# 10. Automation recipes

A `.gss` script is deliberately small: no files beyond its case and its export, no counting loop, no text values. A
study that needs more than that drives `gridsim-script` from a program and keeps the language for the part that should
be readable and recorded. This chapter has four recipes, each run as shown, and points to the Python object model for
studies that are easier written as code.

The recipes name the console by the `GRIDSIM_SCRIPT` environment variable, or `gridsim-script` on the `PATH`, and run
from a folder laid out as the repository is (`data/matpower/lib/case9.m`, `docs/_captures/scripting/`).

## A batch of outages, tabulated

One script per line outage of case9, each run with its own record; the losses and the voltage at bus 5 are read from
the output, and the canonical script hash and the model hash from the record:

```python
"""Batch: one .gss per line outage of case9, run each, and tabulate the losses and the run-record hashes."""
import csv, json, os, pathlib, subprocess, sys

GSS = os.environ.get("GRIDSIM_SCRIPT", "gridsim-script")
LINES = ["4-5", "5-6", "6-7", "7-8", "8-9", "9-4"]
out = pathlib.Path("batch"); out.mkdir(exist_ok=True)
rows = []
for line in LINES:
    name = "trip-" + line
    script = out / (name + ".gss")
    script.write_text(
        "GRAMMAR 1\n"
        'LOAD CASE "../data/matpower/lib/case9.m" FREQUENCY 60 HZ\n'
        f'TRIP LINE "{line}"\n'
        "SOLVE POWERFLOW\n"
        "PRINT LOSSES\n"
        'PRINT VM OF BUS "5"\n', encoding="utf-8", newline="\n")
    record = out / (name + ".run.json")
    if record.exists(): record.unlink()
    p = subprocess.run([GSS, "run", str(script), "--record", str(record)], capture_output=True, text=True)
    rec = json.loads(record.read_text(encoding="utf-8"))
    values = [l.split(" = ", 1)[1] for l in p.stdout.splitlines() if " = " in l]
    rows.append({"outage": line, "exit": p.returncode, "status": rec["result"]["status"],
                 "losses": values[0] if values else "", "vm5": values[1] if len(values) > 1 else "",
                 "canonical": rec["canonicalScriptSha256"][:12], "model": rec["modelSha256"][:12]})
with open(out / "summary.csv", "w", newline="", encoding="utf-8") as f:
    w = csv.DictWriter(f, fieldnames=list(rows[0])); w.writeheader(); w.writerows(rows)
for r in rows: print(r["outage"], r["exit"], r["status"], r["losses"], r["vm5"], r["canonical"], r["model"])
```

```text
4-5 0 ok 6.13596537069803 MW 0.941821071307362 PU c413eaa5bc6a db4af3785d6a
5-6 0 ok 9.49138042427154 MW 0.96386671746317 PU b986a386f98d db4af3785d6a
6-7 0 ok 5.35318528702609 MW 1.00871796823446 PU 91ac13c29398 db4af3785d6a
7-8 0 ok 12.0928325587821 MW 0.999376138274284 PU 35cd4b15cd97 db4af3785d6a
8-9 0 ok 13.208322873112 MW 0.974811290269967 PU d6df54999d7e db4af3785d6a
9-4 0 ok 9.56693233423627 MW 1.02024995650823 PU 588b3529a753 db4af3785d6a
```

Every row has the same model hash and a different canonical script hash: one case, six studies. The losses with `5-6`
out, 9.49138042427154 MW, are the value chapter 2's first script prints. The CSV and the six records are the evidence
of the batch; a reviewer re-runs any one script and compares its record (chapter 11).

For N-1 itself, `STUDY CONTINGENCY` (chapter 9, example 5) runs every outage in one statement with the CLI verb's
code. The batch form is for studies the verbs do not cover: a sequence of edits per case, a custom reading, a run of the
live engine per outage.

## A parameter sweep, generated

The language sweeps a few values by calling a procedure once per value (chapter 9, example 6). For many values, write
the calls from Python and run the one script:

```python
"""Generate one .gss that calls a procedure for each value, run it, and tabulate the printed readings."""
import os, pathlib, subprocess

GSS = os.environ.get("GRIDSIM_SCRIPT", "gridsim-script")
steps = range(0, 151, 25)                       # extra MW at bus 5
lines = ["GRAMMAR 1",
         'LOAD CASE "data/matpower/lib/case9.m" FREQUENCY 60 HZ',
         "PROC try(MW extra)",
         '  SET LOAD "L5" P P OF LOAD "L5" + extra',
         "  SOLVE POWERFLOW",
         '  PRINT VM OF BUS "5"',
         "  PRINT LOSSES",
         '  SET LOAD "L5" P P OF LOAD "L5" - extra',
         "END"] + [f"CALL try({mw} MW)" for mw in steps]
script = pathlib.Path("sweep-many.gss")
script.write_text("\n".join(lines) + "\n", encoding="utf-8", newline="\n")
p = subprocess.run([GSS, "run", str(script), "--base-dir", ".", "--record", "sweep-many.run.json"],
                   capture_output=True, text=True)
values = [l.split(" = ", 1)[1].split()[0] for l in p.stdout.splitlines() if " = " in l]
print("extra MW   Vm bus 5 (pu)       losses (MW)")
for mw, vm, loss in zip(steps, values[0::2], values[1::2]):
    print(f"{mw:8}   {vm:<18}  {loss}")
print("exit", p.returncode)
```

```text
extra MW   Vm bus 5 (pu)       losses (MW)
       0   1.01265432401778    4.64102147448284
      25   1.00818499109955    4.97600032338079
      50   1.00295696305486    5.50533136299465
      75   0.996920265663734   6.23928851805682
     100   0.990010715499109   7.19123122524503
     125   0.982145924383523   8.37843506419202
     150   0.973219420042688   9.82331477035052
exit 0
```

The generated script is the record of the sweep: anyone can read which values ran, and its run record holds every call
with its argument. The 0 MW row is the base case, the same losses (4.64102147448284 MW) and voltage as the first call
of chapter 9's sweep.

## Check and run every script, in PowerShell

A gate for a folder of scripts, as a CI step or before a review: check them all, then run each with a record and list
the outcome:

```powershell
$gss = 'gridsim-script'
# Check every script, then run each one with a run record, and stop on the first failure.
$scripts = Get-ChildItem docs\_captures\scripting\*.gss | Where-Object Name -ne 'refused.gss' | Sort-Object Name
foreach ($s in $scripts) { & $gss check $s.FullName | Out-Null; if ($LASTEXITCODE -ne 0) { "check failed: $($s.Name)"; exit 1 } }
New-Item -ItemType Directory -Force records | Out-Null
foreach ($s in $scripts) {
  $rec = "records\$($s.BaseName).run.json"
  if (Test-Path $rec) { Remove-Item $rec }
  & $gss run $s.FullName --base-dir . --record $rec | Out-Null
  $r = Get-Content $rec -Raw | ConvertFrom-Json
  "{0,-12} exit {1}  {2,-5}  outputs {3,2}  canonical {4}" -f $s.BaseName, $LASTEXITCODE, $r.result.status, $r.outputs.Count, $r.canonicalScriptSha256.Substring(0, 12)
}
```

```text
emt3         exit 0  ok     outputs  1  canonical 9d291cf1ef51
engines      exit 0  ok     outputs  2  canonical 7dc24bcd3938
first        exit 0  ok     outputs  3  canonical 5450f51ea12d
layers       exit 0  ok     outputs  3  canonical 9cd1cd9ac368
outage       exit 0  ok     outputs  2  canonical d924df19e89c
report       exit 0  ok     outputs  4  canonical a2a3fa2e0545
studies      exit 0  ok     outputs  6  canonical 920b8bec4338
sweep        exit 0  ok     outputs 12  canonical d8dd7c8abd6b
weakest      exit 0  ok     outputs  2  canonical 10b397068fec
```

`refused.gss` is left out because it is meant to fail (chapter 12). `--record` writes over an existing record (an
`EXPORT RESULT` never writes over a file); removing it first makes sure every record listed comes from this run.

## A report from a script's export

`report.gss` (chapter 9, example 8) exports the solve as `gridsim-solve-export/1` JSON. The command line's report
generator, `gridsim report` ([manual ch. 19](<../manual/0019 CLI reference.md#report>)), renders any result JSON through
a template of JSON pointers, so the export becomes a formatted page with no code. A template for the export,
`case9-template.json`:

```text
{
  "schema": "gridsim-report-template/1",
  "title": "case9 base case",
  "sections": [
    { "heading": "Solve", "blocks": [
      { "type": "value", "label": "Case", "path": "/model/name" },
      { "type": "value", "label": "Status", "path": "/solve/status" },
      { "type": "value", "label": "Iterations", "path": "/solve/iterations" },
      { "type": "value", "label": "Losses (MW)", "path": "/result/totalLossMw" } ] },
    { "heading": "Buses", "blocks": [
      { "type": "table", "title": "Bus voltages", "path": "/result/buses", "columns": [
        { "key": "id", "title": "Bus" },
        { "key": "vm", "title": "Vm", "unit": "pu", "decimals": 4 },
        { "key": "vaDeg", "title": "Va", "unit": "deg", "decimals": 3 } ] } ] }
  ]
}
```

With the RC-5 command line:

```text
gridsim report case9-template.json results/case9-base.json --out case9-report.md --format md
```

```text
# case9 base case

## Solve

- **Case:** case9
- **Status:** Converged
- **Iterations:** 4
- **Losses (MW):** 4.6410

## Buses

**Bus voltages**

| Bus | Vm (pu) | Va (deg) |
| --- | --- | --- |
| 1 | 1.0400 | 0.000 |
| 2 | 1.0250 | 9.280 |
| 3 | 1.0250 | 4.665 |
| 4 | 1.0258 | -2.217 |
| 5 | 1.0127 | -3.687 |
| 6 | 1.0324 | 1.967 |
| 7 | 1.0159 | 0.728 |
| 8 | 1.0258 | 3.720 |
| 9 | 0.9956 | -3.989 |

---

Template SHA-256: 83c28213984cce338bf4dce3f0b1edde91f0bfe0c82d5d3335a095d24a02fe84  
Result SHA-256: c32b69ca9c33741f1c2c344153242a87ac1a8fe7c7cd7f3ed736f0a10140d024  
Generator: gridsim-report/1 (GridSim 2.1.174)
```

The report's `Result SHA-256` is the export's SHA-256, the value the script printed (`sha256 c32b69ca9c33`) and its run
record holds in `outputs`: the page names the exact result it shows, and the run record names the script, model and
build that made it. `--format html` and `csv` render the same template. Each block is checked against the template
schema: a `table` without a `title` is refused (`sections[1].blocks[0]: missing member 'title'`).

## When to use the object model instead

A script edits the plant through named elements and reads named results. When a study needs to iterate over data the
case does not hold (a list of set-points from a file), to build elements (a new bus and branch), or to keep many cases
open at once, write it in Python with `ModelSession` (chapter 7): the numbers are the same, because the same Core entry
points answer both.
