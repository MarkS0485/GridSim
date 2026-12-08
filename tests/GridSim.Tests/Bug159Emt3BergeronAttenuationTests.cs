using GridSim.Core.Dynamics.Emt;
using GridSim.Core.Dynamics.Emt.FrequencyDependent;
using GridSim.Core.Dynamics.Emt.Nodal;
using GridSim.Core.Lines;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// #159: the emt3 <c>bergeron</c> line takes the line constants (no shunt conductance, G' = 0) and attenuates each mode's
/// wave by the constant-parameter front attenuation <c>h = exp(-R' l / (2 Zc))</c> (alpha = R/(2 Zc) of the low-loss
/// line, <see cref="LossyLineParameters.FrontAttenuation"/>); it used <c>exp(-R' l / Zc)</c>, the distortionless-line
/// value (R'/L' = G'/C'), which with G' = 0 doubles the nepers.
/// <para>The model (read from Emt3Runner and FdLine): each mode is an <see cref="FdMode.Bergeron"/> mode, a lossless
/// travelling-wave two-port with <c>Yc = 1/Zc</c> and a constant propagation factor <c>A = h exp(-s tau)</c>; R is NOT split
/// into lumped resistors (that is <see cref="LossyBergeronLine"/>, a different element). End k injects
/// <c>i_k = v_k/Zc - j_k</c> with <c>j_k(n) = h w_m(n - q)</c>, the wave <c>w = 2 v/Zc - j</c> leaving the other end q
/// steps earlier (tau = q dt exactly here, so no interpolation). With the receiving end matched (a resistor Zc to ground
/// per phase, which is Zc in every mode because the Clarke transform is orthonormal), the receiving end solves
/// <c>v_R/Zc - j_R = -v_R/Zc</c>, so <c>v_R = Zc j_R / 2</c>, the wave it sends back is <c>2 v_R/Zc - j_R = 0</c>, and
/// <c>j_S = 0</c>: the sending end sees Zc forever and <c>v_S = w_S Zc / 2</c>. Hence, exactly in the model,
/// <c>v_R(n) = h v_S(n - q)</c> per positive-sequence mode, and for a balanced source (zero-sequence voltage 0 up to
/// rounding) per phase.</para>
/// <para>Tolerance: every sample is a fresh solve of the same resistive network with history sources (no reflection
/// carries error round the line), so each side holds O(10 eps) relative rounding of the LU solve, the Clarke transform
/// and the source sines; the residual zero-sequence voltage is of the same order. 1e-9 of the sending-end peak is far
/// above that and far below the 5% gap between exp(-R l/(2 Zc)) and exp(-R l/Zc) on this 500 km line.</para>
/// </summary>
public sealed class Bug159Emt3BergeronAttenuationTests
{
    private static LineGeometry Overhead() => new(
        [new ConductorData("A", ConductorRole.Phase, -4, 15, 0.07, 0.0116, 0.0149),
         new ConductorData("B", ConductorRole.Phase, 0, 15, 0.07, 0.0116, 0.0149),
         new ConductorData("C", ConductorRole.Phase, 4, 15, 0.07, 0.0116, 0.0149)],
        50.0, 100.0, EarthReturnMethod.EarthIntegral, true);

    [Fact]
    public void A_matched_bergeron_line_delivers_the_sent_wave_attenuated_by_exp_minus_r_l_over_2_zc()
    {
        const double lenKm = 500.0;
        const int q = 100;
        // The positive-sequence mode exactly as Emt3Runner derives it from the line constants.
        LineConstantsResult lc = LineConstantsSolver.Solve(Overhead());
        var sq = lc.Sequence!;
        var z1 = sq.Z1;
        double w = 2.0 * Math.PI * lc.FrequencyHz;
        double lKm = z1.Imaginary / w, cKm = sq.C1FaradPerKm;
        double zc = Math.Sqrt(lKm / cKm);
        double tau = lenKm * Math.Sqrt(lKm * cKm);
        double h = Math.Exp(-z1.Real * lenKm / (2.0 * zc));            // the front attenuation, alpha = R/(2 Zc)
        double hOld = Math.Exp(-z1.Real * lenKm / zc);                  // the distortionless value the line used
        Assert.True(h - hOld > 0.01, $"the test line must tell the two apart: h {h:R}, old {hOld:R}");
        double dt = tau / q;

        var study = new Emt3Study(dt, 4.0 * tau, 1, 50.0, IntegrationRule.Trapezoidal, NodalEventRule.Trapezoidal, new NewtonPolicy(),
            ["S", "R"],
            [new Emt3Source("G", "S", 400_000.0, 50.0, 0.0, zc, 0.0)], [],
            [new Emt3Shunt("ZL", "R", zc, 0.0, 0.0)],
            [new Emt3Line("L1", "S", "R", lenKm, "bergeron", Overhead(), new FdFitOptions())], [], [], [], [], [],
            [new Emt3Output("vsa", "voltage", "S", "a", ""), new Emt3Output("vra", "voltage", "R", "a", ""),
             new Emt3Output("vsb", "voltage", "S", "b", ""), new Emt3Output("vrb", "voltage", "R", "b", "")]);
        NodalResult run = Emt3Runner.Run(study).Run;
        Assert.Equal(NodalStatus.Completed, run.Status);

        for (int p = 0; p < 2; p++)
        {
            double[] vs = run.Series[2 * p], vr = run.Series[2 * p + 1];
            double peak = vs.Max(x => Math.Abs(x));
            Assert.True(peak > 0.0);
            double tol = 1e-9 * peak, worst = 0.0;
            // From two samples after one travel time on (the first sample may be the solved start, which no step wrote into
            // the line's history), the received voltage is the sent voltage q steps earlier times h.
            for (int i = q + 2; i < vr.Length; i++)
                worst = Math.Max(worst, Math.Abs(vr[i] - h * vs[i - q]));
            Assert.True(worst <= tol, $"phase {"ab"[p]}: |v_R(n) - h v_S(n - q)| reached {worst:R} (tolerance {tol:R}, h {h:R})");
            // Before the wave arrives the receiving end is at rest.
            for (int i = 0; i < q - 1; i++) Assert.True(Math.Abs(vr[i]) <= tol, $"phase {"ab"[p]}: v_R moved before one travel time at sample {i}");
        }
    }
}
