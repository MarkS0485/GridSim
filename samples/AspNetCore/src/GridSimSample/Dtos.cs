using GridSim.Core.PowerFlow;

namespace GridSimSample;

/// <summary>One bus of a solved state.</summary>
public sealed record BusState(int Id, double VmPu, double VaDeg, double PInjMw, double QInjMvar);

/// <summary>One branch of a solved state.</summary>
public sealed record BranchFlow(int From, int To, string Name, double PFromMw, double QFromMvar, double PToMw, double QToMvar,
    double PLossMw, double LoadingPercent);

/// <summary>The answer to a power-flow request. Numbers are written in shortest round-trip form, so a client that
/// parses them gets back the same doubles the solver produced.</summary>
public sealed record PowerFlowResponse(
    string Case,
    bool Converged,
    string Status,
    int Iterations,
    double MaxMismatchPu,
    double TotalLossMw,
    double TotalLossMvar,
    IReadOnlyList<BusState> Buses,
    IReadOnlyList<BranchFlow> Branches,
    EvidenceBlock Evidence)
{
    /// <summary>Project a result. The arrays are copied out: the response never aliases the result's arrays.</summary>
    public static PowerFlowResponse From(LoadedCase loaded, PowerFlowRequest request, PowerFlowResult r)
    {
        var buses = new BusState[r.BusIds.Count];
        for (int i = 0; i < buses.Length; i++)
            buses[i] = new BusState(r.BusIds[i], r.Vm[i], r.VaDeg[i], r.PInjMw[i], r.QInjMvar[i]);
        var branches = r.LineFlows
            .Select(f => new BranchFlow(f.From, f.To, f.Name, f.PFromMw, f.QFromMvar, f.PToMw, f.QToMvar, f.PLossMw, f.LoadingPercent))
            .ToArray();
        var evidence = new EvidenceBlock(BuildEvidence.Current, loaded.CaseSha256, request with { Case = loaded.Id }, StateHash.Of(r));
        return new PowerFlowResponse(loaded.Id, r.Converged, r.Status.ToString(), r.Iterations, r.MaxMismatch,
            r.TotalLossMw, r.TotalLossMvar, buses, branches, evidence);
    }
}
