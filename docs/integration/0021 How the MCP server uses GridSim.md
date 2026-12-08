# 21. How the MCP server uses GridSim

The GridSim plugin for AI tools (`mcp/gridsim-mcp`) is an out-of-process integration built on the same protocol this Part
describes. It is worth reading as a worked design: an untrusted caller (an AI model) drives GridSim through an allowlist,
and every answer carries its evidence and a hash-chained record entry. This chapter shows how it holds GridSim and what an
integrator can take from it; the full design is [technical ch. 47](<../technical/0047 MCP server design.md>).

## The architecture

```text
AI tool (any MCP client)
   | stdio, MCP (JSON-RPC)
gridsim-mcp  (Python, the official MCP SDK)    allowlist, evidence, study record, build status
   | stdio pipe, gridsim-rpc/2, one host per session
gridsim rpc  (the user's GridSim installation, unchanged)
```

- **One rpc host per session.** The server starts `gridsim rpc --protocol 2` as a child process and talks to it over
  its standard input and output: a pipe, no network and no token. Each MCP session owns its host, its cases, its results
  and its record.
- **Level 2 for editing.** Its case tools (`case_new`, `case_edit`, `case_inspect`, `case_save`) are the level 2 object
  model operations; `solve_pf` is `solve`; `study` is the level 2 `study` operation; `run_verb` is `run-verb` behind the
  allowlist.
- **An allowlist, not a denylist.** Before every call that names a verb, the server checks the verb against the verbs it
  has classified, refuses live, network, device and plug-in flags, and refuses forbidden locations. A new GridSim verb
  is refused until it is classified.
- **Hidden host tokens.** Level 2 handles carry the host's random token; the server renames cases `c1`, `c2`, ... and
  replaces the token with `<host>` before anything is shown or hashed, so hashes repeat across sessions.

## Evidence and the record

Every tool answer carries an evidence block: the build and build tag, the case hash, the result hash (SHA-256 of the
result document's canonical JSON) and the record entry. The record (`gridsim-mcp-record/1`) is JSON Lines, one entry
per call, each with the hash of the entry before: the shape of the sample's `EvidenceLog` (chapter 11). `record_replay`
re-runs a record's calls and compares the hashes; `reproduce_check` runs a study several times in fresh GridSim
processes and reports MATCH when the bits agree.

## What an integrator takes from it

- Hold one rpc host per independent client session, so handles and edits never cross between clients.
- Classify what an untrusted caller may run, and refuse everything else by default.
- Hash the result document, keep the hash with the call, and chain the entries.
- Strip anything volatile (host tokens, temporary paths) before hashing, so the same calls give the same hashes.

## Planned

The plugin drives GridSim over a pipe today, on the machine the AI tool runs on. Reaching a remote GridSim through the
same `gridsim-rpc` protocol over an authenticated WebSocket is planned; it is not in this build.

## See also

- [Technical ch. 47, MCP server design](<../technical/0047 MCP server design.md>)
- [User manual ch. 37, Using GridSim from AI tools (MCP)](<../manual/0037 Using GridSim from AI tools (MCP).md>)
