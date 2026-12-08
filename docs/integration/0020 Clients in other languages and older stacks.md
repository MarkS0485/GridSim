# 20. Clients in other languages and older stacks

Any program that can start a process or open a TCP socket can drive GridSim: the protocol is JSON lines and a token file.
This chapter shows the sample's tested Python client, which computes the same result hash as the C# sample, and the routes
for .NET Framework and other stacks that cannot reference GridSim.Core.

## A Python client

`clients/python/gridsim_socket.py` uses only the standard library. `RpcSocket` starts `gridsim rpc --listen`, reads the
first line and the token, and connects:

```python
class RpcSocket:
    """One ``gridsim rpc --listen`` host started as a child process, and one connection to it."""

    def __init__(self, cli, work_folder):
        cmd = (["dotnet", cli] if cli.lower().endswith(".dll") else [cli]) + [
            "rpc", "--listen", "127.0.0.1:0", "--idle-seconds", "0"]
        self._proc = subprocess.Popen(cmd, cwd=work_folder, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL,
                                      text=True, encoding="utf-8")
        first = json.loads(self._proc.stdout.readline())
        host, port = first["listening"].rsplit(":", 1)
        with open(first["token_file"], encoding="ascii") as f:
            self._token = f.read().strip()
        self._sock = socket.create_connection((host, int(port)))
        self._file = self._sock.makefile("rw", encoding="utf-8", newline="\n")
        self._next = 0
```

`call` writes one request line and reads one response line:

```python
def call(self, op, **fields):
    """One request; the ``result`` object, or GridSimError for an error response."""
    self._next += 1
    request = {"id": self._next, "op": op, "token": self._token, **fields}
    self._file.write(json.dumps(request) + "\n")
    self._file.flush()
    response = json.loads(self._file.readline())
    if response["status"] == "error":
        e = response["error"]
        raise GridSimError(e["kind"], e["message"], response["exitCode"])
    return response["result"], response
```

Python's `float` parsing is correctly rounded, so the doubles it reads are the solver's. `state_hash` packs them exactly
as the C# `StateHash` does:

```python
def state_hash(r):
    """SHA-256 over the IEEE 754 bits of a solve result, in the C# sample's StateHash order."""
    h = hashlib.sha256()
    pack_long = lambda v: h.update(struct.pack("<q", v))
    pack_double = lambda d: h.update(struct.pack("<d", number(d)))
    pack_long(1 if r["converged"] else 0)
    pack_long(r["iterations"])
    pack_double(r["max_mismatch_pu"])
    pack_double(r["loss_mw"])
    pack_double(r["loss_mvar"])
    pack_long(len(r["bus"]))
    for b in r["bus"]:
        pack_long(b)
    for column in ("vm_pu", "va_deg", "p_inj_mw", "q_inj_mvar"):
        for d in r[column]:
            pack_double(d)
    return h.hexdigest()
```

Run as a script against the CLI the sample's tests build:

```text
cd samples/AspNetCore/clients/python
python gridsim_socket.py ../../../../src/GridSim.Cli/bin/Debug/net10.0/gridsim.dll
```

```text
gridsim 2.1.174+ffe9f8a2ef600f8082dfb762356663b8df85fefc UNSUPPORTED BUILD
converged True in 4 iterations
case 08ff2c3a8d510502dacf8bae013b85b9023d5170027c759f27a31db5512d402f
result 676958852c6964873e3a93acdef33ec53d9e0065d05ba6d8151020d085fd797c
```

The case hash is the one the C# sample reports for case9, and the result hash is the C# sample's pinned case9 hash:
one answer, computed in another process and hashed in another language. The tests assert it for four cases:

```python
def test_the_socket_gives_the_pinned_result_hash_of_the_in_process_path(self):
    for case, expected in GOLDEN.items():
        with self.subTest(case=case):
            loaded, _ = self.gs.call("load", case=case)
            solved, envelope = self.gs.call("solve", handle=loaded["handle"])
            self.assertEqual(envelope["exitCode"], 0)
            self.assertEqual(state_hash(solved), expected)
            self.gs.call("release", handle=loaded["handle"])
```

```text
python -m unittest -v
```

All three tests pass (`Ran 3 tests ... OK`).

GridSim's own Python package (`python/gridsim`, `gridsim.Session` and `gridsim.ModelSession`) drives the same protocol
over a pipe, levels 1 and 2, and is what the MCP server uses (chapter 21).

## JavaScript, Java, Go and the rest

The same four steps in any language: start the host (or connect to one already listening), read the token file named in
the first line, write one JSON object per line with `op`, `id` and `token`, read one line back. Parse numbers with the
language's standard JSON parser (they are plain JSON numbers, or the three strings for non-finite values). The pipe
transport needs no token at all: start `gridsim rpc` as a child process and use its standard input and output.

## .NET Framework and older stacks

GridSim.Core does not load into .NET Framework (chapter 3). A .NET Framework 4.x application drives GridSim out of
process, by one of four routes:

| Route | How | When |
|---|---|---|
| `gridsim rpc` over a pipe | `System.Diagnostics.Process` with redirected standard input and output; one JSON line each way | A desktop or service application on the same machine |
| `gridsim rpc --listen` | `System.Net.Sockets.TcpClient`, the token from the file | A process that cannot own a child process |
| The GridSim web host | `HttpClient` to `POST /api/solve`; `ClientWebSocket` to `/ws/sim` | A server shared by many clients |
| The command line | `gridsim <verb> <case> --json result.json`, then read the file | Batch jobs and scheduled runs |

The result documents are the same in every route, so a .NET Framework client can store them and compare them with
`gridsim result-diff` exactly as a .NET 10 client would.

## See also

- [Chapter 17, The rpc protocol reference](<0017 The rpc protocol reference.md>)
- [User manual ch. 35, Scripting](<../manual/0035 Scripting.md>)
- [User manual ch. 19, Python](<../manual/0019 CLI reference.md#python>)
