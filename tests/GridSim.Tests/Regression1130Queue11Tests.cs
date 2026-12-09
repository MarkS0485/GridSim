using System.Numerics;
using GridSim.Core.Dynamics.SmallSignal.Full;
using GridSim.Core.Dynamics.UserModels;
using GridSim.Core.Harmonics;
using GridSim.Core.IO.Cim.Shacl;
using GridSim.Core.Model;
using GridSim.Core.PowerFlow;
using GridSim.Core.Presentation.Workbench;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// Bug job, code-only pass 11 (2026-11-30): the low-severity fixes of the eleventh pass.
/// </summary>
public sealed class Regression1130Queue11Tests
{
    // ---- full small-signal controller operating outputs (dynamics3-004 #320) ---------------------------------------------

    // A governor (speed in, pm out) whose output is twice its preset reference: it does not hold pm0 at the operating point.
    private const string DoublingGovernorDoc = """
    {
      "format": "gridsim-model/1", "id": "GOV2X", "role": "governor", "source": "test fixture",
      "ports": { "inputs": [ { "name": "speed", "unit": "pu" } ], "outputs": [ { "name": "pm", "unit": "pu", "from": "pmech" } ] },
      "blocks": [
        { "id": "pref", "type": "hold" },
        { "id": "twice", "type": "gain", "inputs": ["pref"], "params": { "k": 2.0 } },
        { "id": "droop", "type": "gain", "inputs": ["speed"], "params": { "k": -20.0 } },
        { "id": "pmech", "type": "sum", "inputs": ["twice", "droop"], "signs": "++" }
      ],
      "initialisation": { "inputs": [ { "name": "pm0", "unit": "pu" } ], "steps": [
        { "action": "initialise", "block": "pref", "values": ["pm0"] } ] }
    }
    """;

    // An exciter (verr and speed in, efd out) whose output is twice what its initialisation sets: it does not hold efd0.
    private const string DoublingExciterDoc = """
    {
      "format": "gridsim-model/1", "id": "EXC2X", "title": "doubling exciter", "role": "exciter", "source": "test fixture",
      "parameters": [ { "name": "K", "unit": "pu", "value": 50.0, "min": 0, "minExclusive": true, "description": "gain" } ],
      "ports": {
        "inputs": [ { "name": "verr", "unit": "pu" }, { "name": "speed", "unit": "pu" } ],
        "outputs": [ { "name": "efd", "unit": "pu", "from": "twice" } ]
      },
      "blocks": [
        { "id": "a", "type": "lag", "inputs": ["verr"], "params": { "gain": "@K", "time": 0.05 } },
        { "id": "twice", "type": "gain", "inputs": ["a"], "params": { "k": 2.0 } }
      ],
      "initialisation": {
        "inputs": [ { "name": "efd0", "unit": "pu" } ],
        "equilibriumError": "verr0",
        "steps": [
          { "id": "verr0", "type": "div", "inputs": ["efd0"], "params": { "d": "@K" } },
          { "action": "initialise", "block": "a", "values": ["efd0"] }
        ]
      }
    }
    """;

    private static FullSmallSignalModel AssembleWith(UserModel? exciter, UserModel? governor)
    {
        (GridModel model, PowerFlowResult pf) = R412Fixtures.Smib(80.0, 1.0, 0.3, 1.0, 3.5);
        var specs = new List<FullMachineSpec>
        {
            new(0, FullMachineModel.Classical, Xdp: R412Fixtures.XInf, InfiniteBus: true),
            new(1, FullMachineModel.FluxDecay, Xdp: 0.3, Xd: 1.6, Xq: 1.5, Tdop: 5.0, Exciter: exciter, Governor: governor),
        };
        return FullModelAssembler.Assemble(model, pf, specs);
    }

    /// <summary>dynamics3-004 (#320): a governor that does not hold pm0 is reported NOT LINEARISED [not-at-equilibrium]; it escaped
    /// as an InvalidOperationException 'internal consistency'.</summary>
    [Fact]
    public void Dynamics3_004_a_governor_off_pm0_is_not_linearised()
    {
        FullSmallSignalModel fm = AssembleWith(R412Fixtures.Sexs(50.0, 0.05), UserModel.FromDocument(R412Fixtures.Doc(DoublingGovernorDoc)));
        NotLinearisedController nl = Assert.Single(fm.NotLinearised);
        Assert.Equal("GOV2X (governor)", nl.Controller);
        Assert.StartsWith("[not-at-equilibrium]", nl.Reason, StringComparison.Ordinal);
        Assert.Contains("pm0", nl.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain(fm.States, st => st.Category == FullStateCategory.Governor);
    }

    /// <summary>dynamics3-004 (#320): an exciter that does not hold efd0 is reported NOT LINEARISED [not-at-equilibrium]; it was
    /// linearised about a point where dE'q/dt is not zero, and A was reported as a valid linearisation.</summary>
    [Fact]
    public void Dynamics3_004_an_exciter_off_efd0_is_not_linearised()
    {
        FullSmallSignalModel fm = AssembleWith(UserModel.FromDocument(R412Fixtures.Doc(DoublingExciterDoc)), null);
        NotLinearisedController nl = Assert.Single(fm.NotLinearised);
        Assert.Equal("EXC2X (exciter)", nl.Controller);
        Assert.StartsWith("[not-at-equilibrium]", nl.Reason, StringComparison.Ordinal);
        Assert.Contains("efd0", nl.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain(fm.States, st => st.Category == FullStateCategory.Exciter);
    }

    /// <summary>dynamics3-004 (#320): a well-formed exciter (SEXS) still holds efd0 and is linearised.</summary>
    [Fact]
    public void Dynamics3_004_a_well_formed_exciter_is_still_linearised()
    {
        FullSmallSignalModel fm = AssembleWith(R412Fixtures.Sexs(50.0, 0.05), null);
        Assert.Empty(fm.NotLinearised);
        Assert.Contains(fm.States, st => st.Category == FullStateCategory.Exciter);
    }

    // ---- coupled harmonic power flow (protection-024 #246) ---------------------------------------------------------------

    private static GridModel ResonantFeeder() => new()
    {
        BaseMva = 100,
        FrequencyHz = 50,
        Buses = new[] { new Bus(0, BusType.Slack, Bs: -500), new Bus(1, BusType.Pq, Bs: 8) },
        Generators = Array.Empty<Generator>(),
        Branches = new[] { new Branch(0, 1, 0.002, 0.1) },
    };

    /// <summary>protection-024 (#246): two converters on one bus are two Norton branches: the same as one converter of twice the
    /// current with twice the coupling admittance (the bus set folded ONE admittance in, so two behaved as one).</summary>
    [Fact]
    public void Protection024_two_converters_on_one_bus_each_add_their_coupling_admittance()
    {
        GridModel model = ResonantFeeder();
        var opt = new HarmonicModelOptions { Orders = new[] { 5, 7 } };
        var two = new[] { HarmonicSourceLibrary.Make("6-pulse", bus: 1, fundamentalCurrentPu: 0.25), HarmonicSourceLibrary.Make("6-pulse", bus: 1, fundamentalCurrentPu: 0.25) };
        var one = new[] { HarmonicSourceLibrary.Make("6-pulse", bus: 1, fundamentalCurrentPu: 0.5) };
        CoupledHarmonicResult rTwo = CoupledHarmonicPowerFlow.Solve(model, two, new NortonCouplingModel(0.2), opt);
        CoupledHarmonicResult rOneDouble = CoupledHarmonicPowerFlow.Solve(model, one, new NortonCouplingModel(0.4), opt);
        CoupledHarmonicResult rOneSingle = CoupledHarmonicPowerFlow.Solve(model, one, new NortonCouplingModel(0.2), opt);
        for (int oi = 0; oi < opt.Orders.Count; oi++)
        {
            Complex a = rTwo.Result.Voltage[oi][1], b = rOneDouble.Result.Voltage[oi][1];
            Assert.True((a - b).Magnitude <= 1e-12 * (1.0 + b.Magnitude), $"order {opt.Orders[oi]}: {a} vs {b}");
            Assert.True(a.Magnitude < rOneSingle.Result.Voltage[oi][1].Magnitude);
        }
    }

    /// <summary>protection-024 (#246): a NaN or non-positive tolerance and an iteration limit below 1 are refused.</summary>
    [Theory]
    [InlineData(double.NaN, 50)]
    [InlineData(0.0, 50)]
    [InlineData(-1e-10, 50)]
    [InlineData(double.PositiveInfinity, 50)]
    [InlineData(1e-10, 0)]
    [InlineData(1e-10, -3)]
    public void Protection024_bad_tolerance_or_iteration_limit_is_refused(double tol, int maxIter)
    {
        var src = new[] { HarmonicSourceLibrary.Make("6-pulse", bus: 1, fundamentalCurrentPu: 0.5) };
        Assert.Throws<ArgumentOutOfRangeException>(() => CoupledHarmonicPowerFlow.Solve(
            ResonantFeeder(), src, new NortonCouplingModel(), new HarmonicModelOptions { Orders = new[] { 5 } }, tol: tol, maxIter: maxIter));
    }

    // ---- SHACL lexical and range checks (io-025 #314) ----------------------------------------------------------------------

    private static bool ShaclConforms(string value, string constraint)
    {
        var data = new RdfGraph();
        TurtleReader.Read(data, "@prefix ex: <http://e/> .\n@prefix xsd: <http://www.w3.org/2001/XMLSchema#> .\nex:a ex:v " + value + " .\n", "d.ttl");
        var shapes = new RdfGraph();
        TurtleReader.Read(shapes, "@prefix sh: <http://www.w3.org/ns/shacl#> .\n@prefix ex: <http://e/> .\n@prefix xsd: <http://www.w3.org/2001/XMLSchema#> .\n"
            + "[] a sh:NodeShape ; sh:targetNode ex:a ; sh:property [ sh:path ex:v ; " + constraint + " ] .\n", "s.ttl");
        return ShaclValidator.Validate(data, shapes).Conforms;
    }

    /// <summary>io-025 (#314): XSD lexical forms use ASCII digits only; INF is a number to the range tests and 'Infinity' is not;
    /// sh:maxLength counts characters, not UTF-16 units.</summary>
    [Fact]
    public void Io025_shacl_checks_follow_the_xsd_lexical_spaces()
    {
        Assert.True(ShaclConforms("\"123\"^^xsd:integer", "sh:datatype xsd:integer"));
        Assert.False(ShaclConforms("\"\u0661\u0662\u0663\"^^xsd:integer", "sh:datatype xsd:integer"));       // Arabic-Indic digits
        Assert.False(ShaclConforms("\"\uFF11\uFF12\"^^xsd:decimal", "sh:datatype xsd:decimal"));             // full-width digits
        Assert.True(ShaclConforms("\"INF\"^^xsd:double", "sh:minInclusive 0"));
        Assert.False(ShaclConforms("\"INF\"^^xsd:double", "sh:maxInclusive 1000"));
        Assert.True(ShaclConforms("\"-INF\"^^xsd:double", "sh:maxExclusive 0"));
        Assert.False(ShaclConforms("\"Infinity\"", "sh:minInclusive 0"));
        Assert.True(ShaclConforms("\"2.5\"^^xsd:double", "sh:minInclusive 1 ; sh:maxInclusive 3"));
        Assert.True(ShaclConforms("\"\U0001F600\U0001F600\"", "sh:maxLength 2"));                       // two characters, four UTF-16 units
        Assert.False(ShaclConforms("\"\U0001F600\U0001F600\"", "sh:maxLength 1"));
        Assert.True(ShaclConforms("\"\U0001F600\U0001F600\"", "sh:minLength 2"));
    }

    // ---- workbench canonical fields (final-015 #402) -------------------------------------------------------------------

    /// <summary>final-015 (#402): a free text in a canonical form escapes the backslash, tab, line feed and carriage return, so
    /// ("a TAB b", "c") and ("a", "b TAB c") joined by a tab are no longer one text; plain text is unchanged.</summary>
    [Fact]
    public void Final015_canonical_fields_escape_the_separators()
    {
        string bs = ((char)92).ToString();
        Assert.Equal("plain id 1", WorkbenchText.Field("plain id 1"));
        Assert.Equal("a" + bs + "tb", WorkbenchText.Field("a\tb"));
        Assert.Equal("a" + bs + "nb" + bs + "r", WorkbenchText.Field("a\nb\r"));
        Assert.Equal(bs + bs, WorkbenchText.Field(bs));
        Assert.NotEqual(WorkbenchText.Field("a" + bs + "tb"), WorkbenchText.Field("a\tb"));
        Assert.NotEqual(WorkbenchText.Field("a\tb") + "\t" + WorkbenchText.Field("c"), WorkbenchText.Field("a") + "\t" + WorkbenchText.Field("b\tc"));
    }

    // ---- complex Bessel overflow (leftovers-001 #345) ------------------------------------------------------------------

    /// <summary>leftovers-001 (#345): exp of a large real argument is (inf, 0), not (inf, NaN); I0 and I1 at Re z = 710, where
    /// exp(z) overflows but the functions do not (I0(710) is about 3.3e306), are finite.</summary>
    [Fact]
    public void Leftovers001_bessel_values_overflow_only_with_the_true_value()
    {
        Complex big = GridSim.Core.Numerics.ComplexBessel.Exp(new Complex(800.0, 0.0));
        Assert.True(double.IsPositiveInfinity(big.Real));
        Assert.Equal(0.0, big.Imaginary);
        Assert.Equal(Math.Exp(3.0), GridSim.Core.Numerics.ComplexBessel.Exp(new Complex(3.0, 0.0)).Real, 12);

        GridSim.Core.Numerics.ComplexBessel.Values v = GridSim.Core.Numerics.ComplexBessel.Unscaled(new Complex(710.0, 0.0));
        Assert.True(double.IsFinite(v.I0.Real) && double.IsFinite(v.I1.Real), $"I0 {v.I0}, I1 {v.I1}");
        Assert.InRange(v.I0.Real, 3.0e306, 3.6e306);
        Assert.True(v.I1.Real < v.I0.Real);
        Assert.Equal(0.0, v.I0.Imaginary);
    }
}
