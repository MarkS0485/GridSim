using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace GridSim.Drivers;

/// <summary>
/// experiment/accel-tier: the AMD twin of <see cref="NvmlTelemetry"/>. Samples device load, clocks, power, temperature and
/// VRAM while accelerator work runs, by running the stock ROCm command-line tools and reading their JSON: <c>amd-smi metric
/// --json</c> (ROCm 6 and later), else <c>rocm-smi ... --json</c> (older releases). A tool, not a P/Invoke: the ROCm SMI
/// and AMD SMI C libraries have changed their structs and entry points between releases, while the JSON key names are
/// stable enough to read leniently (a missing field is null, never an error).
/// <para>
/// A sample costs one process start (tens to hundreds of milliseconds), so the effective rate is the tool's, not the
/// requested period; the sampler runs on its own thread and never touches the device itself. Never throws for a tool
/// condition: <see cref="TryOpen"/> returns null with the reason when neither tool answers.
/// </para>
/// </summary>
public sealed class AmdSmiTelemetry
{
    /// <summary>Which tool answered.</summary>
    public enum Tool
    {
        /// <summary><c>amd-smi metric --json</c>.</summary>
        AmdSmi,

        /// <summary><c>rocm-smi --showuse --showmemuse --showpower --showtemp --showclocks --showmeminfo vram --json</c>.</summary>
        RocmSmi,
    }

    private static readonly string[] RocmSmiArgs = ["--showuse", "--showmemuse", "--showpower", "--showtemp", "--showclocks", "--showmeminfo", "vram", "--json"];
    private static readonly string[] AmdSmiArgs = ["metric", "--json"];

    private readonly string _path;
    private readonly TimeSpan _timeout;

    private AmdSmiTelemetry(Tool tool, string path, TimeSpan timeout)
    {
        Source = tool;
        _path = path;
        _timeout = timeout;
    }

    /// <summary>The tool this sampler runs.</summary>
    public Tool Source { get; }

    /// <summary>Find a tool that answers with at least one device, or null with the reason in <paramref name="note"/>.
    /// <paramref name="timeout"/> bounds each run (default 10 s).</summary>
    public static AmdSmiTelemetry? TryOpen(out string note, TimeSpan? timeout = null)
    {
        TimeSpan limit = timeout ?? TimeSpan.FromSeconds(10);
        var why = new List<string>();
        foreach ((Tool tool, string exe) in new[] { (Tool.AmdSmi, "amd-smi"), (Tool.RocmSmi, "rocm-smi") })
        {
            string? path = Locate(exe);
            if (path is null) { why.Add($"{exe} not found"); continue; }
            var t = new AmdSmiTelemetry(tool, path, limit);
            IReadOnlyList<DeviceTelemetry> first = t.Sample(out string sampleNote);
            if (first.Count == 0) { why.Add($"{exe}: {sampleNote}"); continue; }
            note = $"{exe} ({path}), {first.Count} device(s)";
            return t;
        }
        note = "no AMD SMI tool answered (" + string.Join("; ", why) + ")";
        return null;
    }

    /// <summary>One reading of every device the tool reports (empty with the reason when the run failed).</summary>
    public IReadOnlyList<DeviceTelemetry> Sample(out string note)
    {
        string? json = Run(_path, Source == Tool.AmdSmi ? AmdSmiArgs : RocmSmiArgs, _timeout, out note);
        if (json is null) return [];
        try
        {
            IReadOnlyList<DeviceTelemetry> r = Source == Tool.AmdSmi ? ParseAmdSmiJson(json, DateTimeOffset.UtcNow) : ParseRocmSmiJson(json, DateTimeOffset.UtcNow);
            note = r.Count == 0 ? "the JSON named no device" : "ok";
            return r;
        }
        catch (JsonException ex)
        {
            note = $"unreadable JSON ({ex.Message})";
            return [];
        }
    }

    /// <summary>
    /// Read <c>amd-smi metric --json</c>. Every object with a numeric <c>"gpu"</c> member is one device (the top level may
    /// be an array of them or wrap them, e.g. <c>{"gpu_data": [...]}</c>). Values may be numbers, numeric strings
    /// (<c>"139 W"</c>) or <c>{"value": .., "unit": ..}</c> objects; "N/A" reads as absent. Fields: <c>usage.gfx_activity</c>,
    /// <c>usage.umc_activity</c>, <c>power.socket_power</c> (or current / average socket power), <c>temperature.hotspot</c>
    /// (else edge), <c>clock.gfx_0.clk</c>, <c>clock.mem_0.clk</c>, <c>mem_usage.used_vram</c> / <c>total_vram</c> (MB
    /// unless the unit says otherwise).
    /// </summary>
    public static IReadOnlyList<DeviceTelemetry> ParseAmdSmiJson(string json, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(json);
        using JsonDocument doc = JsonDocument.Parse(json);
        var devices = new List<DeviceTelemetry>();
        foreach (JsonElement gpu in GpuObjects(doc.RootElement))
        {
            int id = (int)(Number(gpu.GetProperty("gpu")) ?? 0);
            JsonElement? usage = Member(gpu, "usage"), power = Member(gpu, "power"), temp = Member(gpu, "temperature"),
                clock = Member(gpu, "clock"), mem = Member(gpu, "mem_usage");
            double? watts = First(power, "socket_power", "current_socket_power", "average_socket_power");
            double? celsius = First(temp, "hotspot", "edge");
            double? sclk = clock is JsonElement c && Member(c, "gfx_0") is JsonElement g0 ? First(g0, "clk") : null;
            double? mclk = clock is JsonElement c2 && Member(c2, "mem_0") is JsonElement m0 ? First(m0, "clk") : null;
            ulong? used = Bytes(mem, "used_vram"), total = Bytes(mem, "total_vram");
            devices.Add(new DeviceTelemetry(
                string.Create(CultureInfo.InvariantCulture, $"gpu{id}"), at,
                U(First(usage, "gfx_activity")), U(First(usage, "umc_activity")), U(sclk), U(mclk),
                watts, U(celsius), used, total));
        }
        return devices;
    }

    /// <summary>
    /// Read <c>rocm-smi --showuse --showmemuse --showpower --showtemp --showclocks --showmeminfo vram --json</c>: one
    /// <c>"cardN"</c> object per device whose values are strings. Keys are matched by their stable parts: <c>GPU use (%)</c>,
    /// <c>GPU Memory Allocated (VRAM%)</c> (or <c>GPU memory use (%)</c>), a <c>... Power (W)</c> key, the junction
    /// temperature (else edge), <c>sclk clock speed:</c> / <c>mclk clock speed:</c> (<c>"(1700Mhz)"</c>) and
    /// <c>VRAM Total Used Memory (B)</c> / <c>VRAM Total Memory (B)</c>.
    /// </summary>
    public static IReadOnlyList<DeviceTelemetry> ParseRocmSmiJson(string json, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(json);
        using JsonDocument doc = JsonDocument.Parse(json);
        var devices = new List<DeviceTelemetry>();
        if (doc.RootElement.ValueKind != JsonValueKind.Object) return devices;
        foreach (JsonProperty card in doc.RootElement.EnumerateObject())
        {
            if (!card.Name.StartsWith("card", StringComparison.OrdinalIgnoreCase) || card.Value.ValueKind != JsonValueKind.Object) continue;
            double? util = null, memUtil = null, watts = null, junction = null, edge = null, sclk = null, mclk = null, used = null, total = null;
            foreach (JsonProperty p in card.Value.EnumerateObject())
            {
                string k = p.Name;
                double? v = Number(p.Value);
                if (k.Contains("GPU use (%)", StringComparison.OrdinalIgnoreCase)) util ??= v;
                else if (k.Contains("VRAM%", StringComparison.OrdinalIgnoreCase) || k.Contains("GPU memory use (%)", StringComparison.OrdinalIgnoreCase)) memUtil ??= v;
                else if (k.Contains("Power (W)", StringComparison.OrdinalIgnoreCase)) watts ??= v;
                else if (k.Contains("Temperature", StringComparison.OrdinalIgnoreCase) && k.Contains("junction", StringComparison.OrdinalIgnoreCase)) junction ??= v;
                else if (k.Contains("Temperature", StringComparison.OrdinalIgnoreCase) && k.Contains("edge", StringComparison.OrdinalIgnoreCase)) edge ??= v;
                else if (k.StartsWith("sclk", StringComparison.OrdinalIgnoreCase)) sclk ??= v;
                else if (k.StartsWith("mclk", StringComparison.OrdinalIgnoreCase)) mclk ??= v;
                else if (k.Contains("VRAM Total Used Memory", StringComparison.OrdinalIgnoreCase)) used ??= v;
                else if (k.Contains("VRAM Total Memory", StringComparison.OrdinalIgnoreCase)) total ??= v;
            }
            devices.Add(new DeviceTelemetry(card.Name, at, U(util), U(memUtil), U(sclk), U(mclk), watts, U(junction ?? edge),
                used is double ub && ub >= 0 ? (ulong)ub : null, total is double tb && tb >= 0 ? (ulong)tb : null));
        }
        return devices;
    }

    private static IEnumerable<JsonElement> GpuObjects(JsonElement e)
    {
        if (e.ValueKind == JsonValueKind.Object)
        {
            if (e.TryGetProperty("gpu", out JsonElement id) && Number(id) is not null) { yield return e; yield break; }
            foreach (JsonProperty p in e.EnumerateObject())
                foreach (JsonElement g in GpuObjects(p.Value)) yield return g;
        }
        else if (e.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in e.EnumerateArray())
                foreach (JsonElement g in GpuObjects(item)) yield return g;
        }
    }

    private static JsonElement? Member(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out JsonElement v) ? v : null;

    private static double? First(JsonElement? e, params string[] names)
    {
        if (e is not JsonElement o) return null;
        foreach (string n in names)
            if (Member(o, n) is JsonElement v && Number(v) is double d) return d;
        return null;
    }

    private static ulong? Bytes(JsonElement? e, string name)
    {
        if (e is not JsonElement o || Member(o, name) is not JsonElement v || Number(v) is not double d || d < 0) return null;
        string unit = Unit(v)?.Trim().ToUpperInvariant() ?? "MB";
        double scale = unit switch
        {
            "B" => 1,
            "KB" or "KIB" => 1024,
            "GB" or "GIB" => 1073741824,
            _ => 1048576,   // MB / MiB, amd-smi's unit
        };
        return (ulong)(d * scale);
    }

    private static string? Unit(JsonElement v)
    {
        if (v.ValueKind == JsonValueKind.Object && v.TryGetProperty("unit", out JsonElement u) && u.ValueKind == JsonValueKind.String) return u.GetString();
        if (v.ValueKind == JsonValueKind.String)
        {
            string s = v.GetString() ?? "";
            int i = 0;
            while (i < s.Length && (char.IsAsciiDigit(s[i]) || s[i] is '.' or '-' or ' ')) i++;
            return i < s.Length ? s[i..] : null;
        }
        return null;
    }

    /// <summary>A number from a JSON number, a numeric string (the first number in it: "139 W", "(1700Mhz)") or a
    /// <c>{"value": ..}</c> object; null for "N/A" and anything else.</summary>
    internal static double? Number(JsonElement v)
    {
        switch (v.ValueKind)
        {
            case JsonValueKind.Number:
                return v.TryGetDouble(out double d) ? d : null;
            case JsonValueKind.Object:
                return v.TryGetProperty("value", out JsonElement inner) ? Number(inner) : null;
            case JsonValueKind.String:
                string s = v.GetString() ?? "";
                int start = 0;
                while (start < s.Length && !(char.IsAsciiDigit(s[start]) || (s[start] == '-' && start + 1 < s.Length && char.IsAsciiDigit(s[start + 1])))) start++;
                if (start == s.Length) return null;
                int end = start + 1;
                while (end < s.Length && (char.IsAsciiDigit(s[end]) || s[end] == '.')) end++;
                return double.TryParse(s.AsSpan(start, end - start), NumberStyles.Float, CultureInfo.InvariantCulture, out double x) ? x : null;
            default:
                return null;
        }
    }

    private static uint? U(double? v) => v is double d && d >= 0 && d <= uint.MaxValue ? (uint)Math.Round(d) : null;

    private static string? Locate(string exe)
    {
        string rocm = Environment.GetEnvironmentVariable("ROCM_PATH") ?? "/opt/rocm";
        var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).ToList();
        dirs.Add(Path.Combine(rocm, "bin"));
        foreach (string d in dirs)
        {
            try
            {
                string p = Path.Combine(d, exe);
                if (File.Exists(p)) return p;
                if (OperatingSystem.IsWindows() && File.Exists(p + ".exe")) return p + ".exe";
            }
            catch (ArgumentException) { /* a malformed PATH entry */ }
        }
        return null;
    }

    private static string? Run(string path, string[] args, TimeSpan timeout, out string note)
    {
        try
        {
            var psi = new ProcessStartInfo(path) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            foreach (string a in args) psi.ArgumentList.Add(a);
            using Process? p = Process.Start(psi);
            if (p is null) { note = "the process did not start"; return null; }
            Task<string> stdout = p.StandardOutput.ReadToEndAsync();
            Task<string> stderr = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeout))
            {
                try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { /* already gone */ }
                note = string.Create(CultureInfo.InvariantCulture, $"no answer within {timeout.TotalSeconds:0.#} s");
                return null;
            }
            string output = stdout.GetAwaiter().GetResult();
            if (p.ExitCode != 0)
            {
                string err = stderr.GetAwaiter().GetResult().Trim();
                note = string.Create(CultureInfo.InvariantCulture, $"exit code {p.ExitCode}{(err.Length > 0 ? ": " + err : "")}");
                return null;
            }
            // Some releases print a warning line before the JSON; start at the first bracket.
            int at = output.IndexOfAny(['{', '[']);
            note = "ok";
            return at < 0 ? null : output[at..];
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            note = $"{ex.GetType().Name}: {ex.Message}";
            return null;
        }
    }
}
