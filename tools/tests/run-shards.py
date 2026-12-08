#!/usr/bin/env python3
"""Run the GridSim test suite in pieces, one test host at a time (for small machines and small CI runners).

  python tools/tests/run-shards.py --list                 # shard names and their summed seconds
  python tools/tests/run-shards.py --shard s03            # one shard
  python tools/tests/run-shards.py --all                  # every shard in turn, then the App and Scripting projects
  python tools/tests/run-shards.py --all --from s05       # resume
  python tools/tests/run-shards.py --all --threads 1      # xUnit maxParallelThreads=1 (lowest memory)

It runs `dotnet test <project> -c Release --no-build --filter <classes of the shard>`: build first. A shard fails
if dotnet test fails; the script then stops (use --keep-going to run the rest) and prints the failed shard names.
Nothing here changes what a test asserts: all shards together are the whole suite (ShardManifestTests keeps it so).
"""
import argparse
import json
import os
import subprocess
import sys
from xml.sax.saxutils import escape as xml_escape

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
MANIFEST = os.path.join(ROOT, "tests", "shards", "shards.json")
EXTRA = [
    ("app", "tests/GridSim.App.Tests/GridSim.App.Tests.csproj"),
    ("scripting", "tests/GridSim.Scripting.Tests/GridSim.Scripting.Tests.csproj"),
]


def filter_for(classes):
    # "FullyQualifiedName~Ns.Class." (trailing dot) so a class never matches a longer class that starts with its name.
    # A nested type is written Ns.Outer+Inner in the manifest and its tests are Ns.Outer+Inner.Method.
    return "|".join("FullyQualifiedName~" + c + "." for c in classes)


def run(project, flt, threads, results_dir, name):
    cmd = ["dotnet", "test", os.path.join(ROOT, project), "-c", "Release", "--no-build", "--nologo",
           "--logger", "trx;LogFileName=%s.trx" % name, "--results-directory", results_dir]
    settings = None
    if flt:
        # The filter goes in a run-settings file (RunConfiguration/TestCaseFilter), not on the command line: a shard of
        # many small classes makes a filter longer than Windows' 32767-character command line (WinError 206).
        os.makedirs(results_dir, exist_ok=True)
        settings = os.path.join(results_dir, "%s.runsettings" % name)
        with open(settings, "w", encoding="utf-8", newline="\n") as f:
            f.write("<RunSettings><RunConfiguration><TestCaseFilter>%s</TestCaseFilter></RunConfiguration></RunSettings>\n"
                    % xml_escape(flt))
        cmd += ["--settings", settings]
    if threads:
        cmd += ["--", "xunit.maxParallelThreads=%d" % threads]
    print(">>", name, flush=True)
    return subprocess.call(cmd, cwd=ROOT)


def main():
    ap = argparse.ArgumentParser()
    g = ap.add_mutually_exclusive_group(required=True)
    g.add_argument("--list", action="store_true")
    g.add_argument("--shard")
    g.add_argument("--all", action="store_true")
    ap.add_argument("--from", dest="start")
    ap.add_argument("--threads", type=int, default=0)
    ap.add_argument("--keep-going", action="store_true")
    ap.add_argument("--results", default=os.path.join(ROOT, "TestResults-shards"))
    a = ap.parse_args()

    m = json.load(open(MANIFEST, encoding="utf-8"))
    shards = m["shards"]
    if a.list:
        for s in shards:
            print("%s  %6.0f s  %4d classes" % (s["name"], s["seconds"], len(s["classes"])))
        print("total %.0f s in %d shards (plus app, scripting)" % (sum(s["seconds"] for s in shards), len(shards)))
        return 0

    todo = []
    if a.shard:
        todo = [s for s in shards if s["name"] == a.shard]
        if not todo:
            print("no such shard", a.shard)
            return 2
    else:
        todo = shards
        if a.start:
            todo = [s for s in shards if s["name"] >= a.start]

    failed = []
    for s in todo:
        if run(m["project"], filter_for(s["classes"]), a.threads, a.results, s["name"]) != 0:
            failed.append(s["name"])
            if not a.keep_going:
                break
    if a.all and (not failed or a.keep_going):
        for name, proj in EXTRA:
            if run(proj, None, a.threads, a.results, name) != 0:
                failed.append(name)
                if not a.keep_going:
                    break
    if failed:
        print("FAILED:", " ".join(failed))
        return 1
    print("all shards passed")
    return 0


if __name__ == "__main__":
    sys.exit(main())
