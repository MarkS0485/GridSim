"""Drive GridSim over its socket from Python: ``gridsim rpc --listen`` (protocol ``gridsim-rpc/1``).

Standard library only. The protocol is one JSON object per line each way, answered in order. The host prints one line
when it listens (the address and the token file); every request carries the token. Numbers arrive in round-trip form
(``"NaN"`` / ``"Infinity"`` / ``"-Infinity"`` as strings), and Python's float parsing is correctly rounded, so the doubles
read here are the doubles GridSim computed. ``state_hash`` is the same SHA-256 the C# sample computes (``StateHash``).
"""

import hashlib
import json
import socket
import struct
import subprocess


class GridSimError(Exception):
    """An error response: ``kind`` is the protocol's error kind, ``exit_code`` the CLI exit-code equivalent."""

    def __init__(self, kind, message, exit_code):
        super().__init__(message)
        self.kind = kind
        self.exit_code = exit_code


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

    def close(self):
        try:
            self.call("shutdown")
        except (OSError, GridSimError, ValueError):
            pass
        self._file.close()
        self._sock.close()
        try:
            self._proc.wait(timeout=10)
        except subprocess.TimeoutExpired:
            self._proc.kill()

    def __enter__(self):
        return self

    def __exit__(self, *_):
        self.close()


def number(v):
    """A protocol number: a JSON number, or "NaN" / "Infinity" / "-Infinity"."""
    return float(v)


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


if __name__ == "__main__":
    import sys
    import tempfile

    with tempfile.TemporaryDirectory() as work, RpcSocket(sys.argv[1], work) as gs:
        hello, _ = gs.call("hello")
        print(hello["tool"], hello["build_status"])
        loaded, _ = gs.call("load", case="case9")
        solved, envelope = gs.call("solve", handle=loaded["handle"])
        print("converged", solved["converged"], "in", solved["iterations"], "iterations")
        print("case", envelope["case_sha256"])
        print("result", state_hash(solved))
