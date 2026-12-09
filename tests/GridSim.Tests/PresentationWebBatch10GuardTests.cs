using System.Collections.ObjectModel;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using GridSim.Core.IO;
using GridSim.Core.Model;
using GridSim.Core.PowerFlow;
using GridSim.Core.Presentation;
using GridSim.Core.Presentation.Workbench;
using GridSim.Core.Presentation.Workbench.Sld;
using GridSim.Web.Api;
using GridSim.Web.Sessions;
using GridSim.Web.Site;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// defect sweep, batch 10 (2026-12-05): GridSim.Core Presentation and GridSim.Web (components, sessions, API, site;
/// its SSO test went with the estate single sign-on, retired and removed 2026-12-06).
/// Each test names its tracker id. Every valid input renders and runs as before; these are malformed inputs that used to be
/// accepted (extreme plot data, invalid SVG sizes, stale colouring input, incomplete security.txt contacts), views a caller
/// could cast back to their backing collections, and web paths that leaked or mixed state.
/// </summary>
public sealed class PresentationWebBatch10GuardTests
{
    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "GridSim.slnx"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    private static string Src(params string[] parts) => File.ReadAllText(Path.Combine(new[] { Root(), "src" }.Concat(parts).ToArray()));

    // ------------------------------------------------------------------------------------------------ plots

    [Fact]
    public void Bug601_finite_data_whose_span_overflows_is_refused_before_any_tick_is_listed()
    {
        var series = new[] { new PlotSeriesData("s", new double[] { 0, 1 }, new double[] { -1e308, 1e308 }) };
        Assert.Throws<ArgumentException>(() => PlotBuilders.Lines("p", "t", "x", "y", series, false, false));
        // An ordinary span still gives its handful of ticks.
        PlotSpec ok = PlotBuilders.Lines("p", "t", "x", "y", new[] { new PlotSeriesData("s", new double[] { 0, 1 }, new double[] { -3, 7 }) }, false, false);
        Assert.InRange(ok.Panels[0].Y.Ticks.Count, 2, PlotBuilders.MaxLinearTicks);
    }

    [Fact]
    public void Bug603_a_log_axis_over_extreme_finite_data_keeps_finite_positive_bounds()
    {
        PlotBuilders.Scale tiny = PlotBuilders.BuildScale("y", true, new[] { double.Epsilon, 1.0 }, 0, 100, false, 5);
        Assert.True(tiny.Axis.Min > 0 && double.IsFinite(tiny.Axis.Min));
        PlotBuilders.Scale huge = PlotBuilders.BuildScale("y", true, new[] { 1.0, 1.7e308 }, 0, 100, false, 5);
        Assert.True(double.IsFinite(huge.Axis.Max) && huge.Axis.Max > 0);
        Assert.All(huge.Axis.Ticks, t => Assert.True(double.IsFinite(t.Value) && t.Value > 0));
        // An ordinary range is unchanged: 1 to 1000 is the decades 1, 10, 100, 1000.
        PlotBuilders.Scale plain = PlotBuilders.BuildScale("y", true, new[] { 1.0, 1000.0 }, 0, 100, false, 5);
        Assert.Equal(new[] { 1.0, 10.0, 100.0, 1000.0 }, plain.Axis.Ticks.Select(t => t.Value));
    }

    [Fact]
    public void Bug1390_a_pipe_inside_a_legend_entry_no_longer_shares_a_hash_with_two_entries()
    {
        var one = new PlotSpec("p", "t", 640, 400, [], ["A|B"]);
        var two = new PlotSpec("p", "t", 640, 400, [], ["A", "B"]);
        Assert.NotEqual(one.Sha256(), two.Sha256());
        // A legend without a pipe or a backslash is written as it was.
        Assert.Contains("legend\tA|B\n", two.Canonical(), StringComparison.Ordinal);
    }

    [Fact]
    public void Bug1391_svg_renderers_refuse_invalid_sizes()
    {
        Assert.Throws<ArgumentException>(() => PlotSvg.Render(new PlotSpec("p", "t", 0, 400, [], [])));
        Assert.Throws<ArgumentException>(() => PlotSvg.Render(new PlotSpec("p", "t", 640, double.NaN, [], [])));
        SldModel m = SldModel.From(IeeeCases.Case9());
        SldGeometry g = SldDiagrams.Build(m, SldLayoutMode.Auto).Geometry;
        Assert.Throws<ArgumentOutOfRangeException>(() => SldExport.ToSvg(g, null, "t", 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => SldExport.ToSvg(g, null, "t", double.PositiveInfinity));
        Assert.StartsWith("<svg ", SldExport.ToSvg(g), StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------------ tables, reports

    private static GridModel TwoUnits(string? name = null) => new()
    {
        Name = "two-units",
        BaseMva = 100,
        Buses = [new Bus(1, BusType.Slack), new Bus(2, BusType.Pq, Pd: 5)],
        Branches = [new Branch(1, 2, 0.01, 0.1)],
        Generators = [new Generator(1, 10, Pmax: 100, Name: name), new Generator(1, 20)],
    };

    [Fact]
    public void Bug1044_an_unbounded_member_makes_the_section_total_unknown_not_a_partial_sum()
    {
        ModelTableView v = ModelTable.Build(TwoUnits(), new ModelTableQuery(ModelElementKind.Generator));
        int pmax = v.Columns.ToList().FindIndex(c => c.Key == "pmax"), pg = v.Columns.ToList().FindIndex(c => c.Key == "pg");
        Assert.Null(v.Sections[0].Totals[pmax]);         // was 100: the unbounded second unit left out
        Assert.Equal(30.0, v.Sections[0].Totals[pg]);    // every unit has an output: the total is kept
    }

    [Fact]
    public void Bug1343_a_label_with_a_tab_or_line_break_stays_on_one_row()
    {
        ModelTableView v = ModelTable.Build(TwoUnits("G\t1\nX"), new ModelTableQuery(ModelElementKind.Generator));
        IReadOnlyList<string> lines = WorkbenchTextTables.Lines(v);
        Assert.Equal(v.AllRows.Count() + 2, lines.Count);
        Assert.All(lines, l => Assert.True(l.IndexOfAny(['\t', '\n', '\r']) < 0, l));
        Assert.Contains(lines, l => l.Contains("G\\t1\\nX", StringComparison.Ordinal));
    }

    [Fact]
    public void Bug1344_the_default_template_binds_every_series_of_a_plot()
    {
        const string result = """
            {"study":{"id":"s"},"plots":{"p":{"title":"T","xLabel":"x","yLabel":"y",
             "series":[{"name":"a","x":[0,1],"y":[0,1]},{"name":"b","x":[0,1],"y":[1,0]}]}}}
            """;
        ReportTemplate t = ReportTemplate.Parse(Encoding.UTF8.GetBytes(ReportTemplate.DefaultJson(Encoding.UTF8.GetBytes(result))));
        ReportPlotBlock[] plots = t.Sections.SelectMany(s => s.Blocks).OfType<ReportPlotBlock>().ToArray();
        Assert.Equal(new[] { "/plots/p/series/0/y", "/plots/p/series/1/y" }, plots.Select(b => b.YPath));
        Assert.Equal(new[] { "T", "T (b)" }, plots.Select(b => b.Title));
    }

    // ------------------------------------------------------------------------------------------------ read-only views

    [Fact]
    public void Bug741_bug1453_global_tables_are_read_only_views()
    {
        Assert.IsType<ReadOnlyCollection<(string, IReadOnlyList<string>)>>(InterconnectorCorridors.All);
        Assert.All(InterconnectorCorridors.All, c => Assert.IsType<ReadOnlyCollection<string>>(c.Members));
        Assert.IsType<ReadOnlyCollection<string>>(DesktopLaunchArgs.ValueFlags);
    }

    [Fact]
    public void Bug913_web_allow_lists_are_read_only_views()
    {
        Assert.IsType<ReadOnlyCollection<string>>(SessionManager.BridgeSources);
        Assert.IsType<ReadOnlyCollection<string>>(SessionManager.DefaultReplayCases);
        Assert.IsType<ReadOnlyCollection<string>>(SessionManager.ReadReplayCases("gb-full,uk"));
    }

    [Fact]
    public void Bug1454_project_state_is_read_only_and_a_kept_result_must_belong_to_a_study()
    {
        WorkbenchProject p = WorkbenchProject.WithDefaultStudies("case9", IeeeCases.Case9());
        Assert.IsType<ReadOnlyCollection<WorkbenchStudyDefinition>>(p.Studies);
        Assert.IsType<ReadOnlyDictionary<string, WorkbenchResult>>(p.Results);

        WorkbenchStudyDefinition def = WorkbenchStudyDefinition.Of("pf-2", WorkbenchStudies.PowerFlow, ("k", "v1"));
        p.AddStudy(def);
        ((Dictionary<string, string>)def.Parameters)["k"] = "v2";   // the caller's own dictionary
        Assert.Equal("v1", p.Studies.Single(s => s.Id == "pf-2").Parameters["k"]);

        Assert.Throws<ArgumentException>(() => p.Keep(new WorkbenchResult("no-such-study", WorkbenchStudies.PowerFlow, "CONVERGED", "x", null, [], [])));
        Assert.Throws<ArgumentException>(() => p.Keep(new WorkbenchResult("power-flow", "qv-curve", "OK", "x", null, [], [])));
        p.Keep(p.Evaluate("power-flow"));   // its own result is kept as before
        Assert.True(p.Results.ContainsKey("power-flow"));
    }

    // ------------------------------------------------------------------------------------------------ SCADA, SLD colouring

    [Fact]
    public void Bug1455_a_nan_frequency_is_an_alarm_not_in_band()
    {
        Assert.True(ScadaThresholds.IsFrequencyAlarm(double.NaN, 50.0));
        Assert.False(ScadaThresholds.IsFrequencyAlarm(50.0, 50.0));
    }

    [Fact]
    public void Bug706_a_colouring_input_made_for_another_diagram_is_refused()
    {
        SldModel m = SldModel.From(IeeeCases.Case9());
        SldGeometry g = SldDiagrams.Build(m, SldLayoutMode.Auto).Geometry;
        var stale = new SldColourInput { ElementLoadingPercent = new double[m.Elements.Count + 3] };
        Assert.Throws<ArgumentException>(() => SldColouring.Colour(m, g, SldColourMode.Loading, stale));
        var fits = new SldColourInput { ElementLoadingPercent = new double[m.Elements.Count] };
        Assert.Equal(g.Symbols.Count, SldColouring.Colour(m, g, SldColourMode.Loading, fits).Symbols.Count);
    }

    // ------------------------------------------------------------------------------------------------ web site

    [Theory]
    [InlineData("https://", false)]
    [InlineData("mailto:", false)]
    [InlineData("tel:", false)]
    [InlineData("mailto:@example.com", false)]
    [InlineData("tel:+44 20", false)]
    [InlineData("mailto:security@example.com", true)]
    [InlineData("https://www.example.com/security", true)]
    [InlineData("tel:+442071234567", true)]
    public void Bug772_a_security_txt_contact_must_be_a_complete_uri(string contact, bool ok) =>
        Assert.Equal(ok, SiteSettings.IsCompleteContactUri(contact));

    // ------------------------------------------------------------------------------------------------ sessions, sockets

    [Fact]
    public async Task Bug1366_a_session_error_is_scrubbed_of_server_paths_before_it_is_forwarded()
    {
        SimSession s = SimSession.CreateLive("t", "case9", "IEEE 9", IeeeCases.Case9(), holdSteady: true);
        try
        {
            var outbound = new SimOutbound();
            long gen = outbound.BeginSession();
            SimWebSocket.WireErrorForwarding(s, outbound, gen);
            s.SetErrorForTests(@"could not read C:\secret\runs\case9.json or /srv/gridsim/data/x.json");
            var sent = new List<object>();
            while (outbound.Reader.TryRead(out SimOutbound.Item item)) sent.AddRange(outbound.PrepareSend(item));
            object frame = Assert.Single(sent);
            string message = (string)frame.GetType().GetProperty("Message")!.GetValue(frame)!;
            Assert.Contains("<path>", message, StringComparison.Ordinal);
            Assert.DoesNotContain("secret", message, StringComparison.Ordinal);
            Assert.DoesNotContain("/srv/gridsim", message, StringComparison.Ordinal);
            Assert.Contains("secret", s.Error, StringComparison.Ordinal);   // the session keeps the full text
        }
        finally { await s.DisposeAsync(); }
    }

    [Fact]
    public async Task Bug463_rest_generation_is_the_units_solved_output_as_on_the_stream()
    {
        string keys = TestTemp.Under("gridsim-batch10-keys-" + Guid.NewGuid().ToString("N"));
        await using var f = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("Auth:KeysDirectory", keys);
            b.UseSetting("GridSim:ReplayOnly", "false");
        });
        using HttpClient c = f.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using HttpResponseMessage r = await c.PostAsJsonAsync(new Uri("/api/solve", UriKind.Relative), new { @case = "case9" });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        using JsonDocument doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
        double? rest = FindHeadlineGeneration(doc.RootElement);
        Assert.NotNull(rest);

        var solver = new SteadyStateSolver();
        PowerFlowResult result = solver.Solve(IeeeCases.Case9(), options: null, maxOltcPasses: RestApi.RestOltcPassCap);
        GridModel solved = solver.RegulatedModel;
        double units = SolvedGeneration.GeneratorOutputMw(solved, result);
        Assert.Equal(units, rest!.Value, 6);
    }

    private static double? FindHeadlineGeneration(JsonElement e)
    {
        if (e.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty p in e.EnumerateObject())
            {
                if (string.Equals(p.Name, "headline", StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == JsonValueKind.Object)
                    foreach (JsonProperty h in p.Value.EnumerateObject())
                        if (string.Equals(h.Name, "generationMw", StringComparison.OrdinalIgnoreCase) && h.Value.ValueKind == JsonValueKind.Number)
                            return h.Value.GetDouble();
                if (FindHeadlineGeneration(p.Value) is double d) return d;
            }
        }
        else if (e.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement x in e.EnumerateArray())
                if (FindHeadlineGeneration(x) is double d) return d;
        }
        return null;
    }

    // ------------------------------------------------------------------------------------------------ components (source)

    [Fact]
    public void Bug695_bug700_bug969_bug1045_bug1414_component_guards_are_in_place()
    {
        Assert.Contains("Allowed(\"pause\")", Src("GridSim.Web", "Components", "TransportBar.razor"), StringComparison.Ordinal);
        string sld = Src("GridSim.Web", "Components", "Tabs", "SldTab.razor");
        Assert.Contains("AccessControl.SolveRole, AccessControl.WorkbenchStudyOperation", sld, StringComparison.Ordinal);
        Assert.Contains("if (generation != _generation) return;", sld, StringComparison.Ordinal);
        Assert.Contains("if (!ReferenceEquals(from, _session)) return;", Src("GridSim.Web", "Components", "Pages", "Dashboard.razor"), StringComparison.Ordinal);
        Assert.Contains("outbound.TryWrite(shape.Apply(f), generation)", Src("GridSim.Web", "Api", "SimWebSocket.cs"), StringComparison.Ordinal);
        Assert.Contains("\"gridsimMap.setBackdrop\", CanvasId, Backdrop)", Src("GridSim.Web", "Components", "Visuals", "NetworkMap.razor"), StringComparison.Ordinal);
    }
}
