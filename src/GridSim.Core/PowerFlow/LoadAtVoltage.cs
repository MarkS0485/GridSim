using GridSim.Core.Model;

namespace GridSim.Core.PowerFlow;

/// <summary>
/// The single rule for "how much load does this bus actually draw at voltage V" (R065, October 2026).
/// <para>A bus with no <see cref="Bus.Zip"/>, or a ZIP whose coefficients do not vary with voltage, draws exactly
/// its nominal <see cref="Bus.Pd"/> / <see cref="Bus.Qd"/> - returned as the stored doubles, untouched, so every
/// constant-power case stays bit-for-bit on the historical numbers. A voltage-dependent ZIP load draws
/// <c>Pd * PMultiplier(V)</c> and <c>Qd * QMultiplier(V)</c>, the same polynomial the Newton mismatch and Jacobian
/// already use.</para>
/// <para>Before this helper only the Newton mismatch honoured ZIP; the reactive-limit check, the physics audit
/// and the backward/forward sweep all used the nominal load, so an exactly solved ZIP case was reported as
/// violating KCL and its generators' reactive output was mis-measured.</para>
/// </summary>
public static class LoadAtVoltage
{
    /// <summary>The (P, Q) load in MW / MVAr that <paramref name="bus"/> draws at voltage magnitude
    /// <paramref name="vmPu"/> (pu).</summary>
    public static (double PMw, double QMvar) Mw(Bus bus, double vmPu)
    {
        if (bus.Zip is not { VariesWithVoltage: true } zip) return (bus.Pd, bus.Qd);
        return (bus.Pd * zip.PMultiplier(vmPu), bus.Qd * zip.QMultiplier(vmPu));
    }

    /// <summary>The reactive load (MVAr) at voltage <paramref name="vmPu"/> for a bus with nominal reactive load
    /// <paramref name="qdMvar"/> and load model <paramref name="zip"/> (null or non-varying = constant power, the
    /// nominal value returned untouched).</summary>
    public static double QMvar(double qdMvar, ZipLoad? zip, double vmPu)
        => zip is { VariesWithVoltage: true } ? qdMvar * zip.QMultiplier(vmPu) : qdMvar;

    /// <summary>D1 (P1, #1280 #1134 #1040): the real power (MW) <paramref name="bus"/> consumes at voltage
    /// <paramref name="vmPu"/>: its load under its ZIP law (<see cref="Mw"/>) plus its shunt conductance draw
    /// <c>Gs x V^2</c> (Gs is the MW drawn at 1 pu, stamped as Gs / BaseMva in the admittance matrix). A bus with no
    /// varying ZIP and Gs exactly 0 returns its stored <see cref="Bus.Pd"/> untouched, so such a bus keeps its bits.</summary>
    public static double RealDemandMw(Bus bus, double vmPu)
    {
        double p = Mw(bus, vmPu).PMw;
        return bus.Gs == 0.0 ? p : p + bus.Gs * vmPu * vmPu;
    }

    /// <summary>D1: the voltage a pre-solve demand estimate is taken at: the bus's stored <see cref="Bus.Vm"/> (the last
    /// solved state when the model was warm-started from a solve, the case's own stored state otherwise), or 1 pu when the
    /// stored value is not a usable magnitude (not finite, or not above 0).</summary>
    public static double StoredVmPu(Bus bus) => double.IsFinite(bus.Vm) && bus.Vm > 0 ? bus.Vm : 1.0;

    /// <summary>D1 (#512): each bus's (P, Q) load in MW / MVAr at the voltage magnitude of <paramref name="result"/>,
    /// keyed by bus id. A bus with no voltage-varying ZIP, or one the result does not hold, gets its stored Pd / Qd
    /// untouched (the historical values, bit for bit).</summary>
    internal static Dictionary<int, (double Pd, double Qd)> AtSolvedVoltage(GridModel model, PowerFlowResult result)
    {
        var vm = new Dictionary<int, double>(result.BusIds.Count);
        for (int i = 0; i < result.BusIds.Count; i++) vm[result.BusIds[i]] = result.Vm[i];
        var load = new Dictionary<int, (double Pd, double Qd)>(model.Buses.Count);
        foreach (Bus b in model.Buses)
        {
            double pd = b.Pd, qd = b.Qd;
            if (b.Zip is { VariesWithVoltage: true } && vm.TryGetValue(b.Id, out double v)) (pd, qd) = Mw(b, v);
            load[b.Id] = (pd, qd);
        }
        return load;
    }

    /// <summary>D1 (NUM-04, #770): the coefficients of a ZIP triple re-based so that a constant-power part
    /// <paramref name="d"/> joins a voltage-varying load <paramref name="load"/>: with <c>total = load + d</c>,
    /// <c>total x (A' V^2 + B' V + C') = load x (A V^2 + B V + C) + d</c>, i.e. A' = A load / total, B' = B load / total,
    /// C' = (C load + d) / total (the triple still sums to 1 when the original does). A total that cancels the load
    /// exactly, or to within 1e-9 of it, while the varying part is not zero cannot be written as one ZIP and is refused,
    /// the message prefixed by <paramref name="owner"/>.</summary>
    internal static (double A, double B, double C) RebaseWithConstant(double a, double bb, double c, double load, double d, double total,
        int busId, string what, string owner)
    {
        if (d == 0.0) return (a, bb, c);
        // R5-12: near-cancellation is refused as exact cancellation is: with |total| below 1e-9 of the load the re-based
        // A and B would be 1e9 times larger and their product with the demand would be cancellation error.
        if (total == 0.0 || Math.Abs(total) < 1e-9 * Math.Abs(load))
        {
            if (load * a == 0.0 && load * bb == 0.0) return (0.0, 0.0, 1.0);
            throw new InvalidOperationException(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"{owner}: at bus {busId} the device injections cancel the {what} load exactly, or to within 1e-9 of it, while its ZIP part still varies with voltage, so the devices cannot be kept at constant power; change the bus's ZIP or the device size slightly."));
        }
        return (a * load / total, bb * load / total, (c * load + d) / total);
    }
}
