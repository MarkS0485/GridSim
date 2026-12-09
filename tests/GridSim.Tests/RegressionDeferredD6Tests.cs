using System.Numerics;
using System.Text;
using GridSim.Core.Api;
using GridSim.Core.Distribution;
using GridSim.Core.Estimation;
using GridSim.Core.Harmonics;
using GridSim.Core.IO;
using GridSim.Core.IO.Cim.Shacl;
using GridSim.Core.IO.Json;
using GridSim.Core.IO.Json.Lossless;
using GridSim.Core.IO.Matpower;
using GridSim.Core.Model;
using GridSim.Core.Numerics;
using GridSim.Gda;
using GridSim.Gda.Ltds;
using GridSim.Gda.Npg;
using GridSim.Gpu;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// Deferred decisions batch D6 (2026-12-06): numerics, GPU and IO. The Krylov solvers (#1038), the large-argument Bessel
/// functions (#1400) and the estimators' weights (#834) are rescaled on their overflow branch only; the GPU accelerator is
/// read under the device lock and the driver probe runs once (#1023, #1375); NPg keys tell real voltage collisions apart
/// (#1009); a one-point piecewise cost is refused (#1389); MATPOWER's optional gen columns are reported (#1393); RDF
/// relative IRIs lose their dot segments (#1395); the v2 writer numbers repeated names (#1324); removing the only JSON child
/// keeps its neighbours' comments (#946); PSS/E keys are bound only to the branches they name (#940); parallel branches sum
/// in the three-phase WLS (#1312); and a zero current has no angle (#721). Each test names its tracker id.
/// </summary>
public sealed class RegressionDeferredD6Tests
{
    // ------------------------------------------------------------------------------------------------- #1038 BiCGSTAB

    private static CsrMatrix Csr(double[,] a)
    {
        int n = a.GetLength(0);
        var b = new CsrMatrix.Builder(n);
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
                if (a[i, j] != 0.0) b.Add(i, j, a[i, j]);
        return b.Build();
    }

    [Fact]
    public void D1038_bicgstab_solves_a_finite_system_whose_norms_overflow()
    {
        // 1e200 x [[4, 1], [1, 3]] x = 1e200 x [5, 4] has x = [1, 1]; ||b||^2 = 4.1e401 overflowed, so the solve failed.
        const double s = 1e200;
        CsrMatrix a = Csr(new[,] { { 4 * s, 1 * s }, { 1 * s, 3 * s } });
        var x = new double[2];
        Assert.True(BiCgStab.Solve(a, new[] { 5 * s, 4 * s }, x, Ilu0.Factor(a)));
        Assert.Equal(1.0, x[0], 10);
        Assert.Equal(1.0, x[1], 10);
    }

    [Fact]
    public void D1038_bicgstab_on_1e200_identity_returns_exactly_one()
    {
        // The issue's example: A = 1e200 I, b = 1e200. The rescaled solve divides b by a power of two and multiplies x back.
        CsrMatrix a = Csr(new[,] { { 1e200, 0, 0 }, { 0, 1e200, 0 }, { 0, 0, 1e200 } });
        var x = new double[3];
        Assert.True(BiCgStab.Solve(a, new[] { 1e200, 1e200, 1e200 }, x, Ilu0.Factor(a)));
        Assert.All(x, v => Assert.Equal(1.0, v));
    }

    [Fact]
    public void D1038_complex_bicgstab_solves_a_finite_system_whose_norms_overflow()
    {
        const double s = 1e200;
        var b = new ComplexCsr.Builder(2);
        b.Add(0, 0, 4 * s, 0); b.Add(0, 1, 1 * s, 0); b.Add(1, 0, 1 * s, 0); b.Add(1, 1, 3 * s, 0);
        Complex[]? x = new SparseComplexBiCgStabSolver().Solve(b.Build(), new[] { new Complex(5 * s, 0), new Complex(4 * s, 0) });
        Assert.NotNull(x);
        Assert.True(Complex.Abs(x![0] - 1.0) < 1e-9, $"x0 = {x[0]}");
        Assert.True(Complex.Abs(x[1] - 1.0) < 1e-9, $"x1 = {x[1]}");
    }

    // ------------------------------------------------------------------------------------------------- #1400 Bessel

    [Theory]
    [InlineData(1e10, 0.0)]
    [InlineData(1e300, 0.0)]
    [InlineData(9e307, 9e307)]
    [InlineData(1e-3, 1e12)]
    [InlineData(3e9, -4e9)]
    public void D1400_scaled_bessel_functions_stay_finite_for_huge_arguments(double re, double im)
    {
        var z = new Complex(re, im);
        ComplexBessel.Values v = ComplexBessel.Scaled(z);
        foreach (Complex c in new[] { v.I0, v.I1, v.K0, v.K1 })
            Assert.True(double.IsFinite(c.Real) && double.IsFinite(c.Imaginary), $"{c} at {z}");
        // The Wronskian I0 K1 + I1 K0 = 1/z holds for the scaled functions too (the exp(z) and exp(-z) cancel).
        Complex w = (v.I0 * v.K1 + v.I1 * v.K0) * z;
        Assert.True(Complex.Abs(w - 1.0) < 1e-12, $"z W = {w} at {z}");
    }

    [Fact]
    public void D1400_the_large_real_argument_matches_the_leading_terms()
    {
        // exp(-x) I0(x) = (2 pi x)^(-1/2) (1 + 1/(8x) + ...), exp(x) K0(x) = (pi / 2x)^(1/2) (1 - 1/(8x) + ...).
        const double x = 1e10;
        ComplexBessel.Values v = ComplexBessel.Scaled(new Complex(x, 0));
        Assert.Equal(1.0 / Math.Sqrt(2 * Math.PI * x) * (1 + 1 / (8 * x)), v.I0.Real, 1e-19);
        Assert.Equal(Math.Sqrt(Math.PI / (2 * x)) * (1 - 1 / (8 * x)), v.K0.Real, 1e-19);
        Assert.Equal(0.0, v.I0.Imaginary);
    }

    // ------------------------------------------------------------------------------------------------- #834 weights

    private static MultiPhaseModel TwoBusFeeder() => new(
        new[] { new PhaseBus(0, true, MultiPhaseModel.BalancedNominal()), new PhaseBus(1, false) },
        new[] { new PhaseBranch(0, 1, PhaseImpedance.Diagonal(new Complex(0.02, 0.05))) },
        Array.Empty<PhaseLoad>());

    [Fact]
    public void D834_branch_current_estimator_combines_weights_that_overflow_when_summed()
    {
        // Two measurements per phase with sigma 1e-154: each weight is 1e308 (finite), their sum is infinite and the mean
        // was Inf / Inf. Equal sigmas: the mean is the plain average.
        const double sigma = 1e-154;
        var currents = new List<ThreePhaseCurrent>();
        for (int p = 0; p < 3; p++)
        {
            currents.Add(new ThreePhaseCurrent(0, 1, p, new Complex(0.1, -0.05), sigma));
            currents.Add(new ThreePhaseCurrent(0, 1, p, new Complex(0.3, -0.15), sigma));
        }
        BranchCurrentEstimate e = BranchCurrentDsse.Estimate(TwoBusFeeder(), currents);
        Assert.True(e.Converged);
        Complex[] i = e.BranchCurrents[(0, 1)];
        Assert.All(i, c => Assert.True(Complex.Abs(c - new Complex(0.2, -0.1)) < 1e-15, $"{c}"));
    }

    [Fact]
    public void D834_three_phase_wls_gives_the_same_estimate_when_its_gain_would_overflow()
    {
        MultiPhaseModel model = TwoBusFeeder();
        Complex[] v0 = MultiPhaseModel.BalancedNominal();
        var z = new Complex(0.02, 0.05);
        var current = new Complex(0.4, -0.2);
        (List<ThreePhaseVMag> Vm, List<ThreePhaseCurrent> I) Set(double sigma)
        {
            var vm = new List<ThreePhaseVMag>();
            var cur = new List<ThreePhaseCurrent>();
            for (int p = 0; p < 3; p++)
            {
                Complex ip = current * Complex.FromPolarCoordinates(1.0, -2.0 * Math.PI * p / 3.0);
                cur.Add(new ThreePhaseCurrent(0, 1, p, ip, sigma));
                vm.Add(new ThreePhaseVMag(1, p, (v0[p] - z * ip).Magnitude, sigma));
            }
            return (vm, cur);
        }
        (List<ThreePhaseVMag> vmA, List<ThreePhaseCurrent> iA) = Set(1e-3);
        (List<ThreePhaseVMag> vmB, List<ThreePhaseCurrent> iB) = Set(1e-154);   // weight 1e308: H^T W H overflows
        ThreePhaseWlsResult a = ThreePhaseWlsEstimator.Estimate(model, vmA, iA);
        ThreePhaseWlsResult b = ThreePhaseWlsEstimator.Estimate(model, vmB, iB);
        Assert.True(a.Converged);
        Assert.True(b.Converged);
        for (int p = 0; p < 3; p++)
        {
            Assert.True(Complex.Abs(a.V[1][p] - b.V[1][p]) < 1e-9, $"phase {p}: {a.V[1][p]} vs {b.V[1][p]}");
            Assert.True(double.IsFinite(b.V[1][p].Real) && double.IsFinite(b.V[1][p].Imaginary));
        }
    }

    [Fact]
    public void D834_harmonic_estimator_gives_the_same_injection_when_its_normal_equations_would_overflow()
    {
        GridModel model = IeeeCases.Case9();
        var opt = new HarmonicModelOptions { Orders = new[] { 5 } };
        int source = model.Buses[4].Id;
        List<HarmonicVoltageMeasurement> Meas(double sigma) => model.Buses
            .Select((b, i) => new HarmonicVoltageMeasurement(b.Id, new Complex(100.0 + 10.0 * i, -20.0 + 3.0 * i), sigma)).ToList();
        HarmonicStateEstimate a = HarmonicStateEstimator.Estimate(model, 5, Meas(1.0), new[] { source }, opt);
        HarmonicStateEstimate b = HarmonicStateEstimator.Estimate(model, 5, Meas(1e-154), new[] { source }, opt);   // H^H W z overflows
        Assert.True(double.IsFinite(b.Injection[0].Real) && double.IsFinite(b.Injection[0].Imaginary), $"{b.Injection[0]}");
        Assert.True(Complex.Abs(a.Injection[0] - b.Injection[0]) <= 1e-12 * Complex.Abs(a.Injection[0]), $"{a.Injection[0]} vs {b.Injection[0]}");
        // The weighted residual norm scales with 1 / sigma: 1e154 times the unit-sigma norm.
        Assert.True(Math.Abs(b.ResidualNorm / (a.ResidualNorm * 1e154) - 1.0) < 1e-12, $"{a.ResidualNorm} / {b.ResidualNorm}");
    }

    // ------------------------------------------------------------------------------------------------- #1023 / #1375 GPU

    [Fact]
    public void D1375_concurrent_first_callers_share_one_driver_probe()
    {
        var shared = new SharedDriverProbe();
        int probes = 0;
        using var release = new ManualResetEventSlim(false);
        string Run() => GpuContext.ProbeWithTimeout(() =>
        {
            Interlocked.Increment(ref probes);
            release.Wait();   // a wedged cuInit
            return "late";
        }, TimeSpan.FromMilliseconds(300));

        const int callers = 16;
        var results = new string[callers];
        using var start = new Barrier(callers);
        var threads = new Thread[callers];
        for (int t = 0; t < callers; t++)
        {
            int k = t;
            threads[t] = new Thread(() => { start.SignalAndWait(); results[k] = shared.Get(Run); }) { IsBackground = true };
            threads[t].Start();
        }
        foreach (Thread th in threads) Assert.True(th.Join(TimeSpan.FromSeconds(30)), "a caller did not return");
        try
        {
            Assert.Equal(1, Volatile.Read(ref probes));   // one stranded probe worker, not one per caller
            Assert.All(results, r => Assert.StartsWith("driver probe timed out", r, StringComparison.Ordinal));
            // A later caller gets the stored answer and runs nothing.
            Assert.Equal(results[0], shared.Get(() => throw new InvalidOperationException("must not run")));
        }
        finally { release.Set(); }
    }

    [Fact]
    public void D1023_the_accelerator_is_read_only_under_the_device_lock()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => GpuContext.AcceleratorUnderLock(ILGPU.Runtime.AcceleratorType.Cuda));
        Assert.Contains("while holding GpuContext.Lock", ex.Message, StringComparison.Ordinal);
        lock (GpuContext.Lock)
        {
            // Under the lock it answers (null on a host with no device or before initialisation); it never initialises, so
            // it cannot take InitLock while Lock is held.
            Exception? none = Record.Exception(() => GpuContext.AcceleratorUnderLock(ILGPU.Runtime.AcceleratorType.OpenCL));
            Assert.Null(none);
        }
    }

    // ------------------------------------------------------------------------------------------------- #1009 NPg keys

    private static string NpgLake(string circuits, string transformers, string load)
    {
        string root = TestTemp.Under("gridsim-d1009-npg-" + Guid.NewGuid().ToString("N"));
        string raw = Path.Combine(root, "NorthernPowerGrid", "RAWData");
        void Write(string dataset, string csv)
        {
            Directory.CreateDirectory(Path.Combine(raw, dataset));
            File.WriteAllText(Path.Combine(raw, dataset, dataset + ".csv"), csv);
        }
        Write("LTDS_Appendix_3_Circuit_Data",
            "License,S/S Group,S/S or Busbar Name Node 1,S/S or Busbar Name Node 2,Operating Voltage (kV),Positive Sequence Impedance R (% on 100 MVA Base),Positive Sequence Impedance X (% on 100 MVA Base),Susceptance B (% on 100 MVA Base),Rating (MVA),Circuit Length (km)\n" + circuits);
        Write("LTDS_Appendix_4_Transformer_Data",
            "License,S/S Group,S/S or Busbar Name Node,Primary Voltage (kV),Secondary Voltage (kV),Vector Group,Positive Sequence Impedance R (% on 100 MVA Base),Positive Sequence Impedance X (% on 100 MVA Base),Zero Sequence Reactance X (% on 100 MVA Base),Minimum Tap %,Maximum Tap %,Transformer Rating (MVA)\n" + transformers);
        Write("LTDS_Appendix_5_Load_Information",
            "S/S Group,S/S or Busbar Name,Voltage Level (kV),2024/25 Net (Observed) Maximum Load (MVA),2024/25 Net (Observed) Maximum Load (PF),Firm Capacity (MVA)\n" + load);
        return root;
    }

    [Fact]
    public void D1009_two_circuit_voltages_that_round_alike_are_two_nodes_and_a_load_joins_its_own()
    {
        // 11.41 and 11.42 kV both key "|11.4": the second circuit's end at A used to land on the first's node.
        string root = NpgLake(
            "NPG,Test,A,B,11.41,1,5,0.1,40,5\n" +
            "NPG,Test,A,C,11.42,1,5,0.1,40,5\n" +
            "NPG,Test,D,E,33,1,5,0.1,40,5\n",
            "NPG,Test,D,33,11,Dyn11,1,40,36,-10,10,20\n",
            "Test,A,11.42,5,0.95,10\n" +
            "Test,A,11.41,4,0.95,10\n" +
            "Test,B,11.41,3,0.95,10\n");
        try
        {
            LtdsDataset ds = NpgSource.Load(root, preferParquet: false);
            Assert.Equal(("A|11.4", "B|11.4"), (ds.Circuits[0].Node1, ds.Circuits[0].Node2));   // the first owns the rounded key
            Assert.Equal(("A|11.42", "C|11.4"), (ds.Circuits[1].Node1, ds.Circuits[1].Node2)); // C has one voltage: unchanged
            Assert.Equal(new[] { "A|11.42", "A|11.4", "B|11.4" }, ds.Demand.Select(d => d.Node));
            // A transformer whose two voltages are far apart is untouched.
            LtdsTransformer2 t = Assert.Single(ds.Transformers2);
            Assert.Equal(("D|33", "D|11"), (t.Node1, t.Node2));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void D1009_a_transformer_whose_voltages_round_alike_is_not_a_self_connection()
    {
        string root = NpgLake(
            "NPG,Test,X,Y,33,1,5,0.1,40,5\n",
            "NPG,Test,T,11.42,11.41,Dyn11,1,40,36,-10,10,20\n",
            "Test,X,33,5,0.95,10\n");
        try
        {
            LtdsTransformer2 t = Assert.Single(NpgSource.Load(root, preferParquet: false).Transformers2);
            Assert.Equal("T|11.4", t.Node1);
            Assert.Equal("T|11.41", t.Node2);   // was "T|11.4": both windings on one node
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    // ------------------------------------------------------------------------------------------------- #1389 / #1393 MATPOWER

    private const string Case3 = @"function mpc = c3
mpc.baseMVA = 100;
mpc.bus = [ 1 3 0 0 0 0 1 1 0 230 1 1.1 0.9; 2 1 50 10 0 0 1 1 0 230 1 1.1 0.9; 3 2 0 0 0 0 1 1 0 230 1 1.1 0.9; ];
mpc.gen = [ 1 0 0 100 -100 1 100 1 200 0; 3 20 0 50 -50 1.01 100 1 100 0; ];
mpc.branch = [ 1 2 0.01 0.1 0 0 0 0 0 0 1 -360 360; 2 3 0.01 0.1 0 0 0 0 0 0 1 -360 360; ];
";

    [Fact]
    public void D1389_a_one_point_piecewise_cost_is_refused_at_import()
    {
        string text = Case3 + "mpc.gencost = [ 2 0 0 2 10 0; 1 0 0 1 50 500; ];\n";
        var ex = Assert.Throws<InvalidDataException>(() => MatpowerParser.ParseWithDiagnostics(text, frequencyHz: 50));
        Assert.Contains("mpc.gencost row 2", ex.Message, StringComparison.Ordinal);
        Assert.Contains("needs at least 2 (MW, cost) points", ex.Message, StringComparison.Ordinal);
        // Two points, and a one-coefficient polynomial (a constant cost), still load.
        MatpowerParseResult ok = MatpowerParser.ParseWithDiagnostics(Case3 + "mpc.gencost = [ 2 0 0 1 10; 1 0 0 2 0 0 100 2500; ];\n", frequencyHz: 50);
        Assert.Equal(2, ok.Model.AllGenerators[1].Cost!.PointCount);
    }

    [Fact]
    public void D1393_values_in_the_optional_gen_columns_are_reported_by_name()
    {
        string text = Case3.Replace(
            "mpc.gen = [ 1 0 0 100 -100 1 100 1 200 0; 3 20 0 50 -50 1.01 100 1 100 0; ];",
            "mpc.gen = [ 1 0 0 100 -100 1 100 1 200 0 0 0 0 0 0 0 5 0 0 0 0.5; 3 20 0 50 -50 1.01 100 1 100 0 0 0 0 0 0 0 0 0 0 0 0; ];",
            StringComparison.Ordinal);
        MatpowerParseResult r = MatpowerParser.ParseWithDiagnostics(text, frequencyHz: 50);
        string note = Assert.Single(r.Notes, n => n.Contains("optional mpc.gen columns", StringComparison.Ordinal));
        Assert.Contains("RAMP_AGC (column 17), APF (column 21)", note, StringComparison.Ordinal);
        Assert.Contains("1 generator row(s)", note, StringComparison.Ordinal);
        // All-zero optional columns (the MATPOWER default) say nothing.
        string zeros = Case3.Replace("1 0 0 100 -100 1 100 1 200 0;", "1 0 0 100 -100 1 100 1 200 0 0 0 0 0 0 0 0 0 0 0 0;", StringComparison.Ordinal)
                            .Replace("3 20 0 50 -50 1.01 100 1 100 0;", "3 20 0 50 -50 1.01 100 1 100 0 0 0 0 0 0 0 0 0 0 0 0;", StringComparison.Ordinal);
        Assert.DoesNotContain(MatpowerParser.ParseWithDiagnostics(zeros, frequencyHz: 50).Notes, n => n.Contains("optional mpc.gen columns", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------------------------------------------- #1395 RDF

    [Theory]
    [InlineData("http://ex.org/a/b/doc.xml", "../equipment#x", "http://ex.org/a/equipment#x")]
    [InlineData("http://ex.org/a/b/doc.xml", "./c#x", "http://ex.org/a/b/c#x")]
    [InlineData("http://a/b/c/d;p?q", "../../../g", "http://a/g")]
    [InlineData("http://a/b/c/d;p?q", "../g", "http://a/b/g")]
    [InlineData("http://a/b/c/d;p?q", "./g/.", "http://a/b/c/g/")]
    [InlineData("http://ex.org/a/b/doc.xml", "c#x", "http://ex.org/a/b/c#x")]          // no dot segment: as before
    [InlineData("http://ex.org/a/b/doc.xml", "#x", "http://ex.org/a/b/doc.xml#x")]
    public void D1395_relative_iris_resolve_with_dot_segments_removed(string baseIri, string reference, string expected)
        => Assert.Equal(expected, RdfGraph.Resolve(baseIri, reference));

    // ------------------------------------------------------------------------------------------------- #1324 v2 names

    [Fact]
    public void D1324_repeated_branch_and_boundary_names_are_numbered_and_disclosed()
    {
        GridModel m = IeeeCases.Case9();
        var branches = m.Branches.Select((b, i) => b with { Name = i < 2 ? "L1" : "L" + (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) }).ToList();
        var boundaries = new[]
        {
            new Boundary("B", 100, new[] { new BoundaryBranch("L3") }),
            new Boundary("B", 200, new[] { new BoundaryBranch("L4") }),
        };
        GridModel dup = m.CopyWith(branches: branches, boundaries: boundaries);
        using TrackedTempDir dir = TestTemp.NewDir("gridsim-d1324-");
        V2CaseWriteResult w = V2CaseWriter.Write(dup, dir.File("d.case.json"));
        string network = File.ReadAllText(w.NetworkPath);
        Assert.Contains("\"L1#2\"", network, StringComparison.Ordinal);
        Assert.Contains("\"B#2\"", network, StringComparison.Ordinal);
        Assert.Contains(w.Notes, n => n.StartsWith("1 branch(es) repeat another branch's name", StringComparison.Ordinal));
        Assert.Contains(w.Notes, n => n.StartsWith("1 boundar(ies) repeat another boundary's name", StringComparison.Ordinal));

        // Unique names: no note, and the written names are the model's.
        GridModel unique = m.CopyWith(branches: m.Branches.Select((b, i) => b with { Name = "U" + i.ToString(System.Globalization.CultureInfo.InvariantCulture) }).ToList());
        V2CaseWriteResult u = V2CaseWriter.Write(unique, dir.File("u.case.json"));
        Assert.DoesNotContain(u.Notes, n => n.Contains("repeat another", StringComparison.Ordinal));
        Assert.DoesNotContain("#2\"", File.ReadAllText(u.NetworkPath), StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------------- #946 JSON

    [Fact]
    public void D946_removing_the_only_child_keeps_the_comments_around_it()
    {
        JsonSourceText t = JsonSourceText.Parse(Encoding.UTF8.GetBytes("[\n  // the one record\n  {\"bus\": 1}, /* trailing note */\n]\n"), "x.json", StringComparer.OrdinalIgnoreCase);
        t = t.Apply(JsonTextOps.RemoveElement(t, t.Root, 0)).Text;
        string after = Encoding.UTF8.GetString(t.ToArray());
        Assert.Equal("[\n  // the one record\n   /* trailing note */\n]\n", after);
        Assert.Empty(t.Root.Elements);

        // Without a comment inside, the container is emptied exactly as before.
        JsonSourceText plain = JsonSourceText.Parse(Encoding.UTF8.GetBytes("[ { \"bus\": 1 } ]"), "y.json", StringComparer.OrdinalIgnoreCase);
        plain = plain.Apply(JsonTextOps.RemoveMember(plain, plain.Root.Elements[0], 0)).Text;
        Assert.Equal("[ {} ]", Encoding.UTF8.GetString(plain.ToArray()));
    }

    // ------------------------------------------------------------------------------------------------- #940 keys

    [Fact]
    public void D940_native_branch_keys_bind_only_to_the_branches_they_name()
    {
        GridModel m = IeeeCases.Case9();
        var right = m.Branches.Select(b => new ElementKeys.BranchId(b.From, b.To, 0, "1", 0)).ToList();
        Assert.Equal("1-4:1", ElementKeys.Branches(m, right)[0]);
        // Either orientation names the branch.
        var reversed = m.Branches.Select(b => new ElementKeys.BranchId(b.To, b.From, 0, "1", 0)).ToList();
        Assert.Equal("4-1:1", ElementKeys.Branches(m, reversed)[0]);
        // Keys of the same count that name other branches (another case, or a shuffled file) are not bound.
        var shifted = right.Skip(1).Append(right[0]).ToList();
        Assert.Equal("1-4", ElementKeys.Branches(m, shifted)[0]);
    }

    // ------------------------------------------------------------------------------------------------- #1312 parallels

    [Fact]
    public void D1312_parallel_branches_carry_the_measured_current_together()
    {
        // Two identical parallel lines from 0 to 1 (the second authored 1 -> 0) are one line of half the impedance.
        Complex zLine = new(0.02, 0.05);
        var parallel = new MultiPhaseModel(
            new[] { new PhaseBus(0, true, MultiPhaseModel.BalancedNominal()), new PhaseBus(1, false) },
            new[] { new PhaseBranch(0, 1, PhaseImpedance.Diagonal(zLine)), new PhaseBranch(1, 0, PhaseImpedance.Diagonal(zLine)) },
            Array.Empty<PhaseLoad>());
        var single = new MultiPhaseModel(
            new[] { new PhaseBus(0, true, MultiPhaseModel.BalancedNominal()), new PhaseBus(1, false) },
            new[] { new PhaseBranch(0, 1, PhaseImpedance.Diagonal(zLine / 2.0)) },
            Array.Empty<PhaseLoad>());
        Complex[] v0 = MultiPhaseModel.BalancedNominal();
        var vm = new List<ThreePhaseVMag>();
        var cur = new List<ThreePhaseCurrent>();
        for (int p = 0; p < 3; p++)
        {
            Complex ip = new Complex(0.4, -0.2) * Complex.FromPolarCoordinates(1.0, -2.0 * Math.PI * p / 3.0);
            cur.Add(new ThreePhaseCurrent(0, 1, p, ip, 1e-3));
            vm.Add(new ThreePhaseVMag(1, p, (v0[p] - zLine / 2.0 * ip).Magnitude, 1e-3));
        }
        ThreePhaseWlsResult a = ThreePhaseWlsEstimator.Estimate(parallel, vm, cur);
        ThreePhaseWlsResult b = ThreePhaseWlsEstimator.Estimate(single, vm, cur);
        Assert.True(a.Converged && b.Converged);
        for (int p = 0; p < 3; p++)
            Assert.True(Complex.Abs(a.V[1][p] - b.V[1][p]) < 1e-9, $"phase {p}: {a.V[1][p]} vs {b.V[1][p]}");
        Assert.True(a.ObjectiveJ < 1e-12, $"J = {a.ObjectiveJ}");   // consistent data fits exactly (one line's Y left J large)
    }

    // ------------------------------------------------------------------------------------------------- #721 zero current

    [Fact]
    public void D721_a_zero_current_angle_adds_no_constraint()
    {
        // Case9's 1-4 transformer (tap 1, no charging) carries exactly zero flow at the flat start, where atan2(0, 0) = 0
        // made the row "Va_1 = measured angle" with a unit Jacobian entry.
        GridModel model = IeeeCases.Case9();
        var set = new MeasurementSet
        {
            Case = model.Name, BaseMva = model.BaseMva,
            Measurements = new List<Measurement> { new(MeasurementKind.IAngDeg, -30.0, 0.05, From: 1, To: 4) },
        };
        var mm = new MeasurementModel(model, set);
        int n = model.BusCount;
        var vm = Enumerable.Repeat(1.0, n).ToArray();
        var va = new double[n];
        var h = new double[1];
        mm.EvaluateH(vm, va, h);
        Assert.Equal(mm.ZPu[0], h[0]);   // residual exactly 0
        var j = new double[1, mm.StateSize];
        mm.EvaluateJacobian(vm, va, j);
        for (int c = 0; c < mm.StateSize; c++) Assert.Equal(0.0, j[0, c]);
    }
}
