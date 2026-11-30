# 18. Driving studies and streaming

Through the socket a client reaches every GridSim study, not only the power flow: `run-verb` runs any CLI verb and
returns its result document, and level 2 adds `study` on an edited case. This chapter shows both, how a long study is
bounded, and how a client streams a running simulation from `/ws/sim`.

## Any study: run-verb

`run-verb` runs `gridsim <verb> <args>` as a child process of the host, exactly as the command line would, and returns
the verb's own result document (the file `--json` would write), its standard output and its standard error. The host
adds `--json <temporary file>` itself, so a client never names a result path, and `--json`, `--csv` and `--out` are
refused in `args` for those verbs. The request for an N-1 screen of case9:

```text
{"id":1,"op":"run-verb","verb":"nminus1","args":["case9"]}
```

and what came back, with a request that tried to name its own result file:

```text
status ok exitCode 3
document members: schema, tool, buildStatus, verb, args, exitCode, summary, tables
stdout first line: GridSim  -  N-1 branch screening: IEEE 9-bus (WSCC)
status error exitCode 2
{'kind': 'bad-argument', 'message': "--json is the endpoint's to give: it writes the result to a temporary file and returns the document."}
```

The N-1 screen answered `status` `ok` with `exitCode` 3: it ran, and its verdict is that case9 is not N-1 secure. The
document is the CLI's `gridsim-result` document (`schema`, `tool`, `buildStatus`, `verb`, `args`, `exitCode`, `summary`,
`tables`), the same document the CLI writes and `gridsim result-diff` compares; its `args` no longer carry the temporary
path, so it does not depend on where the host wrote it.

Every verb and its flags are in [user manual ch. 19](<../manual/0019 CLI reference.md>): `iec60909`, `fault`, `dcopf`,
`acopf-full`, `scopf`, `nminus2`, `stability`, `qsts`, `hosting`, `harmonics`, `emt` and the rest run the same way.

## Bounding a long study

A verb runs until it ends unless the request gives `timeout_s`; at the deadline the host kills the verb's process tree and
answers an error of kind `timeout`. The host serves one request at a time, so a long verb holds the connection: run long
studies on a host of their own, and keep a second host for quick solves.

There is no progress message in the protocol: a request is answered once, when it is done. For progress, split the
study into requests (one `solve` per outage on an edited case at level 2, for example) or run it in process (chapter 8).

## Edited cases: level 2

At level 2 a held case is editable. `set`, `add` and `delete` change it in one revision each and are checked before they
apply; `solve` and `study` then work on the case as it stands. `study` runs `pf`, `nminus1`, `nminus2`, `iec60909`,
`fault`, `acopf-full`, `dcopf`, `scopf` or `stability`: with no edit it passes the loaded case as the CLI would; with
edits it writes the case as a JSON v2 case to a temporary folder, reads it back, checks every attribute survived, and runs
the verb on that. The element keys and attributes are in [technical ch. 41](<../technical/0041 Scripting object model and API.md>).
The GridSim MCP server builds its case-editing tools on exactly these operations (chapter 21).

## Streaming a simulation: /ws/sim

`/ws/sim` streams a running simulation rather than answering requests. After `start` the server sends one `topology`
frame (the buses, branches and fleet of the case, once) and then a `state` frame per tick (the solved state and every
dashboard block); control frames steer it:

| Control frame | Effect |
|---|---|
| `{"action":"start","case":"case9"}` | Open a live session on the case (optional `fps`, `solver`, `source`, `assetGraph`, `waveField`) |
| `{"action":"play"}`, `pause`, `step` | Run, stop, or advance one frame |
| `{"action":"seek","value":0.5}` | Replay only: jump to half-way |
| `{"action":"speed","value":10}` | Frames per second, 0.1 to 60 |
| `{"action":"trip","value":500}` | Live only: trip 500 MW of infeed |

Anything the server cannot act on is answered with `{"type":"error","message":"..."}` and the connection stays open.
The sample's test drives it end to end against a real web host:

```csharp
await sim.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/ws/sim"), timeout.Token);
await sim.SendAsync(new JsonObject { ["action"] = "start", ["case"] = "case9" }, timeout.Token);

using JsonDocument? topology = await sim.ReceiveTypeAsync("topology", timeout.Token);
Assert.NotNull(topology);
await sim.SendAsync(new JsonObject { ["action"] = "step" }, timeout.Token);
using JsonDocument? state = await sim.ReceiveTypeAsync("state", timeout.Token);
Assert.NotNull(state);

await sim.SendAsync(new JsonObject { ["action"] = "jump" }, timeout.Token);
using JsonDocument? error = await sim.ReceiveTypeAsync("error", timeout.Token);
Assert.NotNull(error);
Assert.Contains("jump", error.RootElement.GetProperty("message").GetString(), StringComparison.Ordinal);
```

State frames go through a queue of 256 that drops the oldest under back-pressure (the topology frame is never dropped),
so a slow client sees the latest state rather than an ever-growing delay. A control frame over 16 KiB closes the socket.
The frame shapes are in [technical ch. 10](<../technical/0010 File and wire formats.md>) and the protocol in
[technical ch. 34](<../technical/0034 Web host, REST and WebSocket, SSO and sessions.md>).

## Limits

- `gridsim rpc` has no progress message and no cancel operation; `timeout_s` and closing the connection are the
  controls.
- `/ws/sim` runs a simulation of a catalogue case; it does not take an uploaded case or run an arbitrary study.

## See also

- [Chapter 17, The rpc protocol reference](<0017 The rpc protocol reference.md>)
- [Chapter 8, Long-running studies](<0008 Long-running studies.md>)
- [User manual ch. 9, The web app and REST and WebSocket API](<../manual/0009 The web app and REST and WebSocket API.md>)
