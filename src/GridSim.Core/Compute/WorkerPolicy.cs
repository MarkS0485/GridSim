using System.Globalization;
using System.Text.Json;

namespace GridSim.Core.Compute;

/// <summary>One working window: days of the week (<c>Mon-Fri</c>, <c>Sat-Sun</c>, <c>Mon,Wed</c>, <c>all</c>), local
/// times <c>HH:mm</c> from and to (to may be earlier than from: the window runs past midnight, and counts as the day it
/// starts), and the share of logical cores the client may use in it.</summary>
public sealed record WorkWindow(string Days, string From, string To, int MaxCoresPct);

/// <summary>
/// A compute client's local policy, <c>gridsim-worker-policy/1</c> (technical ch. 50, phase 5). It is held on the client,
/// never sent by the server, because a limit the server could loosen is a limit nobody can promise a workstation owner.
/// </summary>
/// <param name="Name">The policy's name.</param>
/// <param name="Windows">When the client may work, and with what share of cores. Empty with <see cref="OutsideWindows"/>
/// <c>all</c> means always.</param>
/// <param name="OutsideWindows"><c>none</c> (no work outside the windows) or <c>all</c> (work outside them at 100%).</param>
/// <param name="YieldToOwner">Step aside when the owner is present.</param>
/// <param name="IdleBeforeStartSeconds">How long the machine must be free of its owner before work starts or resumes.</param>
/// <param name="YieldGraceSeconds">How long a running job may take to finish once the owner returns; then it is stopped.</param>
/// <param name="MemoryPct">No new work while the machine's memory load is above this share (1-100).</param>
/// <param name="IdlePriority">Run jobs at the operating system's idle (lowest) priority.</param>
/// <param name="OwnerOptIn">The policy is for someone's workstation: the client starts only with <c>--owner-opt-in</c>.</param>
/// <param name="DetectInput">Count keyboard or mouse input in the last ten seconds as the owner being present (Windows,
/// interactive session); the client's <c>--presence-file</c> is a second signal on every OS.</param>
public sealed record WorkerPolicy(string Name, List<WorkWindow> Windows, string OutsideWindows, bool YieldToOwner,
    int IdleBeforeStartSeconds, int YieldGraceSeconds, int MemoryPct, bool IdlePriority, bool OwnerOptIn, bool DetectInput = false)
{
    /// <summary>The schema tag.</summary>
    public const string Schema = "gridsim-worker-policy/1";

    /// <summary>Servers: work at any time, all cores, no owner to yield to.</summary>
    public static WorkerPolicy ServerAlwaysOn { get; } = new("server-always-on", [], "all", false, 0, 0, 100, false, false, false);

    /// <summary>A workstation out of hours: weekday evenings and nights at 75%, weekends at 90%, nothing in working hours,
    /// stepping aside whenever the owner is present.</summary>
    public static WorkerPolicy WorkstationNight { get; } = new("workstation-night",
        [new("Mon-Fri", "19:00", "06:30", 75), new("Sat-Sun", "00:00", "24:00", 90)], "none", true, 600, 20, 50, true, true, true);

    /// <summary>A workstation at weekends only.</summary>
    public static WorkerPolicy WorkstationWeekend { get; } = new("workstation-weekend",
        [new("Sat-Sun", "00:00", "24:00", 90)], "none", true, 600, 20, 50, true, true, true);

    /// <summary>The shipped policies by name.</summary>
    public static IReadOnlyDictionary<string, WorkerPolicy> Shipped { get; } = new Dictionary<string, WorkerPolicy>(StringComparer.Ordinal)
    {
        [ServerAlwaysOn.Name] = ServerAlwaysOn, [WorkstationNight.Name] = WorkstationNight, [WorkstationWeekend.Name] = WorkstationWeekend
    };

    /// <summary>Read a policy file strictly: every member present, known and in range.</summary>
    /// <exception cref="InvalidDataException">The file is not a valid policy, naming the member.</exception>
    public static WorkerPolicy Parse(byte[] bytes)
    {
        using JsonDocument doc = JsonDocument.Parse(bytes);
        JsonElement r = doc.RootElement;
        string[] members = ["schema", "name", "windows", "outsideWindows", "yieldToOwner", "idleBeforeStartSeconds", "yieldGraceSeconds",
            "memoryPct", "idlePriority", "ownerOptIn", "detectInput"];
        if (r.ValueKind != JsonValueKind.Object) throw new InvalidDataException("a worker policy is a JSON object.");
        foreach (JsonProperty p in r.EnumerateObject())
            if (Array.IndexOf(members, p.Name) < 0) throw new InvalidDataException($"unknown member \"{p.Name}\".");
        foreach (string m in members)
            if (!r.TryGetProperty(m, out _)) throw new InvalidDataException($"member \"{m}\" is missing.");
        if (r.GetProperty("schema").GetString() != Schema) throw new InvalidDataException($"schema must be \"{Schema}\".");
        var windows = new List<WorkWindow>();
        foreach (JsonElement w in r.GetProperty("windows").EnumerateArray())
            windows.Add(new WorkWindow(w.GetProperty("days").GetString()!, w.GetProperty("from").GetString()!, w.GetProperty("to").GetString()!,
                w.GetProperty("maxCoresPct").GetInt32()));
        var policy = new WorkerPolicy(r.GetProperty("name").GetString()!, windows, r.GetProperty("outsideWindows").GetString()!,
            r.GetProperty("yieldToOwner").GetBoolean(), r.GetProperty("idleBeforeStartSeconds").GetInt32(), r.GetProperty("yieldGraceSeconds").GetInt32(),
            r.GetProperty("memoryPct").GetInt32(), r.GetProperty("idlePriority").GetBoolean(), r.GetProperty("ownerOptIn").GetBoolean(),
            r.GetProperty("detectInput").GetBoolean());
        policy.Check();
        return policy;
    }

    /// <summary>Refuse a policy with a value out of range.</summary>
    public void Check()
    {
        if (string.IsNullOrWhiteSpace(Name)) throw new InvalidDataException("name is empty.");
        if (OutsideWindows is not ("none" or "all")) throw new InvalidDataException("outsideWindows must be none or all.");
        if (IdleBeforeStartSeconds is < 0 or > 86_400) throw new InvalidDataException("idleBeforeStartSeconds must be 0 to 86400.");
        if (YieldGraceSeconds is < 0 or > 3_600) throw new InvalidDataException("yieldGraceSeconds must be 0 to 3600.");
        if (MemoryPct is < 1 or > 100) throw new InvalidDataException("memoryPct must be 1 to 100.");
        foreach (WorkWindow w in Windows)
        {
            _ = Days(w.Days);
            _ = Minutes(w.From, allow24: false);
            _ = Minutes(w.To, allow24: true);
            if (w.MaxCoresPct is < 1 or > 100) throw new InvalidDataException("maxCoresPct must be 1 to 100.");
        }
    }

    /// <summary>The share of cores the client may use at local time <paramref name="local"/>, or 0 when it may not work.</summary>
    public int CoresPctAt(DateTime local)
    {
        int minute = local.Hour * 60 + local.Minute;
        foreach (WorkWindow w in Windows)
        {
            int from = Minutes(w.From, false), to = Minutes(w.To, true);
            HashSet<DayOfWeek> days = Days(w.Days);
            if (from < to)
            {
                if (days.Contains(local.DayOfWeek) && minute >= from && minute < to) return w.MaxCoresPct;
            }
            else
            {
                // Past midnight: the evening part on the window's own day, the morning part on the day after.
                if (days.Contains(local.DayOfWeek) && minute >= from) return w.MaxCoresPct;
                if (days.Contains(local.AddDays(-1).DayOfWeek) && minute < to) return w.MaxCoresPct;
            }
        }
        return OutsideWindows == "all" ? 100 : 0;
    }

    /// <summary>How many logical cores <paramref name="pct"/> per cent of <paramref name="total"/> allows (at least 1).</summary>
    public static int Cores(int pct, int total) => Math.Max(1, (int)Math.Floor(total * pct / 100.0));

    private static readonly string[] DayNames = ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"];

    private static HashSet<DayOfWeek> Days(string text)
    {
        var set = new HashSet<DayOfWeek>();
        if (text == "all") { foreach (DayOfWeek d in Enum.GetValues<DayOfWeek>()) set.Add(d); return set; }
        foreach (string part in text.Split(',', StringSplitOptions.TrimEntries))
        {
            int dash = part.IndexOf('-');
            int a = Array.IndexOf(DayNames, dash > 0 ? part[..dash] : part), b = dash > 0 ? Array.IndexOf(DayNames, part[(dash + 1)..]) : a;
            if (a < 0 || b < 0) throw new InvalidDataException($"days '{text}' is not a day list (Mon-Fri, Sat-Sun, Mon,Wed or all).");
            for (int d = a; ; d = (d + 1) % 7) { set.Add((DayOfWeek)d); if (d == b) break; }
        }
        return set;
    }

    private static int Minutes(string hhmm, bool allow24)
    {
        if (allow24 && hhmm == "24:00") return 1440;
        if (hhmm.Length == 5 && hhmm[2] == ':' && int.TryParse(hhmm[..2], NumberStyles.None, CultureInfo.InvariantCulture, out int h)
            && int.TryParse(hhmm[3..], NumberStyles.None, CultureInfo.InvariantCulture, out int m) && h < 24 && m < 60)
            return h * 60 + m;
        throw new InvalidDataException($"'{hhmm}' is not a time HH:mm.");
    }
}
