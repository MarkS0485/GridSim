# 17. The rpc protocol reference

The complete wire contract of `gridsim rpc`: framing, the request and response envelopes, every operation, the errors,
the limits and the protocol versions. Everything here is the behaviour of `src/GridSim.Cli/RpcCommand.cs`; the CLI
reference's [rpc section](<../manual/0019 CLI reference.md#rpc>) is the user-level summary.

## Framing

- One request is one JSON object on one line, ended by a line feed (a carriage return before it is dropped). One
  response is one line. UTF-8, no byte-order mark.
- Requests are answered in order, one at a time. Pipelining is allowed (send several lines, read several), but there
  is no concurrency inside one host: run several hosts for parallel work.
- A blank line is not a request.
- Over `--listen`, a line longer than 16,777,216 characters, a line that is not JSON and a line that is not a JSON object
  are answered with an error and then the connection ends, so a client speaking another protocol (a browser, an HTTP
  request) never reaches an operation. Over a pipe, a line that is not JSON or not an object is answered with an error
  and the session continues.
- Duplicate property names are refused; nesting deeper than 64 is refused.

## A session

A real session over a pipe (`hello`, `load`, `solve`, a solve of a handle never issued, `stats`, `shutdown`), each
response one line as the host wrote it:

```text
{"protocol":"gridsim-rpc/1","id":1,"op":"hello","status":"ok","exitCode":0,"case_sha256":null,"result":{"protocol":"gridsim-rpc/1","tool":"gridsim 2.1.174+ffe9f8a2ef600f8082dfb762356663b8df85fefc","build_status":"UNSUPPORTED BUILD","operations":["hello","load","release","solve","stats","run-verb","line-constants","shutdown"]}}
{"protocol":"gridsim-rpc/1","id":2,"op":"load","status":"ok","exitCode":0,"case_sha256":"08ff2c3a8d510502dacf8bae013b85b9023d5170027c759f27a31db5512d402f","result":{"handle":"case-1","case":"IEEE 9-bus (WSCC)","buses":9,"branches":9,"case_identity":"built-in-name"}}
{"protocol":"gridsim-rpc/1","id":3,"op":"solve","status":"ok","exitCode":0,"case_sha256":"08ff2c3a8d510502dacf8bae013b85b9023d5170027c759f27a31db5512d402f","result":{"case":"IEEE 9-bus (WSCC)","converged":true,"iterations":4,"max_mismatch_pu":1.639919196257382E-14,"loss_mw":4.641021474482841,"loss_mvar":-92.16012521906433,"bus":[1,2,3,4,5,6,7,8,9],"vm_pu":[1.04,1.025,1.025,1.0257883928440104,1.0126543240177754,1.032352949002368,1.0158825836274985,1.025769372386454,0.9956308580482943],"va_deg":[0,9.280005481642794,4.664751333136765,-2.216787799949793,-3.687396170157065,1.966716074449075,0.7275360768742873,3.7197011546217555,-3.9888052728514722],"p_inj_mw":[71.64102147448249,162.99999999999997,85.00000000000001,-6.833123352771933E-13,-90.00000000000013,6.074552671667178E-13,-100.00000000000074,1.6399191962573822E-12,-125.00000000000031],"q_inj_mvar":[27.0459235334927,6.653660318427831,-10.859709070988526,9.110831137029243E-13,-29.999999999999766,-1.8338272216353743E-13,-34.99999999999988,1.093279464171588E-12,-49.9999999999985]}}
{"protocol":"gridsim-rpc/1","id":4,"op":"solve","status":"error","exitCode":2,"case_sha256":null,"error":{"kind":"unknown-handle","message":"no case is held under handle 'case-7' (it was never issued or has been released)."}}
{"protocol":"gridsim-rpc/1","id":5,"op":"stats","status":"ok","exitCode":0,"case_sha256":null,"result":{"requests":5,"loads":1,"solves":1,"verb_runs":0,"handles":1}}
{"protocol":"gridsim-rpc/1","id":6,"op":"shutdown","status":"ok","exitCode":0,"case_sha256":null,"result":{"stopping":true}}
```

## The request

| Member | Type | Meaning |
|---|---|---|
| `op` | string, required | The operation. |
| `id` | string, number or null | Echoed in the response. Use it to match responses when pipelining. |
| `token` | string | Over `--listen`, required in every request and checked first. Over a pipe, refused. |
| others | per operation | An operation refuses any member it does not take, naming it and listing the ones it takes. |

## The response

| Member | Meaning |
|---|---|
| `protocol` | `gridsim-rpc/1` or `gridsim-rpc/2`. |
| `id`, `op` | From the request. |
| `status` | `ok` or `error`. |
| `exitCode` | The CLI exit-code equivalent: 0 done, 1 input error, 2 usage error, 3 a verdict (a study that ran and failed its check, a solve that did not converge). |
| `case_sha256` | The held case's identity for an operation on a case, else null. |
| `result` | With `status` `ok`: the operation's answer. |
| `error` | With `status` `error`: `kind`, `message`, and for a failed verb its `stdout` and `stderr`. |

A study whose verdict is a failure is `status` `ok` with `exitCode` 3 and its result: the answer exists and says no. An
`error` means there is no answer.

## Numbers

Numbers are written in round-trip form (`"R"`, invariant culture): parse them with a correctly rounded parser and you
have the solver's doubles. Non-finite values are the strings `"NaN"`, `"Infinity"` and `"-Infinity"`. The sample reads
both forms:

```csharp
public static double Number(JsonElement e) =>
    e.ValueKind == JsonValueKind.String
        ? double.Parse(e.GetString()!, NumberStyles.Float, CultureInfo.InvariantCulture)
        : e.GetDouble();
```

## Operations, level 1 (`gridsim-rpc/1`, the default)

| `op` | Takes | Answers |
|---|---|---|
| `hello` | - | `protocol`, `tool` (`gridsim <version>+<commit>`), `build_status` (`RELEASE` or `UNSUPPORTED BUILD`), `operations` |
| `load` | `case`: a built-in name, a `.m`, `.raw`, `.rawx` or `.uct` file, or a case folder | `handle` (`case-1`, `case-2`, ... per session), `case`, `buses`, `branches`, `case_identity` (`built-in-name`, `file` or `files`); `case_sha256` in the envelope |
| `solve` | `handle` | The `pf` verb's solve of the held case: `converged`, `iterations`, `max_mismatch_pu`, `loss_mw`, `loss_mvar`, `bus`, `vm_pu`, `va_deg`, `p_inj_mw`, `q_inj_mvar`; `exitCode` 3 when it does not converge |
| `release` | `handle` | `released: true` |
| `stats` | - | `requests`, `loads`, `solves`, `verb_runs`, `handles` |
| `run-verb` | `verb`, `args` (strings), optional `timeout_s` | The verb run as `gridsim <verb> <args>` in a child process: `document` (the verb's result file, or null), `stdout`, `stderr` |
| `line-constants` | `geometry` (a `gridsim-lineconstants/1` object), optional `per_unit` | The `line-constants` result document |
| `shutdown` | - | `stopping: true`; the session ends (over `--listen`, the host stops) |

The case identity (`case_sha256`) is the SHA-256 of the file for a file case, of the consumed files for a folder or JSON
case, and of `built-in:<name>:<version>+<commit>` for a built-in name.

## Level 2 (`gridsim rpc --protocol 2`, `gridsim-rpc/2`)

Level 2 answers every level 1 operation the same way apart from the label and the handle, and adds an editable object
model over each held case: `elements`, `get`, `set`, `edits`, `study`, `save`, `add` and `delete`. Its handles carry a
random token of the host (`case-<token>-1`), so a handle from another host, or from this program before a restart, is
refused. `study` runs `pf`, `nminus1`, `nminus2`, `iec60909`, `fault`, `acopf-full`, `dcopf`, `scopf` or `stability` on
the case as it stands, edits included. The element keys and attributes are in
[technical ch. 41](<../technical/0041 Scripting object model and API.md>).

## Errors

| `kind` | When |
|---|---|
| `malformed-request` | Not JSON, not an object, over the line limit, `op` missing or not a string, a bad `id` |
| `unauthorised` | Over `--listen`, no token or the wrong one (the connection ends) |
| `unknown-operation` | An `op` the level does not have (the message lists them) |
| `bad-argument` | A missing or wrong-typed member, a member the operation does not take, a path outside the working folder or a network path over `--listen`, a refused flag in `args` |
| `unknown-handle` | A handle never issued, released, or (level 2) issued by another host |
| `licence-refused` | The licence does not cover the case (the CLI's own message) |
| `case-load-failed` | The case could not be read |
| `solve-failed` | The solver refused the case |
| `verb-failed` | The verb wrote no result and exited non-zero (its `stdout` and `stderr` are in the error) |
| `timeout` | `run-verb` ran past `timeout_s`; its process tree was killed |
| `host-failed`, `internal-error` | The host could not run the verb, or an operation hit a defect; the session continues |

An error never ends a pipe session; over `--listen` only the framing and token errors end the connection.

## Cancellation and limits

- There is no cancel operation. A `run-verb` with `timeout_s` is killed at its deadline (`timeout`). Closing the
  connection ends a `--listen` session; the next connection gets a fresh session with no handles.
- One connection at a time over `--listen`. Requests on it are sequential.
- The first request within 10 seconds of the connection; `--idle-seconds` of silence (default 120) then closes it.

## Versions

The protocol label is the version. Level 1 is fixed: its responses are byte for byte what they were when it was
published, and `--protocol 1` is the default. New operations arrive as a new level (`--protocol 2` added the object
model) and as additive members of existing answers (`build_status` in `hello`). A client checks `protocol` in `hello`
and ignores members it does not know.

## Determinism

A response is a pure function of the request and the session's earlier requests: no timestamps, no process ids, no
temporary paths (a verb's temporary result path is written as `<result>`), handles numbered per session. Level 2 handles
and the level 2 `hello` carry the host's random token, by design.

## See also

- [Chapter 18, Driving studies and streaming](<0018 Driving studies and streaming.md>)
- [Technical ch. 41, Scripting object model and API](<../technical/0041 Scripting object model and API.md>)
- [Technical ch. 47, MCP server design](<../technical/0047 MCP server design.md>)
