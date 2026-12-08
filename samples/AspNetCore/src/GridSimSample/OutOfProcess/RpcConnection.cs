using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GridSimSample.OutOfProcess;

/// <summary>An rpc operation answered <c>status: "error"</c>: <see cref="Kind"/> is the protocol's error kind.</summary>
public sealed class RpcException(string kind, string message, int exitCode) : Exception(message)
{
    /// <summary>The error kind (<c>bad-argument</c>, <c>unknown-handle</c>, <c>licence-refused</c>, ...).</summary>
    public string Kind { get; } = kind;

    /// <summary>The CLI exit code equivalent: 1 input, 2 usage.</summary>
    public int ExitCode { get; } = exitCode;
}

/// <summary>
/// One <c>gridsim rpc --listen</c> host and the one TCP connection to it. The protocol (<c>gridsim-rpc/1</c>) is one
/// JSON object per line each way, answered in order, so requests on a connection are serialised here; for more
/// throughput run several hosts. The host is started as a child process on a loopback port the system chooses; its
/// first output line names the port and the token file, and every request carries the token.
/// </summary>
public sealed class RpcConnection : IAsyncDisposable
{
    private readonly Process _process;
    private readonly TcpClient _tcp;
    private readonly StreamReader _reader;
    private readonly StreamWriter _writer;
    private readonly string _token;
    private readonly SemaphoreSlim _turn = new(1, 1);
    private int _nextId;

    private RpcConnection(Process process, TcpClient tcp, string token)
    {
        _process = process;
        _tcp = tcp;
        _token = token;
        NetworkStream stream = tcp.GetStream();
        _reader = new StreamReader(stream, new UTF8Encoding(false));
        _writer = new StreamWriter(stream, new UTF8Encoding(false)) { NewLine = "\n", AutoFlush = true };
    }

    /// <summary>The address the host listens on (loopback).</summary>
    public required IPEndPoint Endpoint { get; init; }

    /// <summary>
    /// Start <c>gridsim rpc --listen 127.0.0.1:0</c> in <paramref name="workFolder"/> and connect to it.
    /// <paramref name="cli"/> is the gridsim program, or its <c>gridsim.dll</c> (then run with <c>dotnet</c>).
    /// </summary>
    public static async Task<RpcConnection> StartAsync(string cli, string workFolder, CancellationToken ct)
    {
        Directory.CreateDirectory(workFolder);
        var psi = new ProcessStartInfo(cli.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? "dotnet" : cli)
        {
            WorkingDirectory = workFolder,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        if (cli.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) psi.ArgumentList.Add(cli);
        foreach (string a in new[] { "rpc", "--listen", "127.0.0.1:0", "--idle-seconds", "0" }) psi.ArgumentList.Add(a);

        Process process = Process.Start(psi) ?? throw new InvalidOperationException("could not start gridsim rpc");
        process.ErrorDataReceived += (_, _) => { };   // stderr carries engine chatter; drained so it never blocks the host
        process.BeginErrorReadLine();

        // First line: {"protocol":"gridsim-rpc/1","listening":"127.0.0.1:<port>","token_file":"<path>"}
        string? first = await process.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false);
        if (first is null) throw new InvalidOperationException("gridsim rpc ended before it listened");
        using JsonDocument hello = JsonDocument.Parse(first);
        string listening = hello.RootElement.GetProperty("listening").GetString()!;
        string tokenFile = hello.RootElement.GetProperty("token_file").GetString()!;
        string token = (await File.ReadAllTextAsync(tokenFile, ct).ConfigureAwait(false)).Trim();

        IPEndPoint endpoint = IPEndPoint.Parse(listening);
        var tcp = new TcpClient();
        await tcp.ConnectAsync(endpoint, ct).ConfigureAwait(false);
        return new RpcConnection(process, tcp, token) { Endpoint = endpoint };
    }

    /// <summary>
    /// Send one request (<paramref name="op"/> plus <paramref name="fields"/>) and read its response. Returns the
    /// <c>result</c> object; an error response throws <see cref="RpcException"/>. The whole response is returned in
    /// <paramref name="envelope"/> (protocol, id, op, status, exitCode, case_sha256).
    /// </summary>
    public async Task<(JsonElement Result, JsonElement Envelope)> CallAsync(string op, JsonObject? fields, CancellationToken ct)
    {
        var request = new JsonObject
        {
            ["id"] = Interlocked.Increment(ref _nextId),
            ["op"] = op,
            ["token"] = _token,
        };
        if (fields is not null)
            foreach (KeyValuePair<string, JsonNode?> f in fields) request[f.Key] = f.Value?.DeepClone();

        await _turn.WaitAsync(ct).ConfigureAwait(false);
        string? line;
        try
        {
            await _writer.WriteLineAsync(request.ToJsonString().AsMemory(), ct).ConfigureAwait(false);
            line = await _reader.ReadLineAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _turn.Release();
        }
        if (line is null) throw new IOException("the rpc host closed the connection");

        using JsonDocument doc = JsonDocument.Parse(line);
        JsonElement envelope = doc.RootElement.Clone();
        if (envelope.GetProperty("status").GetString() == "error")
        {
            JsonElement e = envelope.GetProperty("error");
            throw new RpcException(e.GetProperty("kind").GetString()!, e.GetProperty("message").GetString()!,
                envelope.GetProperty("exitCode").GetInt32());
        }
        return (envelope.GetProperty("result"), envelope);
    }

    /// <summary>A protocol number: a JSON number, or <c>"NaN"</c> / <c>"Infinity"</c> / <c>"-Infinity"</c> as a string.</summary>
    public static double Number(JsonElement e) =>
        e.ValueKind == JsonValueKind.String
            ? double.Parse(e.GetString()!, NumberStyles.Float, CultureInfo.InvariantCulture)
            : e.GetDouble();

    /// <summary>Ask the host to stop, then end the process.</summary>
    public async ValueTask DisposeAsync()
    {
        try
        {
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await CallAsync("shutdown", null, stop.Token).ConfigureAwait(false);
            await _process.WaitForExitAsync(stop.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or RpcException or ObjectDisposedException)
        {
            // The host is gone already or did not stop in time.
        }
        finally
        {
            if (!_process.HasExited) _process.Kill(entireProcessTree: true);
            _reader.Dispose();
            _writer.Dispose();
            _tcp.Dispose();
            _process.Dispose();
            _turn.Dispose();
        }
    }
}
