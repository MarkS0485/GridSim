# 41. The compute service

The compute service runs a `study-case` batch on compute clients instead of in one `gridsim` process. The results are
byte-identical to running the same study yourself, so you can check them rather than trust them.

The server and its clients can run on one machine, over loopback, or across your site's own network: ordinary
workstations and servers on private addresses, over TLS, with a certificate authority the server makes for your site.
Nothing in this chapter ever uses a public address or connects outside your network.

You do not need any of this to use GridSim. Plain `gridsim study-case` is unchanged.

## The parts

| Part | What it does |
|---|---|
| `GridSim.Compute.Server` | Receives jobs, queues them, keeps their files and results, and hands out work. It solves nothing. |
| `GridSim.Compute.Client` | Asks the server for work, runs it with your installed `gridsim`, and sends the results back. Run one or more. |
| `gridsim compute` | Submits a study case, shows how it is going, fetches the results, or cancels it. |

## Getting started

1. Start the server with a folder for its data:

   ```
   GridSim.Compute.Server --data C:\gridsim-compute
   ```

   On its first start it writes two token files into that folder. `user.token` is for you, and `client.token` is for
   clients. It listens on `http://127.0.0.1:8470`.

2. Start one or more clients, each in its own window or as a background task:

   ```
   GridSim.Compute.Client --server http://127.0.0.1:8470 --token-file C:\gridsim-compute\client.token
   ```

   A client finds `gridsim` in its own folder. If it is elsewhere, give its path with `--gridsim`.

3. Submit a study case and wait for it:

   ```
   gridsim compute submit northern-2030.study.json --token-file C:\gridsim-compute\user.token --wait
   ```

   `submit` checks the study case exactly as `gridsim study-case` does before it sends anything. It then sends the study
   case, its groups file and the master case's files, and prints a job id.

4. Fetch the results into a new folder:

   ```
   gridsim compute fetch <job id> --out results\northern-2030 --token-file C:\gridsim-compute\user.token
   ```

   You get each job's `result.json`, in the same folders as a `study-case` run, and a `batch.json` with the batch hash.

To avoid typing the token file each time, set `GRIDSIM_COMPUTE_TOKEN_FILE` to it. Set `GRIDSIM_COMPUTE_URL` if the
server is not on the default port.

## Across your network

1. On the server machine, once, make the site's certificate authority and the server's certificate for the address it
   will listen on:

   ```
   GridSim.Compute.Server --data D:\gridsim-compute --init-pki --hosts 10.20.0.5
   ```

   Keep `pki\ca.key` on the server. Give `pki\ca.pem` (the site authority) to each workstation and user.

2. Start the server on that address. `--allow-lan` is the deliberate step that lets it leave loopback:

   ```
   GridSim.Compute.Server --data D:\gridsim-compute --listen 10.20.0.5:8470 --allow-lan --audit-log D:\gridsim-compute\audit.log
   ```

3. For each workstation, make a one-use enrolment token and start the client with it once:

   ```
   gridsim compute hosts enrol --server https://10.20.0.5:8470 --ca ca.pem --token-file user.token
   GridSim.Compute.Client --server https://10.20.0.5:8470 --ca ca.pem --state C:\gridsim-client --enrol <token>
   ```

   The client keeps its key and certificate in `--state`. Later starts need neither the token nor any password.

4. Submit, follow and fetch exactly as on one machine, adding `--ca ca.pem` (or set `GRIDSIM_COMPUTE_CA`).

`gridsim compute hosts` shows every workstation. `hosts drain <name>` stops a machine getting new work, for maintenance or
when its owner needs it, and `hosts resume <name>` lets it work again. `hosts remove <name>` withdraws its certificate.

### Running them as services

The server and the client are ordinary console programs; stop them with Ctrl+C. To start them with the machine:

- **Linux (systemd).** A unit such as

  ```
  [Service]
  ExecStart=/opt/gridsim/GridSim.Compute.Client --server https://10.20.0.5:8470 --ca /etc/gridsim/ca.pem --state /var/lib/gridsim-client
  User=gridsim
  Restart=on-failure
  ```

  under `[Unit]` and `[Install]` sections, enabled with `systemctl enable --now`.
- **Windows (Task Scheduler).** A task that runs at start-up under a dedicated account, for example
  `schtasks /Create /TN "GridSim compute client" /SC ONSTART /RU <account> /TR "C:\GridSim\GridSim.Compute.Client.exe --server https://10.20.0.5:8470 --ca C:\GridSim\ca.pem --state C:\GridSim\client-state"`.

Run them under an ordinary account, never an administrator. The client needs no inbound port: it always connects out
to the server.

## Checking one machine against another

GridSim gives the same bits on every machine that computes correctly, so the service can check machines against each
other without trusting any of them:

```
gridsim compute submit northern-2030.study.json --verify sample-2pc --token-file user.token
gridsim compute submit acceptance.study.json --verify full --retention acceptance --token-file user.token
```

`sample-2pc` re-runs a random 2 per cent of the jobs on a second machine. The sample is drawn from a seed the server
keeps and publishes afterwards, so it can be checked. `full` re-runs every job. A machine's first piece of work is
always checked in full.

If two machines disagree, a third decides. The answer two machines agree on is the one you get. The odd machine is
marked `suspect` and gets no new work until you look at it, starting with `gridsim integrity` on it. If all three
disagree, the job ends `unresolved`, and you should suspect the study or the build rather than any one machine.
`fetch` adds `evidence.json`, which records what was checked and how it came out.

A sample is good evidence that no machine fails often, and weak evidence that none failed once. Use `--verify full`
for anything you will rely on. Acceptance work (`--retention acceptance`) cannot be submitted unverified.

## Commissioning workstations

Before a machine is trusted with work, it can be asked to prove it reproduces GridSim's known answers
([ch. 42](<0042 Integrity checking.md>)):

```
gridsim compute hosts commission ws-0417 --references refs.json
```

The workstation runs `gridsim integrity` and sends back its journal. The server checks the journal itself, against its
own copy of the reference digests. Two clean sessions at least an hour apart earn the machine a bit-identity class for
this build, valid for 90 days. Start the server with `--require-class` and only machines holding a class get work.

## Workstations: only when their owners are away

A workstation's client runs under a local policy that its owner can rely on, because the server cannot change it:

```
GridSim.Compute.Client --server https://10.20.0.5:8470 --ca ca.pem --state C:\gridsim-client --policy workstation-night --owner-opt-in
```

`workstation-night` works on weekday evenings and nights (19:00 to 06:30) on three quarters of the cores, and at
weekends on nine tenths. It works at the lowest priority, and only while the machine's memory is less than half used.
`workstation-weekend` works at weekends only. You can also write your own policy file ([technical ch.
50](<../technical/0050 Compute job contract and batch hash.md>)). A workstation policy needs `--owner-opt-in`: start it
only once the owner has agreed.

When the owner comes back (keyboard or mouse input on Windows, or the file named by `--presence-file` appearing), the
client stops taking work. The job in progress gets 20 seconds to finish, and the jobs already done are handed back to
the server. The client waits until the machine has been quiet for 10 minutes before starting again. `gridsim compute
hosts` shows the machine as `away` meanwhile. At most one job's work is lost, and the results are the same as ever.

## What you can rely on

- **The same bytes as a standalone run.** Every fetched `result.json`, and the fetched `batch.json`, are byte-identical to
  what `gridsim study-case` writes for the same study on the same build. That holds however many clients ran it and
  whichever client ran which part. Compare them yourself with `gridsim result-diff`, or compare the batch hashes.
- **Every byte is checked.** Files travel with their SHA-256 and are checked on arrival. `fetch` writes nothing unless
  every result matches its digest and the batch hash recomputes.
- **No half results.** `fetch` refuses a job that has not completed. A cancelled or failed job is never handed over as if
  it were whole.
- **Only the right build runs a job.** A job records the build and .NET version that made it, in its contract. A client
  with a different build is never given it.

## Running a job again

`gridsim compute replay <job> --wait` runs a finished job again under the same contract and reports `Reproduced` when
it gives the same batch hash. It is a cheap way to show a result can be reproduced, on whatever machines are free at the
time. `submit --priority high` puts urgent work ahead of the queue; it never interrupts work already running.

## Licences

Each compute client runs your installed `gridsim`, so it applies the site licence installed on that machine exactly as
any GridSim run does. A machine without the licence a network needs fails that work with the licence message, and
`gridsim compute status` shows it as the reason. Install the site licence on every client.

## From Python

`gridsim.Compute` (python/README.md) submits, follows, fetches and replays jobs through `gridsim compute`, so Python
scripts get exactly the CLI's behaviour and checks.

## What happens when something goes wrong

- **A client stops or crashes.** Its work returns to the queue once its lease runs out (`--lease-seconds`, default 120),
  and another client picks it up. The result cannot change, only who computed it.
- **A run keeps failing.** After `--attempts` tries (default 3), that part of the job fails and the job ends `failed`.
  `gridsim compute status <job>` gives the reason.
- **The server stops.** Start it again on the same data folder. Submitted jobs and finished results are kept, and
  unfinished work is queued again.
- **You change your mind.** `gridsim compute cancel <job>` stops it. Clients stop at their next check-in.

Every flag and exit code is in [ch. 19, compute](<0019 CLI reference.md#compute>). How the service works inside is in
[technical ch. 50](<../technical/0050 Compute job contract and batch hash.md>).

## Not in this version

- Certificate revocation lists. Withdraw a client with `hosts remove`. If the site authority's key is lost, make a new
  PKI and enrol every client again.
- A Windows Service or systemd integration built into the programs. Use the task or unit above.
- A master case written as a v2 case manifest. Submit a native JSON case folder.
- Temperature or power limits, quotas and fair share. `submit --priority` orders the queue.
