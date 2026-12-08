using Xunit;

namespace GridSim.Tests;

/// <summary>
/// #373 / #375: probabilistic and the harmonic planning verbs refuse what used to end as an internal error. A null array row
/// is refused naming its place; probabilistic's load is held to 876,000 hours; flicker's synthetic flickermeter signal is held to
/// 50,000,000 samples. Each refusal is an input error (exit 1).
/// </summary>
public sealed class Bug373StudyInputLimitsTests : IDisposable
{
    private readonly string _dir = TestTemp.Under("gridsim-bug373-" + Guid.NewGuid().ToString("N"));

    public Bug373StudyInputLimitsTests() => Directory.CreateDirectory(_dir);

    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } }

    private string Write(string name, string text)
    {
        string p = Path.Combine(_dir, name);
        File.WriteAllText(p, text);
        return p;
    }

    private static string Adequacy(string units, string load, string methods) =>
        "{ \"schemaVersion\": 1, \"study\": \"adequacy\", \"seed\": 7, \"units\": " + units + ", \"load\": " + load + ", \"methods\": " + methods + " }";

    private const string TwoUnits = "[ {\"id\":\"g1\",\"capacityMw\":100,\"availability\":0.9}, {\"id\":\"g2\",\"capacityMw\":100,\"availability\":0.9} ]";
    private const string OneMethod = "[ {\"method\":\"convolution\",\"samples\":1} ]";

    [Fact]
    public void A_null_probabilistic_row_is_refused_naming_its_place()
    {
        CliProcess.Result r = CliProcess.RunBuilt("probabilistic", Write("u.json", Adequacy("[ null ]", "{ \"constantMw\": 120, \"hours\": 1 }", OneMethod)));
        Assert.True(r.ExitCode == 1, r.ToString());
        Assert.Contains("Array rows cannot be null (at $.units[0])", r.StdErr, StringComparison.Ordinal);

        r = CliProcess.RunBuilt("probabilistic", Write("m.json", Adequacy(TwoUnits, "{ \"constantMw\": 120, \"hours\": 1 }", "[ {\"method\":\"convolution\",\"samples\":1}, null ]")));
        Assert.True(r.ExitCode == 1, r.ToString());
        Assert.Contains("Array rows cannot be null (at $.methods[1])", r.StdErr, StringComparison.Ordinal);

        r = CliProcess.RunBuilt("probabilistic", Write("s.json", Adequacy("[ {\"id\":\"g1\",\"states\":[ {\"capacityMw\":100,\"probability\":1}, null ]} ]", "{ \"constantMw\": 50, \"hours\": 1 }", OneMethod)));
        Assert.True(r.ExitCode == 1, r.ToString());
        Assert.Contains("Array rows cannot be null (at $.units[0].states[1])", r.StdErr, StringComparison.Ordinal);
    }

    [Fact]
    public void Probabilistic_load_hours_are_held_to_a_hundred_years()
    {
        CliProcess.Result r = CliProcess.RunBuilt("probabilistic", Write("h.json", Adequacy(TwoUnits, "{ \"constantMw\": 120, \"hours\": 2147483647 }", OneMethod)));
        Assert.True(r.ExitCode == 1, r.ToString());
        Assert.Contains("load.hours is 2147483647; an adequacy study takes at most 876000.", r.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain("internal error", r.StdErr, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_flickermeter_signal_above_the_sample_cap_is_refused_before_it_is_generated()
    {
        const string p = """
            "parameters": { "sampleRateHz": 4000, "nominalRmsVolts": 230, "highPassCornerHz": 0.05, "lowPassOrder": 6, "lowPassCornerHz": 35,
              "k": 1.5, "lambda": 25.13, "omega1": 56.55, "omega2": 15.7, "omega3": 7.54, "omega4": 131.9, "slidingMeanTauSeconds": 0.3,
              "p1sPercentiles": [0.7, 1.0, 1.5], "p3sPercentiles": [2.2, 3.0, 4.0], "p10sPercentiles": [6, 8, 10], "p50sPercentiles": [30, 50, 80] },
            "signal": { "durationSeconds": 1000000, "carrierHz": 50, "modulation": "sine", "modulationHz": 8.8, "depthPct": 0.2, "settleSeconds": 5 }
            """;
        CliProcess.Result r = CliProcess.RunBuilt("flicker", Write("f.json", "{ \"schemaVersion\": 1, \"study\": \"flicker\", \"nominalKv\": 11, \"flickermeter\": { " + p + " } }"));
        Assert.True(r.ExitCode == 1, r.ToString());
        Assert.Contains("flickermeter.signal.durationSeconds (1000000) x flickermeter.parameters.sampleRateHz (4000) is 4000000000 samples; at most 50000000 are generated.", r.StdErr, StringComparison.Ordinal);
    }
}
