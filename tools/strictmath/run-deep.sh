#!/usr/bin/env bash
# Optional StrictMath verification tiers (docs/technical/0038, "Proof"): generate a tier's Java StrictMath reference
# fixture, then check GridSim's DetMath against it.
#
# Usage (from anywhere in the repository, on a Linux box with a JDK 17+ and the .NET 10 SDK):
#   tools/strictmath/run-deep.sh extended     # 100,000 arguments per class, about 10.1 million results
#   tools/strictmath/run-deep.sh deep         # 1,000,000 arguments per class, about 101 million results
#   tools/strictmath/run-deep.sh deep --skip-generate   # reuse an existing fixture, run only the test
#
# The tier table lives in tools/strictmath/StrictMathVectors.java (TIERS) and FdlibmStrictMathTierTests.Tiers. The
# standard tier (strictmath-vectors.txt, 20,000 per class) is part of the ordinary suite and is not regenerated here.
set -euo pipefail

tier="${1:-}"
skip_generate="${2:-}"
case "$tier" in
  extended|deep) ;;
  *) echo "usage: $0 extended|deep [--skip-generate]" >&2; exit 2 ;;
esac

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
fixture="$root/tests/GridSim.Tests/fixtures/strictmath/strictmath-vectors-$tier.txt"

if [ "$skip_generate" != "--skip-generate" ]; then
  if ! command -v javac >/dev/null 2>&1 || ! command -v java >/dev/null 2>&1; then
    echo "No JDK found (javac and java are needed). Install one, for example:" >&2
    echo "  sudo apt-get install -y openjdk-21-jdk-headless" >&2
    exit 1
  fi
  java -version 2>&1 | head -1

  build="$(mktemp -d)"
  trap 'rm -rf "$build"' EXIT
  javac -d "$build" "$root/tools/strictmath/StrictMathVectors.java"

  echo "Generating the $tier tier into $fixture ..."
  start=$(date +%s)
  java -cp "$build" StrictMathVectors --tier "$tier" > "$fixture.tmp"
  mv "$fixture.tmp" "$fixture"
  end=$(date +%s)
  echo "Generated in $((end - start)) s: $(grep -c '^d ' "$fixture") classes, $(grep -c '^c ' "$fixture") chunks"
fi

if [ ! -f "$fixture" ]; then
  echo "missing fixture $fixture (run without --skip-generate)" >&2
  exit 1
fi
echo "SHA-256 $(sha256sum "$fixture" | cut -d' ' -f1)  $fixture"

if ! command -v dotnet >/dev/null 2>&1; then
  echo "No dotnet found: install the .NET 10 SDK to run the check." >&2
  exit 1
fi

echo "Checking DetMath against the $tier tier ..."
start=$(date +%s)
status=0
GRIDSIM_MATH_TIER="$tier" dotnet test "$root/tests/GridSim.Tests/GridSim.Tests.csproj" -c Release \
  --filter "FullyQualifiedName~FdlibmStrictMathTierTests" --logger "console;verbosity=detailed" || status=$?
end=$(date +%s)
echo "Test finished in $((end - start)) s (exit $status)"
exit $status
