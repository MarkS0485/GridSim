using System.Globalization;
using GridSim.Core.IO.Psse;
using GridSim.Core.Model;
using GridSim.Core.PowerFlow;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// #259: a device-coupled power flow that fails on a FACTS / static var compensator or VSC rating step after its AC solve
/// still carries every device family's results at that solve (they were null), and a settled solve is unchanged.
/// Network: <see cref="PsseFactsTests.Case"/> with a STATCOM and a switched shunt at bus 2, as in
/// <see cref="PsseSharedVoltageControlTests"/>.
/// </summary>
public sealed class Bug259HvdcFailureResultsTests
{
    private static string I(double v) => v.ToString("R", CultureInfo.InvariantCulture);

    private static string Statcom(double vset, double rmpct)
        => $"'S', 2, 0, 1, 0, 0, {I(vset)}, 500, 9999, 0.9, 1.1, 1.0, 0, 0.05, {I(rmpct)}, 1, 0, 0, 0, 0, ''";

    private static string Svc(double vhi, double vlo, double rmpct) => $"2, 2, 0, 1, {I(vhi)}, {I(vlo)}, 0, {I(rmpct)}, '', 0, 4, 25";

    private static GridModel Read(string facts, string svc)
    {
        string raw = PsseFactsTests.Case(facts).Replace("0 / END OF FACTS DEVICE DATA, BEGIN SWITCHED SHUNT DATA",
            "0 / END OF FACTS DEVICE DATA, BEGIN SWITCHED SHUNT DATA\n" + svc, StringComparison.Ordinal);
        return PsseRawParser.ParseWithDiagnostics(raw, "bug259", new PsseReadOptions { FrequencyHz = 50, ApplyShuntControl = true }).Model;
    }

    [Fact]
    public void A_facts_failure_keeps_the_facts_and_svc_results_of_its_solve()
    {
        // The STATCOM holds 1.01 pu, below the SVC's band 1.02..1.04: a set-point conflict after the AC solve.
        PowerFlowResult pf = new NewtonRaphsonPowerFlow().Solve(Read(Statcom(1.01, 50), Svc(1.04, 1.02, 50)));
        Assert.False(pf.Converged);
        Assert.Contains("conflicting set-points", pf.FactsNote, StringComparison.Ordinal);
        FactsResult f = Assert.Single(pf.FactsDevices!);
        Assert.Equal("S", f.Name);
        SvcResult s = Assert.Single(pf.StaticVarCompensators!);
        Assert.Equal(SvcState.Initial, s.State);   // the state the failing solve was made with, before the update
    }

    [Fact]
    public void A_settled_solve_is_unchanged_and_repeats_bit_for_bit()
    {
        GridModel m = Read(Statcom(1.01, 50), Svc(1.03, 0.97, 50));
        PowerFlowResult a = new NewtonRaphsonPowerFlow().Solve(m), b = new NewtonRaphsonPowerFlow().Solve(m);
        Assert.True(a.Converged, a.FactsNote);
        Assert.Equal(a.Vm.Select(BitConverter.DoubleToInt64Bits), b.Vm.Select(BitConverter.DoubleToInt64Bits));
        Assert.Equal(BitConverter.DoubleToInt64Bits(a.FactsDevices![0].ShuntMvar), BitConverter.DoubleToInt64Bits(b.FactsDevices![0].ShuntMvar));
        Assert.Equal(SvcState.Initial, Assert.Single(a.StaticVarCompensators!).State);
    }
}
