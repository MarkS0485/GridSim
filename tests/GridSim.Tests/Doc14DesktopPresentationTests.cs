using System.Text.RegularExpressions;
using GridSim.Core.Presentation;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// DOC-14 (docs-session findings, stream 14: desktop and presentation). The rules each fix needs are in Core (or
/// GridSim.Ui) where they can be driven directly, and the wiring is pinned by source-contract checks. Each section
/// names its D-DOC item. (The checks that read the WPF app's sources went with the WPF app, 2026-11-30.)
/// </summary>
public class Doc14DesktopPresentationTests
{
    // The pickers exactly as MainWindow offers them (zone cases, preset days, sources), and a realistic tab strip
    // and model list, so the resolution is tested against the shapes the app passes in.
    private static readonly string[] Zones =
        { "zone-nged", "zone-ukpn", "zone-ssen", "zone-spen", "zone-npg", "zone-enwl", "gb-full", "gb-spine" };
    private static readonly int[] BackDays = { 9, 12, 14, 21, 30, 60 };
    private static readonly string[] Sources = { "presolved", "estimated", "live" };
    private static readonly string[] Tabs =
    {
        "NETWORK", "GENERATION & INERTIA", "THE MACHINE", "SCADA", "OPERATOR", "MARKET", "NESO RP1", "MECHANICAL",
        "HUMAN SCALE", "SPEED DOMAINS", "INVERTER FLEET", "EXPERIMENTAL", "HARMONICS", "CYCLE", "ASSETS", "ABOUT",
    };
    private static readonly string[] Models =
        { "GB reduced (data/uk)", "case9 (MATPOWER)", "case30 (MATPOWER)", "case118 (MATPOWER)", "Live bridge" };

    private static DesktopLaunchPlan Plan(params string[] args) =>
        DesktopLaunchArgs.Parse(args).Resolve(Zones, BackDays, Sources, Tabs, Models);

    // ================================ D-DOC-074: a flag's value is never the model ================================

    [Fact]
    public void D074_back_30_does_not_boot_case30()
    {
        // Before: the model text was the first word not starting with '-', so "--back 30" made "30" the model and the
        // picker opened "case30 (MATPOWER)". Now "30" is --back's value and there is no model text.
        DesktopLaunchArgs a = DesktopLaunchArgs.Parse(new[] { "--back", "30" });
        Assert.True(a.Ok);
        Assert.Null(a.ModelText);
        Assert.Equal(30, a.BackDays);

        DesktopLaunchPlan p = Plan("--back", "30");
        Assert.True(p.Ok);
        Assert.Null(p.ModelIndex);            // no model text: the app keeps its last-used / first default
        Assert.Equal(4, p.BackIndex);         // the 30-day preset
    }

    [Fact]
    public void D074_tab_value_is_not_searched_for_in_the_model_picker()
    {
        DesktopLaunchPlan p = Plan("--tab", "OPERATOR");
        Assert.True(p.Ok);
        Assert.Null(p.ModelIndex);
        Assert.Equal(4, p.TabIndex);
    }

    [Fact]
    public void D074_model_text_may_sit_anywhere_and_flag_values_are_skipped()
    {
        DesktopLaunchPlan p = Plan("--zone", "ukpn", "bridge", "--back", "30", "--bridge-source", "estimated");
        Assert.True(p.Ok, string.Join(" | ", p.Errors));
        Assert.Equal(4, p.ModelIndex);        // "Live bridge"
        Assert.Equal(1, p.ZoneIndex);         // zone-ukpn
        Assert.Equal(4, p.BackIndex);
        Assert.Equal(1, p.BridgeSourceIndex); // estimated

        DesktopLaunchPlan q = Plan("case118", "--tab", "assets");
        Assert.True(q.Ok);
        Assert.Equal(3, q.ModelIndex);
        Assert.Equal(14, q.TabIndex);
    }

    [Fact]
    public void D074_an_empty_command_line_is_fine_and_selects_nothing()
    {
        DesktopLaunchPlan p = Plan();
        Assert.True(p.Ok);
        Assert.Null(p.ModelIndex);
        Assert.Null(p.ZoneIndex);
        Assert.Null(p.BackIndex);
        Assert.Null(p.BridgeSourceIndex);
        Assert.Null(p.TabIndex);
    }

    [Fact]
    public void D074_two_model_words_are_refused()
    {
        DesktopLaunchPlan p = Plan("case9", "case30");
        Assert.False(p.Ok);
        Assert.Contains(p.Errors, e => e.Contains("More than one model text", StringComparison.Ordinal)
                                       && e.Contains("'case9'", StringComparison.Ordinal) && e.Contains("'case30'", StringComparison.Ordinal));
    }

    // ================================ D-DOC-142: unmatched values are refused ================================

    [Theory]
    [InlineData(new[] { "--zone", "nowhere" }, "--zone 'nowhere' matches no bridge zone")]
    [InlineData(new[] { "--back", "31" }, "--back 31 is not a start preset")]
    [InlineData(new[] { "--back", "thirty" }, "--back 'thirty' is not a whole number of days")]
    [InlineData(new[] { "--back", "-9" }, "--back '-9' is not a whole number of days")]
    [InlineData(new[] { "--back", "9.0" }, "--back '9.0' is not a whole number of days")]
    [InlineData(new[] { "--bridge-source", "solves" }, "--bridge-source 'solves' is not a bridge source")]
    [InlineData(new[] { "--tab", "nosuchtab" }, "--tab 'nosuchtab' matches no tab")]
    [InlineData(new[] { "case999" }, "The model text 'case999' matches no entry")]
    [InlineData(new[] { "--zone" }, "--zone needs a value")]
    [InlineData(new[] { "--zone", "--back", "30" }, "--zone needs a value")]
    [InlineData(new[] { "--zone=ukpn" }, "give the value as the next word (--zone ukpn)")]
    [InlineData(new[] { "--Zone", "ukpn" }, "Options are case-sensitive: did you mean --zone?")]
    [InlineData(new[] { "--verbose" }, "Unknown option '--verbose'")]
    [InlineData(new[] { "--zone", "ukpn", "--zone", "npg" }, "--zone is given more than once")]
    public void D142_every_value_that_cannot_be_honoured_is_refused_with_a_message_naming_it(string[] args, string expected)
    {
        DesktopLaunchPlan p = Plan(args);
        Assert.False(p.Ok);
        Assert.Contains(p.Errors, e => e.Contains(expected, StringComparison.Ordinal));
        // The refusal text lists every problem and says how to recover.
        string text = p.RefusalText();
        Assert.Contains(expected, text, StringComparison.Ordinal);
        Assert.Contains("manual chapter 8", text, StringComparison.Ordinal);
    }

    [Fact]
    public void D142_matching_keeps_the_documented_rules()
    {
        // Zone, tab and model: first entry CONTAINING the text, ignoring case. Source: equal, ignoring case.
        Assert.Equal(1, Plan("--zone", "UKPN").ZoneIndex);
        Assert.Equal(6, Plan("--zone", "gb").ZoneIndex);              // first of gb-full / gb-spine, left to right
        Assert.Equal(2, Plan("--bridge-source", "LIVE").BridgeSourceIndex);
        Assert.Equal(1, Plan("--tab", "generation").TabIndex);
        Assert.Equal(1, Plan("CASE9").ModelIndex);
        // A source must be equal, not merely contained ("est" is not a source).
        Assert.False(Plan("--bridge-source", "est").Ok);
    }

    [Fact]
    public void D142_all_problems_are_reported_together()
    {
        DesktopLaunchPlan p = Plan("--zone", "nowhere", "--back", "31", "--bridge-source", "x", "--tab", "qq", "zzz");
        Assert.Equal(5, p.Errors.Count);
    }

    // ================================ helper for the source-contract checks below ================================

    /// <summary>The body of the first method or lambda block that follows <paramref name="anchor"/>.</summary>
    private static string BlockAfter(string src, string anchor)
    {
        int at = src.IndexOf(anchor, StringComparison.Ordinal);
        Assert.True(at >= 0, $"not found: {anchor}");
        int open = src.IndexOf('{', at);
        int depth = 0;
        for (int i = open; i < src.Length; i++)
        {
            if (src[i] == '{') depth++;
            else if (src[i] == '}' && --depth == 0) return src.Substring(at, i - at + 1);
        }
        throw new InvalidOperationException("unbalanced braces");
    }

    // ================================ D-DOC-143: MarketVm.Reset ================================

    [Fact]
    public void D143_market_reset_clears_every_value_the_lake_writes_and_runs_on_every_timeline_break()
    {
        // src/GridSim.Ui/Tabs/Market/MarketModel.cs: the colour tokens are bound properties SetMarketData writes, so
        // the rule below requires Reset to clear them too.
        string vm = PresentationConstantsAntiDriftTests.Source("src", "GridSim.Ui", "Tabs", "Market", "MarketModel.cs");
        string set = BlockAfter(vm, "public void SetMarketData(");
        // The interconnector rows are rebuilt from scratch (their object initialisers are not tab properties); the
        // scalar properties are everything written before that.
        set = set[..set.IndexOf("Interconnectors.Clear();", StringComparison.Ordinal)];
        string reset = BlockAfter(vm, "public void Reset()");

        // Every bound property SetMarketData assigns ("Name = ...") must be assigned in Reset too, so no lake value can
        // outlive the bridge. Read from the source, so a property added to SetMarketData later is caught here.
        var written = Regex.Matches(set, @"(?m)(?:^|[\s{;])([A-Z][A-Za-z]+) = (?!new\b)")
            .Select(m => m.Groups[1].Value)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        Assert.Contains("ImbalancePrice", written);
        Assert.Contains("Niv", written);
        Assert.Contains("PriceTrace", written);
        foreach (string p in written)
            Assert.Matches(new Regex(@"\b" + p + @" = "), reset);
        Assert.Contains("Interconnectors.Clear();", reset, StringComparison.Ordinal);
        Assert.Contains("_priceHist.Clear();", reset, StringComparison.Ordinal);
        Assert.Contains("_pricePeriod = null;", reset, StringComparison.Ordinal);

        // ResetTimeline (model switch, replay, bridge connect and restart) is in src/GridSim.Ui/Dashboard/DashboardModel.cs
        // and calls the tab resets through its ResetTabs hook as its first statement, so the resets run on every
        // timeline break before anything else. (The WPF ResetTabs override that called the Market, RP1 and OPERATOR
        // resets went with the WPF app, 2026-11-30.)
        string timelineUi = BlockAfter(PresentationConstantsAntiDriftTests.Source("src", "GridSim.Ui", "Dashboard", "DashboardModel.cs"), "public void ResetTimeline()");
        Assert.Matches(new Regex(@"public void ResetTimeline\(\)\s*\{\s*ResetTabs\(\);"), timelineUi);
    }

    // ================================ D-DOC-200: RP1 price trace per settlement period ================================

    private static readonly DateTime T0 = new(2026, 7, 1, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void D200_the_capacity_overloads_keep_the_given_length_and_the_period_rule()
    {
        // One RP1 day (48 periods) of 1 s ticks: 30 min of ticks is ONE sample, as on MARKET.
        var h = new Queue<double>();
        long? period = null;
        for (int s = 0; s < 1800; s++) ImbalancePriceTrace.Append(h, 55.0 + s, T0.AddSeconds(s), ref period, 48);
        Assert.Single(h);
        Assert.Equal(55.0 + 1799, h.Peek());   // the period's latest price

        // 200 periods into a 48-period trace keeps the newest 48.
        h.Clear(); period = null;
        for (int k = 0; k < 200; k++) ImbalancePriceTrace.Append(h, k, T0.AddMinutes(30 * k), ref period, 48);
        Assert.Equal(48, h.Count);
        Assert.Equal(152.0, h.Peek());
        Assert.Equal(199.0, h.Last());

        // Undated fallback with a capacity.
        var u = new Queue<double>();
        for (int k = 0; k < 60; k++) ImbalancePriceTrace.Append(u, k, 48);
        Assert.Equal(48, u.Count);
        Assert.Equal(12.0, u.Peek());

        Assert.Throws<ArgumentOutOfRangeException>(() => ImbalancePriceTrace.Append(new Queue<double>(), 1.0, 0));
        long? p0 = null;
        Assert.Throws<ArgumentOutOfRangeException>(() => ImbalancePriceTrace.Append(new Queue<double>(), 1.0, T0, ref p0, 0));
    }

    [Fact]
    public void D200_the_default_overloads_are_unchanged_96_periods()
    {
        // The MARKET overloads (no capacity) keep HistoryLength = 96, exactly as before the capacity parameter.
        var a = new Queue<double>();
        var b = new Queue<double>();
        long? pa = null, pb = null;
        for (int k = 0; k < 300; k++)
        {
            ImbalancePriceTrace.Append(a, k * 1.5, T0.AddMinutes(30 * k), ref pa);
            ImbalancePriceTrace.Append(b, k * 1.5, T0.AddMinutes(30 * k), ref pb, ImbalancePriceTrace.HistoryLength);
        }
        Assert.Equal(96, a.Count);
        Assert.Equal(b.ToArray(), a.ToArray());
    }

    [Fact]
    public void D200_the_rp1_trace_uses_the_settlement_period_rule_with_its_one_day_length()
    {
        string rp1 = PresentationConstantsAntiDriftTests.Source("src", "GridSim.Ui", "Tabs", "NesoRp1", "NesoRp1Model.cs");
        Assert.Contains("private readonly Queue<double> _price = new();", rp1, StringComparison.Ordinal);
        Assert.Contains("ImbalancePriceTrace.Append(_price, px, at, ref _pricePeriod, PriceTraceLen)", rp1, StringComparison.Ordinal);
        Assert.Contains("ImbalancePriceTrace.Append(_price, px, PriceTraceLen)", rp1, StringComparison.Ordinal);
        Assert.DoesNotContain("_price.Add(px);", rp1, StringComparison.Ordinal);
        Assert.Contains("_pricePeriod = null;", BlockAfter(rp1, "public void Reset()"), StringComparison.Ordinal);
    }

    // ================================ D-DOC-144: shard coverage labelled honestly ================================

    [Fact]
    public void D144_shard_coverage_is_labelled_cumulative_since_load_on_both_shells()
    {
        // ShardsCovered only grows (a HashSet of every shard ever completed), so "rolling" was false. Both shells
        // (the web app and the desktop app) say what it is, with one wording.
        const string label = "N-1 shards covered since load";
        string web = PresentationConstantsAntiDriftTests.Source("src", "GridSim.Web", "Components", "Tabs", "CycleTab.razor");
        Assert.Contains($"<span>{label}</span>", web, StringComparison.Ordinal);
        Assert.DoesNotContain("rolling coverage", web, StringComparison.Ordinal);
        // The desktop view (src/GridSim.App/Tabs/CycleView.axaml) carries the same label and refuses the same wording.
        string axaml = PresentationConstantsAntiDriftTests.Source("src", "GridSim.App", "Tabs", "CycleView.axaml");
        Assert.Contains($"<TextBlock Text=\"{label}\"", axaml, StringComparison.Ordinal);
        Assert.DoesNotContain("rolling coverage", axaml, StringComparison.Ordinal);
        // The Core property says so too.
        string core = PresentationConstantsAntiDriftTests.Source("src", "GridSim.Core", "Scheduling", "ResidentCycleService.cs");
        Assert.Contains("CUMULATIVE: it only grows", core, StringComparison.Ordinal);
        Assert.DoesNotContain("rolling coverage numerator", core, StringComparison.Ordinal);
    }

    // ================================ D-DOC-148: STABILITY TREND label ================================

    [Fact]
    public void D148_the_stability_trend_is_labelled_by_its_real_span_in_frames()
    {
        Assert.Equal(60, FrequencyRiskPresenter.TraceCapacity);
        Assert.Equal("STABILITY TREND  *  last 60 frames", FrequencyRiskPresenter.StabilityTrendTitle);

        // The trace really holds TraceCapacity points, whatever time they span.
        var trace = new FrequencyRiskPresenter.PurchasedTimeTrace();
        for (int i = 0; i < 500; i++) trace.Add(i % 10);
        Assert.Equal(FrequencyRiskPresenter.TraceCapacity, trace.Points.Count);

        // The model carries the title, and the desktop view (src/GridSim.App/Tabs/NesoRp1View.axaml) binds it and
        // refuses the old wording, so the trend is labelled in frames.
        Assert.Contains("public string StabilityTrendTitle { get; } = FrequencyRiskPresenter.StabilityTrendTitle;",
            PresentationConstantsAntiDriftTests.Source("src", "GridSim.Ui", "Tabs", "NesoRp1", "NesoRp1Model.cs"), StringComparison.Ordinal);
        string axaml = PresentationConstantsAntiDriftTests.Source("src", "GridSim.App", "Tabs", "NesoRp1View.axaml");
        Assert.DoesNotContain("30 min", axaml, StringComparison.Ordinal);
        Assert.Contains("Text=\"{Binding StabilityTrendTitle}\"", axaml, StringComparison.Ordinal);
    }

    // ================================ D-DOC-145: STATIC DEMO tags on the desktop asset pages ================================

    [Fact]
    public void D145_the_protection_demo_flag_exists_on_the_transformer_page()
    {
        // The STATIC DEMO tags on the fixed-value panel headers, the tag style and the DEMO dial captions are pinned on
        // the desktop view by App.Tests AssetsViewParityTests; the PROTECTION tag is shown by the page's ProtectionIsDemo
        // flag (both directions are asserted by behaviour in UiAssetFixesTests, S7_...). (The checks that read the WPF
        // asset templates went with the WPF app, 2026-11-30.)
        Assert.Contains("public bool ProtectionIsDemo", PresentationConstantsAntiDriftTests.Source("src", "GridSim.Ui", "Assets", "Pages", "TransformerPages.cs"), StringComparison.Ordinal);
    }

    // ================================ D-DOC-146: circuits open by index, not by name ================================

    [Fact]
    public void D146_repeated_circuit_names_and_index_identity_tells_the_namesakes_apart()
    {
        // gb-full's bundled names were made unique (N169 / N190), but a materialised GDA zone or a user case can repeat a
        // circuit name (two circuits of one double-circuit route, or a parallel line and a different corridor sharing a
        // label). This case has both: two parallel circuits "Route A" on 1-2, and a "Route A" on 2-3.
        var m = new GridSim.Core.Model.GridModel
        {
            BaseMva = 100,
            Buses = new[]
            {
                new GridSim.Core.Model.Bus(1, GridSim.Core.Model.BusType.Slack, BaseKv: 400),
                new GridSim.Core.Model.Bus(2, GridSim.Core.Model.BusType.Pq, Pd: 100, BaseKv: 400),
                new GridSim.Core.Model.Bus(3, GridSim.Core.Model.BusType.Pq, Pd: 50, BaseKv: 400),
            },
            Branches = new[]
            {
                new GridSim.Core.Model.Branch(1, 2, 0.01, 0.10, Name: "Route A"),
                new GridSim.Core.Model.Branch(1, 2, 0.02, 0.20, Name: "Route A"),
                new GridSim.Core.Model.Branch(2, 3, 0.01, 0.10, Name: "Route A"),
            },
            Generators = new[] { new GridSim.Core.Model.Generator(1, 150) },
        };
        // Circuits (not transformers) whose name is shared by another circuit: the pages the old name lookup got wrong.
        var groups = m.Branches.Select((b, i) => (b, i))
            .Where(x => !x.b.IsTransformer && x.b.Name is not null)
            .GroupBy(x => x.b.Name!, StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .ToList();
        Assert.NotEmpty(groups);

        int checkedRows = 0;
        foreach (var g in groups)
        {
            var members = g.ToList();
            // The old lookup ("first branch with this name") gave the same index for every member.
            int firstByName = -1;
            for (int k = 0; k < m.Branches.Count; k++) if (m.Branches[k].Name == g.Key) { firstByName = k; break; }
            foreach ((GridSim.Core.Model.Branch b, int i) in members)
            {
                // The new identity: each row's own index, confirmed by its ends and name, resolves to itself.
                (GridSim.Core.Model.Branch Branch, int Index)? hit = AssetLookup.FindBranch(m, i, b.From, b.To, b.Name);
                Assert.NotNull(hit);
                Assert.Equal(i, hit!.Value.Index);
                Assert.Same(b, hit.Value.Branch);
                checkedRows++;
            }
            // The second and third members were opened as the first before.
            Assert.NotEqual(firstByName, members[1].i);
            Assert.NotEqual(firstByName, members[2].i);
        }
        Assert.Equal(3, checkedRows);
    }

    [Fact]
    public void D146_an_unnamed_circuit_resolves_by_index_where_the_name_lookup_never_did()
    {
        var m = new GridSim.Core.Model.GridModel
        {
            BaseMva = 100,
            Buses = new[] { new GridSim.Core.Model.Bus(1, GridSim.Core.Model.BusType.Slack), new GridSim.Core.Model.Bus(2, GridSim.Core.Model.BusType.Pq, Pd: 10) },
            Branches = new[] { new GridSim.Core.Model.Branch(1, 2, 0.01, 0.1) },   // no name
            Generators = new[] { new GridSim.Core.Model.Generator(1, 10) },
        };
        Assert.Equal(0, AssetLookup.FindBranch(m, 0, 1, 2, null)!.Value.Index);
    }

    [Fact]
    public void D146_the_circuit_page_and_every_route_to_it_use_the_index()
    {
        // The lookup, the row click-through and the explorer's index routes are asserted, string for string, in
        // src/GridSim.Ui/Assets/Pages/CircuitPages.cs and AssetPages.cs; neither file may match a circuit by name or
        // offer a name route, and UiAssetPagesParityTests.An_unnamed_and_a_repeated_name_circuit_each_open_their_own_index
        // checks the behaviour itself.
        string pages = PresentationConstantsAntiDriftTests.Source("src", "GridSim.Ui", "Assets", "Pages", "CircuitPages.cs");
        Assert.Contains("public class CircuitDetailModel<TStatus>(int index, int fromBus, int toBus, string? branchName, AssetExplorerModel explorer)", pages, StringComparison.Ordinal);
        Assert.Contains("AssetLookup.FindBranch(m, index, fromBus, toBus, branchName);", pages, StringComparison.Ordinal);
        Assert.Contains("_explorer.OpenCircuit(captured, b)", pages, StringComparison.Ordinal);
        Assert.DoesNotContain("m.Branches[k].Name == name", pages, StringComparison.Ordinal);

        string explorer = PresentationConstantsAntiDriftTests.Source("src", "GridSim.Ui", "Assets", "Pages", "AssetPages.cs");
        Assert.Contains("public void OpenCircuit(int index, GridSim.Core.Model.Branch br) =>", explorer, StringComparison.Ordinal);
        Assert.Contains("else OpenCircuit(index, br);", explorer, StringComparison.Ordinal);
        Assert.DoesNotContain("OpenCircuit(string", explorer, StringComparison.Ordinal);
    }

    // ================================ D-DOC-147: one SCADA priority rule ================================

    [Fact]
    public void D147_the_priorities_are_one_set_of_core_constants_with_frequency_at_P2()
    {
        Assert.Equal("P1", ScadaThresholds.PriorityVoltageOutOfBand);
        Assert.Equal("P2", ScadaThresholds.PriorityFrequencyOutOfBand);
        Assert.Equal("P2", ScadaThresholds.PriorityCorridorAlarm);
        Assert.Equal("P3", ScadaThresholds.PriorityInformation);

        // Neither console writes a priority literal any more: both read the constants. (The desktop console is
        // src/GridSim.Ui/Tabs/Scada/ScadaModel.cs; its amber token is pinned to #F3C13A.)
        string web = PresentationConstantsAntiDriftTests.Source("src", "GridSim.Web", "Sessions", "ScadaService.cs");
        string wpf = PresentationConstantsAntiDriftTests.Source("src", "GridSim.Ui", "Tabs", "Scada", "ScadaModel.cs");
        Assert.DoesNotMatch(new Regex(@"""P[123]"""), web);
        Assert.DoesNotMatch(new Regex(@"""P[123]"""), wpf);
        Assert.Contains("Kind.SystemFreq => ScadaThresholds.PriorityFrequencyOutOfBand,", web, StringComparison.Ordinal);
        Assert.Contains("Add(clock, ScadaThresholds.PriorityFrequencyOutOfBand, AmberColour, \"SYS.F_HZ\"", wpf, StringComparison.Ordinal);
        Assert.Contains("private static readonly UiColour AmberColour = ColourRamps.FromHex(\"#F3C13A\");", wpf, StringComparison.Ordinal);
    }

    [Fact]
    public void D147_a_web_frequency_excursion_now_logs_P2()
    {
        // Drive the real web console off a frame that is outside the 49.9-50.1 Hz band (the frequency is the frame's,
        // so build one from a solved fixture with the frequency moved).
        GridSim.Core.Simulation.SimFrame solved = WebProjectionFixtures.Solve(WebProjectionFixtures.MixedFleet());
        GridSim.Core.Simulation.SimFrame low = solved with { FrequencyHz = 49.85 };
        var console = new GridSim.Web.Sessions.ScadaService();
        GridSim.Web.Projection.ScadaDto d = console.Project(low);
        Assert.Contains(d.Events, e => e.Tag == "SYS.FREQ" && e.Priority == "P2");
        Assert.DoesNotContain(d.Events, e => e.Tag == "SYS.FREQ" && e.Priority == "P1");
    }

    // ================================ D-DOC-078: bridge replies pair by id only ================================

    private static string Reply(string? id, string op, string payload = """{"verdict":"FEASIBLE","violations":[]}""") =>
        "{\"type\":\"result\",\"op\":\"" + op + "\"" + (id is null ? "" : ",\"id\":\"" + id + "\"")
        + ",\"at\":\"2026-09-01T11:00:00Z\",\"payload\":" + payload + "}";

    private static (GridSim.Core.Net.GridBridgeClient Client, List<GridSim.Core.Net.BridgeMessageException> Rejected) Client()
    {
        var c = new GridSim.Core.Net.GridBridgeClient();
        var rejected = new List<GridSim.Core.Net.BridgeMessageException>();
        c.MessageRejected += rejected.Add;
        return (c, rejected);
    }

    [Fact]
    public async Task D078_a_reply_with_no_id_pairs_with_no_query_even_when_one_op_matches()
    {
        (var c, var rejected) = Client();
        Task<GridSim.Core.IO.QueryResult> first = c.AddPendingForTest("1", "feasibility");
        Task<GridSim.Core.IO.QueryResult> second = c.AddPendingForTest("2", "feasibility");

        // Before: this completed "1" (the oldest same-op query) with an answer that may have been meant for "2".
        c.DispatchGuarded(Reply(null, "feasibility"));
        Assert.False(first.IsCompleted);
        Assert.False(second.IsCompleted);
        Assert.Single(rejected);
        Assert.Contains("carries no 'id'", rejected[0].Message, StringComparison.Ordinal);
        Assert.Equal(1, c.RejectedMessages);

        // An empty id is the same as none.
        c.DispatchGuarded(Reply("", "feasibility"));
        Assert.False(first.IsCompleted);
        Assert.Equal(2, c.RejectedMessages);

        // The exact replies still pair, each with its own query, in any order.
        c.DispatchGuarded(Reply("2", "feasibility", """{"verdict":"INFEASIBLE","violations":[]}"""));
        c.DispatchGuarded(Reply("1", "feasibility"));
        Assert.True(first.IsCompletedSuccessfully && second.IsCompletedSuccessfully);
        Assert.Equal("INFEASIBLE", (await second).Verdict);
        Assert.Equal("FEASIBLE", (await first).Verdict);
        Assert.Equal(2, c.RejectedMessages);
    }

    [Fact]
    public void D078_a_reply_whose_id_matches_nothing_is_reported_not_guessed()
    {
        (var c, var rejected) = Client();
        Task<GridSim.Core.IO.QueryResult> pending = c.AddPendingForTest("7", "inertia");
        c.DispatchGuarded(Reply("8", "inertia"));
        Assert.False(pending.IsCompleted);
        Assert.Single(rejected);
        Assert.Contains("id '8'", rejected[0].Message, StringComparison.Ordinal);
        Assert.Contains("matches no pending query", rejected[0].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void D078_a_reply_for_the_right_id_but_another_op_fails_that_query_at_once()
    {
        (var c, var rejected) = Client();
        Task<GridSim.Core.IO.QueryResult> pending = c.AddPendingForTest("3", "scenario");
        c.DispatchGuarded(Reply("3", "feasibility"));
        Assert.True(pending.IsFaulted);
        var ex = Assert.IsType<InvalidDataException>(pending.Exception!.InnerException);
        Assert.Contains("answers op 'feasibility', but that query asked op 'scenario'", ex.Message, StringComparison.Ordinal);
        Assert.Single(rejected);
    }

    [Fact]
    public void D078_a_paired_reply_with_an_unreadable_payload_fails_its_query_now_not_after_the_timeout()
    {
        (var c, var rejected) = Client();
        Task<GridSim.Core.IO.QueryResult> pending = c.AddPendingForTest("4", "scenario");
        c.DispatchGuarded(Reply("4", "scenario", """{"verdict":"x","violations":[],"solveExport":{"schema":"nope"}}"""));
        Assert.True(pending.IsFaulted);
        Assert.IsType<InvalidDataException>(pending.Exception!.InnerException);
        Assert.Single(rejected);   // the receive-loop guard reported the message too
    }

    [Fact]
    public void D078_the_legacy_op_fallback_is_gone_from_the_source()
    {
        string src = PresentationConstantsAntiDriftTests.Source("src", "GridSim.Core", "Net", "GridBridgeClient.cs");
        Assert.DoesNotContain("best-effort match on op", src, StringComparison.Ordinal);
        Assert.DoesNotContain("kv.Value.Op == op", src, StringComparison.Ordinal);
    }

    // ================================ D-DOC-079: protections-only cases arm the integrator ================================

    /// <summary>A two-bus case with a protections bundle and NO asset-dynamics bundle: one under-voltage device at the
    /// load bus whose pickup (1.05 pu) sits above the solved voltage, so it operates as soon as it is evaluated.</summary>
    private static GridSim.Core.Model.GridModel ProtectionsOnlyCase()
    {
        var uvHigh = new GridSim.Core.Assets.AssetClass("uv-high", GridSim.Core.Assets.AssetKind.Protection, "protection",
            new Dictionary<string, double> { [GridSim.Core.Assets.AssetParams.UvTripPu] = 1.05, [GridSim.Core.Assets.AssetParams.UvTripDwellS] = 0.0 },
            new Dictionary<string, GridSim.Core.Assets.AssetClassProvenance>
            {
                [GridSim.Core.Assets.AssetClass.DefaultKey] = new(GridSim.Core.Diagnostics.ProvenanceTag.CuratedPlaceholder, "test [VERIFY]"),
            });
        return new GridSim.Core.Model.GridModel
        {
            BaseMva = 100,
            Buses = new[]
            {
                new GridSim.Core.Model.Bus(1, GridSim.Core.Model.BusType.Slack, BaseKv: 132),
                new GridSim.Core.Model.Bus(2, GridSim.Core.Model.BusType.Pq, Pd: 40, Qd: 10, BaseKv: 132),
            },
            Branches = new[] { new GridSim.Core.Model.Branch(1, 2, 0.01, 0.05, Name: "L12") },
            Generators = new[] { new GridSim.Core.Model.Generator(1, Pg: 40, MBase: 100, H: 4.0, Name: "G1") },
            Protections = new GridSim.Core.Assets.Protection.ProtectionModel(
                new GridSim.Core.Assets.AssetClassLibrary(new[] { uvHigh }),
                new[] { new GridSim.Core.Assets.Protection.ProtectionInstance("uv", "uv-high", 2, 25) }),
        };
    }

    [Fact]
    public void D079_the_shared_rule_arms_on_either_bundle()
    {
        GridSim.Core.Model.GridModel prot = ProtectionsOnlyCase();
        Assert.Null(prot.AssetDynamics);
        Assert.True(GridSim.Core.Simulation.LiveSim.HasAuthoredBundle(prot));
        GridSim.Core.Dynamics.DynamicsConfig? cfg = GridSim.Core.Simulation.LiveSim.AuthoredBundleConfig(prot);
        Assert.NotNull(cfg);
        Assert.True(cfg!.EnableAssetDynamics);
        Assert.False(cfg.EnablePassivePlant);   // only the asset switch, as the shells always set

        // A case with neither bundle keeps the plain integrator (null config), as before.
        GridSim.Core.Model.GridModel plain = AssetTestHelpers.Model(null);
        Assert.Null(GridSim.Core.Simulation.LiveSim.AuthoredBundleConfig(plain));
    }

    [Fact]
    public void D079_a_protections_only_case_now_runs_its_protections_in_the_live_loop()
    {
        GridSim.Core.Model.GridModel m = ProtectionsOnlyCase();

        // Before (the shells' old rule: AssetDynamics only): no config, no fleet, the device never acts.
        GridSim.Core.Dynamics.DynamicsConfig? oldRule = m.AssetDynamics is not null
            ? new GridSim.Core.Dynamics.DynamicsConfig { EnableAssetDynamics = true } : null;
        var before = new GridSim.Core.Simulation.LiveSim(m, holdSteady: true, dynamicsConfig: oldRule);
        Assert.Null(before.AssetFleet);
        GridSim.Core.Simulation.SimFrame fb = before.Step(1, 1.0 / 60.0);
        Assert.Equal(0.0, fb.AssetTrippedMw);

        // After: the shared rule arms the fleet and the under-voltage device operates on the solved voltage.
        var after = new GridSim.Core.Simulation.LiveSim(m, holdSteady: true,
            dynamicsConfig: GridSim.Core.Simulation.LiveSim.AuthoredBundleConfig(m));
        Assert.NotNull(after.AssetFleet);
        GridSim.Core.Simulation.SimFrame fa = after.Step(1, 1.0 / 60.0);
        Assert.True(fa.Result.Converged);
        Assert.Equal(25.0, fa.AssetTrippedMw);
    }

    [Fact]
    public void D079_no_bundled_case_changes_every_protections_bundle_ships_with_an_asset_dynamics_bundle()
    {
        // The old and new rules differ only for a case with protections.json and no asset-classes.json. No bundled case
        // is like that, so every bundled number the desktop, web and cycle runner produce is unchanged.
        string data = Path.Combine(AppContext.BaseDirectory, "data");
        string[] withProtections = Directory.GetFiles(data, "protections.json", SearchOption.AllDirectories);
        Assert.NotEmpty(withProtections);
        foreach (string p in withProtections)
            Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(p)!, "asset-classes.json")),
                $"{p}: a bundled protections-only case would now arm the integrator; record its before / after");
        GridSim.Core.Model.GridModel synth = GridSim.Core.IO.Json.JsonGridLoader.LoadDirectory(Path.Combine(data, "gb-synthetic"));
        Assert.NotNull(synth.AssetDynamics);
        Assert.NotNull(synth.Protections);
    }

    [Fact]
    public void D079_the_desktop_web_and_cycle_runner_use_the_shared_rule()
    {
        // The desktop's LiveSim construction is src/GridSim.Ui/Hosting/SimHost.cs (LoadLive), which the window drives.
        string wpf = PresentationConstantsAntiDriftTests.Source("src", "GridSim.Ui", "Hosting", "SimHost.cs");
        string web = PresentationConstantsAntiDriftTests.Source("src", "GridSim.Web", "Sessions", "SimSession.cs");
        string cycle = PresentationConstantsAntiDriftTests.Source("src", "GridSim.Core", "Scheduling", "CycleRunner.cs");
        foreach (string src in new[] { wpf, web, cycle })
        {
            Assert.Contains("LiveSim.AuthoredBundleConfig(model)", src, StringComparison.Ordinal);
            Assert.DoesNotMatch(new Regex(@"AssetDynamics is not null\s*\?\s*new"), src);
        }
    }

    // ================================ D-DOC-081: cycle --jobs refuses unknown keys ================================

    [Theory]
    [InlineData("bogus", "Unknown analysis job 'bogus'")]
    [InlineData("n-1,bogus,zzz", "Unknown analysis jobs 'bogus', 'zzz'")]
    [InlineData(",", "No analysis job selected")]
    [InlineData("", "No analysis job selected")]
    [InlineData(" , ", "No analysis job selected")]
    public void D081_unknown_or_empty_job_lists_are_refused_naming_the_valid_keys(string csv, string expected)
    {
        var ex = Assert.Throws<ArgumentException>(() => GridSim.Core.Scheduling.AnalysisJobLibrary.ParseJobKeys(csv));
        Assert.Contains(expected, ex.Message, StringComparison.Ordinal);
        Assert.Contains("watch, n-1, nminus1, harmonics, rocof, physics, conformance", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void D081_known_keys_parse_ignoring_case_and_build_the_same_jobs_as_before()
    {
        IReadOnlySet<string> keys = GridSim.Core.Scheduling.AnalysisJobLibrary.ParseJobKeys(" N-1 ,Harmonics,watch ");
        Assert.Equal(3, keys.Count);
        GridSim.Core.Model.GridModel m = GridSim.Core.IO.IeeeCases.Case9();
        var opt = new GridSim.Core.Scheduling.CycleOptions { NMinus1Shards = 2 };
        IReadOnlyList<GridSim.Core.Scheduling.AnalysisJob> jobs = GridSim.Core.Scheduling.AnalysisJobLibrary.Build(m, opt, keys);
        Assert.Equal(new[] { "watch", "n-1:hot", "n-1:lp:0", "n-1:lp:1", "harmonics" }, jobs.Select(j => j.Id).ToArray());

        // Null still means every job, in the documented order (unchanged).
        IReadOnlyList<GridSim.Core.Scheduling.AnalysisJob> all = GridSim.Core.Scheduling.AnalysisJobLibrary.Build(m, opt);
        Assert.Equal(new[] { "watch", "n-1:hot", "n-1:lp:0", "n-1:lp:1", "harmonics", "rocof", "physics" },
            all.Select(j => j.Id).ToArray());
    }

    [Fact]
    public void D081_build_refuses_an_unknown_key_or_a_set_that_builds_nothing()
    {
        GridSim.Core.Model.GridModel m = GridSim.Core.IO.IeeeCases.Case9();
        var opt = new GridSim.Core.Scheduling.CycleOptions();
        Assert.Throws<ArgumentException>(() => GridSim.Core.Scheduling.AnalysisJobLibrary.Build(m, opt, new HashSet<string> { "bogus" }));
        Assert.Throws<ArgumentException>(() => GridSim.Core.Scheduling.AnalysisJobLibrary.Build(m, opt, new HashSet<string>()));
        // A known key in a case-SENSITIVE set that matches no job ("N-1" against "n-1") is refused, not run empty.
        var ex = Assert.Throws<ArgumentException>(() =>
            GridSim.Core.Scheduling.AnalysisJobLibrary.Build(m, opt, new HashSet<string>(StringComparer.Ordinal) { "N-1" }));
        Assert.Contains("built no analysis job", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void D081_cycle_jobs_bogus_exits_2_with_the_message_and_never_claims_HP_met()
    {
        CliProcess.Result r = CliProcess.RunBuilt("cycle", "case9", "--jobs", "bogus", "--cycles", "1");
        Assert.True(r.ExitCode == 2, $"expected exit 2\n{r}");
        Assert.Contains("error: cycle --jobs: Unknown analysis job 'bogus'. Choose from: watch, n-1, nminus1, harmonics, rocof, physics, conformance.",
            r.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain("(Parameter", r.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain("HP met every cycle", r.StdOut, StringComparison.Ordinal);
    }

    // ================================ D-DOC-202: the dead priority parameter ================================

    [Fact]
    public void D202_harmonics_and_watch_list_take_no_priority_and_are_high_tier()
    {
        var opt = new GridSim.Core.Scheduling.CycleOptions();
        Assert.Equal(GridSim.Core.Scheduling.JobPriority.High, GridSim.Core.Scheduling.AnalysisJobLibrary.Harmonics(opt).Priority);
        Assert.Equal(GridSim.Core.Scheduling.JobPriority.High, GridSim.Core.Scheduling.AnalysisJobLibrary.WatchList().Priority);
        // The parameter is gone, not merely unused: neither factory has a JobPriority parameter.
        foreach (string name in new[] { "Harmonics", "WatchList" })
        {
            System.Reflection.MethodInfo mi = typeof(GridSim.Core.Scheduling.AnalysisJobLibrary).GetMethod(name)!;
            Assert.DoesNotContain(mi.GetParameters(), p => p.ParameterType == typeof(GridSim.Core.Scheduling.JobPriority));
        }
    }
}
