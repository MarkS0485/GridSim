# 4. The object model

The object model is how a program reads and edits a case element by element. It lives in Core
(`GridSim.Core.Api.CaseEditor`), it is served over `gridsim rpc --protocol 2`, and the Python `ModelSession` of
chapter 7 is a thin client of it. A scripting session edits its plant by the same rule. This chapter describes the
elements, their keys and attributes, what an edit does, and the protocol operations, with a real level 2 session.
The design and its verification are in [technical ch. 41](<../technical/0041 Scripting object model and API.md>).

## One immutable model, an edit log, a revision

A `CaseEditor` holds one immutable `GridModel`, an ordered log of edits and a revision counter. Every write builds new
element records and replaces the model, so a study never sees a half-applied edit. The values of one write are all
checked before any is applied, and the edited model is checked as the loaders check one: an error the case did not
already have refuses the write. A refused write leaves the model, the log and the revision exactly as they were.

Because an edit replaces records and an undo restores equal records, an edit followed by its undo solves to the same
bits as the case as loaded, and an edit made through the object model solves to the same bits as the same edit made in
the source file.

## Elements, keys and attributes

Five kinds of element are addressed by text keys, compared ordinally and listed in model order (never hash order):

| Kind | Key | Attributes (ro = read only) |
|---|---|---|
| bus | the bus id, `"5"` | `type` (1 PQ, 2 PV, 3 slack), `vm`, `va_deg`, `base_kv` (ro), `name` (ro), `vmin`, `vmax` |
| generator | `<bus>:<machine id>` for a PSS/E case, else the model name, else `G<bus>`; a repeat gets `#2`, `#3` | `pg`, `qg`, `vg`, `qmin`, `qmax`, `pmin`, `pmax`, `mbase`, `status` |
| load | the id of a bus with demand when the case was loaded | `pd`, `qd`, `status` |
| branch | `<from>-<to>:<circuit>` for a PSS/E case (a three-winding winding adds `-<third>` and `:<winding>`), else the name, else `<from>-<to>`, with `#n` on a repeat | `r`, `x`, `b`, `tap`, `shift_deg`, `rate_a`, `rate_b`, `rate_c`, `status` |
| shunt | the id of a bus with Gs or Bs when the case was loaded | `gs`, `bs` |

Values are in the model's own units: MW, MVAr, MVA, per unit on the system base, degrees. A write takes finite numbers;
`status` is 0 or 1 and a bus `type` 1, 2 or 3. `set` never adds or removes an element: status 0 takes one out of
service, which keeps every key stable. A load taken out keeps its set-point: the bus draws nothing, and `pd` and `qd`
read and write the kept value until status 1 restores it.

Some branch and generator attributes read the solved case rather than the data. On a branch, `p_from_mw`,
`q_from_mvar`, `p_to_mw`, `q_to_mvar` and `loading_pct` read a power flow of the case at the current revision; on a
generator, `p_solved_mw` and `q_solved_mvar` read the unit's output from the same solve. They are read only and asked
for by name.

## Adding and deleting

`add(kind, key, values)` and `delete(kind, key, cascade)` work on a draft and change nothing unless every rule holds
and the edited model passes the validity check. One accepted call is one revision.

| Kind | Add | Delete |
|---|---|---|
| bus | an unused id; `base_kv` required (above 0); `type` 1, `vm` 1, `va_deg` 0 by default. A second slack is refused. | Refused while a branch, unit, load or shunt refers to it, unless `cascade`, which deletes them first, each logged. |
| generator | `bus:id`, new, at an existing bus. A PQ bus that gets an in-service unit becomes PV (logged). | A PV bus left with no in-service unit becomes PQ. The last unit, or the last in-service unit, at a slack bus is refused. |
| load | the id of a bus with no demand; `pd`, `qd` (one not zero). A second load at a bus is refused: GridSim holds one load per bus. | The bus demand is zeroed and the key removed. |
| branch | `from-to:circuit`, both buses existing; `x` required. Giving `tap` or `shift_deg` makes it a transformer. | Removed; a tap changer, flow control or zero-sequence mutual that names it refuses the delete unless `cascade`. |
| shunt | the id of a bus with no fixed shunt; `gs`, `bs` (one not zero). | Gs and Bs are zeroed and the key removed. |

A structural edit may leave an island with no slack bus, because building or taking apart a network passes through
such states. A solve of that case does not converge, a study refuses it naming the island, and a later `set` that makes
a new island is still refused. A bus is not deleted from a case that carries HVDC, FACTS, SVC or induction machine
records, and nothing is deleted from a case with authored protection or asset dynamics, because those records name
elements the editor does not re-map.

## Protocol level 2

`gridsim rpc` speaks one JSON object per line ([integration guide ch. 17](<../integration/0017 The rpc protocol reference.md>)).
Level 1 is the default and is unchanged byte for byte. `--protocol 2` adds eight operations over the `CaseEditor` of a
held case: `elements`, `get`, `set`, `edits`, `add`, `delete`, `study` and `save`. A level 2 host draws a random 64-bit
token at start; its handles are `case-<token>-1`, `case-<token>-2`, and a handle another host issued is refused as "not
issued by this host", so it can never reach another case.

A session against the RC-5 command line (`gridsim rpc --protocol 2`, one request per line on standard input). The
token in the handle differs on every run; nothing else does:

```text
{"id":1,"op":"load","case":"data/matpower/lib/case9.m"}
{"protocol":"gridsim-rpc/2","id":1,"op":"load","status":"ok","exitCode":0,"case_sha256":"db4af3785d6aa42effe0a528579f2003a4362ab2b2457a3e0f54d0529da7326a","result":{"handle":"case-d92cc0d36df6a705-1","case":"case9","buses":9,"branches":9,"case_identity":"file"}}
{"id":2,"op":"get","handle":"case-d92cc0d36df6a705-1","kind":"load","key":"9","attributes":["pd","qd","status"]}
{"protocol":"gridsim-rpc/2","id":2,"op":"get","status":"ok","exitCode":0,"case_sha256":"db4af3785d6aa42effe0a528579f2003a4362ab2b2457a3e0f54d0529da7326a","result":{"kind":"load","key":"9","revision":0,"values":{"pd":125,"qd":50,"status":1}}}
{"id":3,"op":"set","handle":"case-d92cc0d36df6a705-1","kind":"load","key":"9","values":{"pd":0.0}}
{"protocol":"gridsim-rpc/2","id":3,"op":"set","status":"ok","exitCode":0,"case_sha256":"db4af3785d6aa42effe0a528579f2003a4362ab2b2457a3e0f54d0529da7326a","result":{"kind":"load","key":"9","revision":1}}
{"id":4,"op":"get","handle":"case-d92cc0d36df6a705-1","kind":"branch","key":"8-9","attributes":["x","rate_a","p_from_mw","loading_pct"]}
{"protocol":"gridsim-rpc/2","id":4,"op":"get","status":"ok","exitCode":0,"case_sha256":"db4af3785d6aa42effe0a528579f2003a4362ab2b2457a3e0f54d0529da7326a","result":{"kind":"branch","key":"8-9","revision":1,"values":{"x":0.161,"rate_a":250,"p_from_mw":70.79005907861968,"loading_pct":28.691701157983147}}}
```

`p_from_mw` after the edit, 70.79005907861968 MW, is the same double the Python listing of chapter 2 prints: both read
the same solve. A read-only attribute is refused and changes nothing:

```text
{"id":5,"op":"set","handle":"case-d92cc0d36df6a705-1","kind":"bus","key":"5","values":{"base_kv":132}}
{"protocol":"gridsim-rpc/2","id":5,"op":"set","status":"error","exitCode":2,"case_sha256":"db4af3785d6aa42effe0a528579f2003a4362ab2b2457a3e0f54d0529da7326a","error":{"kind":"refused","message":"bus attribute 'base_kv' is read only."}}
```

Adding a bus, a branch to it and a load, then deleting the bus, which needs `cascade`:

```text
{"id":6,"op":"add","handle":"case-d92cc0d36df6a705-1","kind":"bus","key":"10","values":{"base_kv":345}}
{"protocol":"gridsim-rpc/2","id":6,"op":"add","status":"ok","exitCode":0,"case_sha256":"db4af3785d6aa42effe0a528579f2003a4362ab2b2457a3e0f54d0529da7326a","result":{"kind":"bus","key":"10","revision":2}}
{"id":7,"op":"add","handle":"case-d92cc0d36df6a705-1","kind":"branch","key":"9-10:1","values":{"x":0.05}}
{"protocol":"gridsim-rpc/2","id":7,"op":"add","status":"ok","exitCode":0,"case_sha256":"db4af3785d6aa42effe0a528579f2003a4362ab2b2457a3e0f54d0529da7326a","result":{"kind":"branch","key":"9-10:1","revision":3}}
{"id":8,"op":"add","handle":"case-d92cc0d36df6a705-1","kind":"load","key":"10","values":{"pd":20,"qd":5}}
{"protocol":"gridsim-rpc/2","id":8,"op":"add","status":"ok","exitCode":0,"case_sha256":"db4af3785d6aa42effe0a528579f2003a4362ab2b2457a3e0f54d0529da7326a","result":{"kind":"load","key":"10","revision":4}}
{"id":10,"op":"delete","handle":"case-d92cc0d36df6a705-1","kind":"bus","key":"10"}
{"protocol":"gridsim-rpc/2","id":10,"op":"delete","status":"error","exitCode":2,"case_sha256":"db4af3785d6aa42effe0a528579f2003a4362ab2b2457a3e0f54d0529da7326a","error":{"kind":"refused","message":"bus 10 cannot be deleted: 1 branch(es), a load refer to it; delete them first or delete with cascade; nothing was changed."}}
{"id":11,"op":"delete","handle":"case-d92cc0d36df6a705-1","kind":"bus","key":"10","cascade":true}
{"protocol":"gridsim-rpc/2","id":11,"op":"delete","status":"ok","exitCode":0,"case_sha256":"db4af3785d6aa42effe0a528579f2003a4362ab2b2457a3e0f54d0529da7326a","result":{"kind":"bus","key":"10","revision":5}}
```

`edits` (request 9, not shown) returns the log: revision, kind, key, attribute, before and after, with `add` and
`delete` entries as attribute `add` or `delete` (before null, after 1 or 0).

## Studies and saving over the protocol

- `study` {handle, verb, args} runs one of `pf`, `nminus1`, `nminus2`, `iec60909`, `fault`, `acopf-full`, `dcopf`,
  `scopf` or `stability` on the case as edited. With no edit, the host passes the case it loaded, so the result is the
  command line's own. With edits it writes the model as a JSON v2 case, reads it back and writes it again, and runs the
  verb only when every object-model attribute of the copy equals the held model's, doubles bit for bit, and the two
  writes are byte-identical. Otherwise it refuses, naming the first difference.
- `save` {handle, path, format} writes `raw33`, `raw34`, `raw35` or `v2`, never over a file with other content and
  never through a link. Over `--listen`, every file written must lie inside the host's working folder.

## What the object model does not cover

More than one load or fixed shunt per bus (the model folds them onto the bus); adding or deleting three-winding
transformers, HVDC, FACTS or switched shunts; areas, zones and owners; switched-shunt, tap-changer, HVDC and FACTS
attributes. These stay editable through their files, and the case editor ([The GridSim Case Editor
Guide](<../editor/0000 Contents.md>)) edits any field of a case file.
