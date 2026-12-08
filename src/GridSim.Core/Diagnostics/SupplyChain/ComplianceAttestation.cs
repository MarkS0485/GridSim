using System.Globalization;

namespace GridSim.Core.Diagnostics.SupplyChain;

/// <summary>
/// What a running GridSim binary states about its own build and control set (NCSC CAF A4.b). It binds the build
/// identity (<see cref="BuildProvenance"/>) to the compliance manifest (<see cref="ComplianceManifest"/>): the version,
/// the commit, the build hash (an identity label, not an integrity proof: see <see cref="BuildProvenance"/>), the SBOM
/// hash and the manifest hash, plus how many in-scope controls the manifest records as Achieved. A reviewer reads it
/// from a running binary (<c>gridsim compliance verify</c> or the web endpoint). Whether a downloaded binary is the
/// released one is checked outside it: the signed build-provenance attestation and SHA256SUMS of the Release.
///
/// <para><b>The verdict.</b> <see cref="IsCompliant"/> needs BOTH (1) a release build (<see cref="IsExactRelease"/>:
/// a well-formed SBOM hash was injected, the source tree was clean at build time and the commit is a full git object
/// name, the same rule <see cref="BuildStatus"/> applies) and (2) every
/// in-scope control recorded as Achieved. Bug #196: a release build does NOT by itself prove that the full test matrix
/// passed. release.yml injects the SBOM hash only after the matrix, but anyone can build with an SBOM hash outside it,
/// as the 2.1.000 RC-1 release was; that is why supply-chain and secure-sdlc-attestation are recorded
/// PartiallyAchieved until a release is published through release.yml. The manifest's statuses are maintained by hand in source, so (2) is an inventory, not a measurement: a
/// control whose product wiring is missing is recorded PartiallyAchieved, and the verdict then reads NOT COMPLIANT.
/// A local or development build never attests compliance, whatever the manifest says.</para>
/// </summary>
/// <param name="Version">The release version, for example <c>1.95.295</c>.</param>
/// <param name="Commit">The full git commit the build was made from, or <c>unknown</c>.</param>
/// <param name="BuildHash">The deterministic build hash from <see cref="BuildProvenance"/>.</param>
/// <param name="SbomSha256">The SHA-256 of the SBOM this build was produced against, or <c>unset</c> for a non-release build.</param>
/// <param name="ManifestHash">The hash of the compliance manifest this build embeds.</param>
/// <param name="InScopeControlCount">How many controls GridSim owns (are in scope).</param>
/// <param name="AchievedControlCount">How many of those are Achieved.</param>
/// <param name="IsReleaseBuild">True for a CI release build (<see cref="BuildProvenance.IsReleaseBuild"/>: a well-formed
/// SBOM hash was injected, the commit is known and the tree was clean). The release rule adds the full-commit condition:
/// see <see cref="IsExactRelease"/>, which the verdict and the report read.</param>
public sealed record ComplianceAttestation(
    string Version,
    string Commit,
    string BuildHash,
    string SbomSha256,
    string ManifestHash,
    int InScopeControlCount,
    int AchievedControlCount,
    bool IsReleaseBuild)
{
    /// <summary>Why the build is not a release build (from <see cref="BuildProvenance.NotReleaseReason"/>), or null to
    /// use the plain "SBOM hash not injected" wording. Shown on the report's release-build line (bug #176).</summary>
    public string? NotReleaseReason { get; init; }

    /// <summary>The state of the source tree the build was made from (<see cref="BuildProvenance.SourceTree"/>).</summary>
    public string SourceTree { get; init; } = BuildProvenance.SourceTreeUnknown;

    /// <summary>The attestation of the currently running build.</summary>
    public static ComplianceAttestation Current { get; } = FromCurrent();

    /// <summary>
    /// #142: the one release rule, shared with <see cref="BuildStatus.Of"/>: a CI release build (<see cref="IsReleaseBuild"/>)
    /// whose stamped commit is a full git object name (<see cref="BuildStatus.IsFullCommit"/>: 40 or 64 hexadecimal digits),
    /// so the binary identifies the exact release checkout. A build stamped with a short or symbolic commit ("abc1234",
    /// "main") used to read "release build yes" here, and could attest COMPLIANT, while every result header and journal
    /// entry called it UNSUPPORTED BUILD.
    /// </summary>
    public bool IsExactRelease => ReleaseRefusalReason is null;

    /// <summary>Why this build does not meet the release rule (<see cref="IsExactRelease"/>), in plain words, or null when
    /// it does: <see cref="NotReleaseReason"/> (or the plain "SBOM hash not injected" wording) when it is not a CI release
    /// build, else the short-commit reason.</summary>
    public string? ReleaseRefusalReason =>
        !IsReleaseBuild ? NotReleaseReason ?? "local/dev build; SBOM hash not injected"
        : BuildStatus.IsFullCommit(Commit) ? null
        : "the commit the build was made from is not a full git object name (40 or 64 hexadecimal digits), so it does not name one checkout";

    /// <summary>True only for a release build (<see cref="IsExactRelease"/>) whose every in-scope control is recorded
    /// Achieved (see the class summary). A local or development build, or one stamped with a short commit, is never
    /// compliant.</summary>
    public bool IsCompliant => IsExactRelease && InScopeControlCount == AchievedControlCount && InScopeControlCount > 0;

    private static ComplianceAttestation FromCurrent()
    {
        BuildProvenance p = BuildProvenance.Current;
        int inScope = ComplianceManifest.InScope.Count();
        int achieved = ComplianceManifest.InScope.Count(c => c.Status == ComplianceStatus.Achieved);
        return new ComplianceAttestation(
            p.Version, p.Commit, p.BuildHash, p.SbomSha256, ComplianceManifest.Hash,
            inScope, achieved, p.IsReleaseBuild)
        {
            NotReleaseReason = p.NotReleaseReason,
            SourceTree = p.SourceTree,
        };
    }

    /// <summary>A human-readable report of the attestation, one field per line. Used by the CLI verb and the web
    /// endpoint so both show the same thing.</summary>
    public string Report()
    {
        var ci = CultureInfo.InvariantCulture;
        string verdict = IsCompliant ? "COMPLIANT"
                       : !IsExactRelease ? "NOT ATTESTED (not a release build: only a release build can attest compliance)"
                       : "NOT COMPLIANT (in-scope controls not all Achieved)";
        string release = IsExactRelease ? "yes" : "no (" + ReleaseRefusalReason + ")";
        return string.Join('\n',
            $"GridSim compliance attestation",
            $"  version        {Version}",
            $"  commit         {Commit}",
            $"  build hash     {BuildHash}",
            $"  sbom sha256    {SbomSha256}",
            $"  source tree    {SourceTree}",
            $"  manifest hash  {ManifestHash}",
            $"  release build  {release}",
            string.Create(ci, $"  controls       {AchievedControlCount}/{InScopeControlCount} in-scope controls Achieved"),
            $"  verdict        {verdict}")
            + NotAchievedLines();
    }

    // One line per in-scope control the manifest does not record as Achieved, with its status, so the report says
    // exactly what stands between this build and a compliant verdict.
    private static string NotAchievedLines()
    {
        var sb = new System.Text.StringBuilder();
        foreach (ComplianceControl c in ComplianceManifest.InScope)
            if (c.Status != ComplianceStatus.Achieved)
                sb.Append('\n').Append("  not achieved   ").Append(c.Id).Append(" (").Append(c.Principle).Append("): ")
                  .Append(c.Status).Append(" - ").Append(c.Description);
        return sb.ToString();
    }
}
