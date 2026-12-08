using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GridSim.Core.Compute;

/// <summary>
/// The canonical JSON form that compute identities are hashed over (technical ch. 50). One object gives one byte
/// sequence, wherever and however it was built:
/// <list type="bullet">
/// <item>UTF-8 without a byte-order mark, compact (no whitespace), no trailing newline;</item>
/// <item>object members in ordinal (UTF-16 code unit) order of their names, at every level;</item>
/// <item>array elements in their given order;</item>
/// <item>strings escaped only where JSON requires it (quote, backslash and control characters), so non-ASCII text is
/// written as itself;</item>
/// <item>values limited to strings, <c>true</c>, <c>false</c>, <c>null</c> and integers. A non-integer number is refused,
/// so no identity ever depends on how a floating-point value is formatted.</item>
/// </list>
/// </summary>
public static class CanonicalJson
{
    private static readonly JsonWriterOptions Options = new()
    {
        Indented = false,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        SkipValidation = false
    };

    /// <summary>The canonical bytes of <paramref name="node"/>.</summary>
    /// <exception cref="ArgumentException">A value is a non-integer number, or an object has two members of one name.</exception>
    public static byte[] Encode(JsonNode? node)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, Options)) Write(writer, node, "$");
        return stream.ToArray();
    }

    /// <summary>The canonical text of <paramref name="node"/> (the UTF-8 decoding of <see cref="Encode"/>).</summary>
    public static string Text(JsonNode? node) => new UTF8Encoding(false).GetString(Encode(node));

    private static void Write(Utf8JsonWriter w, JsonNode? node, string path)
    {
        switch (node)
        {
            case null:
                w.WriteNullValue();
                return;
            case JsonObject obj:
                w.WriteStartObject();
                var names = new List<string>(obj.Count);
                foreach (KeyValuePair<string, JsonNode?> member in obj) names.Add(member.Key);
                names.Sort(StringComparer.Ordinal);
                for (int i = 1; i < names.Count; i++)
                    if (string.Equals(names[i - 1], names[i], StringComparison.Ordinal))
                        throw new ArgumentException($"{path} has two members named \"{names[i]}\".", nameof(node));
                foreach (string name in names)
                {
                    w.WritePropertyName(name);
                    Write(w, obj[name], path + "." + name);
                }
                w.WriteEndObject();
                return;
            case JsonArray array:
                w.WriteStartArray();
                for (int i = 0; i < array.Count; i++) Write(w, array[i], $"{path}[{i}]");
                w.WriteEndArray();
                return;
            case JsonValue value:
                WriteValue(w, value, path);
                return;
            default:
                throw new ArgumentException($"{path} is not a JSON value.", nameof(node));
        }
    }

    private static void WriteValue(Utf8JsonWriter w, JsonValue value, string path)
    {
        JsonElement e;
        if (value.TryGetValue(out JsonElement parsed)) e = parsed;
        else
        {
            using JsonDocument doc = JsonDocument.Parse(value.ToJsonString());
            e = doc.RootElement.Clone();
        }
        switch (e.ValueKind)
        {
            case JsonValueKind.String: w.WriteStringValue(e.GetString()); return;
            case JsonValueKind.True: w.WriteBooleanValue(true); return;
            case JsonValueKind.False: w.WriteBooleanValue(false); return;
            case JsonValueKind.Null: w.WriteNullValue(); return;
            case JsonValueKind.Number:
                if (e.TryGetInt64(out long l)) { w.WriteNumberValue(l); return; }
                throw new ArgumentException($"{path} is the number {e.GetRawText()}: canonical JSON takes integers only.", nameof(value));
            default:
                throw new ArgumentException($"{path} is not a JSON value.", nameof(value));
        }
    }
}
