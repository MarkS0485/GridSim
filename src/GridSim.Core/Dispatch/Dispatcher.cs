using GridSim.Core.Model;

namespace GridSim.Core.Dispatch;

/// <summary>
/// Turns capacities into a balanced dispatch. Non-slack generators run at their
/// chosen output (from <c>OutputMw</c>, or capacity x capacity-factor); the slack
/// generator  -  the marginal plant, gas in GB  -  is set to make total generation
/// meet demand plus an allowance for losses. The power flow then balances it
/// exactly (the slack bus absorbs the true losses), but starting balanced gives a
/// clean, fast, "natural" steady state and lets us sanity-check the slack stays
/// within its capacity: <see cref="BalanceDetailed"/> reports a marginal target outside the
/// marginal plant's [Pmin, Pmax] (R076; the check was promised here but never made).
/// Multi-island models (D8, #1281): each island (buses joined by in-service branches, the rule GridModel.Validate and
/// IslandPartition use) is balanced on its own: its first slack bus (in bus order) carries its marginal plant, set to the
/// island's own demand plus the loss allowance minus the island's other units. An island has no path out, so nothing
/// outside it can supply its demand or its losses. Any further slack bus in the same island keeps its generators at
/// their chosen outputs, and the result says how many slack buses there were. A one-island model is balanced exactly
/// as before (same sums in the same order).
/// </summary>
public static class Dispatcher
{
    // N345 (CF3, October 2026): the arms of DefaultCapacityFactor below, named so the v2 kind specs cite each
    // value by symbol instead of quoting the source line. Each constant is the literal it replaces, so no number moves.
    internal const double DefaultCapacityFactorNuclear = 0.90;   // "nuclear"
    internal const double DefaultCapacityFactorBiomass = 0.70;   // "biomass"
    internal const double DefaultCapacityFactorHydro = 0.40;   // "hydro"
    internal const double DefaultCapacityFactorPumped = 0.20;   // "pumped" or "pumpedstorage" or "storage" or "battery"
    internal const double DefaultCapacityFactorWindOffshore = 0.45;   // "wind_offshore" or "offshore"
    internal const double DefaultCapacityFactorWindOnshore = 0.30;   // "wind_onshore" or "onshore" or "wind"
    internal const double DefaultCapacityFactorSolar = 0.15;   // "solar" or "pv"
    internal const double DefaultCapacityFactorInterconnector = 0.60;   // "interconnector" or "hvdc"
    internal const double DefaultCapacityFactorCcgt = 0.50;   // "ccgt" or "gas"
    internal const double DefaultCapacityFactorOcgt = 0.05;   // "ocgt" or "peaker"
    internal const double DefaultCapacityFactorCoal = 0.0;   // "coal"
    internal const double DefaultCapacityFactorOther = 0.40;   // _

    /// <summary>Representative GB capacity factors for a typical operating snapshot.</summary>
    /// <remarks>Both spellings of the compound technology names are matched: the underscore form (older callers) and
    /// the hyphen form, which is the ONLY form the case schemas allow (their type pattern admits no underscore) and the
    /// one the JSON loader itself recommends. Before, a hyphenated <c>wind-onshore</c> / <c>wind-offshore</c> unit with
    /// no output of its own fell through to the 0.40 "other" factor instead of 0.30 / 0.45.</remarks>
    public static double DefaultCapacityFactor(string type) => type.ToLowerInvariant() switch
    {
        "nuclear" => DefaultCapacityFactorNuclear,
        "biomass" => DefaultCapacityFactorBiomass,
        "hydro" => DefaultCapacityFactorHydro,
        "pumped" or "pumpedstorage" or "pumped-storage" or "pumped_storage" or "storage" or "battery" => DefaultCapacityFactorPumped,
        "wind_offshore" or "wind-offshore" or "offshore" => DefaultCapacityFactorWindOffshore,
        "wind_onshore" or "wind-onshore" or "onshore" or "wind" => DefaultCapacityFactorWindOnshore,
        "solar" or "pv" => DefaultCapacityFactorSolar,
        "interconnector" or "hvdc" => DefaultCapacityFactorInterconnector,
        "ccgt" or "gas" => DefaultCapacityFactorCcgt,
        "ocgt" or "peaker" => DefaultCapacityFactorOcgt,
        "coal" => DefaultCapacityFactorCoal,
        _ => DefaultCapacityFactorOther,
    };

    /// <summary>The balanced model plus what the balance had to assume (R076).</summary>
    /// <param name="Model">The model with the marginal plant set to the slack target.</param>
    /// <param name="SlackTargetMw">The marginal plant's target output (MW) in the island of the FIRST slack bus (bus
    /// order), or NaN when that slack bus has no generator. <see cref="BalanceResult.Islands"/> lists every island.</param>
    /// <param name="SlackCapacityNote">Null when every island's target is inside its marginal plant's [Pmin, Pmax];
    /// otherwise the islands' plain-English notes, in island order, joined by a space. Never silently clamped: the power
    /// flow decides what is feasible.</param>
    /// <param name="SlackBusCount">How many slack buses the model has (the first in each island carries its marginal
    /// plant).</param>
    public sealed record BalanceResult(GridModel Model, double SlackTargetMw, string? SlackCapacityNote, int SlackBusCount)
    {
        /// <summary>D8 (#1281): one entry per island that holds a slack bus, in the order of each island's first slack
        /// bus in the bus list.</summary>
        public IReadOnlyList<IslandBalance> Islands { get; init; } = Array.Empty<IslandBalance>();
    }

    /// <summary>D8 (#1281): one island's balance.</summary>
    /// <param name="SlackBusId">The island's first slack bus (bus order), which carries its marginal plant.</param>
    /// <param name="BusCount">The number of buses in the island.</param>
    /// <param name="DemandMw">The island's demand (ZIP load plus Gs V^2 at the stored voltages).</param>
    /// <param name="TargetMw">The marginal plant's target (MW), or NaN when the slack bus has no generator: then nothing
    /// is changed in this island and the power flow's slack bus takes the whole balance.</param>
    /// <param name="Note">Null when the target is inside the marginal plant's [Pmin, Pmax]; otherwise the note.</param>
    public sealed record IslandBalance(int SlackBusId, int BusCount, double DemandMw, double TargetMw, string? Note);

    /// <summary>Balance and return the model only (unchanged behaviour). See <see cref="BalanceDetailed"/>.</summary>
    public static GridModel Balance(GridModel model, double lossAllowance = 0.02) => BalanceDetailed(model, lossAllowance).Model;

    /// <summary>
    /// Balance as <see cref="Balance"/> does (bit-identical model) and also report whether the marginal target is
    /// within the marginal plant's capacity, and how many slack buses there are.
    /// </summary>
    public static BalanceResult BalanceDetailed(GridModel model, double lossAllowance = 0.02)
    {
        // #1286: a NaN or infinite allowance used to be written straight into the marginal plant's Pg; a negative one
        // (losses below zero) has no meaning.
        if (!(double.IsFinite(lossAllowance) && lossAllowance >= 0))
            throw new ArgumentOutOfRangeException(nameof(lossAllowance), lossAllowance, "Dispatch: the loss allowance must be a finite fraction, 0 or more.");
        // SEC-23: a model with no slack bus is refused by name ("Sequence contains no matching element" before).
        if (!model.Buses.Any(b => b.Type == BusType.Slack))
            throw new InvalidDataException($"Dispatch: model '{model.Name}' has no slack bus, so there is no marginal plant to balance it.");

        // D8 (#1281): the islands, as union-find over bus positions joined by IN-SERVICE branches (GridModel.Validate's
        // and IslandPartition's rule). Branch ends that name no bus are ignored, as Validate's island check does.
        int n = model.Buses.Count;
        var indexOf = new Dictionary<int, int>(n);
        for (int i = 0; i < n; i++) indexOf.TryAdd(model.Buses[i].Id, i);
        var parent = new int[n];
        for (int i = 0; i < n; i++) parent[i] = i;
        int Find(int x) { while (parent[x] != x) { parent[x] = parent[parent[x]]; x = parent[x]; } return x; }
        foreach (Branch br in model.Branches)
            if (br.InService && indexOf.TryGetValue(br.From, out int a) && indexOf.TryGetValue(br.To, out int b))
            {
                int ra = Find(a), rb = Find(b);
                if (ra != rb) parent[ra] = rb;
            }

        // Each island's balancing slack: its first slack bus in bus order. Islands are numbered in that order.
        var islandOfRoot = new Dictionary<int, int>();
        var slackOfIsland = new List<int>();
        for (int i = 0; i < n; i++)
            if (model.Buses[i].Type == BusType.Slack && islandOfRoot.TryAdd(Find(i), slackOfIsland.Count))
                slackOfIsland.Add(model.Buses[i].Id);
        int islands = slackOfIsland.Count;

        // D1 (#1280, P1): the demand is what the buses consume: each bus's load under its ZIP law plus its shunt conductance
        // draw Gs V^2, at its stored voltage (this is a pre-solve estimate). A bus with no varying ZIP and Gs 0 adds exactly
        // its Pd. Each island sums its own buses in bus order, so a one-island model sums exactly as before.
        var demand = new double[islands];
        var busCount = new int[islands];
        // An island with no slack bus (GridModel.Validate refuses one, D-DOC-082) has nothing to balance it: its demand is
        // counted in no island's target and its units keep their outputs.
        var orphanBuses = new List<int>();
        double orphanDemand = 0;
        for (int i = 0; i < n; i++)
        {
            Bus bus = model.Buses[i];
            if (islandOfRoot.TryGetValue(Find(i), out int k)) { demand[k] += DemandMw(bus); busCount[k]++; }
            else { orphanBuses.Add(bus.Id); orphanDemand += DemandMw(bus); }
        }

        int IslandOfBus(int busId) => indexOf.TryGetValue(busId, out int p) && islandOfRoot.TryGetValue(Find(p), out int k) ? k : -1;

        // Exactly one generator on each island's slack bus is the marginal plant that absorbs the
        // balance; every other generator  -  including any *additional* generators that
        // happen to sit on the slack bus (real GDA/synthetic buses can carry several)  -
        // runs at its chosen output and is counted once, in its own island. Picking the first slack-bus
        // generator keeps the single-slack-generator case bit-for-bit unchanged.
        var marginalIdx = new int[islands];
        Array.Fill(marginalIdx, -1);
        for (int i = 0; i < model.Generators.Count; i++)
        {
            int k = IslandOfBus(model.Generators[i].Bus);
            if (k >= 0 && marginalIdx[k] < 0 && model.Generators[i].Bus == slackOfIsland[k]) marginalIdx[k] = i;
        }

        var fixedGen = new double[islands];
        for (int i = 0; i < model.Generators.Count; i++)
        {
            int k = IslandOfBus(model.Generators[i].Bus);
            if (k >= 0 && i != marginalIdx[k]) fixedGen[k] += model.Generators[i].Pg;
        }

        var gens = model.Generators.ToList();
        var balances = new IslandBalance[islands];
        for (int k = 0; k < islands; k++)
        {
            int slackBusId = slackOfIsland[k];
            double rawTarget = demand[k] * (1 + lossAllowance) - fixedGen[k];
            // #1378: every demand and output is finite on its own, but their sums can overflow; a non-finite target used to be
            // written into the marginal plant's Pg of the returned (unvalidated) copy.
            if (!double.IsFinite(rawTarget))
                throw new InvalidDataException($"Dispatch: model '{model.Name}' has demand or fixed generation totals that overflow, so no finite slack target exists.");
            double slackTarget = Math.Max(0, rawTarget);

            string? note = null;
            int mi = marginalIdx[k];
            if (mi >= 0)
            {
                gens[mi] = gens[mi] with { Pg = slackTarget };
                Generator g = model.Generators[mi];
                if (slackTarget > g.Pmax)
                    note = FormattableString.Invariant($"slack target {slackTarget:F1} MW exceeds the marginal plant's Pmax {g.Pmax:F1} MW at bus {slackBusId} ") +
                           FormattableString.Invariant($"(short by {slackTarget - g.Pmax:F1} MW).");
                else if (slackTarget < g.Pmin)
                    note = FormattableString.Invariant($"slack target {slackTarget:F1} MW is below the marginal plant's Pmin {g.Pmin:F1} MW at bus {slackBusId} ") +
                           FormattableString.Invariant($"(excess generation {g.Pmin - slackTarget:F1} MW).");
                // A generation surplus is clamped to a zero target; with Pmin 0 (the common case) that used to say nothing,
                // and the power flow then drove the slack strongly negative with no warning.
                else if (rawTarget < 0)
                    note = FormattableString.Invariant($"fixed generation exceeds demand plus losses by {-rawTarget:F1} MW; the slack target at bus {slackBusId} ") +
                           "is held at 0 MW and the slack will absorb the surplus.";
            }
            // D8 (#1281): a slack bus with no unit (gb-full's 3-bus island at bus 6774) gets no target. Its island's units
            // keep their outputs and the power flow's slack bus takes the island's whole balance; no unit elsewhere in the
            // island is promoted, because the slack bus, not that unit, is where the solve puts the balance.
            else note = $"slack bus {slackBusId} has no generator: nothing absorbs the balance.";
            balances[k] = new IslandBalance(slackBusId, busCount[k], demand[k], mi >= 0 ? slackTarget : double.NaN, note);
        }

        string? combined = null;
        foreach (IslandBalance ib in balances)
            if (ib.Note is not null) combined = combined is null ? ib.Note : combined + " " + ib.Note;
        if (orphanBuses.Count > 0)
        {
            string shown = string.Join(", ", orphanBuses.Take(5)) + (orphanBuses.Count > 5 ? ", ..." : "");
            string orphan = FormattableString.Invariant($"{orphanBuses.Count} bus(es) (bus {shown}) are in islands with no slack bus: ") +
                            FormattableString.Invariant($"nothing balances their {orphanDemand:F1} MW of demand.");
            combined = combined is null ? orphan : combined + " " + orphan;
        }
        int slackBuses = model.Buses.Count(b => b.Type == BusType.Slack);

        return new BalanceResult(Clone(model, generators: gens), balances[0].TargetMw, combined, slackBuses) { Islands = balances };
    }

    /// <summary>D1 (#1280, P1): the real power (MW) bus <paramref name="b"/> is expected to consume, for the pre-solve
    /// balance: its load under its ZIP law plus its shunt conductance draw Gs V^2, at its stored voltage
    /// (<see cref="PowerFlow.LoadAtVoltage.StoredVmPu"/>). Exactly Pd for a bus with no varying ZIP and Gs 0.</summary>
    private static double DemandMw(Bus b) => PowerFlow.LoadAtVoltage.RealDemandMw(b, PowerFlow.LoadAtVoltage.StoredVmPu(b));

    // A copy with the in-service generators and/or branches replaced. It goes through GridModel.CopyWith (F16) so the
    // model's OUT-OF-SERVICE generators are carried across: the balance above works on the in-service fleet only
    // (model.Generators), and rebuilding the model by hand from that list used to be where a JSON case's
    // "inService": false units would have been lost. Every property is the same one the hand-built copy set.
    internal static GridModel Clone(
        GridModel m,
        IReadOnlyList<Generator>? generators = null,
        IReadOnlyList<Branch>? branches = null) => m.CopyWith(generators: generators, branches: branches);
}
