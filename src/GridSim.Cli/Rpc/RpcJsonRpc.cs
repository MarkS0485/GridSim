using System.Text;
using System.Text.Json;

namespace GridSim.Cli;

/// <summary>
/// #443 (owner's ruling 2026-11-30): <c>gridsim rpc --protocol jsonrpc</c>, the JSON-RPC 2.0 framing of the level 2
/// operations (<see cref="RpcProtocol.LabelJsonRpc"/>). Each line is one request object or one batch (an array of request
/// objects); each answer is one line. The operations, their arguments and every rule of the endpoint (the verb allow-list,
/// the local-address rule, the token over <c>--listen</c>, the working-folder confinement, the line bound) are exactly those of
/// <c>gridsim-rpc/2</c>: a request is translated to a level 2 request and answered by the same code.
/// <list type="bullet">
/// <item>Request: <c>{"jsonrpc": "2.0", "method": "&lt;operation&gt;", "params": {...}, "id": ...}</c>. <c>params</c> is an
/// object of the operation's arguments by name (as the level 2 request members), or absent; over <c>--listen</c> it carries
/// <c>"token"</c>. By-position params (an array) are refused (-32602). <c>id</c> is a string, a number or null and is
/// returned exactly as written (its JSON text and type).</item>
/// <item>A request with no <c>id</c> member is a notification: it is run and gets no answer, even when it fails.</item>
/// <item>A batch is answered by one array of the answers to its requests that are not notifications, in request order; a batch
/// of notifications only gets no answer; an empty batch is one Invalid Request error.</item>
/// <item>Result: <c>{"jsonrpc": "2.0", "result": {"exitCode": n, "case_sha256": ..., ...the operation's result...}, "id": ...}</c>.</item>
/// <item>Error: <c>{"jsonrpc": "2.0", "error": {"code": c, "message": "...", "data": {"kind": "...", "exitCode": n,
/// "case_sha256": ..., "stdout"?, "stderr"?}}, "id": ...}</c> with the standard codes: -32700 the line is not JSON (id null),
/// -32600 not a valid request object, -32601 unknown method, -32602 invalid params (a bad argument, an unknown handle, a
/// bad geometry), -32603 internal error, and -32000 for every other refusal of an operation (its GridSim kind in
/// <c>data.kind</c>; -32001 for <c>unauthorised</c>).</item>
/// <item>Over <c>--listen</c>, as at level 2, a line that is not JSON, or not an object or array, and a request without the
/// host's token end the connection after their answer.</item>
/// </list>
/// </summary>
internal static partial class RpcCommand
{
    private sealed partial class Session
    {
        /// <summary>One JSON-RPC line: its answer, or null when nothing is to be written (notifications only).</summary>
        private string? HandleJsonRpc(string line, bool overLong, out bool shutdown, out bool fatal)
        {
            shutdown = false;
            fatal = false;
            if (overLong || line.Length > MaxLineChars)
            {
                fatal = true;
                return JsonRpcError(null, -32600, $"Invalid Request: the request line exceeds {MaxLineChars} characters.", "malformed-request", null);
            }
            JsonDocument doc;
            try { doc = JsonDocument.Parse(line, new JsonDocumentOptions { AllowDuplicateProperties = false, MaxDepth = 64 }); }
            catch (JsonException ex)
            {
                fatal = OnNetwork;
                return JsonRpcError(null, -32700, "Parse error: the line is not valid JSON: " + ex.Message, "malformed-request", null);
            }
            using (doc)
            {
                JsonElement root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object) return JsonRpcOne(root, out shutdown, out fatal);
                if (root.ValueKind != JsonValueKind.Array)
                {
                    fatal = OnNetwork;
                    return JsonRpcError(null, -32600, "Invalid Request: a line must hold a request object or an array of them.", "malformed-request", null);
                }
                if (root.GetArrayLength() == 0)
                    return JsonRpcError(null, -32600, "Invalid Request: an empty batch.", "malformed-request", null);
                if (root.GetArrayLength() > MaxBatchRequests)
                    return JsonRpcError(null, -32600, $"Invalid Request: a batch holds at most {MaxBatchRequests} requests; this one holds {root.GetArrayLength()}.", "malformed-request", null);
                var answers = new List<string>();
                foreach (JsonElement item in root.EnumerateArray())
                {
                    string? answer = JsonRpcOne(item, out bool stop, out bool end);
                    if (answer is not null) answers.Add(answer);
                    shutdown |= stop;
                    if (end) { fatal = true; break; }   // a request without the token ends the batch and the connection
                }
                return answers.Count == 0 ? null : "[" + string.Join(",", answers) + "]";
            }
        }

        /// <summary>One request object of a line or a batch: translated to a level 2 request, answered by <see cref="Handle"/>,
        /// and its answer rewritten as a JSON-RPC response (null for a notification).</summary>
        private string? JsonRpcOne(JsonElement req, out bool shutdown, out bool fatal)
        {
            shutdown = false;
            fatal = false;
            // CLI-03 / R2-03: over --listen the token (in params) is checked first, before anything else in the request, so
            // nothing about the request is answered without it; a request without it gets the unauthorised error (no id) and
            // ends the connection.
            if (OnNetwork)
            {
                bool carries = req.ValueKind == JsonValueKind.Object && req.TryGetProperty("params", out JsonElement tp)
                    && tp.ValueKind == JsonValueKind.Object && TokenMatches(tp);
                if (!carries)
                {
                    fatal = true;
                    return JsonRpcError(null, -32001, "a request over --listen must carry the host's token as \"token\" in its params (read it from the file that \"token_file\" names on the host's first output line).", "unauthorised", null);
                }
                MarkAuthenticated();
            }
            if (req.ValueKind != JsonValueKind.Object)
                return JsonRpcError(null, -32600, "Invalid Request: a batch member must be a request object.", "malformed-request", null);
            bool notification = !req.TryGetProperty("id", out JsonElement idv);
            JsonElement? id = null;
            if (!notification)
            {
                if (idv.ValueKind is not (JsonValueKind.String or JsonValueKind.Number or JsonValueKind.Null))
                    return JsonRpcError(null, -32600, "Invalid Request: id must be a string, a number or null.", "malformed-request", null);
                id = idv;
            }
            string? refusal = null;
            int code = -32600;
            JsonElement method = default, prm = default;
            bool hasParams = false;
            if (!req.TryGetProperty("jsonrpc", out JsonElement ver) || ver.ValueKind != JsonValueKind.String || ver.GetString() != "2.0")
                refusal = "Invalid Request: \"jsonrpc\" must be \"2.0\".";
            else if (!req.TryGetProperty("method", out method) || method.ValueKind != JsonValueKind.String)
                refusal = "Invalid Request: \"method\" must be a string.";
            else
            {
                foreach (JsonProperty p in req.EnumerateObject())
                    if (p.Name is not ("jsonrpc" or "method" or "params" or "id")) { refusal = $"Invalid Request: a request takes jsonrpc, method, params and id; it does not take \"{p.Name}\"."; break; }
                hasParams = req.TryGetProperty("params", out prm);
                if (refusal is not null) { }
                else if (hasParams && prm.ValueKind == JsonValueKind.Array)
                    (refusal, code) = ("Invalid params: params must be an object of named arguments; by-position params are not taken.", -32602);
                else if (hasParams && prm.ValueKind != JsonValueKind.Object)
                    refusal = "Invalid Request: params must be an object.";
                else if (hasParams && (prm.TryGetProperty("op", out _) || prm.TryGetProperty("id", out _)))
                    (refusal, code) = ("Invalid params: params may not hold \"op\" or \"id\" (the method and the id are members of the request).", -32602);
            }
            if (refusal is not null)
                return notification ? null : JsonRpcError(id, code, refusal, code == -32602 ? "bad-argument" : "malformed-request", null);

            // The level 2 request: the named params, then the method as "op" and the id (absent for a notification).
            string inner;
            using (var ms = new MemoryStream())
            {
                using (var w = new Utf8JsonWriter(ms, WriterOptions))
                {
                    w.WriteStartObject();
                    if (hasParams) foreach (JsonProperty p in prm.EnumerateObject()) p.WriteTo(w);
                    w.WriteString("op", method.GetString());
                    if (id is JsonElement i) { w.WritePropertyName("id"); i.WriteTo(w); }
                    w.WriteEndObject();
                }
                inner = Encoding.UTF8.GetString(ms.ToArray());
            }
            string answer = Handle(inner, false, out shutdown, out fatal);
            return notification ? null : Rewrap(answer, id);
        }

        /// <summary>A level 2 answer rewritten as a JSON-RPC response with <paramref name="id"/>.</summary>
        private static string Rewrap(string answer, JsonElement? id)
        {
            using JsonDocument d = JsonDocument.Parse(answer);
            JsonElement r = d.RootElement;
            int exit = r.GetProperty("exitCode").GetInt32();
            JsonElement sha = r.GetProperty("case_sha256");
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms, WriterOptions))
            {
                w.WriteStartObject();
                w.WriteString("jsonrpc", "2.0");
                if (r.TryGetProperty("error", out JsonElement e))
                {
                    string kind = e.GetProperty("kind").GetString()!;
                    w.WriteStartObject("error");
                    w.WriteNumber("code", CodeOf(kind));
                    w.WriteString("message", e.GetProperty("message").GetString());
                    w.WriteStartObject("data");
                    w.WriteString("kind", kind);
                    w.WriteNumber("exitCode", exit);
                    w.WritePropertyName("case_sha256");
                    sha.WriteTo(w);
                    if (e.TryGetProperty("stdout", out JsonElement so)) { w.WritePropertyName("stdout"); so.WriteTo(w); }
                    if (e.TryGetProperty("stderr", out JsonElement se)) { w.WritePropertyName("stderr"); se.WriteTo(w); }
                    w.WriteEndObject();
                    w.WriteEndObject();
                }
                else
                {
                    w.WriteStartObject("result");
                    w.WriteNumber("exitCode", exit);
                    w.WritePropertyName("case_sha256");
                    sha.WriteTo(w);
                    foreach (JsonProperty p in r.GetProperty("result").EnumerateObject()) p.WriteTo(w);
                    w.WriteEndObject();
                }
                w.WritePropertyName("id");
                if (id is JsonElement i) i.WriteTo(w); else w.WriteNullValue();
                w.WriteEndObject();
            }
            return Encoding.UTF8.GetString(ms.ToArray());
        }

        /// <summary>The JSON-RPC error code of a GridSim error kind.</summary>
        internal static int CodeOf(string kind) => kind switch
        {
            "malformed-request" => -32600,
            "unknown-operation" => -32601,
            "bad-argument" or "unknown-handle" or "bad-geometry" => -32602,
            "internal-error" => -32603,
            "unauthorised" => -32001,
            _ => -32000,
        };

        private static string JsonRpcError(JsonElement? id, int code, string message, string kind, string? sha)
        {
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms, WriterOptions))
            {
                w.WriteStartObject();
                w.WriteString("jsonrpc", "2.0");
                w.WriteStartObject("error");
                w.WriteNumber("code", code);
                w.WriteString("message", message);
                w.WriteStartObject("data");
                w.WriteString("kind", kind);
                w.WriteNumber("exitCode", CliExit.Usage);
                if (sha is null) w.WriteNull("case_sha256"); else w.WriteString("case_sha256", sha);
                w.WriteEndObject();
                w.WriteEndObject();
                w.WritePropertyName("id");
                if (id is JsonElement i) i.WriteTo(w); else w.WriteNullValue();
                w.WriteEndObject();
            }
            return Encoding.UTF8.GetString(ms.ToArray());
        }
    }
}
