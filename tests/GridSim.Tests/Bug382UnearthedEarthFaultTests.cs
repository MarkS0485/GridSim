using Xunit;

namespace GridSim.Tests;

/// <summary>
/// Bug #382 (B192): fault slg / dlg at a bus that reaches no earthed neutral printed a note and exited 0, while
/// fault-simultaneous refused the same fault with exit 3. Both now exit 3 (a verdict failure, like the other fault verbs)
/// with the same words; fault still prints its study.
/// </summary>
public sealed class Bug382UnearthedEarthFaultTests : IDisposable
{
    private readonly string _dir = TestTemp.Under("gridsim-bug382-" + Guid.NewGuid().ToString("N"));

    public Bug382UnearthedEarthFaultTests() => Directory.CreateDirectory(_dir);

    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } }

    // A v2 chain with winding data (the case SeriesAndSimultaneousFaultTests uses): bus 3 reaches the earthed star of T2,
    // bus 4 sits behind T2's delta and reaches no earthed neutral.
    private string ChainCase()
    {
        File.WriteAllText(Path.Combine(_dir, "chain.network.json"), """
            {
              "schema": "gridsim-network/2",
              "buses": [
                { "id": 1, "name": "G", "baseKv": 20, "type": "slack", "vm": 1.0 },
                { "id": 2, "name": "A", "baseKv": 132, "type": "pq" },
                { "id": 3, "name": "B", "baseKv": 132, "type": "pq" },
                { "id": 4, "name": "L", "baseKv": 20, "type": "pq" }
              ],
              "generators": [ { "name": "G1", "bus": 1, "type": "", "capacityMva": 100, "outputMw": 0, "voltageSetpoint": 1.0, "role": "slack", "subtransientXdPu": 0.2 } ],
              "demands": [ { "name": "load", "bus": 4, "pMw": 60, "qMvar": 20 } ],
              "lines": [ { "name": "L23", "from": 2, "to": 3, "rPu": 0.01, "xPu": 0.2, "ratingMva": 100 } ],
              "transformers": [
                { "name": "T1", "from": 1, "to": 2, "rPu": 0, "xPu": 0.1, "ratingMva": 100, "windings": { "from": "Delta", "to": "WyeGrounded" } },
                { "name": "T2", "from": 3, "to": 4, "rPu": 0, "xPu": 0.15, "ratingMva": 100, "windings": { "from": "WyeGrounded", "to": "Delta" } }
              ]
            }
            """);
        string manifest = Path.Combine(_dir, "chain.case.json");
        File.WriteAllText(manifest, """{ "schema": "gridsim-case/2", "name": "chain4", "system": { "baseMva": 100, "frequencyHz": 50 }, "network": ["chain.network.json"] }""");
        return manifest;
    }

    [Theory]
    [InlineData("slg")]
    [InlineData("dlg")]
    public void Bug382_fault_earth_fault_at_an_unearthed_bus_exits_3_like_fault_simultaneous(string type)
    {
        string c = ChainCase();
        CliProcess.Result fault = CliProcess.RunBuilt("fault", c, "--bus", "4", "--type", type);
        Assert.True(fault.ExitCode == 3, fault.ToString());
        Assert.Contains($"fault: bus 4 reaches no earthed neutral in the zero sequence, so no earth current can flow there and a {type} fault is not defined. Exit 3.",
            fault.StdErr, StringComparison.Ordinal);
        Assert.Contains("fault  -  ", fault.StdOut, StringComparison.Ordinal);   // the study is still printed

        CliProcess.Result sim = CliProcess.RunBuilt("fault-simultaneous", c, "--at", "4:" + type);
        Assert.Equal(fault.ExitCode, sim.ExitCode);
        Assert.Contains($"fault-simultaneous: bus 4 reaches no earthed neutral in the zero sequence, so no earth current can flow there and a {type} fault is not defined. Exit 3.",
            sim.StdErr, StringComparison.Ordinal);
    }

    [Fact]
    public void Bug382_an_earthed_bus_and_a_line_to_line_fault_still_exit_0()
    {
        string c = ChainCase();
        Assert.Equal(0, CliProcess.RunBuilt("fault", c, "--bus", "3", "--type", "slg").ExitCode);
        Assert.Equal(0, CliProcess.RunBuilt("fault", c, "--bus", "4", "--type", "ll").ExitCode);
    }
}
