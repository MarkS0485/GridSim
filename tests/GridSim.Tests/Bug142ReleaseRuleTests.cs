using GridSim.Core.Diagnostics.SupplyChain;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// Bug #142 (B189): one release rule. <see cref="BuildStatus.Of"/> calls a build Release only when its stamped commit is
/// a full git object name, but the compliance attestation took any known commit, so a CI build stamped "abc1234" read
/// "release build yes" and could attest COMPLIANT while every result header said UNSUPPORTED BUILD. The attestation now
/// applies the same rule (<see cref="ComplianceAttestation.IsExactRelease"/>), and a full commit stays compliant.
/// </summary>
public sealed class Bug142ReleaseRuleTests
{
    private const string Full40 = "0123456789abcdef0123456789abcdef01234567";

    private static ComplianceAttestation With(string commit, bool release, int inScope = 18, int achieved = 18) =>
        new("2.1.176", commit, new string('A', 64), release ? new string('B', 64) : BuildProvenance.SbomUnset,
            new string('C', 64), inScope, achieved, release);

    [Fact]
    public void A_full_commit_release_build_stays_compliant_and_reads_release()
    {
        foreach (string commit in new[] { Full40, Full40.ToUpperInvariant(), new string('e', 64) })
        {
            ComplianceAttestation a = With(commit, release: true);
            Assert.True(a.IsExactRelease);
            Assert.Null(a.ReleaseRefusalReason);
            Assert.True(a.IsCompliant);
            Assert.Equal(BuildStatus.Release, BuildStatus.Of(a));
            string report = a.Report();
            Assert.Contains("  release build  yes", report, StringComparison.Ordinal);
            Assert.Contains("  verdict        COMPLIANT", report, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_short_or_symbolic_commit_is_not_a_release_and_never_attests_compliance()
    {
        foreach (string commit in new[] { "abc", "abc1234", "0123abcd", "main", new string('g', 40), Full40[..39] })
        {
            ComplianceAttestation a = With(commit, release: true);
            Assert.True(a.IsReleaseBuild);   // the CI conditions alone hold
            Assert.False(a.IsExactRelease);
            Assert.False(a.IsCompliant);
            Assert.Equal(BuildStatus.Unsupported, BuildStatus.Of(a));
            string report = a.Report();
            Assert.Contains("  release build  no (the commit the build was made from is not a full git object name", report, StringComparison.Ordinal);
            Assert.Contains("NOT ATTESTED (not a release build", report, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_build_that_is_not_a_ci_release_keeps_its_own_reason()
    {
        ComplianceAttestation a = With(Full40, release: false) with { NotReleaseReason = "the source tree had uncommitted changes when it was built" };
        Assert.False(a.IsExactRelease);
        Assert.Equal("the source tree had uncommitted changes when it was built", a.ReleaseRefusalReason);
        Assert.False(a.IsCompliant);
        ComplianceAttestation plain = With(Full40, release: false);
        Assert.Equal("local/dev build; SBOM hash not injected", plain.ReleaseRefusalReason);
        // The status a result header carries and the attestation agree on every build.
        foreach (ComplianceAttestation x in new[] { a, plain, With("abc", true), With(Full40, true), ComplianceAttestation.Current })
            Assert.Equal(x.IsExactRelease, BuildStatus.Of(x) == BuildStatus.Release);
    }
}
