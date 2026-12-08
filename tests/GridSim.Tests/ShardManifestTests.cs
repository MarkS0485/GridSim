using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// The test shards (tests/shards/shards.json, run by tools/tests/run-shards.py) must cover this assembly exactly: every
/// class that holds a test is in one shard, and no shard names a class that no longer exists. That is what makes "run
/// every shard" the same as "run the whole suite" on a small machine: a class cannot drop out of the sharded run, and a
/// new test class cannot be added without the manifest being regenerated (tools/tests/make_shards.py).
/// Setting GRIDSIM_DUMP_TEST_CLASSES=&lt;file&gt; makes the test also write the class list that make_shards.py reads.
/// </summary>
public sealed class ShardManifestTests
{
    private static IEnumerable<string> TestClassNames() =>
        typeof(ShardManifestTests).Assembly.GetTypes()
            .Where(t => t.IsClass && !t.IsAbstract && t.FullName is not null)
            // Inherited and static test methods count too: xUnit runs a base class's facts on every concrete subclass, and
            // a static [Fact] is a test, so a class holding only those must still be in a shard.
            .Where(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.FlattenHierarchy)
                .Any(m => m.IsDefined(typeof(FactAttribute), true)))
            .Select(t => t.FullName!)
            .OrderBy(n => n, StringComparer.Ordinal);

    [Fact]
    public void Every_test_class_is_in_exactly_one_shard_and_no_shard_names_a_missing_class()
    {
        List<string> actual = TestClassNames().ToList();

        string? dump = Environment.GetEnvironmentVariable("GRIDSIM_DUMP_TEST_CLASSES");
        if (!string.IsNullOrWhiteSpace(dump))
            File.WriteAllLines(dump, actual);

        string manifest = Path.Combine(CliProcess.Root(), "tests", "shards", "shards.json");
        Assert.True(File.Exists(manifest), "tests/shards/shards.json is missing: run tools/tests/make_shards.py.");

        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(manifest));
        List<string> listed = doc.RootElement.GetProperty("shards").EnumerateArray()
            .SelectMany(s => s.GetProperty("classes").EnumerateArray().Select(c => c.GetString()!))
            .ToList();

        string[] duplicated = listed.GroupBy(c => c, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key).OrderBy(c => c, StringComparer.Ordinal).ToArray();
        string[] missing = actual.Except(listed, StringComparer.Ordinal).ToArray();
        string[] stale = listed.Except(actual, StringComparer.Ordinal).ToArray();

        Assert.True(duplicated.Length == 0, "classes in more than one shard: " + string.Join(", ", duplicated));
        Assert.True(missing.Length == 0, "test classes in no shard (regenerate the manifest): " + string.Join(", ", missing));
        Assert.True(stale.Length == 0, "shard classes that no longer exist (regenerate the manifest): " + string.Join(", ", stale));
    }
}
