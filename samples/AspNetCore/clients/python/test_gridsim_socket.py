"""Tests of the Python socket client against the real gridsim CLI.

Run from this folder:  python -m unittest -v
The CLI is the one the C# sample tests build (src/GridSim.Cli/bin/<Configuration>/net10.0/gridsim.dll), or the program
named by the environment variable GRIDSIM_SAMPLE_CLI.
"""

import os
import pathlib
import tempfile
import unittest

from gridsim_socket import GridSimError, RpcSocket, state_hash

ROOT = pathlib.Path(__file__).resolve().parents[4]

# The same pins as the C# sample's GoldenHashes: one result hash, computed in two languages and two processes.
GOLDEN = {
    "case9": "676958852c6964873e3a93acdef33ec53d9e0065d05ba6d8151020d085fd797c",
    "case14": "fb66687d763ccc45306789d899360e14aeb2e10c009bb1f7372321452d939357",
    "case118": "bbbb94967eca9c55620333d6dd843cf7df6b152a1aa204586d646e9c658acd62",
    "case300": "46693f6f51dd963a213f52252ac9dc7d1669b0869f3bea7fa5ff00a811e36277",
}


def find_cli():
    explicit = os.environ.get("GRIDSIM_SAMPLE_CLI")
    if explicit:
        return explicit
    for configuration in ("Debug", "Release"):
        dll = ROOT / "src" / "GridSim.Cli" / "bin" / configuration / "net10.0" / "gridsim.dll"
        if dll.exists():
            return str(dll)
    raise unittest.SkipTest("build the sample tests first (they build the gridsim CLI)")


class SocketClientTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.work = tempfile.TemporaryDirectory()
        cls.gs = RpcSocket(find_cli(), cls.work.name)

    @classmethod
    def tearDownClass(cls):
        cls.gs.close()
        cls.work.cleanup()

    def test_hello_names_the_protocol_and_the_build(self):
        hello, envelope = self.gs.call("hello")
        self.assertEqual(envelope["protocol"], "gridsim-rpc/1")
        self.assertTrue(hello["tool"].startswith("gridsim "))
        self.assertIn(hello["build_status"], ("RELEASE", "UNSUPPORTED BUILD"))

    def test_the_socket_gives_the_pinned_result_hash_of_the_in_process_path(self):
        for case, expected in GOLDEN.items():
            with self.subTest(case=case):
                loaded, _ = self.gs.call("load", case=case)
                solved, envelope = self.gs.call("solve", handle=loaded["handle"])
                self.assertEqual(envelope["exitCode"], 0)
                self.assertEqual(state_hash(solved), expected)
                self.gs.call("release", handle=loaded["handle"])

    def test_an_unknown_handle_is_an_error_response_and_the_session_continues(self):
        with self.assertRaises(GridSimError) as caught:
            self.gs.call("solve", handle="case-404")
        self.assertEqual(caught.exception.kind, "unknown-handle")
        stats, _ = self.gs.call("stats")
        self.assertGreaterEqual(stats["requests"], 1)


if __name__ == "__main__":
    unittest.main()
