using System.Reflection;
using System.Text.RegularExpressions;
using GridSim.Ui.Dashboard;
using GridSim.Ui.Tabs.Inspector;
using GridSim.Ui.Tabs.InverterFleet;
using GridSim.Ui.Tabs.Machine;
using GridSim.Ui.Tabs.MachineEngineer;
using Xunit;

namespace GridSim.App.Tests;

/// <summary>
/// UI programme Phase 1.6 (second tab batch): each ported view (src/GridSim.App/Tabs/*.axaml) documents its one line
/// feed in its code-behind, and the main window really wires it that way. (The tests that read the WPF views and
/// compared their bindings and texts with these views went with the WPF app, 2026-11-30.)
/// </summary>
public sealed class TabsBatch2ViewParityTests
{
    private static string RepoRoot()
    {
        for (DirectoryInfo? d = new(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "GridSim.slnx"))) return d.FullName;
        throw new InvalidOperationException("The GridSim checkout (GridSim.slnx) was not found above " + AppContext.BaseDirectory);
    }

    private static string Read(params string[] parts)
    {
        string path = Path.Combine(new[] { RepoRoot() }.Concat(parts).ToArray());
        Assert.True(File.Exists(path), "missing " + path);
        return File.ReadAllText(path);
    }

    public static TheoryData<string> Views => new() { "GenerationView", "MachineView", "MachineEngineerView", "InverterFleetView", "InspectorView" };

    [Theory]
    [MemberData(nameof(Views))]
    public void Each_view_code_behind_documents_its_one_line_feed(string view)
    {
        // Test retargeted 2026-10-20 (UI programme integration): the tabs are now wired into the main window, and THE
        // MACHINE, MECHANICAL and INVERTER FLEET no longer feed themselves (their documented "<view>.Attach(viewModel.Run)"
        // line and the Attach method are gone): each is bound in MainWindow.axaml to the TabModels model the dashboard's
        // tab hooks feed, and GENERATION & INERTIA is given the window's dashboard model in MainWindow.axaml.cs. The
        // assertions are unchanged in kind (the code-behind starts with its feed note and documents its one line, the
        // header now carrying the integration date) and strengthened: the documented line must also be the wiring the
        // window really has (the same element in MainWindow.axaml, the same statement in MainWindow.axaml.cs), and a
        // view fed by the hooks must not keep any way of feeding itself (no Attach, no TabRunFeed).
        string code = Read("src", "GridSim.App", "Tabs", view + ".axaml.cs");
        Assert.StartsWith("// HOW TO FEED (UI programme Phase 1.6; integrated 2026-10-20).", code, StringComparison.Ordinal);
        string windowXaml = Read("src", "GridSim.App", "MainWindow.axaml");
        string windowCode = Read("src", "GridSim.App", "MainWindow.axaml.cs");
        (string documented, string wired, string where) = view switch
        {
            "GenerationView" => ("//     GenerationTab.Model = viewModel.Dashboard;", "GenerationTab.Model = _vm.Dashboard;", windowCode),
            "InspectorView" => ("//     InspectorView.Model = machineEngineerView.Model.Inspector;", "Inspector.Model = m.Inspector;",
                Read("src", "GridSim.App", "Tabs", "MachineEngineerView.axaml.cs")),
            "MachineView" => Bound("MachineView", "MachineTab", "Machine"),
            "MachineEngineerView" => Bound("MachineEngineerView", "MechanicalTab", "Mechanical"),
            "InverterFleetView" => Bound("InverterFleetView", "InverterFleetTab", "InverterFleet"),
            _ => throw new ArgumentOutOfRangeException(nameof(view), view, "not a second-batch view"),
        };
        Assert.Contains(documented, code, StringComparison.Ordinal);
        Assert.Contains(wired, where, StringComparison.Ordinal);
        Assert.DoesNotContain("TabRunFeed", code, StringComparison.Ordinal);
        Assert.DoesNotContain("public void Attach(", code, StringComparison.Ordinal);

        // A hook-fed tab: documented as the window's element, and the window has exactly that element.
        (string, string, string) Bound(string type, string name, string tab)
        {
            string element = $"<tabs:{type} x:Name=\"{name}\" DataContext=\"{{Binding Tabs.{tab}}}\" />";
            return ("//     " + element, element, windowXaml);
        }
    }
}
