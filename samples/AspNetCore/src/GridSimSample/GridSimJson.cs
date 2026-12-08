using System.Text.Json;
using System.Text.Json.Serialization;

namespace GridSimSample;

/// <summary>
/// The JSON rules for every GridSim number this host writes. System.Text.Json writes a double in its shortest
/// round-trip form, so a client that parses the text gets the same IEEE 754 value back, bit for bit, and it never
/// depends on the server's culture. The one addition: a non-finite value (an infinite reactive limit, a NaN that marks
/// "not computed") is written as the string <c>"NaN"</c>, <c>"Infinity"</c> or <c>"-Infinity"</c>, the spelling the
/// GridSim CLI and <c>gridsim rpc</c> use, instead of failing the response.
/// </summary>
public static class GridSimJson
{
    /// <summary>Apply the rules to a serializer options object (the minimal API and MVC options both get them).</summary>
    public static void Configure(JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals;
        options.Converters.Add(new JsonStringEnumConverter());
    }

    /// <summary>A standalone copy of the rules (web defaults: camelCase names).</summary>
    public static JsonSerializerOptions Options { get; } = Create();

    private static JsonSerializerOptions Create()
    {
        var o = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        Configure(o);
        o.MakeReadOnly(populateMissingResolver: true);
        return o;
    }
}
