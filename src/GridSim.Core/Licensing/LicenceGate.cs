using System.IO;
using System.Security.Cryptography;

namespace GridSim.Core.Licensing;

/// <summary>The outcome of a licence check against one network model.</summary>
/// <param name="Allowed">True when the model may be loaded/solved under the active entitlement.</param>
/// <param name="Message">On denial, the user-facing reason (tier, limit, contact); empty when allowed.</param>
public readonly record struct GateResult(bool Allowed, string Message)
{
    public static GateResult Ok() => new(true, string.Empty);

    public static GateResult Deny(string message) => new(false, message);
}

/// <summary>
/// The single entry point every front-end (CLI, Web, WPF) shares for licence enforcement. It resolves
/// the active <see cref="Entitlement"/> once, offline, and answers "may this model be used?" against
/// the bus-count metric (the only licensed quantity, LICENSE.md §2).
///
/// Resolution precedence: an explicit token → the <c>GRIDSIM_LICENCE</c> environment variable → the
/// installed <c>%LOCALAPPDATA%\GridSim\licence.gridsim</c> file → the free Personal default. A key is
/// installed there by <c>gridsim --importLicence &lt;file.gridsim&gt;</c>. This mirrors the established
/// <c>--root ?? GDA_ROOT</c> flag-then-env pattern and the <c>%LOCALAPPDATA%\GridSim\</c> file convention
/// (<c>AppSettings</c>). All reads are best-effort: a missing or unreadable key never stops the software
/// starting - it runs at the free tier.
///
/// F27 (Ruling R1, 2026-10-04): a key is bound to the GridSim major version it was issued for (LICENSE.md section 1
/// sells a licence per major version; <see cref="Entitlement.MajorVersion"/>). A key for 1.x is accepted by every 1.x
/// build and refused by any other major version (2.x, and an older line too), exactly like any other rejected key:
/// resolution falls back to the free tier and <see cref="SourceNote"/> says why, naming both versions; installing such
/// a key fails with the same message. Legacy keys with no major version read as 1.x, so they keep working on 1.x.
/// </summary>
public sealed class LicenceGate
{
    /// <summary>Licensing contact, per LICENSE.md.</summary>
    public const string ContactEmail = "mark@gridsimdigitaltwin.co.uk";

    /// <summary>The GridSim licence-file extension. A <c>.gridsim</c> file holds one <c>GSK1 …</c> key.</summary>
    public const string FileExtension = ".gridsim";

    /// <summary>The environment variable that can carry a licence key for a single run.</summary>
    public const string EnvVar = "GRIDSIM_LICENCE";

    /// <summary>
    /// GR-883 (November 2026): the environment variable that names the licence FILE to use instead of the per-user one
    /// (<see cref="DefaultLicenceFilePath"/>). When set to a non-blank value it is the file read at start-up and the file
    /// <c>--importLicence</c> and <c>gridsim licence import</c> write (a relative value is taken from the working
    /// folder). A run can then be isolated from the licence installed on the machine: the test suite points every CLI
    /// child process at a file in its own temporary folder, so a result never depends on whether the machine running
    /// the tests holds a licence. Unset or blank: the per-user file, as before.
    /// </summary>
    public const string FileEnvVar = "GRIDSIM_LICENCE_FILE";

    /// <summary>The active, verified entitlement (or <see cref="Entitlement.FreeDefault"/>).</summary>
    public Entitlement Entitlement { get; }

    /// <summary>
    /// Non-null when a key was found but rejected (bad signature, wrong build, malformed) and we fell
    /// back to the free tier. Surfaced in <see cref="Describe"/> so a mistyped key is visible, not silent.
    /// </summary>
    public string? SourceNote { get; }

    /// <summary>The major version this gate enforces: the running build's (<see cref="BuildInfo.MajorVersion"/>), or a
    /// test's stand-in for another line.</summary>
    private readonly int _buildMajor;

    public LicenceGate(Entitlement entitlement, string? sourceNote = null)
        : this(entitlement, sourceNote, BuildInfo.MajorVersion)
    {
    }

    /// <summary>Test seam: a gate that behaves as a build of major version <paramref name="buildMajor"/> would.</summary>
    internal LicenceGate(Entitlement entitlement, string? sourceNote, int buildMajor)
        : this(entitlement, sourceNote, buildMajor, LicenceClock.SourceDate ?? DateOnly.MinValue)
    {
    }

    /// <summary>
    /// R5 (#421): test seam and resolution core: a gate whose "today" is never earlier than <paramref name="floor"/>.
    /// </summary>
    internal LicenceGate(Entitlement entitlement, string? sourceNote, int buildMajor, DateOnly floor)
    {
        ArgumentNullException.ThrowIfNull(entitlement);
        Entitlement = entitlement;
        SourceNote = sourceNote;
        _buildMajor = buildMajor;
        TrustedFloor = floor;
    }

    /// <summary>
    /// R5 (#421): the latest date known, offline, to have passed already: the build's source date
    /// (<see cref="LicenceClock.SourceDate"/>) and, for a resolved gate, the high-water mark of this installation
    /// (<see cref="LicenceClock"/>). <see cref="DateOnly.MinValue"/> when there is none.
    /// </summary>
    public DateOnly TrustedFloor { get; }

    /// <summary>R5 (#421): the date the start and expiry checks use: the clock's UTC date, or
    /// <see cref="TrustedFloor"/> when the clock is behind it.</summary>
    public DateOnly Today => LicenceClock.Later(DateOnly.FromDateTime(DateTime.UtcNow), TrustedFloor);

    /// <summary>R5 (#421): the key has expired on <see cref="Today"/>.</summary>
    public bool IsExpired => Entitlement.IsExpiredOn(Today);

    /// <summary>R5 (#421): the key does not start until after <see cref="Today"/>.</summary>
    public bool IsNotYetValid => Entitlement.IsNotYetValidOn(Today);

    /// <summary>R5 (#421): the sentence added to an expiry refusal when the clock is behind the date used.</summary>
    private string ClockNote()
    {
        DateOnly clock = DateOnly.FromDateTime(DateTime.UtcNow);
        return TrustedFloor > clock
            ? FormattableString.Invariant($" This computer's clock ({clock:yyyy-MM-dd}) is behind the latest date this installation has seen ({TrustedFloor:yyyy-MM-dd}), so that date is used.")
            : string.Empty;
    }

    /// <summary>The major version of the running build, which every licence key must have been issued for (F27).</summary>
    public static int BuildMajorVersion => BuildInfo.MajorVersion;

    /// <summary>
    /// F27: does a verified key's major version fit a build of major version <paramref name="buildMajor"/>? True when
    /// they are equal. Otherwise false, with a user-facing <paramref name="reason"/> naming the key's line, the build and
    /// the licence rule, for example: "this key was issued for GridSim 1.x and this build is major version 2 ...".
    /// </summary>
    public static bool FitsMajorVersion(Entitlement entitlement, int buildMajor, out string reason)
    {
        ArgumentNullException.ThrowIfNull(entitlement);
        if (entitlement.MajorVersion == buildMajor) { reason = string.Empty; return true; }
        reason = $"this key was issued for GridSim {entitlement.MajorVersion}.x and this build is major version {buildMajor} " +
                 $"(GridSim {buildMajor}.x); a licence covers every release of the major version it was issued for " +
                 $"(LICENSE.md section 1), so GridSim {buildMajor}.x needs a {buildMajor}.x key: {ContactEmail}";
        return false;
    }

    /// <summary>
    /// The licence file this process reads and installs to: the file named by <see cref="FileEnvVar"/> when that is set
    /// to a non-blank value (GR-883, as a full path), otherwise <see cref="DefaultLicenceFilePath"/>.
    /// </summary>
    public static string LicenceFilePath => LicenceFilePathFor(Environment.GetEnvironmentVariable(FileEnvVar));

    /// <summary>The per-user licence file: <c>%LOCALAPPDATA%\GridSim\licence.gridsim</c> (the platform's local
    /// application-data folder on Linux and macOS).</summary>
    public static string DefaultLicenceFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GridSim", "licence" + FileExtension);

    /// <summary>
    /// GR-883: the licence file for a given value of <see cref="FileEnvVar"/>: the value as a full path (surrounding
    /// white space removed) when it is non-blank, otherwise <see cref="DefaultLicenceFilePath"/>. Split out so the rule is
    /// tested without changing the test process's own environment.
    /// </summary>
    internal static string LicenceFilePathFor(string? fileEnvValue)
        => string.IsNullOrWhiteSpace(fileEnvValue) ? DefaultLicenceFilePath : Path.GetFullPath(fileEnvValue.Trim());

    /// <summary>Resolve the active entitlement using the standard precedence and the embedded public key.</summary>
    public static LicenceGate Resolve(string? explicitToken = null)
    {
        using ECDsa? verifier = LicenceKey.CreateEmbeddedVerifier();
        return Resolve(
            explicitToken,
            Environment.GetEnvironmentVariable(EnvVar),
            ReadLicenceFileToken(),
            verifier,
            BuildInfo.MajorVersion,
            MarkFilePath());
    }

    /// <summary>R5 (#421): the high-water-mark file beside the licence file, or null when the licence path cannot be
    /// formed (a malformed GRIDSIM_LICENCE_FILE, which already reads as no licence).</summary>
    private static string? MarkFilePath()
    {
        try { return LicenceClock.MarkFilePathFor(LicenceFilePath); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException) { return null; }
    }

    /// <summary>
    /// R5 (#421): resolution with the installation's high-water mark at <paramref name="markPath"/> (null: none). The
    /// gate's floor is the later of the build's source date and the mark; when a key (not the free default) is in use,
    /// the mark is then moved forward to the clock's date (never back; best effort). Nothing is fetched from anywhere.
    /// </summary>
    internal static LicenceGate Resolve(string? explicitToken, string? envToken, string? fileToken, ECDsa? verifier, int buildMajor, string? markPath)
    {
        LicenceGate g = Resolve(explicitToken, envToken, fileToken, verifier, buildMajor);
        DateOnly floor = LicenceClock.Later(LicenceClock.SourceDate ?? DateOnly.MinValue, markPath is null ? null : LicenceClock.ReadMark(markPath));
        if (markPath is not null && !ReferenceEquals(g.Entitlement, Entitlement.FreeDefault))
            LicenceClock.AdvanceMark(markPath, DateOnly.FromDateTime(DateTime.UtcNow));
        return new LicenceGate(g.Entitlement, g.SourceNote, buildMajor, floor);
    }

    /// <summary>
    /// Resolution core with every input injected - used by the public <see cref="Resolve(string?)"/> and by
    /// tests (which supply their own verifier and controlled sources). The first non-empty source wins:
    /// if it verifies we use it; if it is present but rejected we note the reason and fall back to free
    /// rather than silently ignoring a key the user clearly intended to use.
    /// </summary>
    internal static LicenceGate Resolve(string? explicitToken, string? envToken, string? fileToken, ECDsa? verifier)
        => Resolve(explicitToken, envToken, fileToken, verifier, BuildInfo.MajorVersion);

    /// <summary>
    /// The resolution core with the build's major version injected too (F27), so tests can show a 1.x key refused by a
    /// 2.x build. A verified key for another major version is treated like any rejected key: free tier, reason noted.
    /// </summary>
    internal static LicenceGate Resolve(string? explicitToken, string? envToken, string? fileToken, ECDsa? verifier, int buildMajor)
    {
        foreach ((string? token, string source) in new[]
                 {
                     (explicitToken, "explicit key"),
                     (envToken, EnvVar),
                     (fileToken, "licence" + FileExtension),
                 })
        {
            if (string.IsNullOrWhiteSpace(token)) continue;
            if (verifier is null)
                return new LicenceGate(Entitlement.FreeDefault, "no public key embedded in this build; running at the free tier", buildMajor);
            if (!LicenceKey.TryParse(token, verifier, out Entitlement ent, out string reason))
                return new LicenceGate(Entitlement.FreeDefault, $"licence key from {source} rejected: {reason}", buildMajor);
            // F27: a genuine key for another major version is still refused (and, like any rejected key, the next
            // source is not tried: the key the user clearly meant to use is named, not silently skipped).
            if (!FitsMajorVersion(ent, buildMajor, out string majorReason))
                return new LicenceGate(Entitlement.FreeDefault, $"licence key from {source} rejected: {majorReason}", buildMajor);
            return new LicenceGate(ent, null, buildMajor);
        }
        return new LicenceGate(Entitlement.FreeDefault, null, buildMajor);
    }

    /// <summary>#66: the bus cap a valid key applies: its own, but never below the free tier's.</summary>
    internal static int EffectiveBusLimit(Entitlement e) => Math.Max(e.BusLimit, Entitlement.FreeDefault.BusLimit);

    /// <summary>
    /// May a model of <paramref name="busCount"/> buses be used? Bundled networks (the shipped IEEE/CIGRE
    /// test cases and the synthetic GB network, LICENSE.md §1) are always allowed and never count. For a
    /// user model: a model above the tier's bus cap is denied. An EXPIRED paid licence falls back to the free
    /// Personal tier (R274 / Q7, Mark 2026-10-02: "always default back to a free tier"): a lapsed customer is never
    /// worse off than an unlicensed user, so a model within the free cap is allowed, and one above it is denied with
    /// a message naming the expiry and the free cap.
    /// </summary>
    public GateResult Check(int busCount, bool bundled)
    {
        if (bundled) return GateResult.Ok();

        // F27, belt and braces: Resolve never hands out a key for another major version, but a gate built directly
        // from such an entitlement must not honour it either. It gets the free tier's rules, like an expired key.
        // (The free default itself is never version-bound.)
        if (!ReferenceEquals(Entitlement, Entitlement.FreeDefault) && !FitsMajorVersion(Entitlement, _buildMajor, out string majorReason))
        {
            Entitlement free = Entitlement.FreeDefault;
            if (busCount > free.BusLimit)
                return GateResult.Deny(
                    $"Your {Entitlement.Tier.DisplayName()} licence does not apply: {majorReason}. The free {free.Tier.DisplayName()} " +
                    FormattableString.Invariant($"tier applies meanwhile: this network has {busCount:N0} buses and the free tier allows {free.BusLimit:N0}."));
            return GateResult.Ok();
        }

        // D-DOC-086 (October 2026): a key dated in the future does not apply yet. Its issue date was never checked, so
        // it applied at once; now it gets the free tier's rules until that day, exactly as an expired key does.
        if (IsNotYetValid)
        {
            Entitlement free = Entitlement.FreeDefault;
            if (busCount > free.BusLimit)
                return GateResult.Deny(
                    FormattableString.Invariant($"Your {Entitlement.Tier.DisplayName()} licence starts on {Entitlement.Issued:yyyy-MM-dd} (UTC) and does not ") +
                    FormattableString.Invariant($"apply before then, so the free {free.Tier.DisplayName()} tier applies: this network has {busCount:N0} buses ") +
                    FormattableString.Invariant($"and the free tier allows {free.BusLimit:N0}. Check the computer's date, or ask: {ContactEmail}"));
            return GateResult.Ok();
        }

        if (IsExpired)
        {
            // The free tier's own rules, exactly as an unlicensed install gets them (Entitlement.FreeDefault).
            Entitlement free = Entitlement.FreeDefault;
            if (busCount > free.BusLimit)
                return GateResult.Deny(
                    FormattableString.Invariant($"Your {Entitlement.Tier.DisplayName()} licence expired on {Entitlement.Expires:yyyy-MM-dd}, so the ") +
                    FormattableString.Invariant($"free {free.Tier.DisplayName()} tier applies: this network has {busCount:N0} buses and the free tier ") +
                    FormattableString.Invariant($"allows {free.BusLimit:N0}. Licences are free at present: to renew or ask about a new term, contact {ContactEmail}") + ClockNote());
            return GateResult.Ok();
        }

        // #66 corerest-003 (owner's ruling 2026-11-30): no key is issued below the free cap, and a key never denies what the
        // free tier allows: the cap is the larger of the key's and the free tier's (a key capped at 1 to 1,499 buses denied
        // models an unlicensed install runs, and was worse off than its own expired state).
        int keyCap = EffectiveBusLimit(Entitlement);
        if (!Entitlement.IsUnlimited && busCount > keyCap)
            return GateResult.Deny(
                FormattableString.Invariant($"This network has {busCount:N0} buses; your {Entitlement.Tier.DisplayName()} licence allows ") +
                FormattableString.Invariant($"{keyCap:N0}. A larger licence removes the limit. Licences are free at present: ask {ContactEmail}"));

        return GateResult.Ok();
    }

    /// <summary>Check a model and throw <see cref="LicenceException"/> on denial - for callers that hard-block.</summary>
    public void Enforce(int busCount, bool bundled)
    {
        GateResult r = Check(busCount, bundled);
        if (!r.Allowed) throw new LicenceException(r.Message);
    }

    /// <summary>N215: the ASCII field separator of the <see cref="Describe"/> status line (and the web footer).</summary>
    public const string Sep = " | ";

    /// <summary>
    /// GR-248: true when the free tier's rules apply although a key is installed: the key has expired, is dated in the
    /// future, or is for another major version (the same rule <see cref="Describe"/> uses for its limit). Every front
    /// end that shows the limit reads it from here, so a footer can never print the key's own limit while the free cap
    /// is enforced.
    /// </summary>
    public bool FreeRulesApply
    {
        get
        {
            Entitlement e = Entitlement;
            bool foreignMajor = !ReferenceEquals(e, Entitlement.FreeDefault) && !FitsMajorVersion(e, _buildMajor, out _);
            return foreignMajor || IsExpired || IsNotYetValid;
        }
    }

    /// <summary>One-line status for CLI <c>licence status</c> and the Web/WPF footers.</summary>
    public string Describe()
    {
        Entitlement e = Entitlement;
        string who = !string.IsNullOrEmpty(e.Org) ? e.Org
                   : !string.IsNullOrEmpty(e.Email) ? e.Email
                   : "unregistered";
        // D-DOC-152 (October 2026): the bus limit shown is the one Check actually applies. An expired key, a key dated in
        // the future (D-DOC-086) and a key for another major version (F27) all get the free tier's rules, but the line
        // used to print the key's own limit ("unlimited buses") next to EXPIRED. It now prints the free cap and says why.
        bool freeRulesApply = FreeRulesApply;
        // SEC-03: every number and date in the invariant culture (a Thai or Saudi calendar printed the wrong year, and some
        // cultures group digits with a non-ASCII space).
        string limit = freeRulesApply
            ? FormattableString.Invariant($"{Entitlement.FreeDefault.BusLimit:N0} buses (the free tier applies)")
            : e.IsUnlimited ? "unlimited buses" : FormattableString.Invariant($"{EffectiveBusLimit(e):N0} buses");
        string expiry = IsNotYetValid ? FormattableString.Invariant($"NOT YET VALID (starts {e.Issued:yyyy-MM-dd})")
                      : e.Expires == DateOnly.MaxValue ? "no expiry"
                      : IsExpired ? FormattableString.Invariant($"EXPIRED {e.Expires:yyyy-MM-dd}") + (TrustedFloor > DateOnly.FromDateTime(DateTime.UtcNow) ? FormattableString.Invariant($" (clock behind {TrustedFloor:yyyy-MM-dd}, the latest date seen)") : string.Empty)
                      : FormattableString.Invariant($"expires {e.Expires:yyyy-MM-dd}");
        // N215 (October 2026): the fields are separated by an ASCII " | " (Sep). They used to be separated by the non-ASCII
        // middle dot U+00B7, which a legacy console code page prints as "?" or mojibake; the fields and their order are
        // unchanged.
        string id = e.LicenceId is "free" or "" ? string.Empty : $"{Sep}id {e.LicenceId}";
        // F27: a key's line ("for GridSim 1.x"); the free default is not bound to one.
        string line = ReferenceEquals(e, Entitlement.FreeDefault) ? string.Empty : $"{Sep}for GridSim {e.MajorVersion}.x";
        string note = SourceNote is null ? string.Empty : $"  ({SourceNote})";
        return $"{e.Tier.DisplayName()}{Sep}{who}{Sep}{limit}{Sep}{expiry}{line}{id}{note}";
    }

    /// <summary>
    /// Validate a token against the embedded key and write it to <see cref="LicenceFilePath"/>. Throws
    /// <see cref="LicenceException"/> if the key is rejected or no public key is embedded. Returns the
    /// verified entitlement.
    /// </summary>
    public static Entitlement Install(string token) => Install(token, LicenceFilePath);

    /// <summary>
    /// <see cref="Install(string)"/> to an explicit licence file, so a test exercises the refusal paths against a temp
    /// file instead of the user's real installed licence (a regression that wrote before verifying would otherwise
    /// overwrite it). The key is verified completely before anything is written.
    /// </summary>
    public static Entitlement Install(string token, string targetPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);
        using ECDsa? verifier = LicenceKey.CreateEmbeddedVerifier()
            ?? throw new LicenceException("This build has no embedded public key, so it cannot validate a licence.");
        string bare = ExtractToken(token);
        if (!LicenceKey.TryParse(bare, verifier, out Entitlement ent, out string reason))
            throw new LicenceException($"Licence key rejected: {reason}");
        // F27: never install a key this build would then refuse at every start.
        if (!FitsMajorVersion(ent, BuildInfo.MajorVersion, out string majorReason))
            throw new LicenceException($"Licence key rejected: {majorReason}");

        WriteLicenceFile(targetPath, bare);
        return ent;
    }

    /// <summary>
    /// Write a verified key to the licence file at <paramref name="targetPath"/>, creating its folder. A file that cannot be
    /// written (a read-only folder, such as the /licence mount of a container) is refused by name with a
    /// <see cref="LicenceException"/>, like a rejected key, instead of ending the program with an unhandled I/O error.
    /// </summary>
    internal static void WriteLicenceFile(string targetPath, string bareToken)
    {
        string path = Path.GetFullPath(targetPath);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, bareToken + Environment.NewLine);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new LicenceException($"Could not write the licence file '{path}': {ex.Message}");
        }
    }

    /// <summary>
    /// Import a licence from a <c>.gridsim</c> file: read it, validate, and install it to
    /// <see cref="LicenceFilePath"/>. This is what <c>gridsim --importLicence &lt;file&gt;</c> runs. Throws
    /// <see cref="LicenceException"/> if the file cannot be read or the key is rejected.
    /// </summary>
    public static Entitlement ImportFromFile(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        string content;
        try { content = File.ReadAllText(filePath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw new LicenceException($"Could not read licence file '{filePath}': {ex.Message}");
        }
        return Install(content);
    }

    /// <summary>
    /// The key held in the licence file at <paramref name="path"/>, or null when there is no file to read: the path does
    /// not exist, names a folder, or cannot be read. Null means "no licence installed", so a GRIDSIM_LICENCE_FILE that
    /// names a missing file (a container with nothing mounted at /licence) runs at the free tier and never stops the
    /// program starting. A file that exists but holds a bad key returns that key, which resolution then rejects by name.
    /// </summary>
    internal static string? ReadFileToken(string path)
    {
        // SEC-13: the start-up contract ("a missing or unreadable key never stops the software starting") holds for every
        // failure: any file-system refusal is "no licence installed", and at most MaxLicenceFileBytes are read, so a
        // GRIDSIM_LICENCE_FILE naming /dev/zero or a huge file is not read until memory runs out on every command.
        try
        {
            if (!File.Exists(path)) return null;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var buffer = new byte[MaxLicenceFileBytes + 1];
            int total = 0, n;
            while (total < buffer.Length && (n = fs.Read(buffer, total, buffer.Length - total)) > 0) total += n;
            if (total > MaxLicenceFileBytes) return null;
            return ExtractToken(new System.Text.UTF8Encoding(false).GetString(buffer, 0, total).TrimStart('\uFEFF'));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException
                                   or System.Security.SecurityException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>SEC-13: a licence file is a key and a few comment lines; anything longer is not read.</summary>
    internal const int MaxLicenceFileBytes = 64 * 1024;

    /// <summary>SEC-13: the licence file's token, with a malformed or over-long GRIDSIM_LICENCE_FILE (which
    /// <see cref="Path.GetFullPath(string)"/> refuses) read as no licence installed instead of stopping start-up.</summary>
    private static string? ReadLicenceFileToken()
    {
        string path;
        try { path = LicenceFilePath; }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException) { return null; }
        return ReadFileToken(path);
    }

    /// <summary>
    /// Pull the bare <c>GSK1 …</c> token out of a <c>.gridsim</c> file's contents: skip blank lines and
    /// <c>#</c> comment lines (so a file may carry a human-readable header), and return the key: the first key line
    /// joined with the key lines that follow it up to the next blank or comment line, so a key wrapped across lines
    /// reads as it does from <c>GRIDSIM_LICENCE</c> (GR-713: only the first line was kept, and a wrapped key failed as
    /// too short). A bare token with no comments passes through unchanged.
    /// </summary>
    internal static string ExtractToken(string content)
    {
        if (string.IsNullOrEmpty(content)) return string.Empty;
        var key = new System.Text.StringBuilder();
        foreach (string raw in content.Split('\n'))
        {
            string line = raw.Trim();
            bool keyLine = line.Length > 0 && line[0] != '#';
            // #64 corerest-001: a key wrapped at the space after GSK1 keeps that space, so the word is still the prefix.
            if (keyLine && key.Length == LicenceKey.Prefix.Length - 1 && key.ToString() == LicenceKey.Prefix.TrimEnd()) key.Append(' ');
            if (keyLine) key.Append(line);
            else if (key.Length > 0) break;   // the key ends at the first blank or comment line after it
        }
        // SEC-14: a file of comment lines only holds no key: it is "no licence installed", not a key rejected as bad base64.
        return key.ToString();
    }
}
