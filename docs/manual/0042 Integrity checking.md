# 42. Integrity checking

`gridsim integrity` runs a fixed set of known-answer workloads and checks that your machine reproduces, bit for bit,
the results GridSim is known to give for them on this build. Use it to commission a new machine, to check one after
maintenance, or before a workstation joins a compute pool ([ch. 41](<0041 The compute service.md>)).

It answers one narrow question: did this machine, running this build, reproduce the expected bits on this run?

- **A pass is not a health check.** It means the expected bits were reproduced this time.
- **A divergence means investigate.** It does not mean the processor is faulty. Most causes are not hardware.
- **Nothing in this tool condemns a CPU.** It records evidence, and you decide.

## A quick check

```
gridsim integrity --repeat 5
```

This runs the `core/1` set five times and prints a table and a verdict:

| Verdict | It says | It does not say |
|---|---|---|
| **Reproduced** | Every eligible repeat gave the reference bits. | That the machine is healthy, or that other work would reproduce. |
| **Divergent** | An eligible repeat gave different bits. Investigate. | That the silicon is faulty. |
| **Outside contract** | Exact equality was never promised for this configuration, so nothing was compared. | That anything is wrong. |
| **Inconclusive** | The run could not decide: interrupted, timed out, or a workload failed to run. | That anything is right or wrong. |

The exit code is 0 for Reproduced and 3 for anything else. Read the verdict, not just the code.

## Commissioning a machine

1. Record the baseline: `gridsim --version`, `gridsim simdcheck`, the BIOS and microcode, and whether the machine is
   virtual. Change no settings.
2. Run every set, 25 times, then a 30-minute soak:

   ```
   gridsim integrity --set all --repeat 25 --duration 30m --journal-dir D:\integrity\rack7-b04-1
   ```

3. At least an hour later, after a cold start if you can, run it again into a second folder.
4. If both are Reproduced and the summary says `class-eligible`, the machine reproduced the references in the depth
   commissioning asks for. Keep both journals as the baseline.

A divergence ends commissioning for that machine. Do not repeat until a clean run turns up: the divergence is
information. Follow the steps below.

## Reference sets

A release build carries the reference digests made for it. A development build carries none. To make them, run
`gridsim integrity references --out refs.json` on a machine you treat as the reference, then give that file to every
run with `--references refs.json`. Making a set runs each workload twice and refuses a machine that does not reproduce
itself.

A development build is `UNSUPPORTED BUILD`, so its runs are outside the contract unless you add
`--allow-unsupported-build`. That is for checking the tool, never for commissioning.

## When a run diverges

1. **Preserve.** Keep the journal folder, the exact binary and the reference set. Do not regenerate references.
2. **Repeat on this machine,** in a new process and after a reboot, with nothing changed:
   `gridsim integrity --workload <id> --repeat 100`. Note how many repeats diverge, and in which field.
3. **Vary one thing at a time:**
   - `--threads 1`;
   - `--core 0`, then `--core 1` and so on, to see if it follows one core;
   - a second machine with the same build;
   - removing other load.
4. **Classify** the divergence:
   - **The same field, the same bits every time, on several machines.** A configuration or software difference.
   - **Only with several threads.** A software defect: report it with the journal.
   - **It follows temperature, a BIOS setting or a virtual machine.** The environment.
   - **Intermittent, on one machine only, surviving reboots.** Suspect hardware. Take it out of service under your own
     policy and get independent evidence, such as vendor diagnostics, memory tests or machine-check logs.

Do not condemn a processor, return it to a vendor or invalidate anyone's results on a divergence alone. A clean rerun
is not clearance: an intermittent fault is intermittent.

## The journal

Each run writes a folder holding these files:

| File | Contents |
|---|---|
| `manifest.json` | What was run, on which build, against which references |
| `host.json` | The machine as the OS describes it, with `unknown` for anything it does not report, and a pseudonym in place of its name |
| `runs.jsonl` | One line per repeat, each chained by hash to the one before |
| `summary.json` | The verdict and counts, closing the chain |
| `divergences/` | The full evidence of any divergence |

Nothing in it is sent anywhere.

- `gridsim integrity show <folder>` summarises a journal.
- `gridsim integrity show <folder> --verify` checks the chain and the summary. An edited, removed or added line
  fails, and so does an interrupted run with no summary.
- `gridsim integrity export <folder> --out <file> --omit host_pseudonym,cpu.brand` writes a copy to hand to someone
  else, without the fields you name.

## Flags

Every flag and exit code is in [ch. 19, integrity](<0019 CLI reference.md#integrity>). How it works inside is in
[technical ch. 51](<../technical/0051 Integrity checking.md>).

## Limits

The workloads exercise GridSim's own FP64 solve paths. They do not test every instruction, the memory system, the
GPU or the disks. A fault outside them passes, and a rare fault may not show in any run of any length. This tool is no
replacement for vendor diagnostics, memory tests or error-correcting-memory logs, and it makes no prediction about a
machine's future.
