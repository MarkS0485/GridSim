using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// Bug #306 (B188): a grid-code study named its case and dynData by path only, and its result's provenance held the case
/// file name and no hash of it. <c>case</c> and <c>dynData</c> may now be <c>{ "path", "sha256" }</c>, checked as the
/// other study documents check their case ("Case SHA256 mismatch. Resolved identity: ..."), and every result records the
/// case identity as <c>provenance.caseSha256</c>. A plain path is still read as before.
/// </summary>
public sealed class Bug306GridCodeCaseIdentityTests : IDisposable
{
    private readonly string _dir = TestTemp.Under("gridsim-bug306-" + Guid.NewGuid().ToString("N"));

    public Bug306GridCodeCaseIdentityTests()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "twobus.m"), string.Join("\n",
            "function mpc = twobus", "mpc.version = '2';", "mpc.baseMVA = 100;",
            "mpc.bus = [", "1 2 0 0 0 0 1 1 0 33 1 1.1 0.9;", "2 3 0 0 0 0 1 1 0 33 1 1.1 0.9;", "];",
            "mpc.gen = [", "1 100 0 50 -50 1 100 1 100 0;", "2 0 0 999 -999 1 100 1 0 0;", "];",
            "mpc.branch = [", "1 2 0 0.1 0 0 0 0 0 0 1 -360 360;", "];", ""));
    }

    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } }

    private static string Sha(byte[] b) => Convert.ToHexStringLower(SHA256.HashData(b));

    private string CaseSha => Sha(File.ReadAllBytes(Path.Combine(_dir, "twobus.m")));

    private string Study(string name, string caseMember, string? dynMember = null)
    {
        string path = Path.Combine(_dir, name);
        File.WriteAllText(path, string.Join("\n",
            "{",
            "  \"schema\": \"gridsim-gridcode-study/1\", \"label\": \"two-bus\", \"case\": " + caseMember + ","
                + (dynMember is null ? "" : " \"dynData\": " + dynMember + ",") + " \"unit\": { \"bus\": 1 }, \"pccBus\": 2, \"plantBuses\": [1],",
            "  \"code\": \"gb-ecc\", \"moduleType\": \"B\", \"technology\": \"synchronous\", \"connectionKv\": 33,",
            "  \"checks\": [ { \"id\": \"q-capability\" } ]",
            "}", ""));
        return path;
    }

    [Fact]
    public void A_plain_case_path_still_runs_and_its_result_records_the_case_identity()
    {
        string o = Path.Combine(_dir, "plain.res");
        CliProcess.Result r = CliProcess.RunBuilt("grid-code", Study("plain.json", "\"twobus.m\""), "--out", o);
        Assert.True(r.ExitCode == 0, r.ToString());
        string text = File.ReadAllText(o);
        Assert.Contains("\"case\": \"twobus.m\"", text, StringComparison.Ordinal);
        Assert.Contains("\"caseSha256\": \"" + CaseSha + "\"", text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_bound_case_runs_when_its_hash_matches_and_gives_the_same_result()
    {
        string a = Path.Combine(_dir, "a.res"), b = Path.Combine(_dir, "b.res");
        Assert.Equal(0, CliProcess.RunBuilt("grid-code", Study("plain.json", "\"twobus.m\""), "--out", a).ExitCode);
        CliProcess.Result r = CliProcess.RunBuilt("grid-code",
            Study("bound.json", "{ \"path\": \"twobus.m\", \"sha256\": \"" + CaseSha.ToUpperInvariant() + "\" }"), "--out", b);
        Assert.True(r.ExitCode == 0, r.ToString());
        // Only the study's own hash differs: the two study files differ, the case and the result do not.
        static string WithoutStudyHash(string s) => string.Join("\n", s.Replace("\r", "", StringComparison.Ordinal).Split('\n')
            .Where(l => !l.Contains("\"studySha256\":", StringComparison.Ordinal)));
        Assert.Equal(WithoutStudyHash(File.ReadAllText(a)), WithoutStudyHash(File.ReadAllText(b)));
    }

    [Fact]
    public void A_bound_case_whose_bytes_differ_is_refused_with_its_resolved_identity()
    {
        string o = Path.Combine(_dir, "x.res");
        CliProcess.Result r = CliProcess.RunBuilt("grid-code",
            Study("wrong.json", "{ \"path\": \"twobus.m\", \"sha256\": \"" + new string('0', 64) + "\" }"), "--out", o);
        Assert.True(r.ExitCode == 1, r.ToString());
        Assert.Contains("Case SHA256 mismatch. Resolved identity: " + CaseSha, r.StdErr, StringComparison.Ordinal);
        Assert.False(File.Exists(o));
    }

    [Fact]
    public void A_malformed_hash_or_member_is_refused_by_name()
    {
        CliProcess.Result shortHash = CliProcess.RunBuilt("grid-code", Study("short.json", "{ \"path\": \"twobus.m\", \"sha256\": \"abc\" }"));
        Assert.True(shortHash.ExitCode == 1, shortHash.ToString());
        Assert.Contains("case.sha256 must be 64 hexadecimal digits", shortHash.StdErr, StringComparison.Ordinal);
        CliProcess.Result extra = CliProcess.RunBuilt("grid-code",
            Study("extra.json", "{ \"path\": \"twobus.m\", \"sha256\": \"" + CaseSha + "\", \"note\": 1 }"));
        Assert.True(extra.ExitCode == 1, extra.ToString());
        Assert.Contains("case: unknown key 'note'", extra.StdErr, StringComparison.Ordinal);
        CliProcess.Result number = CliProcess.RunBuilt("grid-code", Study("number.json", "7"));
        Assert.True(number.ExitCode == 1, number.ToString());
        Assert.Contains("case must be a path (a string) or an object", number.StdErr, StringComparison.Ordinal);
    }

    [Fact]
    public void A_bound_dyndata_whose_bytes_differ_is_refused_with_its_resolved_identity()
    {
        string fixtures = Path.Combine(CliProcess.Root(), "tests", "GridSim.Tests", "fixtures", "psse");
        File.Copy(Path.Combine(fixtures, "case14.raw"), Path.Combine(_dir, "case14.raw"));
        File.Copy(Path.Combine(fixtures, "case14.dyr"), Path.Combine(_dir, "c14.dyr"));
        string dynSha = Sha(File.ReadAllBytes(Path.Combine(_dir, "c14.dyr")));
        string path = Path.Combine(_dir, "dyn.json");
        File.WriteAllText(path, string.Join("\n",
            "{",
            "  \"schema\": \"gridsim-gridcode-study/1\", \"label\": \"case14\", \"case\": \"case14.raw\",",
            "  \"dynData\": { \"path\": \"c14.dyr\", \"sha256\": \"" + new string('f', 64) + "\" }, \"unit\": { \"bus\": 3 }, \"pccBus\": 3,",
            "  \"code\": \"gb-ecc\", \"moduleType\": \"C\", \"technology\": \"synchronous\", \"connectionKv\": 33,",
            "  \"checks\": [ { \"id\": \"frt-envelope\" } ]",
            "}", ""));
        CliProcess.Result r = CliProcess.RunBuilt("grid-code", path);
        Assert.True(r.ExitCode == 1, r.ToString());
        Assert.Contains("dynData SHA256 mismatch. Resolved identity: " + dynSha, r.StdErr, StringComparison.Ordinal);
    }
}
