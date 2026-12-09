using GridSim.Cli;
using GridSim.Core.Dispatch;
using GridSim.Core.IO;
using GridSim.Core.IO.Json;
using GridSim.Core.Model;
using GridSim.Scripting;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// Deferred decisions batch D8 (2026-12-06): #1281 one dispatch slack target per island, #523 the dynamics file's damping
/// D on the machine base carried to the system base, #952 the last input reads through the shared limit, and the retired
/// estate sign-in cookie reader (Auth:ApplicationName, Auth:CookieName, Auth:CookieDomain).
/// </summary>
public sealed class RegressionDeferredD8Tests
{
    // ------------------------------------------------------------------------------------------------ #1281 dispatch

    private static GridModel Model(Bus[] buses, Generator[] gens, Branch[] branches) => new()
    {
        Name = "d8-1281",
        BaseMva = 100,
        Buses = buses,
        Generators = gens,
        Branches = branches,
    };

    [Fact]
    public void Bug1281_each_island_balances_its_own_demand_on_its_own_slack()
    {
        // Two islands, {1, 2} and {3, 4}, with no branch between them: nothing outside an island can supply its demand or
        // its losses, so each slack unit makes its own island's demand plus the allowance, less its island's other units.
        GridModel m = Model(
            new[]
            {
                new Bus(1, BusType.Slack, BaseKv: 132), new Bus(2, BusType.Pq, Pd: 100, BaseKv: 132),
                new Bus(3, BusType.Slack, BaseKv: 132), new Bus(4, BusType.Pq, Pd: 40, BaseKv: 132),
            },
            new[] { new Generator(1, 0, Pmax: 500), new Generator(2, 30, Pmax: 100), new Generator(3, 0, Pmax: 500) },
            new[] { new Branch(1, 2, 0.01, 0.1, Name: "L12"), new Branch(3, 4, 0.01, 0.1, Name: "L34") });
        Dispatcher.BalanceResult r = Dispatcher.BalanceDetailed(m, 0.02);
        Assert.Equal(100 * (1 + 0.02) - 30, r.Model.Generators[0].Pg);   // was (100 + 40) x 1.02 - 30: island 2's load on it
        Assert.Equal(30.0, r.Model.Generators[1].Pg);
        Assert.Equal(40 * (1 + 0.02), r.Model.Generators[2].Pg);        // was 0: island 2's slack unit was never balanced
        Assert.Equal(r.Model.Generators[0].Pg, r.SlackTargetMw);        // the first slack bus's island
        Assert.Null(r.SlackCapacityNote);
        Assert.Equal(2, r.SlackBusCount);
        Assert.Equal(new[] { 1, 3 }, r.Islands.Select(i => i.SlackBusId));
        Assert.Equal(new[] { 2, 2 }, r.Islands.Select(i => i.BusCount));
        Assert.Equal(new[] { 100.0, 40.0 }, r.Islands.Select(i => i.DemandMw));
    }

    [Fact]
    public void Bug1281_an_island_whose_slack_bus_has_no_unit_gets_no_target_and_the_others_still_balance()
    {
        // gb-full's shape: the first slack in bus order (here bus 1, there 6774) is a small island with no unit on its
        // slack bus. Its units keep their outputs and the power flow's slack bus takes its balance; the main island is
        // balanced on its own slack unit (Melksham on gb-full, which stayed at its file value before).
        GridModel m = Model(
            new[]
            {
                new Bus(1, BusType.Slack, BaseKv: 132), new Bus(2, BusType.Pq, Pd: 5, BaseKv: 132),
                new Bus(10, BusType.Slack, BaseKv: 400), new Bus(11, BusType.Pq, Pd: 100, BaseKv: 400),
            },
            new[] { new Generator(2, 3, Pmax: 10), new Generator(10, 0, Pmax: 1000), new Generator(11, 60, Pmax: 100) },
            new[] { new Branch(1, 2, 0.01, 0.1, Name: "L1-2"), new Branch(10, 11, 0.01, 0.1, Name: "L10-11") });
        Dispatcher.BalanceResult r = Dispatcher.BalanceDetailed(m, 0.02);
        Assert.True(double.IsNaN(r.SlackTargetMw));                     // as before: the first slack bus has no unit
        Assert.Contains("slack bus 1 has no generator", r.SlackCapacityNote, StringComparison.Ordinal);
        Assert.Equal(3.0, r.Model.Generators[0].Pg);                    // nothing in the small island is promoted
        Assert.Equal(100 * (1 + 0.02) - 60, r.Model.Generators[1].Pg);   // was 0 (the old single target went nowhere)
        Assert.Equal(60.0, r.Model.Generators[2].Pg);
        Assert.True(double.IsNaN(r.Islands[0].TargetMw));
        Assert.Equal(r.Model.Generators[1].Pg, r.Islands[1].TargetMw);
    }

    [Fact]
    public void Bug1281_an_island_with_no_slack_is_balanced_by_no_one_and_said()
    {
        // Bus 3 has no branch: no slack can reach it (GridModel.Validate refuses such a model, D-DOC-082). Its 20 MW is
        // left out of the slack's target and named, instead of being put on a unit that cannot supply it.
        GridModel m = Model(
            new[] { new Bus(1, BusType.Slack, BaseKv: 132), new Bus(2, BusType.Pq, Pd: 50, BaseKv: 132), new Bus(3, BusType.Pq, Pd: 20, BaseKv: 132) },
            new[] { new Generator(1, 0, Pmax: 500) },
            new[] { new Branch(1, 2, 0.01, 0.1, Name: "L12") });
        Dispatcher.BalanceResult r = Dispatcher.BalanceDetailed(m, 0.02);
        Assert.Equal(50 * (1 + 0.02), r.SlackTargetMw);   // was 70 x 1.02
        Assert.Contains("islands with no slack bus", r.SlackCapacityNote, StringComparison.Ordinal);
        Assert.Contains("20.0 MW", r.SlackCapacityNote, StringComparison.Ordinal);
    }

    [Fact]
    public void Bug1281_a_one_island_case_balances_exactly_as_before()
    {
        // The one-island sums are the old ones, in the same order: demand over every bus, fixed generation over every
        // unit but the marginal one.
        GridModel m = IeeeCases.Case9();
        Dispatcher.BalanceResult r = Dispatcher.BalanceDetailed(m, 0.02);
        double demand = m.Buses.Sum(b => b.Pd);
        int slack = m.Buses.Single(b => b.Type == BusType.Slack).Id;
        int marginal = m.Generators.Select((g, i) => (g, i)).First(x => x.g.Bus == slack).i;
        double fixedGen = m.Generators.Where((_, i) => i != marginal).Sum(g => g.Pg);
        Assert.Equal(BitConverter.DoubleToInt64Bits(Math.Max(0, demand * (1 + 0.02) - fixedGen)), BitConverter.DoubleToInt64Bits(r.SlackTargetMw));
        Assert.Single(r.Islands);
        Assert.Null(r.SlackCapacityNote);
    }

    // ------------------------------------------------------------------------------------------------ #523 damping base

    private static string DynFixture => Path.Combine(CliProcess.Root(), "tests", "GridSim.Tests", "fixtures", "dynamics", "wscc9-genrou.dynamics.json");

    private static string DynSchemas => Path.Combine(CliProcess.Root(), "schemas", "v2");

    [Fact]
    public void Bug523_the_files_damping_is_on_the_machine_base_and_is_carried_to_the_system_base()
    {
        // PSS/E: D in pu on MBASE (schemas/schemaNotes.md, the DYR reader, SubtransientInit). Bus 2's unit is rated 192 MVA
        // on case9's 100 MVA base, so its 0.5 pu machine-base damping is 0.96 pu on the system base.
        GridModel model = IeeeCases.Case9();
        MachineDynamicsSet set = MachineDynamicsLoader.Load(DynFixture, DynSchemas, model);
        Assert.Equal(192.0, model.Generators[1].MBase);
        Assert.Equal(new[] { 0.0, 0.5 * (192.0 / 100.0), 0.0 }, DynDataCli.Damping(model, null, set));

        // A machine whose base is the system base keeps the file's value bit for bit (the factor is exactly 1).
        GridModel onSystemBase = model.CopyWith(generators: model.Generators.Select(g => g with { MBase = model.BaseMva }).ToList());
        MachineDynamicsSet set2 = MachineDynamicsLoader.Load(DynFixture, DynSchemas, onSystemBase);
        Assert.Equal(BitConverter.DoubleToInt64Bits(0.5), BitConverter.DoubleToInt64Bits(DynDataCli.Damping(onSystemBase, null, set2)[1]));
    }

    // ------------------------------------------------------------------------------------------------ #952 script hash

    [Fact]
    public void Bug952_a_scripts_case_folder_hash_reads_through_the_shared_input_limit()
    {
        using TrackedTempDir dir = TestTemp.NewDir("gridsim-d8-952-");
        string folder = Path.Combine(dir.Path, "case-dir");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "big.dat"), new byte[200]);
        var s = new Session(dir.Path);
        using (InputFileLimits.Scope(100))
        {
            // The folder hash reads every file before the loader runs: big.dat is over the limit, so the load is refused
            // naming it (it used to be read whole, then the loader failed for want of system.json).
            ScriptException e = Assert.Throws<ScriptException>(() => s.Execute(Parser.ParseLineText("LOAD CASE \"case-dir\"")!));
            Assert.Contains("big.dat", e.Message, StringComparison.Ordinal);
            Assert.Contains("over the 100-byte limit", e.Message, StringComparison.Ordinal);
        }
    }

    // ------------------------------------------------------------------------------------------------ estate cookie retired

    [Fact]
    public void The_retired_estate_cookie_settings_are_not_read_and_the_defaults_are_unchanged()
    {
        string keys = TestTemp.Under("gridsim-d8-keys-" + Guid.NewGuid().ToString("N"));
        using WebApplicationFactory<Program> f = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("Auth:KeysDirectory", keys);
            b.UseSetting("Auth:ApplicationName", "SomeEstate");
            b.UseSetting("Auth:CookieName", ".Estate.Auth");
            b.UseSetting("Auth:CookieDomain", ".example.com");
        });
        CookieAuthenticationOptions cookie = f.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(IdentityConstants.ApplicationScheme);
        Assert.Equal(".AspNetCore.Identity.Application", cookie.Cookie.Name);
        Assert.Null(cookie.Cookie.Domain);
        var dp = f.Services.GetRequiredService<IOptions<Microsoft.AspNetCore.DataProtection.DataProtectionOptions>>();
        Assert.Equal("GridSim", dp.Value.ApplicationDiscriminator);
    }
}
