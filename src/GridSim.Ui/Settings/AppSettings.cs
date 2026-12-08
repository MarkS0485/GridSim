using System.IO;
using System.Text.Json;
using GridSim.Ui.Models;

namespace GridSim.Ui.Settings;

/// <summary>
/// Small persisted UI state for the control suite  -  the chosen model source and the map
/// overlay toggles  -  so the dashboard reopens the way you left it. Stored as JSON under
/// <c>%LOCALAPPDATA%\GridSim\settings.json</c>. The app must never fail to start because of a settings
/// file, but a file it could not read is never silently replaced: when Load fails, the reason is kept in
/// <see cref="LoadProblem"/> (the window writes it to the event log) and Save leaves the user's file untouched for the
/// rest of the session, so a hand edit with a typo (for example a trailing comma after <c>BridgeEndpoint</c>) is not
/// overwritten by the defaults on exit.
/// </summary>
public sealed class AppSettings
{
    public string? LastSource { get; set; }
    /// <summary>The last-used source's identity (<see cref="ModelSource.Key"/>: its full path, or the bridge URL).
    /// Preferred over <see cref="LastSource"/>, which is a label and can repeat; the label stays as a fallback for a
    /// settings file written before this key existed.</summary>
    public string? LastSourcePath { get; set; }
    public bool ColorVoltage { get; set; }
    public bool Fleet { get; set; }
    public bool Minimap { get; set; } = true;
    public bool Coast { get; set; }
    public bool Boundaries { get; set; }
    public bool GspAreas { get; set; }
    public bool DnoAreas { get; set; }
    public bool GspRegions { get; set; }
    public bool Assets { get; set; }

    /// <summary>
    /// UI programme Phase 5d (2026-10-21): the NETWORK map's "Line routes" layer (View / Line routes), the asset
    /// overlay's line routes drawn as polylines through their towers. Off by default, so the map draws exactly as before
    /// until it is turned on; a settings file written before this member existed reads it as off.
    /// </summary>
    public bool LineRoutes { get; set; }

    /// <summary>
    /// WebSocket endpoint of the GDA<->GridSim bridge (<c>bridge_server.py</c>). When non-empty the model
    /// picker lists a "Live bridge" source that streams solved state from GDA. Blank hides it.
    /// F05: blank by default, so a fresh install points at no particular server. Set it in
    /// <c>%LOCALAPPDATA%\GridSim\settings.json</c> (for example <c>"BridgeEndpoint": "wss://bridge.example.com/ws/bridge"</c>);
    /// an existing settings file keeps the value it already has, because Load reads it back.
    /// </summary>
    public string BridgeEndpoint { get; set; } = "";

    /// <summary>
    /// Allow an unencrypted <c>ws://</c> <see cref="BridgeEndpoint"/> (default false: the bridge client refuses
    /// <c>ws://</c> and asks for <c>wss://</c>). Set it true only for a bridge on loopback or a private network whose
    /// transport is protected by other means, for example <c>"BridgeEndpoint": "ws://127.0.0.1:8770/ws/bridge"</c> with
    /// <c>"BridgeAllowUnencrypted": true</c>.
    /// </summary>
    public bool BridgeAllowUnencrypted { get; set; }

    /// <summary>
    /// NCSC CAF B5: re-establish a lost bridge stream automatically (default false: a lost stream stays lost, the pill
    /// reads BRIDGE FAULT and right-click offers the reconnect, as before). When true the Avalonia app's bridge session
    /// reconnects on the bounded backoff schedule of <c>ResilienceOptions</c> (1 s doubling to a 30 s ceiling), up to
    /// <see cref="BridgeReconnectMaxAttempts"/>, and says each attempt in the event log. A horizon rejection is never
    /// retried. For example <c>"BridgeAutoReconnect": true</c>.
    /// </summary>
    public bool BridgeAutoReconnect { get; set; }

    /// <summary>
    /// NCSC CAF B5: the most reconnect attempts per lost stream before the app gives up and says so (on the pill, as an
    /// alarm and in the event log). 0, the default, means keep trying on the capped backoff. Used only with
    /// <see cref="BridgeAutoReconnect"/>; a negative value is refused (the event log says why and nothing reconnects).
    /// </summary>
    public int BridgeReconnectMaxAttempts { get; set; }

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GridSim", "settings.json");

    /// <summary>
    /// The settings file every desktop front end shares (the WPF window and the Avalonia shell read and write the same
    /// one). Internal: the shell's <see cref="GridSim.Ui.Shell.ShellSettingsStore"/> exposes it.
    /// </summary>
    internal static string DefaultFilePath => FilePath;

    /// <summary>
    /// The file this instance was loaded from, and so the file <see cref="Save"/> writes. Null for an instance that was
    /// not loaded (a fresh <c>new AppSettings()</c>), which saves to <see cref="FilePath"/> as before. Only
    /// <see cref="LoadFrom"/> sets it, so the WPF window (which calls <see cref="Load"/>) reads and writes exactly the
    /// file it always did, while a test can load from a file of its own and never touch the user's settings. A private
    /// field, so it is never serialised.
    /// </summary>
    private string? _loadedFrom;

    // #154 (B186) pins LF on RESULT and CSV files only. This is the desktop settings file, whose format is
    // System.Text.Json's defaults (ShellSettingsTests), so it keeps the default newline.
    private static readonly JsonSerializerOptions SerializerOptions = new() { WriteIndented = true };

    /// <summary>
    /// Why the settings file could not be read this session (null when it was read or did not exist). While this is
    /// set, <see cref="Save"/> does not write: the file on disk may hold hand-edited values (such as
    /// <see cref="BridgeEndpoint"/>) that the defaults would erase. Not persisted.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? LoadProblem { get; private set; }

    /// <summary>Why the last <see cref="Save"/> did not write, or null when it wrote. Not persisted.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? SaveProblem { get; private set; }

    public static AppSettings Load() => LoadFrom(FilePath);

    /// <summary>
    /// <see cref="Load"/> from a named file; the instance then saves back to that same file. The same rules as
    /// <see cref="Load"/>: a missing file gives the defaults, an unreadable one gives the defaults with
    /// <see cref="LoadProblem"/> set and the file protected from <see cref="Save"/>.
    /// </summary>
    internal static AppSettings LoadFrom(string p)
    {
        // A missing file is the normal first-run case: defaults, and Save may create the file.
        if (!File.Exists(p)) return new AppSettings { _loadedFrom = p };
        try
        {
            AppSettings? read = JsonSerializer.Deserialize<AppSettings>(GridSim.Core.IO.InputFile.ReadAllText(p));
            if (read is not null) read._loadedFrom = p;
            return read ?? new AppSettings { LoadProblem = $"{p} holds JSON null, not a settings object", _loadedFrom = p };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            // Defaults apply for this session, but the reason is kept (and reported) and the file is protected from Save.
            return new AppSettings { LoadProblem = $"{p} could not be read ({ex.Message})", _loadedFrom = p };
        }
    }

    public void Save()
    {
        string p = _loadedFrom ?? FilePath;
        if (LoadProblem is not null)
        {
            // Never replace a file that could not be read: the user's hand edits would be lost without a word.
            SaveProblem = $"{p} was not saved: it was not readable when the app started, so it was left as it is";
            return;
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            // #617: the WPF window and the Avalonia shell share this file and its fixed temporary name, so two saves at
            // once could truncate or move each other's temporary file. The write and the move are now made under a
            // named lock that every process saving THIS file takes (SaveLock), so one save completes before the next
            // begins. The temporary name stays fixed (APP-23).
            using SaveLock held = SaveLock.Take(p);
            if (!held.Acquired)
            {
                SaveProblem = $"{p} was not saved: another GridSim window held the settings lock for {SaveLock.WaitSeconds} s";
                return;
            }
            // APP-23: write beside the file and move it over, so a failed write (disk full, file held, process killed)
            // leaves the previous settings.json exactly as it was instead of an empty or truncated one.
            string tmp = p + ".tmp";
            try
            {
                File.WriteAllText(tmp, JsonSerializer.Serialize(this, SerializerOptions));
                File.Move(tmp, p, overwrite: true);
            }
            catch
            {
                try { File.Delete(tmp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* best effort */ }
                throw;
            }
            SaveProblem = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Persisting settings must not stop the window closing; the reason is kept for the caller to report.
            SaveProblem = $"{p} was not saved ({ex.Message})";
        }
    }

    /// <summary>
    /// #617: a cross-process lock for saving one settings file: a named mutex whose name is derived from the file's full
    /// path (upper-cased on Windows, whose file names ignore case), so every GridSim front end saving the same file takes
    /// the same lock and saves of different files never wait for each other. Where the platform has no named mutexes the
    /// save goes ahead unlocked, exactly as before.
    /// </summary>
    internal sealed class SaveLock : IDisposable
    {
        /// <summary>How long a save waits for another process's save to finish.</summary>
        internal const int WaitSeconds = 10;

        private readonly System.Threading.Mutex? _mutex;

        private SaveLock(System.Threading.Mutex? mutex, bool acquired)
        {
            _mutex = mutex;
            Acquired = acquired;
        }

        /// <summary>True when the save may go ahead: the lock is held, or the platform has none.</summary>
        internal bool Acquired { get; }

        /// <summary>The mutex name for <paramref name="settingsPath"/>.</summary>
        internal static string MutexName(string settingsPath)
        {
            string full = Path.GetFullPath(settingsPath);
            if (OperatingSystem.IsWindows()) full = full.ToUpperInvariant();
            byte[] hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(full));
            return "GridSim.Settings." + Convert.ToHexString(hash, 0, 16);
        }

        internal static SaveLock Take(string settingsPath)
        {
            System.Threading.Mutex mutex;
            try { mutex = new System.Threading.Mutex(false, MutexName(settingsPath)); }
            catch (Exception ex) when (ex is PlatformNotSupportedException or System.Threading.WaitHandleCannotBeOpenedException
                or UnauthorizedAccessException or IOException)
            {
                return new SaveLock(null, acquired: true);   // no named lock here: save unlocked, as before #617
            }
            bool got;
            try { got = mutex.WaitOne(TimeSpan.FromSeconds(WaitSeconds)); }
            catch (System.Threading.AbandonedMutexException) { got = true; }   // a process died holding it: the lock is ours now
            if (!got)
            {
                mutex.Dispose();
                return new SaveLock(null, acquired: false);
            }
            return new SaveLock(mutex, acquired: true);
        }

        public void Dispose()
        {
            if (_mutex is null) return;
            _mutex.ReleaseMutex();
            _mutex.Dispose();
        }
    }
}
