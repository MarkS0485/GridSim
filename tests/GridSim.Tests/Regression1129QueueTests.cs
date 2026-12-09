using System.Numerics;
using System.Text.RegularExpressions;
using GridSim.Core.Diagnostics;
using GridSim.Core.Dynamics.Emt;
using GridSim.Core.Dynamics.Emt.Hvdc;
using GridSim.Core.Dynamics.Emt.Nodal;
using GridSim.Core.Estimation;
using GridSim.Core.Harmonics;
using GridSim.Core.Harmonics.Planning;
using GridSim.Core.IO;
using GridSim.Core.IO.Cim.Profiles;
using GridSim.Core.Model;
using GridSim.Core.PowerFlow;
using GridSim.Core.Protection;
using GridSim.Core.Stochastic;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// Fixes from the ranked bug queue of the 2026-11-28/29 sweep (bug job, batch 2). Each test fails without its fix.
/// </summary>
public sealed class Regression1129QueueTests
{
    private static string TempFile(string name)
    {
        string dir = TestTemp.Under($"gridsim-bq1129-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, name);
    }

    // io3-017: a takenUtc written with an offset was read by System.Text.Json as a Local-kind DateTime in the host's zone
    // and written back with the host's offset, so the bytes of a re-saved set (and of the estimate export) depended on
    // the machine's time zone and DST. It is now held as UTC, so every host writes the same 'Z' form.
    [Fact]
    public void Io3_017_a_measurement_set_stamp_with_an_offset_is_held_as_utc()
    {
        string path = TempFile("mset.json");
        new MeasurementSet
        {
            Case = "case9", BaseMva = 100.0, TakenUtc = new DateTime(2024, 3, 1, 12, 0, 0, DateTimeKind.Utc),
            Measurements = [new Measurement(MeasurementKind.VmPu, 1.04, 0.004, Bus: 1)],
        }.Save(path);
        string text = File.ReadAllText(path);
        Assert.Contains("\"2024-03-01T12:00:00Z\"", text, StringComparison.Ordinal);
        File.WriteAllText(path, text.Replace("\"2024-03-01T12:00:00Z\"", "\"2024-03-01T12:00:00+01:00\"", StringComparison.Ordinal));

        MeasurementSet loaded = MeasurementSet.Load(path);
        Assert.Equal(DateTimeKind.Utc, loaded.TakenUtc!.Value.Kind);
        Assert.Equal(new DateTime(2024, 3, 1, 11, 0, 0, DateTimeKind.Utc), loaded.TakenUtc.Value);
        string again = TempFile("mset2.json");
        loaded.Save(again);
        Assert.Contains("\"2024-03-01T11:00:00Z\"", File.ReadAllText(again), StringComparison.Ordinal);
    }

    [Fact]
    public void Io3_017_a_harmonic_source_set_stamp_with_an_offset_is_held_as_utc()
    {
        string path = TempFile("h.json");
        new HarmonicSourceSet
        {
            Case = "case9", TakenUtc = new DateTime(2024, 3, 1, 12, 0, 0, DateTimeKind.Utc),
            Sources = [HarmonicSourceLibrary.Make("6-pulse", bus: 5, fundamentalCurrentPu: 0.8)],
        }.Save(path);
        string text = File.ReadAllText(path);
        Assert.Contains("\"2024-03-01T12:00:00Z\"", text, StringComparison.Ordinal);
        File.WriteAllText(path, text.Replace("\"2024-03-01T12:00:00Z\"", "\"2024-03-01T12:00:00-05:30\"", StringComparison.Ordinal));

        HarmonicSourceSet loaded = HarmonicSourceSet.Load(path);
        Assert.Equal(DateTimeKind.Utc, loaded.TakenUtc!.Value.Kind);
        Assert.Equal(new DateTime(2024, 3, 1, 17, 30, 0, DateTimeKind.Utc), loaded.TakenUtc.Value);
        string again = TempFile("h2.json");
        loaded.Save(again);
        Assert.Contains("\"2024-03-01T17:30:00Z\"", File.ReadAllText(again), StringComparison.Ordinal);
    }

    // io3-017 bit claim: a 'Z' stamp and a naive stamp load with the kind and value they always had.
    [Fact]
    public void Io3_017_z_and_naive_stamps_are_unchanged()
    {
        string path = TempFile("mset.json");
        new MeasurementSet
        {
            Case = "case9", BaseMva = 100.0, TakenUtc = new DateTime(2024, 3, 1, 12, 0, 0, DateTimeKind.Utc),
            Measurements = [new Measurement(MeasurementKind.VmPu, 1.04, 0.004, Bus: 1)],
        }.Save(path);
        string z = File.ReadAllText(path);
        Assert.Equal(DateTimeKind.Utc, MeasurementSet.Load(path).TakenUtc!.Value.Kind);
        File.WriteAllText(path, z.Replace("\"2024-03-01T12:00:00Z\"", "\"2024-03-01T12:00:00\"", StringComparison.Ordinal));
        DateTime naive = MeasurementSet.Load(path).TakenUtc!.Value;
        Assert.Equal(DateTimeKind.Unspecified, naive.Kind);
        Assert.Equal(new DateTime(2024, 3, 1, 12, 0, 0), naive);
    }

    // protection-002: the 21N earth-fault distance element had no collapsed-voltage guard (ANA-02 covered the phase loops
    // of DistanceRelay only), so a relay at the bus of a bolted earth fault decided zone and direction from V_p / I_loop
    // with V_p at rounding level. The study's own result is edited so the relay at the to end of L23 (bus 3) sees a
    // forward residual current and a phase-a voltage of 1e-9 pu lying exactly along the line angle: without the guard
    // that loop is read as Zone 1 (|Z| about 4e-10 pu) and wins over the bus-2 end's Zone 2; with it the loop is not
    // measured and the bus-2 end (Z = j0.2 pu, Zone 2) decides. A real small voltage (1e-3 pu) is still measured.
    [Fact]
    public void Protection_002_a_collapsed_earth_loop_is_not_measured_by_21N()
    {
        var m = new GridModel
        {
            Name = "radial",
            BaseMva = 100,
            Buses = new[] { new Bus(1, BusType.Slack, BaseKv: 20), new Bus(2, BusType.Pq, BaseKv: 132), new Bus(3, BusType.Pq, BaseKv: 132) },
            Generators = new[] { new Generator(1, 0, Vg: 1.0, MBase: 100, SubtransientXdPu: 0.2) },
            Branches = new[]
            {
                new Branch(1, 2, 0, 0.1, Name: "T1", IsTransformer: true, RateAMva: 100,
                    FromWinding: WindingConnection.Delta, ToWinding: WindingConnection.WyeGrounded),
                new Branch(2, 3, 0, 0.2, Name: "L23", RateAMva: 100),
            },
        };
        PowerFlowResult pre = SolverSelector.CreateNewton(m).Solve(m);
        Assert.True(pre.Converged);
        UnbalancedFaultResult fault = FaultAnalysis.Unbalanced(m, pre, 3, FaultType.SingleLineToGround);
        int b3 = -1;
        for (int i = 0; i < fault.BusIds.Count; i++) if (fault.BusIds[i] == 3) b3 = i;
        Assert.True(b3 >= 0);

        RelayVerdict EarthDistanceOnL23(double vaImag)
        {
            // Va = V0 + V1 + V2 = (-1 + j vaImag) + 1 + 0 = j vaImag exactly; Vb and Vc stay about 1.7 pu (healthy loops).
            var v0 = (Complex[])fault.V0.Clone();
            var v1 = (Complex[])fault.V1.Clone();
            var v2 = (Complex[])fault.V2.Clone();
            v0[b3] = new Complex(-1.0, vaImag);
            v1[b3] = new Complex(1.0, 0.0);
            v2[b3] = Complex.Zero;
            // A forward earth-fault current into L23 at bus 3: I0 = I1 = I2 = 0.5, so Ia = 1.5 and |3 I0| = 1.5 releases it.
            var branches = fault.Branches.ToArray();
            var half = new Complex(0.5, 0.0);
            branches[1] = branches[1] with { I0To = half, I1To = half, I2To = half };
            UnbalancedFaultResult edited = fault with { V0 = v0, V1 = v1, V2 = v2, Branches = branches };
            var ctx = new ProtectionContext(m, edited.PositiveSequenceState, new ProtectionSettings(), null, null, edited);
            return Assert.Single(new GroundFaultRelay().Evaluate(ctx),
                v => v.Device.StartsWith("21N", StringComparison.Ordinal) && v.LocationName == "L23");
        }

        RelayVerdict collapsed = EarthDistanceOnL23(1e-9);
        Assert.Equal("21N-Z2", collapsed.Device);
        Assert.DoesNotContain("to end", collapsed.Basis, StringComparison.Ordinal);

        RelayVerdict measured = EarthDistanceOnL23(1e-3);
        Assert.Equal("21N-Z1", measured.Device);
        Assert.Contains("to end", measured.Basis, StringComparison.Ordinal);
    }

    // protection-012: StochasticProvenance.Digest hashed a double's raw bits, so a NaN result gave a digest that depends on
    // the NaN's sign and payload (.NET's double.NaN is 0xFFF8..., an arithmetic NaN varies by CPU and JIT tier). Every NaN
    // is now hashed as DetMath.CanonicalNaNBits (0x7FF8...). Without the fix the two NaNs below give different digests.
    [Fact]
    public void Protection_012_the_stochastic_digest_hashes_every_nan_as_the_canonical_nan()
    {
        double negativeNaN = BitConverter.Int64BitsToDouble(unchecked((long)0xFFF8000000000000UL));
        double payloadNaN = BitConverter.Int64BitsToDouble(0x7FF0000000000001L);
        double canonical = BitConverter.Int64BitsToDouble(GridSim.Core.Numerics.DetMath.CanonicalNaNBits);
        Assert.True(double.IsNaN(negativeNaN) && double.IsNaN(payloadNaN));

        string expected = StochasticProvenance.Digest(new[] { 1.0, canonical, 2.0 });
        Assert.Equal(expected, StochasticProvenance.Digest(new[] { 1.0, double.NaN, 2.0 }));
        Assert.Equal(expected, StochasticProvenance.Digest(new[] { 1.0, negativeNaN, 2.0 }));
        Assert.Equal(expected, StochasticProvenance.Digest(new[] { 1.0, payloadNaN, 2.0 }));

        // The digest is of the canonical bits, little-endian, as an independent SHA-256 of those bytes gives.
        var bytes = new byte[24];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(0), BitConverter.DoubleToInt64Bits(1.0));
        System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(8), 0x7FF8000000000000L);
        System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(16), BitConverter.DoubleToInt64Bits(2.0));
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)), expected);

        // Bit claim: every other value is hashed bit for bit; -0.0 and 0.0 still differ, and infinities are kept.
        Assert.NotEqual(StochasticProvenance.Digest(new[] { 0.0 }), StochasticProvenance.Digest(new[] { -0.0 }));
        Assert.NotEqual(StochasticProvenance.Digest(new[] { double.PositiveInfinity }), StochasticProvenance.Digest(new[] { canonical }));
    }

    // corerest-011: with a verification key, emptying (or deleting) a signed log and deleting its anchor passed as a brand-new
    // log: both signature checks needed an anchor and the entries-but-no-anchor refusal needed entries, so the signed
    // history vanished with no tamper error. A signature with no anchor beside it is now refused before the log is opened.
    [Fact]
    public void Corerest_011_a_signed_log_whose_anchor_was_removed_is_refused()
    {
        string dir = TestTemp.Under($"gridsim-bq1129-audit-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        string log = Path.Combine(dir, "audit.jsonl");
        using var key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        using var pub = System.Security.Cryptography.ECDsa.Create(key.ExportParameters(includePrivateParameters: false));
        AuditRunRecorder.Start(log, "analyst@workstation", "estimate", ProvenanceTag.DerivedFromRecorded, null,
            new AuditRecorderOptions { AnchorSigningKey = key }).Finish(0);
        Assert.True(File.Exists(SignedAuditAnchor.DefaultPathFor(log)));

        File.WriteAllText(log, "");
        File.Delete(AuditAnchorFile.DefaultPathFor(log));
        var ex = Assert.Throws<AuditLogTamperException>(() => AuditRunRecorder.Start(log, "analyst@workstation", "estimate",
            ProvenanceTag.DerivedFromRecorded, null, new AuditRecorderOptions { AnchorVerificationKey = pub }));
        Assert.Contains("is missing but its signature", ex.Message, StringComparison.Ordinal);

        // A truly new log (no anchor and no signature) still starts with a verification key.
        string fresh = Path.Combine(dir, "fresh.jsonl");
        AuditRunRecorder.Start(fresh, "analyst@workstation", "estimate", ProvenanceTag.DerivedFromRecorded, null,
            new AuditRecorderOptions { AnchorVerificationKey = pub }).Finish(0);
        Assert.True(File.Exists(fresh));
    }

    // dynamics-008: an emt3 fault whose clear_s is at or before its at_s was accepted: the solver sorts the two events by time,
    // so the fault stayed applied for the rest of the run (or, at the same instant, never appeared) and the run was reported
    // as Completed. It is now refused, as ThreePhaseEmtEngine refuses it.
    [Theory]
    [InlineData(0.01)]
    [InlineData(0.02)]
    public void Dynamics_008_an_emt3_fault_that_clears_before_it_is_applied_is_refused(double clearS)
    {
        Emt3Study Study(double? clear) => new(5e-5, 0.03, 2, 50, IntegrationRule.Trapezoidal, NodalEventRule.BackwardEulerStep, new NewtonPolicy(),
            ["S", "R"], [new Emt3Source("G", "S", 11_000, 50, 0, 0.5, 0.0)],
            [new Emt3Branch("B", "S", "R", 0.5, 0.01, 1.5, 0.03)], [], [], [], [], [], [],
            [new Emt3Fault("F", "R", "a", 5.0, true, 0.02, clear)],
            [new Emt3Output("vr", "voltage", "R", "a", "")]);
        var ex = Assert.Throws<ArgumentException>(() => Emt3Runner.Run(Study(clearS)));
        Assert.Contains("the fault must clear after it is applied", ex.Message, StringComparison.Ordinal);
    }

    // dynamics-014: a VSC station in power mode clamped only the integral trim of its d-axis reference to CurrentLimitAmps;
    // the feed-forward 2 P* / (3 v_d) was added on top, so the reference went far past the limit (here 20 A against 1 A at the
    // first sample, where v_d is still 0 and the 0.1 v_d,nom floor holds). The whole reference is now held to the limit.
    [Fact]
    public void Dynamics_014_a_power_mode_vsc_reference_is_held_to_its_current_limit()
    {
        VscStationSpec Spec(double limit) => new()
        {
            GridPeakVolts = 325, GridROhm = .1, GridLHenry = .001, FilterROhm = .1, FilterLHenry = .005, DcNominalVolts = 1000, DcCapF = .02,
            Mode = VscStationMode.Power, SetPoint = 1000, CurrentLimitAmps = limit,
        };
        VscOuterLoop Outer(double limit)
        {
            VscHvdcStation st = VscHvdcStation.Add(new NodalNetwork(), "S", "S/", Spec(limit), 1e-5);
            return Assert.IsType<VscOuterLoop>(st.Measurement.Outer);
        }

        // Feed-forward alone: 2 x 1000 / (3 x 32.5) = 20.5 A, far above a 1 A limit.
        (double idLimited, _) = Outer(1.0).Reference(0.0);
        Assert.Equal(1.0, idLimited);

        // Inside the limit the reference is the old sum, bit for bit: feed-forward plus the first trim step.
        double ff = 2.0 * 1000 / (3.0 * (0.1 * 325));
        (double idFree, _) = Outer(1e6).Reference(0.0);
        Assert.True(idFree > ff && idFree < 1e6, $"id* {idFree}");
    }

    // protection-023: an INCOMPLETE Stage 2C carries NaN for the THD it could not predict, and the rule engine took the NaN as
    // a value: a '<=' rule on it FAILED (verdict NON-COMPLIANT) and a condition on it was false (NOT APPLICABLE). Missing
    // evidence is now never a pass and never a fail: the quantity is left out and the rule is NOT EVALUATED (INCOMPLETE).
    [Fact]
    public void Protection_023_a_nan_quantity_from_an_incomplete_stage_2c_is_not_evaluated()
    {
        const string Rules = """
        {
          "schema": "gridsim-connection-rules/1", "id": "toy", "title": "SYNTHETIC toy rules, not a standard",
          "provenance": {"source": "SYNTHETIC TEST FIXTURE", "edition": "none", "filledBy": "test", "date": "2026-11-29"},
          "scope": {"voltageKvMin": 1.0, "voltageKvMax": 60.0, "source": "synthetic"},
          "rules": [
            {"id": "thd", "topic": "harmonics", "clause": "toy 1", "quantity": "harmonic.thd_predicted_pct", "comparison": "<=", "limit": 4.0, "unit": "%"},
            {"id": "inc", "topic": "harmonics", "clause": "toy 2", "quantity": "harmonic.thd_planning_level_pct", "comparison": "<=", "limit": 8.0, "unit": "%",
             "when": [{"quantity": "harmonic.thd_incremental_pct", "op": ">", "value": 0.5}]}
          ]
        }
        """;
        var stage2C = new G55Stage2CResult("INCOMPLETE", 5.0, double.NaN, double.NaN, double.NaN, false, [], ["order 5"], "background not measured");
        var assessment = new ConnectionAssessmentResult(ConnectionAssessmentRunner.Format, ConnectionAssessmentRunner.Incomplete, "test", 11.0, "toy",
            5.0, [], stage2C, null, []);
        IReadOnlyDictionary<string, double> q = Quantities.FromAssessment(assessment);
        Assert.DoesNotContain("harmonic.thd_predicted_pct", q.Keys);
        Assert.DoesNotContain("harmonic.thd_incremental_pct", q.Keys);
        Assert.Equal(5.0, q["harmonic.thd_planning_level_pct"]);

        ConnectionRuleSet set = ConnectionRuleSet.Parse(Rules);
        RuleSetResult r = RuleSetEngine.Evaluate(set, 11.0, q);
        Assert.Equal(RuleSetEngine.Incomplete, r.Verdict);
        Assert.All(r.Rules, x => Assert.Equal(RuleOutcome.NotEvaluated, x.Outcome));

        // The engine also takes a NaN handed to it directly as not supplied (it used to FAIL the rule).
        var direct = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["harmonic.thd_predicted_pct"] = double.NaN, ["harmonic.thd_planning_level_pct"] = 5.0, ["harmonic.thd_incremental_pct"] = double.NaN,
        };
        RuleSetResult d = RuleSetEngine.Evaluate(set, 11.0, direct);
        Assert.Equal(0, d.Failed);
        Assert.Equal(0, d.NotApplicable);
        Assert.Equal(RuleSetEngine.Incomplete, d.Verdict);
    }

    // io-015: the CGMES node-breaker reader read a numeric property that is present but not a number ('0,05', 'n/a') as
    // absent, so its default (0 ohm here) applied without a word, and took NaN or Infinity text as read; a malformed gridsim:
    // model description escaped as a raw JsonException. Each is now an InvalidDataException naming what is wrong.
    [Theory]
    [InlineData("0,05")]
    [InlineData("n/a")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    public void Io_015_a_cgmes_node_breaker_number_that_is_not_a_finite_number_is_refused(string bad)
    {
        CgmesExportResult e = CgmesSubstationExporter.Export(GridSim.Tests.Substations.CgmesProfilesTests.Rich());
        var docs = e.Files.Select(f => (f.Kind, f.FileName, f.Text)).ToList();
        Assert.NotNull(CgmesSubstationReader.Read(docs).Model);
        var edited = docs.Select(d => (d.Kind, d.FileName, Regex.Replace(d.Text, @"PowerTransformerEnd\.r>[^<]*<", "PowerTransformerEnd.r>" + bad + "<"))).ToList();
        Assert.NotEqual(docs.Select(d => d.Text), edited.Select(d => d.Item3));
        var ex = Assert.Throws<InvalidDataException>(() => CgmesSubstationReader.Read(edited));
        Assert.Contains("PowerTransformerEnd.r = '" + bad + "' is not a finite number", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Io_015_a_malformed_cgmes_model_description_is_refused_as_data()
    {
        CgmesExportResult e = CgmesSubstationExporter.Export(GridSim.Tests.Substations.CgmesProfilesTests.Rich());
        var docs = e.Files.Select(f => (f.Kind, f.FileName, f.Text.Replace("gridsim:{", "gridsim:{,", StringComparison.Ordinal))).ToList();
        Assert.Contains(docs, d => d.Item3.Contains("gridsim:{,", StringComparison.Ordinal));
        var ex = Assert.Throws<InvalidDataException>(() => CgmesSubstationReader.Read(docs));
        Assert.Contains("Model.description", ex.Message, StringComparison.Ordinal);
    }
}
