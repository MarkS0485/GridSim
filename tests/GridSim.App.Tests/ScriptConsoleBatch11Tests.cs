using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using GridSim.App.Scripting;
using GridSim.Scripting;
using Xunit;

namespace GridSim.App.Tests;

/// <summary>
/// GPT bug hunt, batch 11 (2026-12-05): the desktop Script Console. A run record never overwrites an earlier one (#673), a
/// run record that cannot be written still ends the session cleanly (#682), closing the console while a statement runs
/// leaves the recording open until it finishes (#672), and a line typed while a statement runs stays in the box (#806).
/// </summary>
public sealed class ScriptConsoleBatch11Tests
{
    private static ScriptConsoleViewModel Make(TempFolder temp) => new(temp.Path, temp.File("sessions"));

    [Fact]
    public async Task Bug673_a_second_run_of_the_same_script_name_keeps_the_first_record()
    {
        using var temp = new TempFolder();
        string script = temp.File("same.gss");
        File.WriteAllText(script, "GRAMMAR 1\nLET a = 1 MW\n");
        using ScriptConsoleViewModel vm = Make(temp);
        await vm.RunFileAsync(script);
        string first = temp.File(Path.Combine("sessions", "same.run.json"));
        Assert.True(File.Exists(first));
        byte[] firstBytes = File.ReadAllBytes(first);

        File.WriteAllText(script, "GRAMMAR 1\nLET b = 2 MW\n");
        await vm.RunFileAsync(script);
        string second = temp.File(Path.Combine("sessions", "same-2.run.json"));
        Assert.True(File.Exists(second));
        Assert.Equal(firstBytes, File.ReadAllBytes(first));   // the earlier record is untouched
        Assert.Contains("same-2.run.json", vm.StatusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Bug682_a_run_record_that_cannot_be_written_still_ends_the_session()
    {
        using var temp = new TempFolder();
        using ScriptConsoleViewModel vm = Make(temp);
        await vm.SubmitAsync("LET a = 1 MW");
        string gss = vm.SessionGssPath!;
        Directory.CreateDirectory(Path.ChangeExtension(gss, ".run.json"));   // the record's name is taken by a folder

        ConsoleRecording? done = vm.EndSession();
        Assert.NotNull(done);
        Assert.Null(vm.SessionGssPath);
        Assert.Null(vm.SessionRunRecordPath);
        Assert.Contains("could not be written", vm.StatusText, StringComparison.Ordinal);
        Assert.Equal(done!.GssBytes, File.ReadAllBytes(gss));   // the recording itself is closed and complete

        await vm.SubmitAsync("LET b = 2 MW");   // a new session starts
        Assert.NotNull(vm.SessionGssPath);
        Assert.NotEqual(gss, vm.SessionGssPath);
    }

    [Fact]
    public async Task Bug672_disposing_while_a_statement_runs_records_the_session_when_it_ends()
    {
        using var temp = new TempFolder();
        using ScriptConsoleViewModel vm = Make(temp);
        using var inGate = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        await vm.SubmitAsync("LET a = 1 MW");
        string gss = vm.SessionGssPath!;
        vm.Gate = (_, _) => { inGate.Set(); release.Wait(TimeSpan.FromSeconds(30)); return null; };
        // The gate is read when a session starts; this session already has its own (none), so end it and start one with it.
        vm.EndSession();
        Task running = vm.SubmitAsync("LET b = 2 MW");
        Assert.True(inGate.Wait(TimeSpan.FromSeconds(30)));
        string live = vm.SessionGssPath!;
        Assert.NotEqual(gss, live);

        vm.Dispose();   // the window closing while the statement runs
        Assert.True(vm.IsBusy);
        release.Set();
        await running;   // the statement writes to its recording: never to a closed one

        Assert.False(vm.IsBusy);
        Assert.Null(vm.SessionGssPath);
        Assert.True(File.Exists(Path.ChangeExtension(live, ".run.json")));
        Assert.Contains("LET b = 2 MW", File.ReadAllText(live), StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task Bug806_a_line_typed_while_a_statement_runs_stays_in_the_input_box()
    {
        using var temp = new TempFolder();
        ScriptConsoleViewModel vm = Make(temp);
        using var inGate = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        vm.Gate = (_, _) => { inGate.Set(); release.Wait(TimeSpan.FromSeconds(30)); return null; };
        var w = new ScriptConsoleWindow(vm);
        w.Show();
        try
        {
            Task first = vm.SubmitAsync("LET a = 1 MW");
            Assert.True(inGate.Wait(TimeSpan.FromSeconds(30)));
            TextBox input = w.FindControl<TextBox>("InputBox")!;
            input.Text = "LET b = 2 MW";
            await w.SendAsync();
            Assert.Equal("LET b = 2 MW", input.Text);   // refused while busy, so not lost
            Assert.Contains("already running", vm.StatusText, StringComparison.Ordinal);
            release.Set();
            await first;
        }
        finally
        {
            release.Set();
            w.Close();
        }
    }
}
