using System.Text;
using GridSim.Core.IO;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// Bug #241: the study, data and control files the CLI reads itself go through the input-size guard
/// (<see cref="InputFile.ReadAllText(string)"/>, the public face of the case parsers' <see cref="InputFileLimits"/>), so an
/// enormous file or a device is refused naming the file and the limit instead of exhausting memory. Inside the limit the
/// text is exactly what <see cref="File.ReadAllText(string)"/> gives.
/// </summary>
public class Bug241CliInputSizeGuardTests
{
    [Fact]
    public void The_guarded_read_gives_the_same_text_as_file_read_all_text()
    {
        string dir = TestTemp.Under("gridsim-bug241-" + Guid.NewGuid().ToString("N"));   // the same path, recorded for clean-up
        Directory.CreateDirectory(dir);
        try
        {
            var cases = new (string Name, byte[] Bytes)[]
            {
                ("plain.json", Encoding.UTF8.GetBytes("{\"a\": \"é\"}\n")),
                ("bom8.json", Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("{\"a\": 1}\r\n")).ToArray()),
                ("bom16.json", Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("{\"a\": 2}")).ToArray()),
                ("empty.json", Array.Empty<byte>()),
            };
            foreach ((string name, byte[] bytes) in cases)
            {
                string p = Path.Combine(dir, name);
                File.WriteAllBytes(p, bytes);
                Assert.Equal(File.ReadAllText(p), InputFile.ReadAllText(p));
            }
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void A_file_over_the_limit_is_refused_naming_the_file_and_the_limit()
    {
        string p = TestTemp.Under("gridsim-bug241-" + Guid.NewGuid().ToString("N") + ".json");   // the same path, recorded for clean-up
        File.WriteAllText(p, "{\"rows\": [1, 2, 3, 4, 5, 6, 7, 8]}");
        try
        {
            using (InputFileLimits.Scope(8))
            {
                IOException ex = Assert.ThrowsAny<IOException>(() => InputFile.ReadAllText(p));
                Assert.IsType<InputFileTooLargeException>(ex);
                Assert.Contains(Path.GetFileName(p), ex.Message, StringComparison.Ordinal);
                Assert.Contains("over the 8-byte limit", ex.Message, StringComparison.Ordinal);
                Assert.Equal(8, InputFile.MaxBytes);
            }
            Assert.Equal(InputFileLimits.DefaultMaxBytes, InputFile.MaxBytes);
        }
        finally { File.Delete(p); }
    }

    /// <summary>The CLI's remaining direct <c>File.ReadAllText</c> calls read only what the program itself wrote (a result
    /// read back, a run marker, a sidecar, the cross-validation sidecar's diff). Every study, data, control and case file
    /// goes through the guard; a new direct read of an input fails here.</summary>
    [Fact]
    public void Only_the_programs_own_files_are_read_without_the_guard()
    {
        string cli = Path.Combine(CliProcess.Root(), "src", "GridSim.Cli");
        var allowed = new[]
        {
            ("Gated.cs", "CgmesWriter.ReadBack(File.ReadAllText(path)"),
            ("Gated.cs", "MatpowerParser.Parse(File.ReadAllText(path)"),
            ("PlanningStudyCommand.cs", "File.ReadAllText(marker) != MarkerText"),
            ("StudyCaseCommand.cs", "File.ReadAllText(marker) != MarkerText"),
            ("Program.cs", "JsonDocument.Parse(File.ReadAllText(diffPath))"),
            ("Program.cs", "MultiPhaseJsonLoader.ParseV2(File.ReadAllText(outPath)"),
            ("RpcCommand.cs", "File.ReadAllText(resultFile, Encoding.UTF8)"),
            ("RunInfo.cs", "JsonNode.Parse(File.ReadAllText(path))"),
        };
        var found = new List<string>();
        foreach (string f in Directory.GetFiles(cli, "*.cs", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(cli, f).Replace('\\', '/');
            if (rel.StartsWith("bin/", StringComparison.Ordinal) || rel.StartsWith("obj/", StringComparison.Ordinal)) continue;
            foreach (string line in File.ReadLines(f))
            {
                if (!line.Contains("File.ReadAllText(", StringComparison.Ordinal) || line.Contains("InputFile.ReadAllText(", StringComparison.Ordinal)) continue;
                string name = Path.GetFileName(f);
                if (!allowed.Any(a => a.Item1 == name && line.Contains(a.Item2, StringComparison.Ordinal)))
                    found.Add($"{rel}: {line.Trim()}");
            }
        }
        Assert.True(found.Count == 0, "unguarded input reads:\n" + string.Join("\n", found));
        // The guarded sites are there (26 when the check was written).
        int guarded = Directory.GetFiles(cli, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Sum(f => File.ReadLines(f).Count(l => l.Contains("GridSim.Core.IO.InputFile.ReadAllText(", StringComparison.Ordinal)));
        Assert.True(guarded >= 26, $"expected the guarded reads, found {guarded}");
    }
}
