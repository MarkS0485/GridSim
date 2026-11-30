# 10. Checking from scripts and CI

`--check` runs the save gate without opening the editor and without writing anything, prints the report and sets the
exit code. It is the console editor's command; the desktop editor is interactive only.

```text
GridSim.SchemaEditor <case-folder | x.case.json | x.network.json> --check
```

## Usage

```text
Usage: GridSim.SchemaEditor <case-folder | x.case.json | x.network.json> [--check]
  <case-folder>   a v1 case folder (buses.json, generation.json, ...)
  x.case.json     a v2 case manifest (gridsim-case/2) and the network files it lists
  x.network.json  a single v2 network file (gridsim-network/2)
  --check        run the save gate (schemas, loader) and print the report; write nothing
No licence is needed to edit, check or save a case of any size; over 1,500 buses the report warns that
GridSim needs a licence to run it.
  --version      print the version
Exit codes: 0 ok, 1 input error, 2 usage, 3 check failed, 78 telemetry guard.
```

(The usage text of the branch that carries the desktop editor; `--help` prints it, and a usage error prints it to
standard error.)

## Exit codes

| Code | Meaning |
|---|---|
| 0 | The check passed (a licence warning, when there is one, does not change it). |
| 1 | The case cannot be read: a missing folder or file, malformed JSON. |
| 2 | A usage error (no case, more than one, an unknown option), or a console that is not interactive when `--check` is not given. |
| 3 | The check found errors. |
| 78 | The telemetry guard refused to start ([technical ch. 35, section Telemetry](<../technical/0035 Deployment and security.md#telemetry>)). |

## Examples

A bundled v1 case:

```text
GridSim.SchemaEditor data/uk --check
CHECK PASSED: the case loads and validates (20 buses).
exit code 0
```

A v2 case with schema errors (chapter 8 has the full report):

```text
GridSim.SchemaEditor docs/_captures/v2-schema/inputs/refused/schema.case.json --check
CHECK FAILED: 3 error(s).
  error: schema.network.json /buses/0: missing required member 'baseKv'.
  ...
exit 3
```

A folder that does not exist:

```text
GridSim.SchemaEditor data/nope --check
Cannot open the case: Case folder not found: data/nope
exit 1
```

No case:

```text
GridSim.SchemaEditor
No case given.
Usage: GridSim.SchemaEditor <case-folder | x.case.json | x.network.json> [--check]
...
exit 2
```

The `data/uk` line is the repository's capture (`docs/_captures/case-editor/check-uk.txt`); the other three were run with
the 2.1.175 build, whose error and refusal lines are the same.

## In CI

A step that checks a list of cases and stops at the first that does not pass. Here, from the repository root, two
cases that pass and the v2 case of chapter 8 that fails:

```powershell
foreach ($c in 'data/uk', 'docs/_captures/networks/inputs/v2-two-bus/two-bus.case.json', 'docs/_captures/v2-schema/inputs/refused/schema.case.json') {
  GridSim.SchemaEditor $c --check | Out-Null
  if ($LASTEXITCODE -ne 0) { "case check failed: $c (exit $LASTEXITCODE)"; break }
  "ok: $c"
}
```

```text
ok: data/uk
ok: docs/_captures/networks/inputs/v2-two-bus/two-bus.case.json
case check failed: docs/_captures/v2-schema/inputs/refused/schema.case.json (exit 3)
```

The same in a POSIX shell:

```bash
for c in data/uk docs/_captures/networks/inputs/v2-two-bus/two-bus.case.json docs/_captures/v2-schema/inputs/refused/schema.case.json; do
  GridSim.SchemaEditor "$c" --check > /dev/null || { echo "case check failed: $c"; break; }
  echo "ok: $c"
done
```

```text
ok: data/uk
ok: docs/_captures/networks/inputs/v2-two-bus/two-bus.case.json
case check failed: docs/_captures/v2-schema/inputs/refused/schema.case.json
```

In a CI job, `throw` (PowerShell) or `exit 1` in place of `break` fails the job.

`--check` writes nothing and needs no licence, so it can run on any build agent. It loads a v1 case and a v2 case
manifest that imports nothing exactly as every `gridsim` verb loads them; for a lone network file or a manifest that
imports library templates, add a `gridsim validate` step (chapter 8, the loader note).
