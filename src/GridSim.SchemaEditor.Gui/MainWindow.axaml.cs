using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using GridSim.Core;
using GridSim.Core.IO.Json.CaseEditing;
using GridSim.Core.IO.Json.Lossless;
using GridSim.SchemaEditor.Gui.Engine;
using GridSim.SchemaEditor.Ui.Views;

namespace GridSim.SchemaEditor.Gui;

/// <summary>
/// The case editor window. It shows the console editor's views (linked from src/GridSim.SchemaEditor/Ui/Views) in
/// three panels: the section tree (root, voltage levels, fuel types, stations), the record list of the selected node,
/// and the form of the selected record. Every change goes through Core's <see cref="CaseOps"/> (one undo step each,
/// every refusal says why) and every save through <see cref="SaveGate"/>; the window only presents them.
/// </summary>
internal sealed partial class MainWindow : Window
{
    private CaseWorkspace? _ws;
    private View? _rootView;
    private readonly List<View> _list = new();   // the centre panel's stack (breadcrumb)
    private readonly List<View> _form = new();   // the properties panel's stack (nested objects)
    private List<int> _visible = new();          // centre rows shown (after the filter), as view rows
    private bool _quiet;                         // set while the window itself changes a selection
    private bool _closeConfirmed;
    private bool _bundledWarned;
    private int _focusField = -1;                // the form row whose editor last had the focus
    private readonly List<(KeyGesture Gesture, Action Run, bool NeedsCase)> _keys = new();

    public MainWindow()
    {
        InitializeComponent();
        Title = "GridSim case editor  -  v" + BuildInfo.Version;
        WireMenu();
        WirePanels();
        WireMap();
        RebuildRecentMenu();
        UpdateChrome();
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Bubble);
    }

    private CaseSession? S => _ws?.Session;

    private View? TopList => _list.Count > 0 ? _list[^1] : null;

    private View? TopForm => _form.Count > 0 ? _form[^1] : null;

    /// <summary>The view row under the list selection, or -1.</summary>
    private int CurrentRow => RecordList.SelectedIndex is int i && i >= 0 && i < _visible.Count ? _visible[i] : -1;

    // =================================================================================================================
    // Wiring: menu, shortcuts, panels
    // =================================================================================================================

    private void WireMenu()
    {
        void On(MenuItem item, string? gesture, Action run, bool needsCase = true)
        {
            item.Click += (_, _) => run();
            if (gesture is not null) _keys.Add((KeyGesture.Parse(gesture), run, needsCase));
        }
        On(OpenFolderItem, "Ctrl+O", () => _ = OpenFolderAsync(), needsCase: false);
        On(OpenFileItem, "Ctrl+Shift+O", () => _ = OpenFileAsync(), needsCase: false);
        On(SaveItem, "Ctrl+S", () => _ = SaveAsync());
        On(SaveAsItem, "Ctrl+Shift+S", () => _ = SaveAsAsync());
        On(CheckItem, "F9", Check);
        On(CloseCaseItem, "Ctrl+W", () => _ = CloseCaseAsync());
        On(ExitItem, null, Close, needsCase: false);
        On(UndoItem, "Ctrl+Z", Undo);
        On(RedoItem, "Ctrl+Y", Redo);
        _keys.Add((KeyGesture.Parse("Ctrl+Shift+Z"), Redo, true));
        On(AddItem, "Ctrl+N", () => _ = AddAsync());
        On(DuplicateItem, "Ctrl+D", Duplicate);
        On(DeleteItem, "Ctrl+Delete", () => _ = DeleteAsync());
        On(RenameItem, "F2", () => _ = RenameAsync());
        On(ResetItem, "Ctrl+Back", ResetFocusedField);
        On(NormaliseItem, "Ctrl+L", () => Apply(CaseOps.NormaliseKeys(S!)));
        On(FilterItem, "Ctrl+F", () => { FilterBox.Focus(); FilterBox.SelectAll(); });
        On(FindItem, "Ctrl+Shift+F", () => _ = FindAsync());
        On(GotoBusItem, "Ctrl+G", () => _ = GotoBusAsync());
        On(WhereUsedItem, "Ctrl+U", WhereUsed);
        On(BackItem, "Alt+Left", ListBack);
        On(KeysItem, "F1", () => _ = Dialogs.Tell(this, "Keys", KeysText), needsCase: false);
        On(AboutItem, null, () => _ = Dialogs.Tell(this, "About", AboutText), needsCase: false);
        _keys.Add((KeyGesture.Parse("F10"), () => _ = SaveAsync(), true));   // the console editor's Save key
    }

    private void WirePanels()
    {
        SectionTree.SelectionChanged += (_, _) => { if (!_quiet && SectionTree.SelectedItem is TreeViewItem { Tag: NavNode n }) ShowNode(n); };
        RecordList.SelectionChanged += (_, _) => { if (!_quiet) PreviewRow(); };
        RecordList.DoubleTapped += (_, _) => OpenRow();
        RecordList.KeyDown += (_, e) =>
        {
            if (Dialogs.IsEnter(e)) { OpenRow(); e.Handled = true; }
            else if (e.Key == Key.Delete && e.KeyModifiers == KeyModifiers.None) { _ = DeleteAsync(); e.Handled = true; }
            else if (e.Key == Key.Back && e.KeyModifiers == KeyModifiers.None) { ListBack(); e.Handled = true; }
        };
        FilterBox.TextChanged += (_, _) => RenderList(keepSelection: false);
        ListBackButton.Click += (_, _) => ListBack();
        FormBackButton.Click += (_, _) => { if (_form.Count > 1) { _form.RemoveAt(_form.Count - 1); RenderForm(); } };
        AddButton.Click += (_, _) => _ = AddAsync();
        DuplicateButton.Click += (_, _) => Duplicate();
        DeleteButton.Click += (_, _) => _ = DeleteAsync();
        RenameButton.Click += (_, _) => _ = RenameAsync();
        WhereUsedButton.Click += (_, _) => WhereUsed();
        HideReportButton.Click += (_, _) => ReportPanel.IsVisible = false;
        ReportList.ItemTemplate = new FuncDataTemplate<ReportLine>((line, _) =>
        {
            var t = new TextBlock { Text = line?.Text ?? "", TextWrapping = TextWrapping.Wrap };
            if (line is not null && line.Kind.Length > 0) t.Classes.Add(line.Kind);
            return t;
        });
        ReportList.DoubleTapped += (_, _) => { if (ReportList.SelectedItem is ReportLine { Target: (int doc, string ptr) }) OpenTarget(doc, ptr); };
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled) return;
        foreach ((KeyGesture g, Action run, bool needsCase) in _keys)
            if (g.Matches(e))
            {
                e.Handled = true;
                if (needsCase && S is null) { Say("Open a case first (Ctrl+O).", error: true); return; }
                run();
                return;
            }
    }


    // =================================================================================================================
    // Opening, closing, the unsaved-changes question
    // =================================================================================================================

    /// <summary>Open the case named on the command line, once the window is shown.</summary>
    public void OpenAtStart(string path) => Opened += (_, _) => OpenPath(path);

    private async Task OpenFolderAsync()
    {
        if (!await MayDiscardAsync()) return;
        IReadOnlyList<IStorageFolder> picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Open a v1 case folder", AllowMultiple = false });
        if (picked.Count > 0 && picked[0].TryGetLocalPath() is string p) OpenPath(p, askedAlready: true);
    }

    private async Task OpenFileAsync()
    {
        if (!await MayDiscardAsync()) return;
        IReadOnlyList<IStorageFile> picked = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open a v2 case manifest or network file",
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("GridSim v2 case or network (*.case.json, *.network.json)") { Patterns = new[] { "*.case.json", "*.network.json" } },
                new FilePickerFileType("JSON (*.json)") { Patterns = new[] { "*.json" } },
            },
        });
        if (picked.Count > 0 && picked[0].TryGetLocalPath() is string p) OpenPath(p, askedAlready: true);
    }

    private async void OpenPath(string path, bool askedAlready = false)
    {
        if (!askedAlready && !await MayDiscardAsync()) return;
        CaseWorkspace ws;
        try
        {
            ws = CaseWorkspace.Open(path);
        }
        // No licence catch (B183): the editor opens any case of any size; the licence is GridSim's, when it runs a case.
        catch (Exception ex) when (ex is DirectoryNotFoundException or FileNotFoundException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            await Dialogs.Tell(this, "Cannot open the case", ex.Message);
            return;
        }
        SetWorkspace(ws);
        RecentCases.Add(path);
        RebuildRecentMenu();
        CasePreflight p = ws.Session.Preflight;
        Say(ws.OpeningMessage(), error: p.LoaderError is not null || p.SchemaErrorCount > 0);
    }

    private void SetWorkspace(CaseWorkspace? ws)
    {
        _ws = ws;
        _bundledWarned = false;
        _list.Clear();
        _form.Clear();
        _focusField = -1;
        ReportPanel.IsVisible = false;
        _quiet = true;
        try { FilterBox.Text = ""; } finally { _quiet = false; }
        BuildTree();
        RenderList(keepSelection: false);
        RenderForm();
        UpdateChrome();
        SelectFirstRecordList();
        MapCaseChanged();
    }

    /// <summary>On open, go to the first non-empty record list (in a v1 case: the buses of the highest voltage level) and its first record.</summary>
    private void SelectFirstRecordList()
    {
        if (SectionTree.ItemsSource is not IEnumerable<TreeViewItem> top) return;
        static TreeViewItem? Find(IEnumerable<TreeViewItem> items)
        {
            foreach (TreeViewItem i in items)
            {
                if (i.Tag is NavNode { Target: RecordListView or MergedListView } n && n.Target!.Count > 0) return i;
                if (i.ItemsSource is IEnumerable<TreeViewItem> kids && Find(kids) is TreeViewItem hit) { i.IsExpanded = true; return hit; }
            }
            return null;
        }
        if (Find(top) is not TreeViewItem first) return;
        SectionTree.SelectedItem = first;
        if (_visible.Count > 0) { RecordList.SelectedIndex = 0; }
    }

    private async Task CloseCaseAsync()
    {
        if (!await MayDiscardAsync()) return;
        SetWorkspace(null);
        Say("Case closed.");
    }

    /// <summary>The unsaved-changes question. True when the caller may go on (saved, discarded, or nothing to lose).</summary>
    private async Task<bool> MayDiscardAsync()
    {
        if (S is not { IsDirty: true } s) return true;
        string files = string.Join(", ", s.DirtyDocuments.Select(d => d.FileName));
        string a = await Dialogs.Ask(this, "Unsaved changes", $"Unsaved changes in {s.DirtyDocuments.Count()} file(s): {files}. Save them first?",
            new[] { "SAVE", "DISCARD", "CANCEL" }, "CANCEL");
        if (a == "SAVE") return await SaveAsync();
        return a == "DISCARD";
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_closeConfirmed || S is not { IsDirty: true }) return;
        e.Cancel = true;
        Dispatcher.UIThread.Post(async () =>
        {
            if (await MayDiscardAsync()) { _closeConfirmed = true; Close(); }
        });
    }

    private void RebuildRecentMenu()
    {
        IReadOnlyList<string> recent = RecentCases.Load();
        var items = new List<MenuItem>();
        foreach (string p in recent)
        {
            var item = new MenuItem { Header = p };
            string path = p;
            item.Click += (_, _) => OpenPath(path);
            items.Add(item);
        }
        if (items.Count == 0) items.Add(new MenuItem { Header = "(none yet)", IsEnabled = false });
        RecentMenu.ItemsSource = items;
    }

    // =================================================================================================================
    // Save, Save As, Check: the save gate and its report
    // =================================================================================================================

    private void Check()
    {
        if (_ws is null) return;
        SaveReport r = _ws.Check();
        ShowReport(r);
        Say(CaseWorkspace.Headline(r) + (r.NewWarnings.Count > 0 ? $" {r.NewWarnings.Count} new warning(s)." : "") + LicenceSuffix(r),
            r.Outcome != SaveOutcome.CheckPassed, warning: LicenceSuffix(r).Length > 0);
    }

    /// <summary>Save through the gate, asking about new warnings. True when nothing unsaved is left (saved, or nothing to save).</summary>
    private async Task<bool> SaveAsync()
    {
        if (_ws is null) return true;
        SaveReport r = _ws.Save(confirmNewWarnings: false);
        if (r.Outcome == SaveOutcome.NeedsConfirmation)
        {
            ShowReport(r);
            string a = await Dialogs.Ask(this, "New warnings", r.Headline + " Save anyway?", new[] { "SAVE ANYWAY", "DO NOT SAVE" }, "DO NOT SAVE", r.NewWarnings);
            if (a != "SAVE ANYWAY") { Say("Not saved.", error: true); return false; }
            r = _ws.Save(confirmNewWarnings: true);
        }
        ShowReport(r);
        bool ok = r.Outcome is SaveOutcome.Saved or SaveOutcome.NothingToSave;
        int changes = r.Notes.Count(n => n.StartsWith("changed: ", StringComparison.Ordinal));
        Say(CaseWorkspace.Headline(r) + (r.Saved && changes > 0 ? $" {changes} change(s)." : "") + LicenceSuffix(r), !ok, warning: LicenceSuffix(r).Length > 0);
        RefreshAll(null);
        return ok;
    }

    private async Task SaveAsAsync()
    {
        if (_ws is null) return;
        string? target;
        if (_ws.Session.Format == CaseFormat.V2Network)
        {
            IStorageFile? f = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save the network file as",
                SuggestedFileName = Path.GetFileName(_ws.Path),
                DefaultExtension = "json",
            });
            target = f?.TryGetLocalPath();
        }
        else
        {
            IReadOnlyList<IStorageFolder> picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Save the case as: choose a NEW or EMPTY folder",
                AllowMultiple = false,
            });
            target = picked.Count > 0 ? picked[0].TryGetLocalPath() : null;
        }
        if (target is null) return;
        CaseWorkspace copy;
        try
        {
            copy = _ws.SaveAsCopy(target);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            await Dialogs.Tell(this, "Save As", "Not saved: " + ex.Message);
            return;
        }
        SetWorkspace(copy);
        RecentCases.Add(copy.Path);
        RebuildRecentMenu();
        await SaveAsync();
    }

    private sealed record ReportLine(string Text, string Kind, (int Doc, string Pointer)? Target = null);

    /// <summary>B183: " " + the licence warning, for the message line, when the gate ran its checks on a case over 1,500
    /// buses; "" otherwise (nothing to save, changed on disk, a commit failure: the gate did not get that far).</summary>
    private string LicenceSuffix(SaveReport r) =>
        r.Outcome is SaveOutcome.Saved or SaveOutcome.CheckPassed or SaveOutcome.CheckFailed or SaveOutcome.Refused or SaveOutcome.NeedsConfirmation
            && _ws?.LicenceWarning is string w ? " " + w : "";

    private void ShowReport(SaveReport r)
    {
        CaseSession s = S!;
        ReportHeadline.Text = CaseWorkspace.Headline(r);
        ReportHeadline.Foreground = Dialogs.Brush(r.Outcome switch
        {
            SaveOutcome.Saved or SaveOutcome.CheckPassed or SaveOutcome.NothingToSave => "Green",
            SaveOutcome.NeedsConfirmation => "Amber",
            _ => "Red",
        });
        // The licence line is informational (the editor needs no licence, B183). Over 1,500 buses the warning follows it
        // in amber: a WARNING, never an error; the save went ahead (or was stopped by something else, listed below).
        var lines = new List<ReportLine> { new("licence: " + _ws!.LicenceText, "") };
        if (LicenceSuffix(r).Length > 0) lines.Add(new(_ws.LicenceWarning!, "Warning"));
        foreach (SaveProblem p in r.Errors)
        {
            CaseDocument? d = s.Documents.FirstOrDefault(x => string.Equals(x.FileName, p.File, StringComparison.Ordinal));
            (int, string)? target = d is null || !d.Exists ? null : (d.Id, CaseOps.TopRecordPointer(s, d, p.Pointer));
            lines.Add(new("error: " + p, "Error", target));
        }
        foreach (string w in r.NewWarnings) lines.Add(new("new warning: " + w, "Warning"));
        foreach (string f in r.FilesWritten) lines.Add(new("written: " + f, "Ok"));
        foreach (string n in r.Notes) lines.Add(new("note: " + n, ""));
        foreach (string o in s.OtherFiles) lines.Add(new("not part of the case (never written): " + o, ""));
        ReportList.ItemsSource = lines;
        ReportPanel.IsVisible = true;
    }

    // =================================================================================================================
    // The section tree
    // =================================================================================================================

    /// <summary>A tree node: row <see cref="Row"/> of <see cref="Parent"/>, which opens <see cref="Target"/>.</summary>
    private sealed record NavNode(View Parent, int Row, View? Target);

    private static bool IsGroup(View? v) => v is BusVoltageView or FuelTypeView or StationView;

    private void BuildTree()
    {
        _quiet = true;
        try
        {
            if (S is null) { _rootView = null; SectionTree.ItemsSource = null; return; }
            _rootView = S.Format == CaseFormat.V1Folder ? new RootView(S) : new V2RootView(S);
            var items = new List<TreeViewItem>();
            for (int i = 0; i < _rootView.Count; i++) items.Add(MakeNode(_rootView, i));
            SectionTree.ItemsSource = items;
        }
        finally { _quiet = false; }
    }

    private static TreeViewItem MakeNode(View parent, int row)
    {
        parent.Refresh();
        View? target = parent.Open(row);
        var item = new TreeViewItem { Header = NodeHeader(parent, row), Tag = new NavNode(parent, row, target) };
        if (IsGroup(target)) FillChildren(item, target!);
        return item;
    }

    private static void FillChildren(TreeViewItem item, View group)
    {
        var kids = new List<TreeViewItem>();
        for (int j = 0; j < group.Count; j++) kids.Add(MakeNode(group, j));
        item.ItemsSource = kids;
    }

    /// <summary>
    /// A tree row. The console views pad each cell to a fixed column width for an 80-column screen, which in the CASE
    /// panel pushed the file name past the edge ("transmission.j"). Here the cells are laid out at their own width
    /// (split on the padding, runs of two or more spaces), the first in the text colour and the rest muted, with the
    /// whole console row as the tooltip.
    /// </summary>
    private static Control NodeHeader(View parent, int row)
    {
        string text = parent.Row(row).TrimEnd();
        string mark = text.StartsWith("* ", StringComparison.Ordinal) ? "* " : "";
        string[] cells = System.Text.RegularExpressions.Regex.Split(text[mark.Length..].Trim(), " {2,}");
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        for (int i = 0; i < cells.Length; i++)
        {
            var cell = new TextBlock { Text = i == 0 ? mark + cells[i] : cells[i] };
            if (i > 0) { cell.Margin = new Thickness(10, 0, 0, 0); cell.Foreground = Dialogs.Brush("Muted"); }
            panel.Children.Add(cell);
        }
        ToolTip.SetTip(panel, text.Trim());
        return panel;
    }

    /// <summary>After a change: new counts and '*' marks in place; a group whose row count changed is rebuilt.</summary>
    private void RefreshTree()
    {
        if (SectionTree.ItemsSource is not IEnumerable<TreeViewItem> top) return;
        _quiet = true;
        try { foreach (TreeViewItem i in top) RefreshNode(i); }
        finally { _quiet = false; }
    }

    private static void RefreshNode(TreeViewItem item)
    {
        if (item.Tag is not NavNode n) return;
        if (n.Row < n.Parent.Count) item.Header = NodeHeader(n.Parent, n.Row);
        if (!IsGroup(n.Target)) return;
        var kids = item.ItemsSource as IReadOnlyList<TreeViewItem> ?? Array.Empty<TreeViewItem>();
        if (n.Target!.Count != kids.Count) FillChildren(item, n.Target);
        else foreach (TreeViewItem k in kids) RefreshNode(k);
    }

    private void ShowNode(NavNode n)
    {
        if (n.Target is null) { Say("Nothing to open here."); return; }
        _list.Clear();
        _list.Add(n.Target);
        _quiet = true;
        try { FilterBox.Text = ""; } finally { _quiet = false; }
        RenderList(keepSelection: false);
        if (n.Target is RecordFormView form) ShowForm(form);
        Say(n.Parent.HelpLine(n.Row) ?? "");
    }

    // =================================================================================================================
    // The record list (centre)
    // =================================================================================================================

    private void RenderList(bool keepSelection)
    {
        View? v = TopList;
        int keep = RecordList.SelectedIndex;
        _quiet = true;
        try
        {
            if (v is null)
            {
                _visible = new List<int>();
                RecordList.ItemsSource = null;
                ListCrumb.Text = S is null ? "" : "Choose a section in the tree";
                ColumnHeader.Text = "";
                ListFooter.Text = "";
                ListBackButton.IsEnabled = false;
                return;
            }
            string filter = FilterBox.Text ?? "";
            int n = v.Count;
            _visible = Enumerable.Range(0, n).Where(i => filter.Length == 0 || v.Row(i).Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();
            RecordList.ItemsSource = _visible.Select(i => v.Row(i)).ToList();
            ListCrumb.Text = string.Join("  /  ", _list.Select(x => x.Crumb));
            ColumnHeader.Text = v.Header;
            ListFooter.Text = filter.Length == 0
                ? $"{n} row(s). Enter or double-click opens; Delete deletes; Backspace goes up."
                : $"{_visible.Count} of {n} row(s) contain '{filter}'.";
            ListBackButton.IsEnabled = _list.Count > 1;
            if (keepSelection && keep >= 0 && _visible.Count > 0) RecordList.SelectedIndex = Math.Min(keep, _visible.Count - 1);
        }
        finally { _quiet = false; }
    }

    private void SelectRow(int viewRow)
    {
        int at = _visible.IndexOf(viewRow);
        if (at < 0) return;
        _quiet = true;
        try { RecordList.SelectedIndex = at; } finally { _quiet = false; }
        RecordList.ScrollIntoView(at);
        PreviewRow();
    }

    /// <summary>Selecting a row shows its record's form (a list row of records, an error, a find result).</summary>
    private void PreviewRow()
    {
        int row = CurrentRow;
        if (row < 0 || TopList is not View v) return;
        if (v is RecordFormView rf)
        {
            // The form's own rows in the centre: focus that field in the properties panel.
            if (TopForm != rf) ShowForm(rf);
            FocusField(row);
            return;
        }
        string? help = v.HelpLine(row);
        if (help is not null) Say(help);
        if (v.RecordAt(row) is not null || v is TextListView)
        {
            v.Refresh();
            if (v.Open(row) is RecordFormView form) ShowForm(form);
        }
    }

    private void OpenRow()
    {
        int row = CurrentRow;
        if (row < 0 || TopList is not View v) { Say("The list is empty."); return; }
        if (v is RecordFormView) { FocusField(row); return; }
        v.Refresh();
        View? next = v.Open(row);
        switch (next)
        {
            case null: Say("Nothing to open here."); break;
            case RecordFormView form: ShowForm(form); FocusField(0); break;
            default:
                _list.Add(next);
                _quiet = true;
                try { FilterBox.Text = ""; } finally { _quiet = false; }
                RenderList(keepSelection: false);
                break;
        }
    }

    private void ListBack()
    {
        if (_list.Count <= 1) return;
        _list.RemoveAt(_list.Count - 1);
        RenderList(keepSelection: false);
    }

    private void PushList(View v, string message)
    {
        _list.Add(v);
        _quiet = true;
        try { FilterBox.Text = ""; } finally { _quiet = false; }
        RenderList(keepSelection: false);
        CentreTabs.SelectedIndex = 0;
        Say(message);
    }

    // =================================================================================================================
    // The record form (properties)
    // =================================================================================================================

    private void ShowForm(View form)
    {
        _form.Clear();
        _form.Add(form);
        _focusField = -1;
        RenderForm();
        MapFollowForm(form);
    }

    private void RenderForm()
    {
        FormHost.Children.Clear();
        View? f = TopForm;
        FormBackButton.IsEnabled = _form.Count > 1;
        if (f is null) { FormCrumb.Text = ""; return; }
        FormCrumb.Text = string.Join("  /  ", _form.Select(x => x.Crumb));
        if (f is RecordFormView rf)
        {
            for (int i = 0; i < rf.Count; i++) FormHost.Children.Add(FieldRow(rf, i));
            if (rf.Count == 0) FormHost.Children.Add(new TextBlock { Text = "This record has no schema fields.", Foreground = Dialogs.Brush("Muted") });
        }
        else
        {
            FormHost.Children.Add(new TextBlock { Text = f.Header, Classes = { "ColumnHeader" } });
            for (int i = 0; i < f.Count; i++) FormHost.Children.Add(new TextBlock { Text = f.Row(i), FontFamily = (FontFamily)this.FindResource("MonoFont")!, FontSize = 11.5 });
            FormHost.Children.Add(new TextBlock { Text = "A map is edited as a whole from its field (raw JSON); its entries are read-only here.", Classes = { "FieldState" }, TextWrapping = TextWrapping.Wrap });
        }
    }

    /// <summary>The text an editor starts from: the decoded string, a container as one line of JSON, else the literal as written (the console editor's F2 rule).</summary>
    private string? CurrentText(FormField f)
    {
        CaseDocument d = S!.Documents[f.Document];
        JsonSourceNode? obj = d.Exists ? d.Text.Resolve(f.ObjectPointer) : null;
        JsonSourceNode? v = obj is { Kind: JsonSourceKind.Object } ? obj.FindMember(f.Spec.Name, d.KeyComparer)?.Value : null;
        return v switch
        {
            null => null,
            { Kind: JsonSourceKind.String } => v.StringValue!,
            { IsContainer: true } => JsonLayout.Format(JsonFresh.FromElement(d.Text.ElementOf(v)), null, "", " "),
            _ => d.Text.RawText(v),
        };
    }

    private Control FieldRow(RecordFormView rf, int i)
    {
        string rowText = rf.Row(i);   // the console form row: label (38), value (30), state
        string state = rowText.Length > 68 ? rowText[68..].Trim() : "";
        FormField? ff = rf.FieldAt(i);
        string label = ff?.Spec.Title ?? rowText[..Math.Min(38, rowText.Length)].Trim();
        string? help = rf.HelpLine(i);
        int index = i;

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("165,*,Auto"), ColumnSpacing = 6 };
        var labelBlock = new TextBlock { Text = label, Classes = { "FieldLabel" } };
        if (ff?.Spec.Required == true) labelBlock.FontWeight = FontWeight.SemiBold;
        ToolTip.SetTip(labelBlock, help);
        grid.Children.Add(labelBlock);

        Control editor;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3 };
        if (ff is null)
        {
            editor = new TextBlock { Text = rowText.Length > 38 ? rowText[38..Math.Min(68, rowText.Length)].Trim() : "", Foreground = Dialogs.Brush("Muted"), VerticalAlignment = VerticalAlignment.Center };
        }
        else if (rf.Descends(i))
        {
            string summary = rowText.Length > 38 ? rowText[38..Math.Min(68, rowText.Length)].Trim() : "";
            var open = new Button { Content = "OPEN  " + summary, Classes = { "FlatBtn" }, HorizontalAlignment = HorizontalAlignment.Left };
            open.Click += (_, _) => OpenNested(rf, index);
            editor = open;
        }
        else if (ff.Spec.Kind is FieldKind.Enum or FieldKind.Boolean)
        {
            IReadOnlyList<string> values = ff.Spec.Kind == FieldKind.Boolean ? new[] { "true", "false" } : ff.Spec.EnumTexts;
            var choices = new List<string> { "(absent: " + ff.Spec.AbsentText + ")" };
            choices.AddRange(values);
            string? now = CurrentText(ff);
            int at = now is null ? 0 : choices.IndexOf(now);
            // #1471: a stored value the schema does not list is shown as itself, marked invalid, never as absent (choosing the
            // absent entry would then look like a no-op and silently delete it). Choosing it again changes nothing.
            int invalidAt = -1;
            if (now is not null && at < 0)
            {
                invalidAt = choices.Count;
                choices.Add("(invalid: " + now + ")");
                at = invalidAt;
            }
            var combo = new ComboBox { ItemsSource = choices, HorizontalAlignment = HorizontalAlignment.Stretch, FontFamily = (FontFamily)this.FindResource("MonoFont")!, FontSize = 11.5 };
            combo.SelectedIndex = at < 0 ? 0 : at;
            combo.SelectionChanged += (_, _) =>
            {
                if (_quiet || combo.SelectedIndex < 0 || combo.SelectedIndex == invalidAt) return;
                Apply(combo.SelectedIndex == 0
                    ? CaseOps.ResetField(S!, ff.Document, ff.ObjectPointer, ff.Spec.Name)
                    : CaseOps.SetField(S!, ff.Document, ff.ObjectPointer, ff.Spec.Name, choices[combo.SelectedIndex]));
            };
            combo.GotFocus += (_, _) => FieldFocused(index, help);
            editor = combo;
        }
        else
        {
            string? now = CurrentText(ff);
            var box = new TextBox { Text = now ?? "", Watermark = "absent: " + ff.Spec.AbsentText, Classes = { "FieldValue" } };
            if (now is null) box.Classes.Add("Absent");
            ToolTip.SetTip(box, help);
            void Commit()
            {
                string text = box.Text ?? "";
                if (string.Equals(text, now ?? "", StringComparison.Ordinal)) return;
                if (now is null && text.Length == 0) return;
                OpResult r = CaseOps.SetField(S!, ff.Document, ff.ObjectPointer, ff.Spec.Name, text);
                if (!r.Ok)
                {
                    box.Classes.Add("Bad");
                    ToolTip.SetTip(box, r.Message);
                    Say(r.Message, error: true);
                    return;
                }
                now = text;
                Apply(r);
            }
            box.KeyDown += (_, e) =>
            {
                if (Dialogs.IsEnter(e)) { Commit(); e.Handled = true; }
                else if (e.Key == Key.Escape) { box.Text = now ?? ""; box.Classes.Remove("Bad"); Say("Edit cancelled."); e.Handled = true; }
            };
            box.LostFocus += (_, _) => Commit();
            box.GotFocus += (_, _) => FieldFocused(index, help);
            editor = box;

            if (ff.Spec.IsBusReference)
            {
                var jump = new Button { Content = "BUS", Classes = { "FlatBtn" }, Padding = new Thickness(6, 2) };
                ToolTip.SetTip(jump, "Go to the bus this field names");
                jump.Click += (_, _) => { if (JsonLiteral.TryParseInt32(box.Text ?? "", out int id, out _)) GoToBus(id); };
                buttons.Children.Add(jump);
            }
        }
        if (ff is not null && !rf.Descends(i))
        {
            var reset = new Button { Content = "x", Classes = { "FlatBtn" }, Padding = new Thickness(7, 2), IsEnabled = CurrentText(ff) is not null };
            ToolTip.SetTip(reset, "Reset to absent: " + ff.Spec.AbsentText);
            reset.Click += (_, _) => Apply(CaseOps.ResetField(S!, ff.Document, ff.ObjectPointer, ff.Spec.Name));
            buttons.Children.Add(reset);
        }
        Grid.SetColumn(editor, 1);
        Grid.SetColumn(buttons, 2);
        grid.Children.Add(editor);
        grid.Children.Add(buttons);

        var stack = new StackPanel { Spacing = 0, Tag = editor };
        stack.Children.Add(grid);
        if (state.Length > 0) stack.Children.Add(new TextBlock { Text = state, Classes = { "FieldState" }, Margin = new Thickness(171, 0, 0, 2) });
        return stack;
    }

    private void FieldFocused(int index, string? help)
    {
        _focusField = index;
        FieldHelp.Text = help ?? "";
    }

    private void FocusField(int index)
    {
        if (index < 0 || index >= FormHost.Children.Count) return;
        if (FormHost.Children[index] is StackPanel { Tag: Control c }) { c.Focus(); c.BringIntoView(); }
    }

    private void OpenNested(RecordFormView rf, int row)
    {
        rf.Refresh();
        switch (rf.Open(row))
        {
            case RecordFormView or MapView:
                _form.Add(rf.Open(row)!);
                _focusField = -1;
                RenderForm();
                break;
            case View list:
                PushList(list, "The nested list is in RECORDS; select a row to edit it.");
                break;
        }
    }

    private void ResetFocusedField()
    {
        if (TopForm is RecordFormView rf && rf.FieldAt(_focusField) is FormField f) Apply(CaseOps.ResetField(S!, f.Document, f.ObjectPointer, f.Spec.Name));
        else Say("Reset applies to the field being edited; click into a field first.");
    }

    private void OpenTarget(int doc, string pointer)
    {
        CaseDocument d = S!.Documents[doc];
        if (!d.Exists && d.Spec is { IsArray: true }) return;
        ShowForm(new RecordFormView(S, doc, pointer, d.FileName + " " + (pointer.Length == 0 ? "(root)" : pointer)));
    }

    // =================================================================================================================
    // Operations (every one is Core's CaseOps; the window asks the questions the console editor asks on its message line)
    // =================================================================================================================

    /// <summary>Show an operation's outcome and refresh every panel. Refusals are errors; a first change to a bundled case says so once.</summary>
    private void Apply(OpResult r)
    {
        // #434: the operation messages name the console editor's undo key (U); the window's undo is Ctrl+Z.
        string text = r.MessageFor("Ctrl+Z");
        if (r.Changed && S!.IsBundled && !_bundledWarned)
        {
            _bundledWarned = true;
            text += " Note: this is a Bundled Network; tests and docs pin its numbers.";
        }
        Say(text, !r.Ok);
        // After the focus has settled (a LostFocus commit runs before the next box gets the focus).
        Dispatcher.UIThread.Post(() => RefreshAll(r.Select));
    }

    private void RefreshAll(RecordRef? select)
    {
        if (S is null) { UpdateChrome(); return; }
        while (_form.Count > 0 && _form[^1].IsGone) _form.RemoveAt(_form.Count - 1);
        while (_list.Count > 1 && _list[^1].IsGone) _list.RemoveAt(_list.Count - 1);
        int focus = _focusField;
        RefreshTree();
        RenderList(keepSelection: true);
        if (select is RecordRef r && TopList is View v && v.RowOf(r) is int row && row >= 0) SelectRow(row);
        RenderForm();
        if (focus >= 0) FocusField(focus);
        UpdateChrome();
        MapEdited();
    }

    private RecordRef? CurrentRecord()
    {
        if (TopList is View v && v.RecordAt(CurrentRow) is RecordRef r) return r;
        if (TopForm is RecordFormView form && _form.Count == 1)
        {
            RecordRef f = CaseOps.RefOf(S!.Documents[form.Document], form.ObjectPointer);
            if (f.Index >= 0 && S.CollectionAt(f.Document, f.ArrayPointer) is not null) return f;
        }
        return null;
    }

    private void Undo()
    {
        if (S is not { CanUndo: true }) { Say("Nothing to undo."); return; }
        Say("Undone: " + S.Undo() + " (Ctrl+Y redoes).");
        RefreshAll(null);
    }

    private void Redo()
    {
        if (S is not { CanRedo: true }) { Say("Nothing to redo."); return; }
        Say("Redone: " + S.Redo());
        RefreshAll(null);
    }

    /// <summary>
    /// Add (the console editor's rule): where the list says (AddContext, with its presets), a new bus gets id = largest
    /// + 1, and the required members the context does not supply are asked for, with the name first when it is optional.
    /// </summary>
    private async Task AddAsync()
    {
        if (S is null) return;
        if (TopList?.AddHere(CurrentRow) is not AddContext ctx) { Say("Add puts a record in a list: choose a section (or a station, a voltage level) first.", error: true); return; }
        CaseDocument d = S.Documents[ctx.Document];
        RecordShape? shape = CaseOps.ItemShape(S, d, ctx.ArrayPointer);
        if (shape is null) { Say("This list does not hold records.", error: true); return; }
        var values = new List<KeyValuePair<string, string>>(ctx.Presets);
        if (CaseOps.KeyField(S, ctx.Document, ctx.ArrayPointer) == "id" && !values.Any(v => v.Key == "id"))
            values.Add(new("id", (ReferenceIndex.Build(S).MaxBusId + 1).ToString(CultureInfo.InvariantCulture)));
        var ask = shape.Fields.Where(f => f.Required && !values.Any(v => v.Key == f.Name)).ToList();
        if (shape.Field("name") is FieldSpec name && !name.Required && !values.Any(v => v.Key == "name")) ask.Insert(0, name);

        string intro = values.Count == 0 ? "Required members are marked *." : "Set from where you are: " + string.Join(", ", values.Select(v => v.Key + " = " + v.Value)) + ". Required members are marked *.";
        IReadOnlyList<string>? typed = ask.Count == 0 ? Array.Empty<string>() : await Dialogs.AskFields(this, "New " + shape.Title.ToLowerInvariant(), intro,
            ask.Select(f => (f.Title + (f.Required ? " *" : ""), "", (string?)(f.Name + ": " + f.Description))).ToList(),
            vals =>
            {
                for (int i = 0; i < ask.Count; i++)
                    if (ask[i].Required && vals[i].Length == 0) return $"{ask[i].Title} is required.";
                return null;
            });
        if (typed is null) { Say("Add abandoned."); return; }
        for (int i = 0; i < ask.Count; i++)
            if (typed[i].Length > 0) values.Add(new(ask[i].Name, typed[i]));
        Apply(CaseOps.AddRecord(S, ctx.Document, ctx.ArrayPointer, ctx.InsertAt, values));
    }

    private void Duplicate()
    {
        if (S is null) return;
        if (CurrentRecord() is RecordRef r) Apply(CaseOps.DuplicateRecord(S, r));
        else Say("Duplicate copies a record of a list; select one first.", error: true);
    }

    private async Task DeleteAsync()
    {
        if (S is null) return;
        if (CurrentRecord() is not RecordRef r) { Say("Delete removes a record of a list; select one first.", error: true); return; }
        CaseDocument d = S.Documents[r.Document];
        JsonSourceNode? rec = d.Exists ? d.Text.Resolve(r.Pointer) : null;
        if (rec is null) { Say("There is no record here.", error: true); return; }
        string what = RecordRead.Describe(d, rec, r.Index);
        IReadOnlyList<ReferenceIndex.Referrer> refs = CaseOps.ReferrersOf(S, r);
        string a = await Dialogs.Ask(this, "Delete", $"Delete {what}?" + (refs.Count > 0 ? $" {refs.Count} record(s) refer to it (the save gate will say if that breaks the case)." : ""),
            new[] { "DELETE", "KEEP" }, "KEEP", refs.Select(x => x.What + "  (" + x.Field + ")").ToList());
        if (a == "DELETE") Apply(CaseOps.DeleteRecord(S, r));
        else Say("Kept.");
    }

    private async Task RenameAsync()
    {
        if (S is null) return;
        if (TopList?.StationAt(CurrentRow) is Station st)
        {
            string? name = await Dialogs.AskText(this, "Rename station", $"New name for '{st.DisplayName}' ({st.Units.Count} units)", st.Name ?? "");
            if (name is not null) Apply(CaseOps.RenameStation(S, st, name));
            return;
        }
        if (CurrentRecord() is not RecordRef r || CaseOps.KeyField(S, r.Document, r.ArrayPointer) is not string key)
        {
            Say("Rename works on a station, or the key of a bus, line, transformer or asset class.", error: true);
            return;
        }
        CaseDocument d = S.Documents[r.Document];
        JsonSourceNode? rec = d.Text.Resolve(r.Pointer);
        JsonSourceNode? current = rec is null ? null : RecordRead.Member(rec, key, d.KeyComparer);
        string now = current is null ? "" : current.Kind == JsonSourceKind.String ? current.StringValue! : d.Text.RawText(current);
        string? text = await Dialogs.AskText(this, "Rename " + key, $"New {key} (every reference follows)", now);
        if (text is null) return;
        OpResult preview = CaseOps.RenameKey(S, r, text, dryRun: true);
        if (!preview.Ok) { Say(preview.Message, error: true); return; }
        if (preview.Message.EndsWith("unchanged.", StringComparison.Ordinal)) { Say(preview.Message); return; }
        string a = await Dialogs.Ask(this, "Rename " + key, preview.Message + " Go ahead?", new[] { "RENAME", "CANCEL" }, "CANCEL");
        if (a == "RENAME") Apply(CaseOps.RenameKey(S, r, text));
        else Say("Not renamed.");
    }

    private void WhereUsed()
    {
        if (S is null) return;
        if (CurrentRecord() is not RecordRef r) { Say("Where used lists what refers to a record; select one first.", error: true); return; }
        IReadOnlyList<ReferenceIndex.Referrer> refs = CaseOps.ReferrersOf(S, r);
        CaseDocument d = S.Documents[r.Document];
        string what = RecordRead.Describe(d, d.Text.Resolve(r.Pointer)!, r.Index);
        if (refs.Count == 0) { Say($"Nothing refers to {what}."); return; }
        PushList(new TextListView(S, "Where used: " + what, $"{refs.Count} reference(s); select one to edit it",
            refs.Select(x => x.What + "  (" + x.Field + ")").ToList(),
            refs.Select(x => ((int, string)?)(x.Record.Document, x.Record.Pointer)).ToList()), "");
    }

    /// <summary>Find a name in every section (the console editor's F: name, or transformer for a tap changer, contains the text).</summary>
    private async Task FindAsync()
    {
        if (S is null) return;
        string? text = await Dialogs.AskText(this, "Find", "Name contains (any case)", "");
        if (string.IsNullOrEmpty(text)) return;
        var lines = new List<string>();
        var targets = new List<(int Doc, string Pointer)?>();
        foreach (RecordCollection c in S.Collections)
        {
            CaseDocument d = S.Documents[c.Document];
            if (S.ArrayOf(c) is not JsonSourceNode root) continue;
            for (int i = 0; i < root.Elements.Count; i++)
            {
                JsonSourceNode rec = root.Elements[i];
                string? name = RecordRead.Str(rec, "name", d.KeyComparer) ?? RecordRead.Str(rec, "transformer", d.KeyComparer);
                if (name is null || !name.Contains(text, StringComparison.OrdinalIgnoreCase)) continue;
                lines.Add(RecordRead.Describe(d, rec, i, d.Spec is null ? c.ArrayPointer : ""));
                targets.Add((d.Id, c.ArrayPointer + "/" + i.ToString(CultureInfo.InvariantCulture)));
            }
        }
        PushList(new TextListView(S, $"Find '{text}'", "record", lines, targets), $"{lines.Count} record(s) named like '{text}'.");
    }

    private async Task GotoBusAsync()
    {
        if (S is null) return;
        string? text = await Dialogs.AskText(this, "Go to bus", "Bus id", "");
        if (text is null) return;
        if (!JsonLiteral.TryParseInt32(text, out int id, out string why)) { Say(why, error: true); return; }
        GoToBus(id);
    }

    private void GoToBus(int id)
    {
        ReferenceIndex ix = ReferenceIndex.Build(S!);
        if (!ix.Buses.TryGetValue(id, out RecordRef bus)) { Say($"There is no bus {id}.", error: true); return; }
        ShowForm(new RecordFormView(S!, bus.Document, bus.Pointer, "bus " + id.ToString(CultureInfo.InvariantCulture)));
        Say("");
    }

    // =================================================================================================================
    // Chrome: title, header, lamp, status bar
    // =================================================================================================================

    private void Say(string message, bool error = false, bool warning = false)
    {
        MessageText.Text = message;
        MessageText.Foreground = Dialogs.Brush(error ? "Red" : warning ? "Amber" : "Text");
        ToolTip.SetTip(MessageText, message);
    }

    private void UpdateChrome()
    {
        bool open = S is not null;
        foreach (MenuItem m in new[] { SaveItem, SaveAsItem, CheckItem, CloseCaseItem, UndoItem, RedoItem, AddItem, DuplicateItem, DeleteItem, RenameItem, ResetItem, NormaliseItem, FilterItem, FindItem, GotoBusItem, WhereUsedItem, BackItem })
            m.IsEnabled = open;
        foreach (Button b in new[] { AddButton, DuplicateButton, DeleteButton, RenameButton, WhereUsedButton }) b.IsEnabled = open;
        FilterBox.IsEnabled = open;
        if (S is not CaseSession s)
        {
            Title = "GridSim case editor  -  v" + BuildInfo.Version;
            CasePathText.Text = "none open - File, Open (Ctrl+O)";
            FormatText.Text = "-";
            LicenceText.Text = "-";
            StatusLamp.Fill = Dialogs.Brush("Muted");
            StatusText.Text = "NO CASE";
            HistoryText.Text = "";
            return;
        }
        int dirty = s.DirtyDocuments.Count();
        Title = $"GridSim case editor  -  {_ws!.Path}{(dirty > 0 ? "  *" : "")}  -  v{BuildInfo.Version}";
        CasePathText.Text = _ws.Path;
        ToolTip.SetTip(CasePathText, _ws.Path);
        FormatText.Text = _ws.FormatText.ToUpperInvariant() + (s.IsBundled ? "  (BUNDLED)" : "");
        LicenceText.Text = _ws.LicenceText;
        ToolTip.SetTip(LicenceText, _ws.LicenceText);
        bool problems = s.Preflight.LoaderError is not null || s.Preflight.SchemaErrorCount > 0;
        (string lamp, string text) = dirty > 0 ? ("Amber", $"MODIFIED ({dirty} FILE{(dirty == 1 ? "" : "S")})")
            : problems ? ("Red", "PROBLEMS (F9)")
            : ("Green", "SAVED");
        StatusLamp.Fill = Dialogs.Brush(lamp);
        StatusText.Text = text;
        UndoItem.Header = s.UndoDescription is string u ? "_Undo: " + u : "_Undo";
        RedoItem.Header = s.RedoDescription is string r ? "_Redo: " + r : "_Redo";
        HistoryText.Text = $"undo {s.UndoDepth}  |  {s.Documents.Count(d => d.Exists)} file(s)  |  {s.BusCount} bus(es)";
    }

    private const string KeysText =
        "Ctrl+O open a case folder;  Ctrl+Shift+O open a v2 manifest or network file\n" +
        "Ctrl+S (or F10) save through the gate;  Ctrl+Shift+S save as;  F9 check without writing;  Ctrl+W close the case\n" +
        "Ctrl+Z undo;  Ctrl+Y (or Ctrl+Shift+Z) redo\n" +
        "Ctrl+N add a record;  Ctrl+D duplicate;  Ctrl+Delete (Delete in the list) delete;  F2 rename;  Ctrl+L normalise spelling\n" +
        "Ctrl+F filter the list;  Ctrl+Shift+F find a name everywhere;  Ctrl+G go to a bus;  Ctrl+U where used\n" +
        "In the list: Enter or double-click opens, Backspace or Alt+Left goes up.  In a field: Enter applies, Esc puts the value back.";

    private static string AboutText =>
        BuildInfo.DisplayLine + "\n\nGridSim case editor (desktop). The case-editing engine and the save gate are GridSim.Core's; the views are the console " +
        "editor's. This build uses a static GridSim.Core from v2.1.174-RC-5.\n\nIt sends nothing anywhere: no telemetry, no analytics, no update check.";
}
