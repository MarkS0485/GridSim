using GridSim.Core.IO.Json.CaseEditing;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// #434: the case editor GUI's message line names its own undo command (Ctrl+Z), not the console editor's key (U) that
/// Core's operation messages carry; the console text is unchanged.
/// </summary>
public sealed class Bug434GuiUndoHintTests
{
    [Fact]
    public void The_undo_hint_is_renamed_for_another_front_end_and_nothing_else_changes()
    {
        OpResult done = OpResult.Done("params.ratedCurrentA 4000 -> 4500 (U to undo).");
        Assert.Equal("params.ratedCurrentA 4000 -> 4500 (U to undo).", done.Message);
        Assert.Equal("params.ratedCurrentA 4000 -> 4500 (Ctrl+Z to undo).", done.MessageFor("Ctrl+Z"));
        Assert.Equal("Duplicated x. (Ctrl+Z to undo)", OpResult.Done("Duplicated x. (U to undo)").MessageFor("Ctrl+Z"));
        Assert.Equal("Nothing to do.", OpResult.NoChange("Nothing to do.").MessageFor("Ctrl+Z"));
        Assert.Equal("U is not a bus.", OpResult.Refused("U is not a bus.").MessageFor("Ctrl+Z"));
    }

    [Fact]
    public void The_gui_shows_operation_messages_with_its_own_undo_command()
    {
        string src = File.ReadAllText(Path.Combine(CliProcess.Root(), "src", "GridSim.SchemaEditor.Gui", "MainWindow.axaml.cs"));
        Assert.Contains("string text = r.MessageFor(\"Ctrl+Z\");", src, StringComparison.Ordinal);
        Assert.Contains("InputGesture=\"Ctrl+Z\"", File.ReadAllText(Path.Combine(CliProcess.Root(), "src", "GridSim.SchemaEditor.Gui", "MainWindow.axaml")), StringComparison.Ordinal);
    }
}
