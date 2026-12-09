using System.Security.Cryptography;
using System.Text.Json;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// The side-file gap of the 2026-11-28/29 sweep (cli-c-016, cli-c-030, cli-c-031, studies-002): a path that a study
/// document names (a case, a table file, a harmonic-assess result, a case manifest's entries) is a side file (R1-02), so a
/// network or device path is refused before anything opens it. Each verb used to make such a path absolute with
/// Path.GetFullPath and open it, so these tests fail without the fix: the run then failed later with the file system's
/// own "not found" message (after a network lookup on Windows), never the side-file refusal. The host name is in the
/// reserved .invalid domain, so even the unfixed code fails fast.
/// </summary>
public sealed class Regression1129SideFileTests : IDisposable
{
    private const string Remote = "//gridsim.invalid/share/";
    private readonly string _dir = TestTemp.Under("gridsim-bq1129-side-" + Guid.NewGuid().ToString("N"));

    public Regression1129SideFileTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private string Write(string name, object document)
    {
        string path = Path.Combine(_dir, name);
        File.WriteAllText(path, JsonSerializer.Serialize(document));
        return path;
    }

    private static void Refused(CliProcess.Result r, string member, string written)
    {
        Assert.True(r.ExitCode == 1, r.ToString());
        Assert.Contains($"{member}: '{written}' is a network or device path", r.StdErr, StringComparison.Ordinal);
    }

    // cli-c-016 (the seven study verbs; cable-size read its table file whole with no limit).
    [Fact]
    public void Cli_c_016_cable_size_refuses_a_network_table_file()
    {
        string tables = Remote + "tables.json";
        string study = Write("cable.json", new
        {
            schemaVersion = 1,
            label = "feeder",
            tables,
            circuit = new
            {
                designCurrentA = 100.0, deviceRatingA = 125.0, systemVoltageV = 400.0, phases = 3, lengthM = 50.0, powerFactor = 0.9,
                conductor = "copper", insulation = "PVC", installationMethod = "C", loadedConductors = 3,
            },
        });
        Refused(CliProcess.RunBuilt("cable-size", study), "tables", tables);
    }

    // cli-c-030: arc-flash's boltedFault.iec60909.case.path.
    [Fact]
    public void Cli_c_030_arc_flash_refuses_a_network_fault_case()
    {
        string path = Remote + "case.m";
        string study = Write("arc.json", new
        {
            schemaVersion = 1,
            label = "bus 5",
            equipment = new { systemVoltageKv = 4.16, configuration = "VOA", gapMm = 104.0, workingDistanceMm = 914.4, frequencyHz = 60.0, phases = 3 },
            boltedFault = new { iec60909 = new { @case = new { path, sha256 = new string('0', 64) }, bus = 5, objective = "Maximum" } },
            clearingTime = new { fullArcingCurrentMs = 100.0, reducedArcingCurrentMs = 100.0, source = "declared" },
        });
        Refused(CliProcess.RunBuilt("arc-flash", study), "boltedFault.iec60909.case.path", path);
    }

    // cli-c-031: transmission-security (and corrective-sequence, restoration-study, grid-code) case.path.
    [Fact]
    public void Cli_c_031_transmission_security_refuses_a_network_case()
    {
        string path = Remote + "parallel.m";
        string study = Write("security.json", new
        {
            schemaVersion = 1,
            @case = new { path, sha256 = new string('0', 64) },
            outages = new[] { new { index = 0, from = 1, to = 2 } },
            voltage = new { minPu = 0.9, maxPu = 1.1 },
            postFaultRating = "A",
        });
        Refused(CliProcess.RunBuilt("transmission-security", study), "case.path", path);
    }

    // studies-002: CaseIdentity resolved a v2 manifest's entries with a prefix check only, so a link inside the case folder
    // that leads to a network path was followed (and every case file was read whole, with no limit). On Windows a link
    // needs a privilege the test may not have; then nothing is checked there (the Linux and macOS runs cover the rule).
    [Fact]
    public void Studies_002_a_case_manifest_entry_that_links_to_a_network_path_is_refused()
    {
        string link = Path.Combine(_dir, "net.json");
        try { File.CreateSymbolicLink(link, OperatingSystem.IsWindows() ? @"\\gridsim.invalid\share\net.json" : Remote + "net.json"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Assert.True(OperatingSystem.IsWindows(), "a link could not be made: " + ex.Message);
            return;
        }
        File.WriteAllText(Path.Combine(_dir, "case.json"), """{"schema":"gridsim-case/2","network":["net.json"]}""");
        string study = Write("security.json", new
        {
            schemaVersion = 1,
            @case = new { path = "case.json", sha256 = Convert.ToHexStringLower(SHA256.HashData([1])) },
            outages = new[] { new { index = 0, from = 1, to = 2 } },
            voltage = new { minPu = 0.9, maxPu = 1.1 },
            postFaultRating = "A",
        });
        Refused(CliProcess.RunBuilt("transmission-security", study), "case manifest entry", "net.json");
    }
}
