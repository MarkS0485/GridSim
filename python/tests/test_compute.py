"""Tests for gridsim.Compute (standard library unittest, no network): the arguments it passes to ``gridsim compute`` and
how it reads the CLI's reports, against a stand-in CLI written here.

Run from the repository root:  python -m unittest discover -s python/tests
"""

import json
import os
import sys
import tempfile
import textwrap
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

import gridsim  # noqa: E402

BATCH = "sha256:" + "ab" * 32

# The stand-in records each command line in calls.jsonl and prints what the real CLI prints for it.
FAKE = textwrap.dedent(f'''
    import json, sys, os
    args = sys.argv[1:]
    with open(os.path.join(os.path.dirname(__file__), "calls.jsonl"), "a", encoding="utf-8") as f:
        f.write(json.dumps(args) + "\\n")
    action = args[1]
    status = ('job J2  completed  "s.json"\\n  contract   sha256:{"cd" * 32}\\n  jobs       5 of 5 done\\n'
              '  partitions 3 of 3 done, 0 running, 0 failed\\n  divergent  0\\n'
              '  verify     none (unverified: no job was re-run on a second host)   retention exploratory   priority high\\n'
              '  batch      {BATCH}\\n')
    if action == "submit":
        print('job J2  queued  "s.json"')
    elif action == "status":
        print(status, end="")
    elif action == "fetch":
        print("job J2: 5 job result(s) written to out\\n  contract   x\\n  batch      {BATCH}  (recomputed from the downloaded bytes: match)")
    elif action == "replay":
        print("job J3  queued  replay of J2  contract x\\n" + status + "replay: Reproduced: the same batch hash as job J2 ({BATCH}).")
    elif action == "cancel":
        print('job J2  cancelled  "s.json"')
        sys.exit(0)
    else:
        print("error", file=sys.stderr)
        sys.exit(2)
''')


class ComputeTests(unittest.TestCase):
    def setUp(self):
        self.dir = tempfile.mkdtemp(prefix="gridsim-compute-py-")
        self.fake = os.path.join(self.dir, "fake_gridsim.py")
        with open(self.fake, "w", encoding="utf-8") as f:
            f.write(FAKE)
        self.c = gridsim.Compute(server="http://127.0.0.1:9999", token_file="u.token", cli=[sys.executable, self.fake])

    def calls(self):
        with open(os.path.join(self.dir, "calls.jsonl"), encoding="utf-8") as f:
            return [json.loads(line) for line in f]

    def test_submit_passes_its_options_and_returns_the_job_id(self):
        job = self.c.submit("s.json", verify="full", priority="high", partition=2)
        self.assertEqual("J2", job)
        self.assertEqual(["compute", "submit", "s.json", "--partition", "2", "--verify", "full", "--priority", "high",
                          "--server", "http://127.0.0.1:9999", "--token-file", "u.token"], self.calls()[0])

    def test_status_is_read_from_the_report(self):
        s = self.c.wait("J2")
        self.assertEqual(("J2", "completed", "s.json"), (s.job_id, s.state, s.name))
        self.assertTrue(s.done)
        self.assertEqual(BATCH, s.batch_sha256)
        self.assertIn("--wait", self.calls()[0])
        self.assertTrue(s.fields["verify"].startswith("none"))

    def test_fetch_returns_the_recomputed_batch_hash(self):
        self.assertEqual(BATCH, self.c.fetch("J2", "out"))
        self.assertEqual(["compute", "fetch", "J2", "--out", "out"], self.calls()[0][:5])

    def test_replay_reports_reproduced(self):
        self.assertEqual(("J3", True), self.c.replay("J2"))

    def test_a_refusal_is_raised_with_its_exit_code(self):
        with self.assertRaises(gridsim.GridSimError) as ctx:
            self.c._run("bogus")
        self.assertEqual(2, ctx.exception.exit_code)


if __name__ == "__main__":
    unittest.main()
