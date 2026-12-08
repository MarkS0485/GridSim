using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace GridSimSample.Tests;

/// <summary>The sample hosted in memory, with settings a test can override.</summary>
public class SampleFactory : WebApplicationFactory<Program>
{
    /// <summary>Settings laid over the sample's appsettings.json; none for the plain fixture.</summary>
    protected virtual IReadOnlyDictionary<string, string?>? Settings => null;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.UseEnvironment("Development");
        if (Settings is { } settings)
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(settings));
    }
}

/// <summary>The sample with <paramref name="settings"/> laid over its configuration.</summary>
public sealed class ConfiguredFactory(IReadOnlyDictionary<string, string?> settings) : SampleFactory
{
    protected override IReadOnlyDictionary<string, string?>? Settings => settings;
}

/// <summary>Paths in the repository and shared JSON helpers.</summary>
public static class Repo
{
    /// <summary>The repository root (the folder holding GridSim.slnx).</summary>
    public static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "GridSim.slnx"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("GridSim.slnx not found above the test folder");
    }

    /// <summary>The build configuration this test assembly was built in (Debug or Release), read from its own path.</summary>
    public static string Configuration()
    {
        string[] parts = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar).Split(Path.DirectorySeparatorChar);
        return parts[^2];
    }

    /// <summary>The gridsim CLI built beside these tests (the project reference builds it first).</summary>
    public static string Cli() => Built(Path.Combine("src", "GridSim.Cli", "bin", Configuration(), "net10.0", "gridsim.dll"));

    /// <summary>The GridSim web host built beside these tests.</summary>
    public static string Web() => Built(Path.Combine("src", "GridSim.Web", "bin", Configuration(), "net10.0", "GridSim.Web.dll"));

    /// <summary>A MATPOWER case from data/matpower/lib.</summary>
    public static string Matpower(string name) => Path.Combine(Root(), "data", "matpower", "lib", name);

    /// <summary>A fresh folder for one test, removed by the caller.</summary>
    public static string TempFolder()
    {
        string dir = Path.Combine(Path.GetTempPath(), "gridsim-sample-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string Built(string relative)
    {
        string path = Path.Combine(Root(), relative);
        if (!File.Exists(path)) throw new FileNotFoundException("not built; build the sample tests first", path);
        return path;
    }

    /// <summary>The sample's JSON rules (camelCase, named non-finite numbers).</summary>
    public static JsonSerializerOptions Json => GridSimJson.Options;

    /// <summary>POST JSON and read the answer as a document.</summary>
    public static async Task<(HttpResponseMessage Response, JsonDocument Body)> PostAsync(HttpClient client, string url, object body)
    {
        ArgumentNullException.ThrowIfNull(client);
        HttpResponseMessage response = await client.PostAsJsonAsync(url, body, Json);
        JsonDocument doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return (response, doc);
    }
}
