using GridSim.Core.IO.Json.CaseEditing;
using GridSim.Core.IO.Json.Lossless;
using GridSim.Core.Licensing;

namespace GridSim.SchemaEditor.Gui.Engine;

/// <summary>
/// The open case and the three things the window asks of it: open, check / save through Core's <see cref="SaveGate"/>
/// (schemas, then the loader or the v2 checks, then the licence), and Save As. Opening is the console editor's rule
/// (EntryPoint.Run): a file is a v2 document (a *.case.json manifest or a *.network.json), a folder is a v1 case.
/// Nothing here decides what is valid: every rule is Core's, so the GUI and the console editor refuse the same saves.
/// </summary>
internal sealed class CaseWorkspace
{
    private CaseWorkspace(CaseSession session, string path, LicenceGate licence)
    {
        Session = session;
        Path = path;
        Licence = licence;
    }

    /// <summary>The licence this machine has (resolved as every GridSim program resolves it). Informational only: the
    /// case editor needs no licence (B183), so it is shown in the header and the report, and never checked.</summary>
    public LicenceGate Licence { get; }

    /// <summary>The Core session (documents, undo history, pre-flight).</summary>
    public CaseSession Session { get; }

    /// <summary>The path the case was opened from (folder, manifest or network file).</summary>
    public string Path { get; }

    /// <summary>"v1 case folder", "v2 case manifest" or "v2 network file".</summary>
    public string FormatText => Session.Format switch
    {
        CaseFormat.V1Folder => "v1 case folder",
        CaseFormat.V2Case => "v2 case manifest",
        _ => "v2 network file",
    };

    /// <summary>
    /// Open a case: any case of any size, with or without a licence (B183, Mark 2026-11-29: "we don't require one for a
    /// case editor"). Throws the I/O and format exceptions <see cref="CaseSession.OpenV1"/> / <see cref="CaseSession.OpenV2"/>
    /// document; never <see cref="CaseLicenceDeniedException"/>.
    /// </summary>
    public static CaseWorkspace Open(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        LicenceGate licence = LicenceGate.Resolve(null);
        // TEMPORARY (RC-5 Core): the static RC-5 GridSim.Core.dll refuses a case over the licence at open and at save, and
        // has no CaseLicenceRule. Until this project moves to a ProjectReference on Core, the session is given a gate that
        // never refuses (EditorGate), so the RC-5 gate runs every other stage (schemas, loader or v2 checks and the v2
        // loader, new warnings) and commits exactly as it does for any case, and the window adds the B183 warning itself
        // (LicenceWarning). With the ProjectReference: open with CaseLicenceRule.Warn and the real gate, drop EditorGate
        // and LicenceWarning, and read SaveGate.LicenceWarning's note from the report.
        LicenceGate editor = EditorGate();
        CaseSession s = File.Exists(path) ? CaseSession.OpenV2(path, editor) : CaseSession.OpenV1(path, editor);
        return new CaseWorkspace(s, path, licence);
    }

    /// <summary>
    /// TEMPORARY (RC-5 Core, see <see cref="Open"/>): the gate the editor's session is checked against. It allows any
    /// bus count, because the editor needs no licence. It exists only inside this process, is never written, never
    /// shown (the header shows <see cref="Licence"/>) and never reaches anything that runs a case: GridSim's own
    /// programs resolve the real licence and enforce it when they run the saved case.
    /// </summary>
    private static LicenceGate EditorGate() => new(
        new Entitlement(Email: "", Org: "", Tier: LicenceTier.Personal, BusLimit: 0, Issued: default, Expires: DateOnly.MaxValue, LicenceId: "case-editor"),
        "the case editor needs no licence");

    /// <summary>The licence line for the header and the report (the real licence's own description).</summary>
    public string LicenceText => Licence.Describe();

    /// <summary>
    /// B183: the warning for a user case over the free tier's 1,500 buses (bundled networks never count), or null. The
    /// same words as Core's SaveGate.LicenceWarning (not in the RC-5 DLL). A warning only: it never stops a save.
    /// </summary>
    public string? LicenceWarning => Session.IsBundled || Session.BusCount <= Entitlement.FreeBusLimit ? null
        : "WARNING: This case has " + FormattableString.Invariant(
            $"{Session.BusCount:N0} buses. GridSim needs a licence to run cases over {Entitlement.FreeBusLimit:N0} buses (the case editor does not).");

    /// <summary>
    /// The report's headline in the B183 wording: the RC-5 gate's "CHECK PASSED: the case loads, validates and is within
    /// the licence (N buses)" claims a licence verdict the editor no longer makes (and, with <see cref="EditorGate"/>,
    /// could not make), so it reads "loads and validates (N buses)", as Core's headline under CaseLicenceRule.Warn does.
    /// </summary>
    public static string Headline(SaveReport r)
    {
        ArgumentNullException.ThrowIfNull(r);
        return r.Headline
            .Replace("loads, validates and is within the licence (", "loads and validates (", StringComparison.Ordinal)
            .Replace(" and is within the licence (", " (", StringComparison.Ordinal);
    }

    /// <summary>The pre-flight summary shown when the case opens (the console editor's opening message, same wording).</summary>
    public string OpeningMessage()
    {
        var parts = new List<string>();
        CasePreflight p = Session.Preflight;
        if (p.LoaderError is not null)
            parts.Add((Session.Format == CaseFormat.V1Folder ? "The loader refuses this case as it is: " : "The v2 checks find problems: ") + p.LoaderError.Split('\n')[0].Trim());
        if (p.SchemaErrorCount > 0) parts.Add($"{p.SchemaErrorCount} schema problem(s) (Check, F9, lists them).");
        if (Session.LeftoverFiles.Count > 0) parts.Add($"Leftover from an interrupted save: {string.Join(", ", Session.LeftoverFiles)}.");
        return parts.Count == 0 ? "Case opened." : string.Join(" ", parts);
    }

    /// <summary>Run the gate without writing (the console editor's --check / F9).</summary>
    public SaveReport Check() => SaveGate.Run(Session, new SaveOptions(CheckOnly: true));

    /// <summary>Save through the gate. <paramref name="confirmNewWarnings"/> is the user's yes to warnings pre-flight did not have.</summary>
    public SaveReport Save(bool confirmNewWarnings) => SaveGate.Run(Session, new SaveOptions(ConfirmNewWarnings: confirmNewWarnings));

    /// <summary>
    /// Save As, step one: make a copy of the case AS IT IS ON DISK at <paramref name="target"/> (a new, empty folder for
    /// a v1 case or a v2 manifest; a new file name for a lone network file), open the copy, and carry every unsaved
    /// edit across as one undo step. The caller then saves the returned workspace through the normal gate, so the copy
    /// is written by exactly the same checks and commit as a Save; if the gate refuses, the copy holds the on-disk case
    /// and the window shows the edits unsaved in the new place. Refuses (InvalidOperationException) a target that
    /// already holds files, and a document that was deleted in memory (not something the editor does today).
    /// </summary>
    public CaseWorkspace SaveAsCopy(string target)
    {
        ArgumentNullException.ThrowIfNull(target);
        string newOpenPath;
        var copies = new List<(CaseDocument From, string To)>();
        if (Session.Format == CaseFormat.V2Network)
        {
            string full = System.IO.Path.GetFullPath(target);
            if (File.Exists(full)) throw new InvalidOperationException($"{full} already exists; Save As writes a new file.");
            copies.Add((Session.Documents[0], full));
            newOpenPath = full;
        }
        else
        {
            string folder = System.IO.Path.GetFullPath(target);
            if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any())
                throw new InvalidOperationException($"{folder} is not empty; Save As writes the case into a new or empty folder.");
            foreach (CaseDocument d in Session.Documents)
            {
                string rel = System.IO.Path.GetRelativePath(Session.RootPath, d.Path);
                copies.Add((d, System.IO.Path.Combine(folder, rel)));
            }
            newOpenPath = Session.Format == CaseFormat.V1Folder ? folder : System.IO.Path.Combine(folder, System.IO.Path.GetRelativePath(Session.RootPath, Session.Documents[0].Path));
        }

        foreach ((CaseDocument from, _) in copies)
            if (!from.Exists && from.BaselineExists)
                throw new InvalidOperationException($"{from.FileName} was removed in this session; Save As cannot carry a removal. Save, then copy the folder.");

        // #611: a failure part way (a write, a copy, the open or the carried edits) removes what this Save As wrote, so the
        // target is as it was (absent or empty) and the same Save As can be tried again; a half copy never looks like a case.
        string written = Session.Format == CaseFormat.V2Network ? newOpenPath : System.IO.Path.GetFullPath(target);
        bool folderExisted = Session.Format != CaseFormat.V2Network && Directory.Exists(written);
        bool done = false;
        try
        {
            CaseWorkspace result = CopyAndCarry(copies, newOpenPath);
            done = true;
            return result;
        }
        finally
        {
            if (!done) RemovePartialCopy(written, Session.Format == CaseFormat.V2Network, folderExisted);
        }
    }

    // Remove a Save As that failed part way: the new file, or the folder's contents (and the folder when this Save As made it).
    // Best effort: a failure here must not hide the error that stopped the Save As.
    private static void RemovePartialCopy(string written, bool isFile, bool folderExisted)
    {
        try
        {
            if (isFile)
            {
                if (File.Exists(written)) File.Delete(written);
            }
            else if (Directory.Exists(written))
            {
                if (!folderExisted) Directory.Delete(written, recursive: true);
                else
                {
                    foreach (string f in Directory.EnumerateFiles(written)) File.Delete(f);
                    foreach (string d in Directory.EnumerateDirectories(written)) Directory.Delete(d, recursive: true);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left as it is; the original error is what the user sees.
        }
    }

    private CaseWorkspace CopyAndCarry(List<(CaseDocument From, string To)> copies, string newOpenPath)
    {
        // 1. The on-disk case (baselines), plus, for a v1 folder, the files the loader does not read, so the copy is the whole folder.
        foreach ((CaseDocument from, string to) in copies)
        {
            if (!from.BaselineExists) continue;
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(to)!);
            File.WriteAllBytes(to, from.Baseline.ToArray());
        }
        if (Session.Format == CaseFormat.V1Folder)
            foreach (string other in Session.OtherFiles)
                File.Copy(System.IO.Path.Combine(Session.RootPath, other), System.IO.Path.Combine(newOpenPath, other));

        // 2. Open the copy (pre-flight runs as for any open; no licence check, B183) and replay the unsaved documents as one step.
        CaseWorkspace copy = Open(newOpenPath);
        using (CaseTransaction tx = copy.Session.Begin("Save As: carry the unsaved edits"))
        {
            foreach (CaseDocument d in Session.Documents.Where(x => x.IsDirty && x.Exists))
            {
                CaseDocument nd = copy.Session.Documents.FirstOrDefault(x => string.Equals(x.FileName, d.FileName, StringComparison.Ordinal))
                    ?? throw new InvalidOperationException($"{d.FileName} is not part of the copied case.");
                byte[] bytes = d.Text.ToArray();
                if (nd.Exists) tx.Patch(nd, new[] { new JsonTextEdit(0, nd.Text.Length, bytes) });
                else tx.Create(nd, bytes);
            }
            tx.Commit();
        }
        return copy;
    }
}
