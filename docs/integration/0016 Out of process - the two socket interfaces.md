# 16. Out of process: the two socket interfaces

Not every caller is a .NET process, and not every .NET host wants the solver inside it. GridSim offers two interfaces for
driving it from outside, and this Part treats them as the equal of embedding: the same engines, the same evidence, and
(chapter 22 proves it) the same bits. This chapter says what each interface is for, how to start it, how to connect and
how a connection is authenticated.

## The two interfaces

| | `gridsim rpc` | `/ws/sim` |
|---|---|---|
| Served by | The `gridsim` CLI, as a resident process | The GridSim web host (`GridSim.Web`) |
| Transport | One JSON object per line, on standard input and output (a pipe), or on a TCP socket with `--listen` | A WebSocket, text frames holding one JSON object |
| Shape | Request and response, in order | A stream: control frames up, a topology frame then a state frame per tick down |
| What it does | Load a case once and solve it again and again; run any CLI verb and return its result document; edit a case through the object model (level 2) | Run a live simulation of a case (or replay a recorded run, or relay a GDA bridge stream) and stream its state |
| Authentication | Over TCP: a per-host random token from a file only the user can read. Over a pipe: the pipe itself | The web host's role bands and sign-on; an anonymous caller on a loopback-only host is an `Operator` |
| Protocol label | `gridsim-rpc/1`, and `gridsim-rpc/2` with `--protocol 2` | `/ws/sim` (described in the OpenAPI document at `/api/openapi.json`) |
| Who uses it today | The GridSim Python package and the GridSim MCP server, both over a pipe | The GridSim dashboard's own stream, and any WebSocket client |

Use `gridsim rpc` to drive studies. Use `/ws/sim` to watch a simulation run.

## Starting an rpc host

Over a pipe, the host reads requests on standard input and writes responses on standard output; anything an engine would
print goes to standard error. There is no network at all:

```text
gridsim rpc
```

Over a socket, `--listen` serves the same lines on one TCP connection at a time. The host refuses any address that is not
loopback unless `--allow-non-loopback` is given, and then only a private IPv4 address (10.0.0.0/8, 172.16.0.0/12,
192.168.0.0/16), because the token and the data travel unencrypted; a public address is always refused. Any exposure beyond
that (a proxy of your own) is not supported, and GridSim gives no security guarantee for it. Port 0 lets the
system choose:

```text
gridsim rpc --listen 127.0.0.1:0 --idle-seconds 0
```

Its first output line is one JSON object with three members: `protocol` (`gridsim-rpc/1`), `listening` (the address
and the port it bound, for example `127.0.0.1:52817`) and `token_file` (the full path of the token file).

The token is 64 hexadecimal characters, written to a new file readable only by the user who started the host (in a 0700
folder, mode 0600, outside Windows; under `%LOCALAPPDATA%` on Windows). The token itself is never printed. The file is
removed when the host stops.

## Connecting and authenticating

A client reads the first line, reads the token from the file, connects, and puts the token in every request as `"token"`.
The sample's `RpcConnection` does exactly that:

```csharp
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
```

The host checks the token first, before anything else in a request. A request without it, or with another, gets an
`unauthorised` error and the connection ends, so another user of the machine, who can reach a loopback port but cannot
read the file, cannot use the host. The first request must arrive within 10 seconds of the connection; after that the
connection closes after `--idle-seconds` of silence (default 120; 0 never). A long-running verb does not count as silence.

Over `--listen` the host also confines files: the case of `load`, the verb of `run-verb` and every file its arguments
name must lie inside the host's working folder, and network (UNC) and device paths are refused. Plug-in model assemblies
are never loaded over `--listen`. Start the host in a folder you own and put the case files there.

## Connecting to /ws/sim

Start the web host (or use a running one) and open a WebSocket to `/ws/sim`:

```text
dotnet src/GridSim.Web/bin/Release/net10.0/GridSim.Web.dll --urls http://127.0.0.1:5540
```

```csharp
public async Task ConnectAsync(Uri uri, CancellationToken ct) => await _socket.ConnectAsync(uri, ct).ConfigureAwait(false);

/// <summary>Send one control frame.</summary>
public async Task SendAsync(JsonObject control, CancellationToken ct)
{
    ArgumentNullException.ThrowIfNull(control);
    byte[] bytes = Encoding.UTF8.GetBytes(control.ToJsonString());
    await _socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, ct).ConfigureAwait(false);
```

On a host that answers only loopback names, an anonymous caller holds the `Operator` band and may drive a stream; on a
host reachable under another name, an anonymous caller is a `Viewer` and every control frame is refused until the caller
signs in or `GridSim:AnonymousRole` says otherwise
([technical ch. 34](<../technical/0034 Web host, REST and WebSocket, SSO and sessions.md>), "Role-based access control").

## Planned

The GridSim MCP server and the Python package drive `gridsim rpc` over a pipe today. Carrying the same `gridsim-rpc`
protocol over a WebSocket, so that the MCP integration and browser clients can reach a remote GridSim through one
authenticated socket, is planned; it is not in this build.

## See also

- [Chapter 17, The rpc protocol reference](<0017 The rpc protocol reference.md>)
- [User manual ch. 19, rpc](<../manual/0019 CLI reference.md#rpc>)
- [User manual ch. 9, The web app and REST and WebSocket API](<../manual/0009 The web app and REST and WebSocket API.md>)
