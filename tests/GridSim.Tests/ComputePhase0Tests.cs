using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GridSim.Core.Compute;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// Compute service phase 0 (technical ch. 50): canonical JSON, the <c>gridsim-job/1</c> contract and its id, the
/// partition cut, the batch hash, and <c>study-case --range</c>, <c>--partition</c>, <c>--dry-run</c> and
/// <c>batch.json</c>. The golden digests were computed independently of GridSim (Python's hashlib over the texts written
/// out in full below). New tests; no existing test was changed.
/// </summary>
public sealed class ComputePhase0Tests : IDisposable
{
    private static readonly string A = new('a', 64), B = new('b', 64), C = new('c', 64);

    private readonly string _root = R401Cases.NewRoot();
    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private string P(string name) => Path.Combine(_root, name);
    private static string Sha(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    private static JsonElement Json(string path) => JsonDocument.Parse(File.ReadAllBytes(path)).RootElement;

    // ---- Canonical JSON --------------------------------------------------------------------------------------------

    [Fact]
    public void Canonical_json_sorts_members_at_every_level_and_is_compact()
    {
        var node = new JsonObject
        {
            ["z"] = 1,
            ["a"] = new JsonObject { ["y"] = "é \"q\"", ["b"] = new JsonArray(3, true, null, "x") },
            ["M"] = false
        };
        Assert.Equal("{\"M\":false,\"a\":{\"b\":[3,true,null,\"x\"],\"y\":\"é \\\"q\\\"\"},\"z\":1}", CanonicalJson.Text(node));
        // A parsed document with the same members in another order gives the same bytes.
        JsonNode parsed = JsonNode.Parse("{ \"a\" : { \"y\" : \"é \\\"q\\\"\", \"b\" : [ 3, true, null, \"x\" ] }, \"z\" : 1, \"M\" : false }")!;
        Assert.Equal(CanonicalJson.Encode(node), CanonicalJson.Encode(parsed));
    }

    [Fact]
    public void Canonical_json_refuses_a_non_integer_number()
    {
        Assert.Throws<ArgumentException>(() => CanonicalJson.Encode(new JsonObject { ["x"] = 0.5 }));
        Assert.Throws<ArgumentException>(() => CanonicalJson.Encode(JsonNode.Parse("{\"x\":1e400}")));
        Assert.Equal("{\"x\":-7}", CanonicalJson.Text(JsonNode.Parse("{\"x\":-7}")));
    }

    // ---- The job contract ------------------------------------------------------------------------------------------

    private static JobContract Golden() => new()
    {
        Verb = JobContract.StudyCaseVerb,
        StudyCaseSha256 = A,
        MasterBundleSha256 = B,
        GroupsSha256 = null,
        BuildVersion = "2.1.178+0123456789abcdef0123456789abcdef01234567",
        BuildStatusText = "UNSUPPORTED BUILD",
        DotnetMajor = 10
    };

    [Fact]
    public void Golden_contract_text_and_id()
    {
        string expected = "{\"build\":{\"status\":\"UNSUPPORTED BUILD\",\"version\":\"2.1.178+0123456789abcdef0123456789abcdef01234567\"}," +
                          "\"method\":{\"verb\":\"study-case\"},\"model\":{\"groups\":null,\"masterBundle\":\"sha256:" + B + "\",\"studyCase\":\"sha256:" + A + "\"}," +
                          "\"partitioning\":{\"jobsPerPartition\":64},\"precisionTier\":\"A\",\"runtime\":{\"dotnet\":10},\"schema\":\"gridsim-job/1\"," +
                          "\"verification\":{\"policy\":\"none\"}}";
        JobContract c = Golden();
        Assert.Equal(expected, Encoding.UTF8.GetString(c.CanonicalBytes()));
        Assert.Equal("sha256:" + Sha(expected), c.Id);
        Assert.Equal("sha256:8459f1d4139de50e861ae06ad5c046cd81ce590e0b3335c52fc05f70ce352f1b", c.Id);
    }

    [Fact]
    public void Every_contract_field_moves_the_id()
    {
        JobContract g = Golden();
        JobContract[] variants =
        [
            g with { StudyCaseSha256 = C }, g with { MasterBundleSha256 = C }, g with { GroupsSha256 = C },
            g with { BuildVersion = "2.1.178+1123456789abcdef0123456789abcdef01234567" }, g with { BuildStatusText = "RELEASE" },
            g with { DotnetMajor = 11 }, g with { JobsPerPartition = 63 }, g with { PrecisionTier = "B" },
            g with { VerificationPolicy = "sample-2pc" }, g with { Verb = "pf" }
        ];
        var ids = new HashSet<string> { g.Id };
        foreach (JobContract v in variants) Assert.True(ids.Add(v.Id), "a field change left the contract id unchanged");
    }

    [Fact]
    public void A_contract_refuses_malformed_digests_and_partition_sizes()
    {
        JobContract g = Golden();
        Assert.Throws<ArgumentException>(() => (g with { StudyCaseSha256 = A.ToUpperInvariant() }).ToJson());
        Assert.Throws<ArgumentException>(() => (g with { MasterBundleSha256 = "abc" }).ToJson());
        Assert.Throws<ArgumentException>(() => (g with { JobsPerPartition = 0 }).ToJson());
        Assert.Throws<ArgumentException>(() => (g with { JobsPerPartition = JobPartitions.MaxJobsPerPartition + 1 }).ToJson());
    }

    // ---- Partitions and ranges -------------------------------------------------------------------------------------

    [Theory]
    [InlineData(0, 64, "")]
    [InlineData(1, 64, "1..1")]
    [InlineData(64, 64, "1..64")]
    [InlineData(65, 64, "1..64 65..65")]
    [InlineData(130, 64, "1..64 65..128 129..130")]
    [InlineData(5, 2, "1..2 3..4 5..5")]
    [InlineData(3, 1, "1..1 2..2 3..3")]
    public void The_cut_is_consecutive_and_depends_only_on_count_and_size(int jobs, int size, string expected)
    {
        IReadOnlyList<JobRange> parts = JobPartitions.Cut(jobs, size);
        Assert.Equal(expected, string.Join(" ", parts));
        Assert.Equal(Enumerable.Range(1, jobs), parts.SelectMany(p => Enumerable.Range(p.First, p.Count)));
    }

    [Fact]
    public void The_cut_refuses_a_bad_size_or_count()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => JobPartitions.Cut(10, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => JobPartitions.Cut(10, JobPartitions.MaxJobsPerPartition + 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => JobPartitions.Cut(-1, 64));
        // The largest count cuts without overflowing: the last partition ends at int.MaxValue.
        IReadOnlyList<JobRange> huge = JobPartitions.Cut(int.MaxValue, JobPartitions.MaxJobsPerPartition);
        Assert.Equal(int.MaxValue, huge[^1].Last);
        Assert.Equal((int.MaxValue + (long)JobPartitions.MaxJobsPerPartition - 1) / JobPartitions.MaxJobsPerPartition, huge.Count);
    }

    [Theory]
    [InlineData("1..1", 1, 1)]
    [InlineData("3..5", 3, 5)]
    [InlineData("10..200", 10, 200)]
    public void A_range_reads_first_dot_dot_last(string text, int first, int last)
    {
        Assert.True(JobRange.TryParse(text, out JobRange r));
        Assert.Equal(new JobRange(first, last), r);
        Assert.Equal(text, r.ToString());
    }

    [Theory]
    [InlineData("0..2")]
    [InlineData("5..3")]
    [InlineData("01..2")]
    [InlineData("1..")]
    [InlineData("..2")]
    [InlineData("1-2")]
    [InlineData(" 1..2")]
    [InlineData("+1..2")]
    [InlineData("1...2")]
    [InlineData("1..2..3")]
    [InlineData("")]
    public void A_malformed_range_is_refused(string text) => Assert.False(JobRange.TryParse(text, out _));

    // ---- The batch hash --------------------------------------------------------------------------------------------

    [Fact]
    public void Golden_batch_hash()
    {
        string text = "gridsim-batch/1\n1\t" + A + "\n2\t" + B + "\n";
        string hash = BatchHash.Of([new JobResultHash(1, A), new JobResultHash(2, B)]);
        Assert.Equal("sha256:" + Sha(text), hash);
        Assert.Equal("sha256:b5a73e91e54900c465e7a121c867fbff30bb2091a056feb327c4f47f70224c6f", hash);
        // Order and ordinals are part of it.
        Assert.NotEqual(hash, BatchHash.Of([new JobResultHash(1, B), new JobResultHash(2, A)]));
        Assert.NotEqual(hash, BatchHash.Of([new JobResultHash(1, A), new JobResultHash(3, B)]));
    }

    [Fact]
    public void The_batch_hash_refuses_bad_order_and_bad_digests()
    {
        Assert.Throws<ArgumentException>(() => BatchHash.Of([new JobResultHash(2, A), new JobResultHash(1, B)]));
        Assert.Throws<ArgumentException>(() => BatchHash.Of([new JobResultHash(1, A), new JobResultHash(1, B)]));
        Assert.Throws<ArgumentException>(() => BatchHash.Of([new JobResultHash(0, A)]));
        Assert.Throws<ArgumentException>(() => BatchHash.Of([new JobResultHash(1, A.ToUpperInvariant())]));
        Assert.Throws<ArgumentException>(() => BatchHash.Of([new JobResultHash(1, "sha256:" + A)]));
    }

    // ---- study-case through the built CLI --------------------------------------------------------------------------

    private static CliProcess.Result Run(params string[] args) => CliProcess.RunBuilt(args);

    /// <summary>The R4-01 two-bus study at three instants: three jobs.</summary>
    private string ThreeJobStudy()
    {
        string dir = R401Cases.TwoBus(_root);
        string instants = "{ \"id\": \"before\", \"instant\": \"2026-06-01T00:00:00Z\" }, { \"id\": \"after\", \"instant\": \"2027-02-01T00:00:00Z\" }, " +
                          "{ \"id\": \"later\", \"instant\": \"2028-02-01T00:00:00Z\" }";
        string path = P("three.json");
        File.WriteAllText(path, R401Cases.TwoBusStudyCase(R401Cases.Bundle(dir), instants: instants), new UTF8Encoding(false));
        return path;
    }

    private static Dictionary<int, (string Result, string Sha)> Jobs(string runDir)
    {
        var jobs = new Dictionary<int, (string, string)>();
        foreach (JsonElement j in Json(Path.Combine(runDir, "run-manifest.json")).GetProperty("jobs").EnumerateArray())
            jobs.Add(j.GetProperty("ordinal").GetInt32(), (j.GetProperty("result").GetString()!, j.GetProperty("resultSha256").GetString()!));
        return jobs;
    }

    [Fact]
    public void Range_runs_reproduce_the_full_run_job_for_job_and_rebuild_its_batch_hash()
    {
        string study = ThreeJobStudy();
        CliProcess.Result full = Run("study-case", study, "--out", P("full"));
        Assert.True(full.ExitCode is 0 or 3, full.ToString());
        Dictionary<int, (string Result, string Sha)> fullJobs = Jobs(P("full"));
        Assert.Equal([1, 2, 3], fullJobs.Keys.Order());

        JsonElement fullBatch = Json(P("full/batch.json"));
        Assert.Equal("gridsim-studycase-batch/1", fullBatch.GetProperty("schemaVersion").GetString());
        Assert.Equal(3, fullBatch.GetProperty("jobCount").GetInt32());
        Assert.True(fullBatch.GetProperty("complete").GetBoolean());
        string fullHash = fullBatch.GetProperty("batchSha256").GetString()!;

        // The batch hash is the gridsim-batch/1 text over each job's result-file bytes, recomputed here from the files.
        var text = new StringBuilder("gridsim-batch/1\n");
        foreach ((int ordinal, (string result, string sha)) in fullJobs.OrderBy(kv => kv.Key))
        {
            Assert.Equal(sha, Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(P("full"), result)))));
            text.Append(ordinal).Append('\t').Append(sha).Append('\n');
        }
        Assert.Equal("sha256:" + Sha(text.ToString()), fullHash);

        // Three cuts: 1..1 + 2..3, 1..2 + 3..3, and 1..3 as one range.
        var collected = new SortedDictionary<int, string>();
        foreach ((string name, string range) in new[] { ("r11", "1..1"), ("r23", "2..3"), ("r12", "1..2"), ("r33", "3..3"), ("r13", "1..3") })
        {
            CliProcess.Result r = Run("study-case", study, "--out", P(name), "--range", range, "--parallel", "2");
            Assert.True(r.ExitCode is 0 or 3, r.ToString());
            Assert.Contains("range " + range + " of 3 jobs\n", r.StdOut);
            JsonElement batch = Json(Path.Combine(P(name), "batch.json"));
            Assert.Equal(fullBatch.GetProperty("contractId").GetString(), batch.GetProperty("contractId").GetString());
            Assert.Equal(range, batch.GetProperty("range").GetProperty("first").GetInt32() + ".." + batch.GetProperty("range").GetProperty("last").GetInt32());
            foreach ((int ordinal, (string result, string sha)) in Jobs(P(name)))
            {
                Assert.True(JobRange.TryParse(range, out JobRange rr) && rr.Contains(ordinal), $"{name} ran job {ordinal}");
                Assert.Equal(fullJobs[ordinal].Sha, sha);
                Assert.True(File.ReadAllBytes(Path.Combine(P(name), result)).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(P("full"), fullJobs[ordinal].Result))),
                    $"job {ordinal} of range {range} differs from the full run");
                if (name is "r11" or "r23") collected[ordinal] = sha;
            }
            if (range == "1..3") Assert.Equal(fullHash, batch.GetProperty("batchSha256").GetString());
        }
        Assert.Equal(fullHash, BatchHash.Of(collected.Select(kv => new JobResultHash(kv.Key, kv.Value))));
    }

    [Fact]
    public void Dry_run_prints_the_contract_and_the_cut_and_writes_nothing()
    {
        string study = ThreeJobStudy();
        string[] before = Directory.GetFileSystemEntries(_root, "*", SearchOption.AllDirectories).Order().ToArray();
        CliProcess.Result dry = Run("study-case", study, "--dry-run", "--partition", "2");
        Assert.True(dry.ExitCode == 0, dry.ToString());
        Assert.Equal(before, Directory.GetFileSystemEntries(_root, "*", SearchOption.AllDirectories).Order().ToArray());
        Assert.Contains("jobs       3\n", dry.StdOut);
        Assert.Contains("partitions 2  (2 jobs each, the last holding the rest)\n  1..2\n  3..3\n", dry.StdOut);

        // The contract id it prints is the one a real run records with the same partition size, and the default size
        // gives another id.
        Run("study-case", study, "--out", P("run"), "--partition", "2");
        string id = Json(P("run/batch.json")).GetProperty("contractId").GetString()!;
        Assert.Contains("contract   " + id + "  (gridsim-job/1)\n", dry.StdOut);
        Assert.Equal(2, Json(P("run/batch.json")).GetProperty("contract").GetProperty("partitioning").GetProperty("jobsPerPartition").GetInt32());
        CliProcess.Result dflt = Run("study-case", study, "--dry-run");
        Assert.DoesNotContain(id, dflt.StdOut);
        Assert.Contains("partitions 1  (64 jobs each, the last holding the rest)\n  1..3\n", dflt.StdOut);
    }

    [Fact]
    public void A_partial_run_has_no_batch_hash()
    {
        string study = ThreeJobStudy();
        CliProcess.Result r = Run("study-case", study, "--out", P("part"), "--max-jobs", "1");
        Assert.Equal(3, r.ExitCode);
        JsonElement batch = Json(P("part/batch.json"));
        Assert.False(batch.GetProperty("complete").GetBoolean());
        Assert.Equal(JsonValueKind.Null, batch.GetProperty("batchSha256").ValueKind);
        Assert.Equal(["COMPLETED", "NOT ATTEMPTED", "NOT ATTEMPTED"], batch.GetProperty("jobs").EnumerateArray().Select(j => j.GetProperty("state").GetString()));
    }

    [Fact]
    public void Range_partition_and_dry_run_usage_errors_exit_2_and_write_nothing()
    {
        string study = ThreeJobStudy();
        (string[] Args, string Message)[] cases =
        [
            (["--out", P("a"), "--range", "0..1"], "--range expected FIRST..LAST"),
            (["--out", P("a"), "--range", "3..2"], "--range expected FIRST..LAST"),
            (["--out", P("a"), "--range", "1..1", "--range", "2..2"], "--range was given twice"),
            (["--out", P("a"), "--range", "2..9"], "--range 2..9 is outside this study case's jobs (1..3)"),
            (["--out", P("a"), "--partition", "0"], "--partition expected a whole number from 1 to 100000"),
            (["--out", P("a"), "--partition", "2", "--partition", "3"], "--partition was given twice"),
            (["--dry-run", "--out", P("a")], "--dry-run runs and writes nothing, so it does not take --out"),
            (["--dry-run", "--range", "1..2"], "--dry-run runs and writes nothing, so it does not take --range"),
            (["--dry-run", "--dry-run"], "--dry-run was given twice"),
        ];
        foreach ((string[] args, string message) in cases)
        {
            CliProcess.Result r = Run(["study-case", study, .. args]);
            Assert.True(r.ExitCode == 2, string.Join(" ", args) + ": " + r);
            Assert.Contains("error: study-case: " + message, r.StdErr);
            Assert.Contains("usage: gridsim study-case", r.StdErr);
            Assert.False(Directory.Exists(P("a")), string.Join(" ", args) + " wrote an output folder");
        }
        // An unknown flag names the new flags after the original sentence.
        CliProcess.Result u = Run("study-case", study, "--out", P("a"), "--bogus", "2");
        Assert.Contains("(it takes --out, --parallel and --max-jobs). It also takes --range, --partition and --dry-run.", u.StdErr);
    }
}
