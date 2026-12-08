#!/usr/bin/env python3
"""Build tests/shards/shards.json: every GridSim.Tests test class in exactly one shard, balanced by measured time.

Inputs
  --classes   text file, one test class full name per line (written by the ShardManifestTests dump, see below)
  --durations CSV with the header class,tests,passed,skipped,seconds (per class, short name, from a trx of a full run)
  --out       the manifest to write
  --target    seconds a shard may sum to (default 300); a class heavier than --solo runs alone (default 120)
  --solo-name extra class short names that always run alone (the big-case ones); repeatable

How the class list is made (one command, on any machine that has built the test project):
  GRIDSIM_DUMP_TEST_CLASSES=<file> dotnet test tests/GridSim.Tests/GridSim.Tests.csproj -c Release --no-build \
      --filter "FullyQualifiedName~ShardManifestTests"

A class with no measured duration weighs 1 s. Output is deterministic: classes sorted by weight then name; bins
filled first-fit decreasing; shard names s01, s02, ... in that order.
"""
import argparse
import csv
import os
import json
import sys


def short(full):
    # Ns.Outer+Inner -> Inner ; Ns.Class -> Class
    return full.rsplit(".", 1)[-1].rsplit("+", 1)[-1]


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--classes", required=True)
    ap.add_argument("--durations", default=None)
    ap.add_argument("--out", required=True)
    ap.add_argument("--target", type=float, default=300.0)
    ap.add_argument("--solo", type=float, default=120.0)
    ap.add_argument("--solo-name", action="append", default=[])
    a = ap.parse_args()

    classes = sorted({l.strip() for l in open(a.classes, encoding="utf-8-sig") if l.strip()})
    # Without a durations file (or with one that predates a class) a class weighs 1 s, so the manifest can always be
    # regenerated; the balance is only as good as the durations it is given.
    secs = {}
    if a.durations and os.path.exists(a.durations):
        with open(a.durations, encoding="utf-8-sig", newline="") as f:
            for row in csv.DictReader(f):
                secs[row["class"]] = float(row["seconds"])
    elif a.durations:
        print("durations file %s not found: every class weighs 1 s" % a.durations)

    per_short = {}
    for c in classes:
        per_short.setdefault(short(c), []).append(c)
    weight = {}
    for s, cs in per_short.items():
        w = secs.get(s, 1.0) / len(cs)
        for c in cs:
            weight[c] = max(w, 0.01)

    solo_names = set(a.solo_name)
    solo = [c for c in classes if weight[c] >= a.solo or short(c) in solo_names]
    rest = [c for c in classes if c not in set(solo)]
    rest.sort(key=lambda c: (-weight[c], c))

    shards = []
    for c in sorted(solo, key=lambda c: (-weight[c], c)):
        shards.append({"seconds": weight[c], "classes": [c]})
    bins = []
    for c in rest:
        for b in bins:
            if b["seconds"] + weight[c] <= a.target:
                b["classes"].append(c)
                b["seconds"] += weight[c]
                break
        else:
            bins.append({"seconds": weight[c], "classes": [c]})
    shards.extend(bins)

    out = {
        "schema": "gridsim-test-shards/1",
        "project": "tests/GridSim.Tests/GridSim.Tests.csproj",
        "note": "Every test class of GridSim.Tests appears exactly once (ShardManifestTests proves it). Regenerate with tools/tests/make_shards.py.",
        "target_seconds": a.target,
        "shards": [
            {"name": "s%02d" % (i + 1), "seconds": round(s["seconds"], 1), "classes": sorted(s["classes"])}
            for i, s in enumerate(shards)
        ],
    }
    os.makedirs(os.path.dirname(os.path.abspath(a.out)), exist_ok=True)
    with open(a.out, "w", encoding="utf-8", newline="\n") as f:
        json.dump(out, f, indent=1)
        f.write("\n")
    print("%d classes, %d shards, heaviest shard %.0f s" % (len(classes), len(shards), max(s["seconds"] for s in shards)))
    return 0


if __name__ == "__main__":
    sys.exit(main())
