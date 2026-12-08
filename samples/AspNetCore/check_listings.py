"""Check that every code listing in docs/integration comes from the sample.

Usage (from the repository root):  python samples/AspNetCore/check_listings.py

A fenced block tagged csharp, python, dockerfile or xml in a chapter of docs/integration must appear in a file under
samples/AspNetCore (or, for xml, a project file there): its non-blank lines, with their leading space removed, must be a
run of consecutive non-blank lines of one file. A line that is only "// ..." or "# ..." marks an elision: the parts
on each side are checked on their own. Blocks of other kinds (text output, shell commands, JSON answers) are not
listings and are not checked here. Exit code 0 when every listing is found, 1 otherwise.
"""

import os
import re
import sys

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
SAMPLE = os.path.join(ROOT, "samples", "AspNetCore")
DOCS = os.path.join(ROOT, "docs", "integration")
CHECKED = {"csharp", "python", "dockerfile", "xml"}
SOURCES = (".cs", ".py", ".csproj", ".slnx", ".json", "Dockerfile")
ELISION = re.compile(r"^\s*(//|#)\s*\.\.\.\s*$")


def norm(lines):
    return [l.strip() for l in lines if l.strip()]


def sources():
    found = {}
    for dp, dn, fn in os.walk(SAMPLE):
        dn[:] = [d for d in dn if d not in ("bin", "obj", "__pycache__")]
        for f in fn:
            if f.endswith(SOURCES):
                p = os.path.join(dp, f)
                with open(p, encoding="utf-8") as h:
                    found[os.path.relpath(p, ROOT)] = norm(h.read().split("\n"))
    return found


def contains(hay, needle):
    n = len(needle)
    return any(hay[i:i + n] == needle for i in range(len(hay) - n + 1))


def blocks(path):
    with open(path, encoding="utf-8") as f:
        lines = f.read().split("\n")
    lang, start, body = None, 0, []
    for i, line in enumerate(lines, 1):
        m = re.match(r"^\s*```(\w*)", line)
        if m and lang is None:
            lang, start, body = (m.group(1) or "text"), i, []
        elif m:
            yield lang, start, body
            lang = None
        elif lang is not None:
            body.append(line)


def main():
    src = sources()
    failures = checked = 0
    for name in sorted(os.listdir(DOCS)):
        if not name.endswith(".md"):
            continue
        for lang, line, body in blocks(os.path.join(DOCS, name)):
            if lang not in CHECKED:
                continue
            checked += 1
            segment, segments = [], []
            for l in body:
                if ELISION.match(l):
                    segments.append(segment)
                    segment = []
                else:
                    segment.append(l)
            segments.append(segment)
            for seg in (norm(s) for s in segments):
                if seg and not any(contains(hay, seg) for hay in src.values()):
                    failures += 1
                    print("docs/integration/%s:%d: %s listing not found in the sample: %s" % (name, line, lang, seg[0][:80]))
    print("listings checked %d, not found %d" % (checked, failures))
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
