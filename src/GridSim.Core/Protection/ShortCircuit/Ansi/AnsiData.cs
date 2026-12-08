using System;
using System.Collections.Generic;
using System.Text.Json;

namespace GridSim.Core.Protection.ShortCircuit.Ansi;

/// <summary>One fault source's ANSI data: its X/R, whether its current is "local" (generation close enough that its AC component decays) and
/// the reactance multipliers of the first-cycle and interrupting networks. Nothing here is defaulted. The multipliers are the owner's: the
/// table of values per machine type comes from IEEE C37.010 / C37.5 (AWAITING STANDARD TEXT). A null interrupting multiplier makes the
/// interrupting duty OUT OF SCOPE.</summary>
public sealed record AnsiSourceData(
    int Bus, string? Name, string Class, double XOverR, bool Local, double FirstCycleMultiplier, double? InterruptingMultiplier);

/// <summary>A motor to be added: its subtransient reactance on its own base, plus the source data.</summary>
public sealed record AnsiMotorData(string Name, double RatedMva, double XdppPu, AnsiSourceData Source);

/// <summary>The sidecar an ANSI run reads (<c>gridsim-ansi-data/1</c>).</summary>
public sealed record AnsiData(IReadOnlyList<AnsiSourceData> Sources, IReadOnlyList<AnsiMotorData> Motors)
{
    public const string Schema = "gridsim-ansi-data/1";
    public static AnsiData Empty { get; } = new(Array.Empty<AnsiSourceData>(), Array.Empty<AnsiMotorData>());

    public static AnsiData Parse(string json)
    {
        var problems = new List<string>();
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch (JsonException ex) { throw new FormatException("ansi data is not valid JSON: " + ex.Message); }
        using (doc)
        {
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new FormatException("ansi data must be a JSON object");
            foreach (JsonProperty p in root.EnumerateObject())
                if (p.Name is not ("schema" or "sources" or "motors")) problems.Add($"unknown key '{p.Name}'");
            if (!root.TryGetProperty("schema", out JsonElement sch) || sch.ValueKind != JsonValueKind.String || sch.GetString() != Schema)
                problems.Add($"schema must be \"{Schema}\"");
            var sources = new List<AnsiSourceData>();
            if (root.TryGetProperty("sources", out JsonElement se) && se.ValueKind == JsonValueKind.Array)
            {
                int i = 0;
                foreach (JsonElement e in se.EnumerateArray()) sources.Add(Source(e, $"sources[{i++}]", problems, null));
            }
            var motors = new List<AnsiMotorData>();
            if (root.TryGetProperty("motors", out JsonElement me) && me.ValueKind == JsonValueKind.Array)
            {
                int i = 0;
                foreach (JsonElement e in me.EnumerateArray())
                {
                    string w = $"motors[{i++}]";
                    string name = Str(e, "name");
                    if (name.Length == 0) problems.Add($"{w}: name is required");
                    double mva = Num(e, "ratedMva", w, problems), xd = Num(e, "xdppPu", w, problems);
                    motors.Add(new AnsiMotorData(name, mva, xd, Source(e, w, problems, name)));
                }
            }
            // #1336: a generator's row is found by (bus, name); two rows with one key would leave the second unread (the
            // first is taken), so a duplicate key is refused. Two generators of one name stay allowed in the case itself.
            var seenKeys = new HashSet<(int, string?)>();
            for (int j = 0; j < sources.Count; j++)
                if (!seenKeys.Add((sources[j].Bus, sources[j].Name)))
                    problems.Add($"sources[{j}]: a second entry for {(sources[j].Name is null ? "the unnamed generator" : $"'{sources[j].Name}'")} at bus {sources[j].Bus}; which one applies would be a guess");
            if (problems.Count > 0) throw new FormatException("ansi data: " + string.Join("; ", problems));
            return new AnsiData(sources, motors);
        }
    }

    private static AnsiSourceData Source(JsonElement e, string w, List<string> problems, string? forcedName)
    {
        int bus = BusNumber(e, w, problems);
        string? name = forcedName ?? (Str(e, "name") is { Length: > 0 } s ? s : null);
        string cls = Str(e, "class");
        if (cls.Length == 0) problems.Add($"{w}: 'class' (a label for the machine type) is required");
        double xr = Num(e, "xOverR", w, problems);
        bool local = false;
        if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty("local", out JsonElement le) && (le.ValueKind == JsonValueKind.True || le.ValueKind == JsonValueKind.False))
            local = le.GetBoolean();
        else problems.Add($"{w}: 'local' (true or false) is required");
        double m1 = Num(e, "firstCycleMultiplier", w, problems);
        double? m2 = null;
        if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty("interruptingMultiplier", out JsonElement ie))
        {
            if (ie.ValueKind != JsonValueKind.Null) m2 = Num(e, "interruptingMultiplier", w, problems);
        }
        else problems.Add($"{w}: 'interruptingMultiplier' is required (a number, or null when the value is not known)");
        return new AnsiSourceData(bus, name, cls, xr, local, m1, m2);
    }

    private static string Str(JsonElement e, string key) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";

    /// <summary>ANA-15: a bus number must be a whole number in the int range ("bus": 2.7 was read as bus 2, and a value out of
    /// range as an unspecified int); a problem line otherwise.</summary>
    private static int BusNumber(JsonElement e, string where, List<string> problems)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("bus", out JsonElement v) || v.ValueKind != JsonValueKind.Number)
        { problems.Add($"{where}: 'bus' is required and must be a number"); return 0; }
        if (v.TryGetInt32(out int bus)) return bus;
        double d = v.GetDouble();   // a whole number written with a point (2.0) is still that bus
        if (double.IsFinite(d) && d == Math.Floor(d) && d >= int.MinValue && d <= int.MaxValue) return (int)d;
        problems.Add($"{where}: 'bus' must be a whole bus number (got {v.GetRawText()})");
        return 0;
    }

    private static double Num(JsonElement e, string key, string where, List<string> problems, bool allowAnySign = false)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(key, out JsonElement v) || v.ValueKind != JsonValueKind.Number)
        { problems.Add($"{where}: '{key}' is required and must be a number"); return double.NaN; }
        double d = v.GetDouble();
        if (!double.IsFinite(d) || (!allowAnySign && !(d > 0))) { problems.Add($"{where}: '{key}' must be finite and above 0"); return double.NaN; }
        return d;
    }
}
