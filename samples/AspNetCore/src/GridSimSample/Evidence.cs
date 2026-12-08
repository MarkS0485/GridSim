using GridSim.Core;
using GridSim.Core.Diagnostics.SupplyChain;
using GridSim.Core.Numerics;

namespace GridSimSample;

/// <summary>The build that produced a result: enough to say which code ran, on which instruction-set tier.</summary>
/// <param name="Version">The release number (<see cref="BuildInfo.Version"/>).</param>
/// <param name="Commit">The source commit (<see cref="BuildInfo.Commit"/>).</param>
/// <param name="BuildHash">The build identity: version, commit, SDK and SBOM hash (<see cref="BuildProvenance.BuildHash"/>).</param>
/// <param name="BuildStatus"><c>RELEASE</c> or <c>UNSUPPORTED BUILD</c> (<see cref="GridSim.Core.Diagnostics.SupplyChain.BuildStatus.Current"/>).</param>
/// <param name="SimdTier">The kernel tier this process selected (<see cref="SimdCapabilities.Tier"/>).</param>
public sealed record BuildEvidence(string Version, string Commit, string BuildHash, string BuildStatus, string SimdTier)
{
    /// <summary>This process's build, read once.</summary>
    public static BuildEvidence Current { get; } = new(
        BuildInfo.Version,
        BuildInfo.Commit,
        BuildProvenance.Current.BuildHash,
        GridSim.Core.Diagnostics.SupplyChain.BuildStatus.Current,
        SimdCapabilities.Tier.ToString());
}

/// <summary>
/// The evidence block every answer carries: the build, the case identity, the request that was solved and the result
/// hash. Store it with the result and the request can be run again later and checked to the bit (chapter 8).
/// </summary>
/// <param name="Build">The build that ran.</param>
/// <param name="CaseSha256">The case identity (<see cref="LoadedCase.CaseSha256"/>).</param>
/// <param name="Request">The request as solved, with the case id.</param>
/// <param name="ResultSha256">The result hash (<see cref="StateHash"/>).</param>
public sealed record EvidenceBlock(BuildEvidence Build, string CaseSha256, PowerFlowRequest Request, string ResultSha256);
