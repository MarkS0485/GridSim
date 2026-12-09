using System.Globalization;
using GridSim.Core.Dynamics;
using GridSim.Core.Dynamics.Distributed;
using GridSim.Core.Dynamics.Impedance;
using GridSim.Core.Dynamics.Models;
using GridSim.Core.Model;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// Sweep 2026-11-28 culture lows: numbers in Core refusal messages, notes and model names are formatted with the
/// invariant culture, so the same input gives the same text on a de-DE host as on the CLI (which pins the invariant
/// culture). Each test runs its call under de-DE, where a plain interpolation would write a decimal comma.
/// </summary>
public sealed class Regression1129CultureTests
{
    private static T InGerman<T>(Func<T> body)
    {
        CultureInfo was = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            return body();
        }
        finally { CultureInfo.CurrentCulture = was; }
    }

    // #284 dynamics2-013: the canonical Thevenin model's NAME travels into results and reports.
    [Fact]
    public void Dynamics2_013_the_canonical_scr_model_name_is_invariant()
    {
        GridModel m = InGerman(() => GridImpedanceAssembler.CanonicalThevenin(2.5, 10.0, 1.0, 100.0));
        Assert.Equal("canonical-scr2.50", m.Name);
    }

    // #284 dynamics2-013: FrequencyBands names the refused edges.
    [Fact]
    public void Dynamics2_013_frequency_band_refusal_is_invariant()
    {
        var ex = InGerman(() => Assert.Throws<ArgumentException>(() => new FrequencyBands(50.0, 49.8, 50.2, 49.5, 50.5, 49.9)));
        Assert.Contains("LFDD 49.9, statutory 49.5 / 50.5", ex.Message, StringComparison.Ordinal);
    }

    // #284 dynamics2-013: PSS1A improper-stage refusal.
    [Fact]
    public void Dynamics2_013_pss1a_refusal_is_invariant()
    {
        var ex = InGerman(() => Assert.Throws<ArgumentOutOfRangeException>(() => new Pss1a(10.0, 10.0, 0.5, 0.0, 0.0, 0.0)));
        Assert.Contains("= 0.5 is a pure derivative", ex.Message, StringComparison.Ordinal);
    }

    // #208 dynamics-025: the live-step guard shared by the frequency integrators.
    [Fact]
    public void Dynamics025_live_step_refusal_is_invariant()
    {
        var ex = InGerman(() => Assert.Throws<ArgumentOutOfRangeException>(() => SwingKernel.RequireLiveStep(-0.5, 0.0, "Probe")));
        Assert.Contains("(got -0.5 s)", ex.Message, StringComparison.Ordinal);
    }

    // #182 dynamics-021: ClassicalInit's no-inertia message.
    [Fact]
    public void Dynamics021_classical_no_inertia_message_is_invariant()
    {
        string text = InGerman(() => ClassicalInit.NoInertiaMessage(new Generator(1, 0.0, H: 0.25)));
        Assert.Contains("(H = 0.25)", text, StringComparison.Ordinal);
    }

    // #168 corerest-016: GridModel.Validate's voltage-band message.
    [Fact]
    public void Corerest016_validate_voltage_band_message_is_invariant()
    {
        var m = new GridModel
        {
            Name = "band", BaseMva = 100,
            Buses = new[] { new Bus(1, BusType.Slack, BaseKv: 11, VminPu: 1.05, VmaxPu: 0.95), new Bus(2, BusType.Pq, Pd: 1, BaseKv: 11) },
            Generators = new[] { new Generator(1, Pg: 0, Vg: 1.0) },
            Branches = new[] { new Branch(1, 2, 0.01, 0.02) },
        };
        IReadOnlyList<GridDiagnostic> diags = InGerman(() => m.Validate());
        Assert.Contains(diags, d => d.Message.Contains("VminPu 1.05 is above its VmaxPu 0.95", StringComparison.Ordinal));
    }

    // #244 protection-022: harmonic active-front-end impedance refusal.
    [Fact]
    public void Protection022_harmonic_refusal_is_invariant()
    {
        var ex = InGerman(() => Assert.Throws<ArgumentException>(
            () => GridSim.Core.Harmonics.FrequencyDependentYBus.ValidateActiveFrontEndImpedance(0.0, -0.5)));
        Assert.Contains("got -0.5.", ex.Message, StringComparison.Ordinal);
    }

    // #78 numerics-001: NumericTolerances row-scale refusal.
    [Fact]
    public void Numerics001_row_scale_refusal_is_invariant()
    {
        var ex = InGerman(() => Assert.Throws<ArgumentException>(
            () => GridSim.Core.Numerics.NumericTolerances.ToRowPivotFloors(new double[] { 2.5 }, 1.5)));
        Assert.Contains("the scale 2.5, above the matrix scale 1.5", ex.Message, StringComparison.Ordinal);
    }
}
