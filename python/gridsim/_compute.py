"""The compute service from Python (technical ch. 50, manual ch. 41).

A thin layer over ``gridsim compute``: every call runs the gridsim CLI, so the protocol, the TLS checks, the digest
checks and the files ``fetch`` writes are the CLI's own, and this module opens no network connection itself.
Standard library only.

    import gridsim
    c = gridsim.Compute(server="http://127.0.0.1:8470", token_file="data/user.token")
    job = c.submit("northern-2030.study.json", verify="full", priority="high")
    status = c.wait(job)                     # polls until the job ends
    c.fetch(job, "results/northern-2030")    # the job results and batch.json, checked byte for byte
"""

import re
import subprocess

from ._cli import GridSimError, find_cli


class ComputeStatus:
    """A job's state as ``gridsim compute status`` reports it.

    ``state`` is queued, running, verifying, completed, failed, unresolved or cancelled; ``batch_sha256`` is set once the
    job has completed; ``fields`` holds every reported line by its label (contract, jobs, partitions, divergent,
    verify, replay of, batch, reason); ``text`` is the report as printed.
    """

    def __init__(self, text):
        self.text = text
        lines = text.splitlines()
        first = re.match(r'^job (\S+)\s+(\S+)\s+"(.*)"$', lines[0] if lines else "")
        if first is None:
            raise GridSimError("not a compute status report: " + (lines[0] if lines else "(empty)"))
        self.job_id, self.state, self.name = first.group(1), first.group(2), first.group(3)
        self.fields = {}
        for line in lines[1:]:
            m = re.match(r"^  (\S+(?: of)?)\s+(.*)$", line)
            if m:
                self.fields[m.group(1)] = m.group(2).strip()
        batch = self.fields.get("batch")
        self.batch_sha256 = batch.split()[0] if batch else None

    @property
    def done(self):
        return self.state in ("completed", "failed", "unresolved", "cancelled")

    def __repr__(self):
        return f"ComputeStatus({self.job_id!r}, {self.state!r})"


class Compute:
    """A compute server, reached through ``gridsim compute``.

    ``server`` (an http:// loopback or https:// private address), ``token_file`` (the server's user.token) and ``ca``
    (the site authority, for https) are passed to every call; when None, the CLI reads GRIDSIM_COMPUTE_URL,
    GRIDSIM_COMPUTE_TOKEN_FILE and GRIDSIM_COMPUTE_CA. ``cli`` is as for :func:`gridsim.find_cli`.
    """

    def __init__(self, server=None, token_file=None, ca=None, cli=None, timeout=None):
        self.command = find_cli(cli)
        self.common = []
        for flag, value in (("--server", server), ("--token-file", token_file), ("--ca", ca)):
            if value is not None:
                self.common += [flag, str(value)]
        self.timeout = timeout

    def _run(self, *args, ok=(0,)):
        cmd = self.command + ["compute", *[str(a) for a in args], *self.common]
        try:
            p = subprocess.run(cmd, capture_output=True, text=True, encoding="utf-8", errors="replace", timeout=self.timeout)
        except subprocess.TimeoutExpired as ex:
            raise GridSimError(f"gridsim compute {args[0]} did not finish within {self.timeout} s", command=cmd) from ex
        if p.returncode not in ok:
            last = next((line for line in reversed(p.stderr.splitlines()) if line.strip()), "")
            raise GridSimError(f"gridsim compute {args[0]} exited {p.returncode}: {last}", p.returncode, p.stdout, p.stderr, cmd)
        return p

    def submit(self, study_case, *, partition=None, verify=None, sample_per_mille=None, retention=None, priority=None, name=None):
        """Submit a study case; returns the job id."""
        args = ["submit", study_case]
        for flag, value in (("--partition", partition), ("--verify", verify), ("--sample-per-mille", sample_per_mille),
                            ("--retention", retention), ("--priority", priority), ("--name", name)):
            if value is not None:
                args += [flag, value]
        first = self._run(*args).stdout.splitlines()[0]
        return first.split()[1]

    def status(self, job):
        """The job's status (a ComputeStatus); a failed or cancelled job is reported, not raised."""
        return ComputeStatus(self._run("status", job, ok=(0, 3)).stdout)

    def wait(self, job):
        """Wait until the job ends (the CLI polls with back-off) and return its status."""
        return ComputeStatus(self._run("status", job, "--wait", ok=(0, 3)).stdout)

    def fetch(self, job, out):
        """Download a completed job's results into ``out`` (a new or empty folder); returns the batch hash, recomputed
        from the downloaded bytes by the CLI."""
        text = self._run("fetch", job, "--out", out).stdout
        m = re.search(r"^  batch\s+(sha256:[0-9a-f]{64})", text, re.MULTILINE)
        if m is None:
            raise GridSimError("gridsim compute fetch reported no batch hash")
        return m.group(1)

    def cancel(self, job, reason=None):
        """Cancel a job; returns its status."""
        args = ["cancel", job] + (["--reason", reason] if reason is not None else [])
        return ComputeStatus(self._run(*args, ok=(0, 3)).stdout)

    def replay(self, job, wait=True):
        """Run a job again under the same contract. Returns ``(new_job_id, reproduced)``: ``reproduced`` is True or
        False once both jobs have completed (the same batch hash or not), None when not waited for or not comparable."""
        p = self._run("replay", job, *(["--wait"] if wait else []), ok=(0, 3))
        new_id = p.stdout.splitlines()[0].split()[1]
        if "replay: Reproduced:" in p.stdout:
            return new_id, True
        if "replay: DIFFERS:" in p.stdout:
            return new_id, False
        return new_id, None
