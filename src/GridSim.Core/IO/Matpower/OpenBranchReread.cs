using GridSim.Core.Model;

namespace GridSim.Core.IO.Matpower;

/// <summary>
/// #293: the check that a second read of a MATPOWER file, made with <see cref="MatpowerParser.ParseWithOpenBranches"/>
/// to keep its open (status 0) branches, is the network the first, gated read admitted. <c>reconfig</c> studies the
/// second read, so a file changed between the two reads must be refused, not studied. Every in-service element is
/// compared exactly: the system base, every bus, every generator (with its cost curves) and the in-service branches in
/// order. Only the open branches may differ, as the gated read drops them and keeping them is the point of the second
/// read. The two reads parse the same text the same way, so an unchanged file gives equal values bit for bit.
/// </summary>
public static class OpenBranchReread
{
    /// <summary>What differs between the gated read <paramref name="gated"/> and the read keeping the open branches
    /// <paramref name="withOpen"/> ("its buses", "its generators", ...), or null when every in-service element is the
    /// same.</summary>
    public static string? ChangedBetweenReads(GridModel gated, GridModel withOpen)
    {
        ArgumentNullException.ThrowIfNull(gated);
        ArgumentNullException.ThrowIfNull(withOpen);
        if (!gated.BaseMva.Equals(withOpen.BaseMva)) return "its system base MVA";
        if (!gated.Buses.SequenceEqual(withOpen.Buses)) return "its buses";
        if (gated.AllGenerators.Count != withOpen.AllGenerators.Count) return "its generators";
        for (int i = 0; i < gated.AllGenerators.Count; i++)
            if (!SameGenerator(gated.AllGenerators[i], withOpen.AllGenerators[i])) return "its generators";
        if (!gated.Branches.SequenceEqual(withOpen.Branches.Where(b => b.InService))) return "its in-service branches";
        return null;
    }

    private static bool SameGenerator(Generator a, Generator b) =>
        (a with { Cost = null, ReactiveCost = null }) == (b with { Cost = null, ReactiveCost = null })
        && SameCost(a.Cost, b.Cost) && SameCost(a.ReactiveCost, b.ReactiveCost);

    // GeneratorCost holds its coefficients in a list, which record equality compares by reference, so compare by value.
    private static bool SameCost(GeneratorCost? a, GeneratorCost? b) =>
        a is null ? b is null
        : b is not null && a.Model == b.Model && a.StartupCost.Equals(b.StartupCost) && a.ShutdownCost.Equals(b.ShutdownCost)
          && a.Coefficients.SequenceEqual(b.Coefficients);
}
