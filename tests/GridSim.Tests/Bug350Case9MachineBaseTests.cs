using GridSim.Core.Dynamics.Distributed;
using GridSim.Core.IO;
using GridSim.Core.Model;
using GridSim.Core.PowerFlow;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// #350: the built-in case9 carries the Anderson and Fouad WSCC 9-bus machine data, published on the 100 MVA base (H 23.64 /
/// 6.40 / 3.01 s; X'd 0.0608 / 0.1198 / 0.1813 pu), converted onto each machine's rating, which stays its MBase (247.5 / 192 /
/// 128 MVA; Mark 2026-12-01, industry norms: machine and controller data are per-unit on the rating). It read the 100 MVA
/// values as if they were on the ratings, which put 2.5 / 1.9 / 1.3 times the published stored energy on the machines and
/// divided X'd by the same factors on the system base.
/// <para>Expectations changed 2026-12-01 with the encoding (these tests were added with #350 and never released): MBase is
/// the rating, not 100 MVA. What they prove is unchanged: the published stored energies, the 3.305 GVA s total, the book's
/// internal voltages, and H on the system base equal to the published value.</para>
/// </summary>
public sealed class Bug350Case9MachineBaseTests
{
    [Fact]
    public void The_machines_carry_the_published_stored_energies_on_their_ratings()
    {
        GridModel c = IeeeCases.Case9();
        var byBus = c.Generators.ToDictionary(g => g.Bus);
        // Anderson and Fouad's stored energies at rated speed: 2364, 640 and 301 MW s, with H = 23.64 / 6.40 / 3.01 s on
        // 100 MVA. On each rating, H = E / rating, so H * MBase is the published energy and H * MBase / 100 the published H.
        foreach ((int bus, double rating, double hSys, double e) in new[] { (1, 247.5, 23.64, 2364.0), (2, 192.0, 6.40, 640.0), (3, 128.0, 3.01, 301.0) })
        {
            Assert.Equal(rating, byBus[bus].MBase);
            Assert.Equal(e / rating, byBus[bus].H);
            // E / rating * rating and that * rating / 100 return the published numbers exactly for these three (checked in
            // IEEE doubles); the bound is half an ulp of each, should a platform round a product differently.
            Assert.True(Math.Abs(byBus[bus].H * byBus[bus].MBase - e) <= 1e-12 * e, $"bus {bus}: E = {byBus[bus].H * byBus[bus].MBase:R} MW s");
            Assert.True(Math.Abs(byBus[bus].H * byBus[bus].MBase / 100.0 - hSys) <= 1e-12 * hSys, $"bus {bus}: H on 100 MVA = {byBus[bus].H * byBus[bus].MBase / 100.0:R} s");
        }
        // The system total is (2364 + 640 + 301) / 1000 = 3.305 GVA s (it was 7.465).
        Assert.True(Math.Abs(c.SystemInertiaGvaS - 3.305) <= 1e-12, $"system inertia {c.SystemInertiaGvaS:R} GVA s");
    }

    [Fact]
    public void The_classical_internal_voltages_are_anderson_and_fouads()
    {
        // Anderson and Fouad's nine-bus example builds the classical model from the solved load flow with X'd on the 100 MVA
        // base and prints E1 = 1.0566 at 2.2717 deg, E2 = 1.0502 at 19.7315 deg, E3 = 1.0170 at 13.1752 deg (slack angle 0).
        // By hand for bus 1 from the case9 solution (1.04 pu at 0, S = 0.716410 + j0.270459 pu):
        //   I = conj(S / V) = 0.688856 - j0.260057;  E' = V + j 0.0608 I = 1.055811 + j0.041882 = 1.056642 at 2.2716 deg.
        // With X'd read on 247.5 MVA (0.0608 * 100 / 247.5 = 0.0246 pu on the system base) it would be 1.046525 at 0.9265 deg.
        // The book rounds to 4 decimals and its load flow to about 0.01 MVAr, so the check holds |E| to 2e-4 and the angle to
        // 0.02 deg; the old base misses bus 1 by 0.01 in |E| and 1.3 deg.
        GridModel c = IeeeCases.Case9();
        PowerFlowResult pf = new NewtonRaphsonPowerFlow().Solve(c);
        Assert.True(pf.Converged);
        double[] xdp = c.Generators.Select(g => IeeeCases.Wscc9TransientReactancePu[g.Bus]).ToArray();
        ClassicalInit.Prepared p = ClassicalInit.FromSolvedCase(c, pf, xdp);
        var book = new Dictionary<int, (double E, double Deg)> { [1] = (1.0566, 2.2717), [2] = (1.0502, 19.7315), [3] = (1.0170, 13.1752) };
        for (int k = 0; k < p.Eq.Length; k++)
        {
            int bus = c.Generators[p.MachineIndex[k]].Bus;
            double deg = p.Delta0[k] * 180.0 / Math.PI;
            Assert.True(Math.Abs(p.Eq[k] - book[bus].E) <= 2e-4, $"bus {bus}: |E'| {p.Eq[k]:R} against the book's {book[bus].E}");
            Assert.True(Math.Abs(deg - book[bus].Deg) <= 0.02, $"bus {bus}: delta0 {deg:R} deg against the book's {book[bus].Deg}");
            // H on the system base is the published value (H x MBase / 100 = E / 100).
            Generator g = c.Generators[p.MachineIndex[k]];
            Assert.Equal(g.H * g.MBase / 100.0, p.H[k], 12);
        }
    }
}
