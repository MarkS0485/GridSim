# 7. Python sessions and psspy

`python/gridsim` is a pure-Python package (standard library only) that drives the GridSim command line. Three layers
share it: `GridSim` runs one verb and reads its result file, `Session` keeps one `gridsim rpc` host for many calls, and
`ModelSession` opens a case through the object model of chapter 4. `gridsim.psspy` maps a listed subset of psspy calls
onto `ModelSession`, for code written against PSS/E's Python API. This chapter covers `ModelSession` and psspy; the
one-shot and `Session` layers are in [manual ch. 19, section Python](<../manual/0019 CLI reference.md#python>), which is
also the reference for every psspy call.

The listings here ran against the RC-5 command line (`gridsim 2.1.174`), named by the `GRIDSIM_CLI` environment
variable. Without it the package looks for `gridsim` on the `PATH`, then for this checkout's build.

## ModelSession

```python
import sys; sys.path.insert(0, "python")
import gridsim

with gridsim.ModelSession() as ms:
    case = ms.open("data/matpower/lib/case9.m")
    print("buses", list(case.buses)[:3], "generators", list(case.generators), "loads", list(case.loads))
    print("load 9 pd", case.loads["9"].pd)
    base = case.solve()
    print("base: converged", base.converged, "vm9", base.bus(9).vm, "p_from 8-9", base.branch("8-9").p_from)
    case.loads["9"].pd = 0.0
    r = case.solve()
    print("edited: vm9", r.bus(9).vm, "p_from 8-9", r.branch("8-9").p_from)
    sc = case.short_circuit("--bus", 5)
    print("Ik'' at bus 5 (kA)", sc.summary["ikpp_ka"])
    case.loads["9"].pd = 125.0
    again = case.solve()
    print("restored: vm9 equal to base bit for bit:", again.bus(9).vm == base.bus(9).vm)
```

```text
buses ['1', '2', '3'] generators ['G1', 'G2', 'G3'] loads ['5', '7', '9']
load 9 pd 125
base: converged True vm9 0.9956308580482943 p_from 8-9 86.62013383316562
edited: vm9 1.0041364193108269 p_from 8-9 70.79005907861968
Ik'' at bus 5 (kA) 1.1557864606652732
restored: vm9 equal to base bit for bit: True
```

- `ms.open(case)` starts `gridsim rpc --protocol 2` (and refuses a host of another protocol) and returns a `Case`.
  `case.buses`, `generators`, `loads`, `branches` and `shunts` are read-only mappings of `Element` objects, keyed as
  chapter 4 lists. Reading an attribute is a `get`; assigning one is a `set`, and a refused write raises
  `GridSimError` and changes nothing.
- `case.solve()` returns a `LoadFlowResult`: `converged`, `bus(id).vm`, `bus(id).va`, `branch(key).p_from`, and
  `generator(key)` for a unit's solved P and Q.
- `case.contingency(...)`, `case.short_circuit(...)` and `case.opf(...)` run `nminus1`, `iec60909` and `acopf-full` on
  the case as edited and return the verb's own `Result` (`summary`, `tables`). The short-circuit current above is the
  same double the `iec60909` verb prints for case9 bus 5 (chapter 9).
- `case.save(path, "raw33"|"raw34"|"raw35"|"v2")` writes the case; `case.rms(study.json)` runs `dynamics-study`.
- `case.add(kind, key, **values)` and `case.delete(kind, key, cascade=False)` add and delete elements and return the
  new revision.
- The last line is an edit and its undo: setting `pd` back to 125 restores records equal to the loaded ones, and the
  solve gives the same double at bus 9 as before the edit.

A `Case` belongs to the session that opened it and to that session's host instance; a session refuses one that is not
its own, or that was opened before its host restarted, before anything is sent.

## psspy

```python
from gridsim import psspy
```

`gridsim.psspy` is never imported by `import gridsim`. It keeps one module-level `ModelSession` and one case. Return
values follow psspy: `ierr`, or `(ierr, value)`. For most calls the non-zero ierr values are GridSim's own: 1 element
not found, 2 bad argument or string, 3 not solved or stale (the case was edited after the last solve), 9 not supported.
The deletes (`purgbrn`, `purgmac`, `purgload`, `purgshunt`), the complex arrays (`abuscplx`, `amachcplx`, `abrncplx`)
and `inimac` return PSS/E's own codes for every condition the API manual names.

A session on the IEEE 14-bus case as a PSS/E RAW 33 file (`tests/GridSim.Tests/fixtures/psse/case14.raw` in the
repository, copied to `data/`):

```python
from gridsim import psspy

psspy.psseinit(50)
print("read", psspy.read(0, "data/case14.raw"))
print("fnsl", psspy.fnsl(), "solved", psspy.solved())
print("bus 14 PU", psspy.busdat(14, "PU"))
print("flow 13-14", psspy.brnflo(13, 14, "1"))
ierr, pu = psspy.abusreal(-1, 1, "PU")
print("abusreal", ierr, [round(v, 4) for v in pu[0]])
print("load_chng_5", psspy.load_chng_5(14, "1", realar=[20.0, 8.0]))
print("solved after edit", psspy.solved())
psspy.fnsl()
print("bus 14 PU after +5.1 MW", psspy.busdat(14, "PU"))
print("purgbrn 99-98", psspy.purgbrn(99, 98, "1"))
print("fdns", end=" ")
try:
    psspy.fdns()
except NotImplementedError as e:
    print("NotImplementedError:", str(e)[:110])
```

```text
read 0
fnsl 0 solved 0
bus 14 PU (0, 1.0355299458557006)
flow 13-14 (0, (5.643850979832849+1.7471737807590932j))
abusreal 0 [1.06, 1.045, 1.01, 1.0177, 1.0195, 1.07, 1.0615, 1.09, 1.0559, 1.051, 1.0569, 1.0552, 1.0504, 1.0355]
load_chng_5 0
solved after edit 3
bus 14 PU after +5.1 MW (0, 1.0242100539214338)
purgbrn 99-98 1
fdns NotImplementedError: psspy.fdns is not supported by GridSim: PSS/E's fixed-slope decoupled Newton is not confirmed to match GridSim
```

- `read` loads a RAW file (revisions 30, 33 to 36); `fnsl` solves with Newton and reactive limits on, and returns 0
  when it ran, converged or not: `solved()` tells (0 converged, 1 not converged, 3 no solve since the last edit).
- `load_chng_5` raised the load at bus 14 from 14.9 MW to 20 MW, and `solved()` turned to 3 until the next `fnsl`.
- `purgbrn` of a branch whose bus does not exist returned PSS/E's own code 1, bus not found.
- A psspy name GridSim does not map, or one whose behaviour it cannot match exactly, raises `NotImplementedError` with
  the reason, or returns ierr 9. Newton is never substituted for another solver, and an option array is never ignored
  silently: `fnsl` with any option other than the defaults is ierr 9.

### What is mapped

Reading (`busdat`, `busint`, `gendat`, `macdat`, `loddt2`, `brnmsc`, `brnflo`, the `abus*`, `abrn*`, `amach*` and
`aarea*` arrays, the complex arrays), changing (`machine_chng_2`, `load_chng_5`, `branch_chng_3`, `bus_chng_4`),
adding (`bus_data_4`, `load_data_6`, `machine_data_4`, `plant_data_4`, `branch_data_3`, `two_winding_data_6`,
`shunt_data`), deleting (`purg*`), iterating (`inibus`/`nxtbus`, `inimac`/`nxtmac`, `inibrn`/`nxtbrn`), solving
(`fnsl`, `solv` as Gauss-Seidel), writing RAW (`writerawversion`, `rawd_2`), and dynamics (`dyre_new`, `strt_2`, `run`,
`dist_bus_fault`, `dist_clear_fault`, `dist_branch_trip`, `dist_machine_trip`, the channel calls). Each mapped call
names its source for the argument layout in the code beside it: the PSS/E 34 Application Program Interface manual as
publicly posted, or a public example call. A layout no public source confirms is refused with ierr 9, never guessed.
The mappings are checked against GridSim's own verbs, not against PSS/E. The full table, call by call, is
[manual ch. 19, section Python](<../manual/0019 CLI reference.md#python>).

### What is refused

`case` and `save` (the `.sav` binary is proprietary); `fdns`, `fncl` and `nsol` (for GridSim's fast-decoupled solution
use `case.study("pf", "--engine", "fdxb")`); `mslv`; `accc*` and `dfax*` (use `case.contingency()`); `ascc*`, `scmu*`
and `iecs_4` (use `case.short_circuit()`); `opf*` (use `case.opf()`); the unverified fault layouts; `bsys` and any
subsystem other than sid -1 (the object model has no areas, zones or owners to select by). The PowerFactory Python API
is not mirrored: its object model is proprietary.

## When to use which

| Need | Use |
|---|---|
| One verb, its result file as Python data | `gridsim.GridSim().run(verb, ...)` |
| Many solves of one case, no edits | `gridsim.Session` |
| Element edits, then solves and studies of the edited case | `gridsim.ModelSession` |
| Existing psspy code | `gridsim.psspy`, call by call, with ierr 9 where GridSim cannot answer exactly |
| A readable, recorded study with a run record | a `.gss` script, driven from Python if it needs files or data structures (chapter 10) |
