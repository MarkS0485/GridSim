using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace GridSim.SchemaEditor.Gui;

/// <summary>
/// The editor's small modal dialogs (Avalonia has no message box): a question with buttons, a line of text, and a set
/// of fields (Add). Built in code in the control-room look: a Panel-coloured window, a cyan header, flat buttons.
/// Enter takes the default button, Esc the cancel one.
/// </summary>
internal static class Dialogs
{
    /// <summary>Ask a question; returns the chosen button's text, or <paramref name="cancel"/> when the window is closed or Esc pressed.</summary>
    public static async Task<string> Ask(Window owner, string title, string message, IReadOnlyList<string> buttons, string cancel, IReadOnlyList<string>? details = null)
    {
        string result = cancel;
        Window w = Shell(title, 560);
        var body = new StackPanel { Spacing = 10, Margin = new Thickness(18, 14) };
        body.Children.Add(Header(title));
        body.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
        if (details is { Count: > 0 })
        {
            var list = new StackPanel { Spacing = 2 };
            foreach (string d in details.Take(12)) list.Children.Add(new TextBlock { Text = d, TextWrapping = TextWrapping.Wrap, Foreground = Brush("Amber"), FontSize = 11.5 });
            if (details.Count > 12) list.Children.Add(new TextBlock { Text = $"... and {details.Count - 12} more", Foreground = Brush("Muted") });
            body.Children.Add(new ScrollViewer { Content = list, MaxHeight = 220 });
        }
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 0, 0) };
        for (int i = 0; i < buttons.Count; i++)
        {
            string text = buttons[i];
            var b = new Button { Content = text, IsDefault = i == 0, IsCancel = text == cancel };
            b.Classes.Add("FlatBtn");
            b.Click += (_, _) => { result = text; w.Close(); };
            row.Children.Add(b);
        }
        body.Children.Add(row);
        w.Content = body;
        await w.ShowDialog(owner);
        return result;
    }

    /// <summary>Show a message with one OK button.</summary>
    public static Task Tell(Window owner, string title, string message) => Ask(owner, title, message, new[] { "OK" }, "OK");

    /// <summary>Ask for one line of text; null when cancelled.</summary>
    public static async Task<string?> AskText(Window owner, string title, string label, string initial)
    {
        IReadOnlyList<string>? r = await AskFields(owner, title, null, new[] { (label, initial, (string?)null) });
        return r?[0];
    }

    /// <summary>Ask for several values (label, initial text, tool tip); null when cancelled. <paramref name="validate"/> returns an error to keep the dialog open.</summary>
    public static async Task<IReadOnlyList<string>?> AskFields(Window owner, string title, string? intro, IReadOnlyList<(string Label, string Initial, string? Tip)> fields, Func<IReadOnlyList<string>, string?>? validate = null)
    {
        IReadOnlyList<string>? result = null;
        Window w = Shell(title, 600);
        var body = new StackPanel { Spacing = 8, Margin = new Thickness(18, 14) };
        body.Children.Add(Header(title));
        if (intro is not null) body.Children.Add(new TextBlock { Text = intro, TextWrapping = TextWrapping.Wrap, Foreground = Brush("Muted") });
        var boxes = new List<TextBox>();
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("230,*"), RowSpacing = 6, ColumnSpacing = 10 };
        for (int i = 0; i < fields.Count; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var label = new TextBlock { Text = fields[i].Label, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
            var box = new TextBox { Text = fields[i].Initial };
            box.Classes.Add("FieldValue");
            if (fields[i].Tip is string tip) { ToolTip.SetTip(label, tip); ToolTip.SetTip(box, tip); }
            Grid.SetRow(label, i);
            Grid.SetRow(box, i);
            Grid.SetColumn(box, 1);
            grid.Children.Add(label);
            grid.Children.Add(box);
            boxes.Add(box);
        }
        body.Children.Add(grid);
        var error = new TextBlock { Foreground = Brush("Red"), TextWrapping = TextWrapping.Wrap, IsVisible = false };
        body.Children.Add(error);
        var ok = new Button { Content = "OK", IsDefault = true };
        var cancel = new Button { Content = "CANCEL", IsCancel = true };
        ok.Classes.Add("FlatBtn");
        cancel.Classes.Add("FlatBtn");
        ok.Click += (_, _) =>
        {
            var values = boxes.Select(b => b.Text ?? "").ToList();
            string? why = validate?.Invoke(values);
            if (why is not null) { error.Text = why; error.IsVisible = true; return; }
            result = values;
            w.Close();
        };
        cancel.Click += (_, _) => w.Close();
        body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { ok, cancel } });
        w.Content = body;
        w.Opened += (_, _) => { if (boxes.Count > 0) { boxes[0].Focus(); boxes[0].SelectAll(); } };
        await w.ShowDialog(owner);
        return result;
    }

    private static Window Shell(string title, double width) => new()
    {
        Title = title,
        Width = width,
        SizeToContent = SizeToContent.Height,
        CanResize = false,
        ShowInTaskbar = false,
        WindowStartupLocation = WindowStartupLocation.CenterOwner,
        Background = Brush("Panel"),
    };

    private static TextBlock Header(string title)
    {
        var t = new TextBlock { Text = title.ToUpperInvariant() };
        t.Classes.Add("PanelHeader");
        return t;
    }

    /// <summary>A palette brush by its key (Palette.axaml).</summary>
    public static IBrush Brush(string key)
        => Application.Current is { } app && app.TryGetResource(key, app.ActualThemeVariant, out object? v) && v is IBrush b ? b : Brushes.Gray;

    /// <summary>True when the key event is a plain Enter (no modifiers).</summary>
    public static bool IsEnter(KeyEventArgs e) => e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None;
}
