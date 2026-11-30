# GridSim Core + ASP.NET Core sample

The application behind [the integration guide](../../docs/integration/0000%20Contents.md). It embeds GridSim.Core in an
ASP.NET Core service (power flow, uploads, N-1 jobs with Server-Sent Events, IEC 60909 faults, DC OPF, evidence and
reproduction) and drives the `gridsim rpc` socket from the same host, so both integration paths can be compared.

| Folder | What it is |
|---|---|
| `src/GridSimSample` | The web app (net10.0, a project reference to `src/GridSim.Core`, no other package). |
| `tests/GridSimSample.Tests` | xUnit tests with WebApplicationFactory, including the in-process vs socket parity test and a `/ws/sim` test. |
| `bench/GridSimSample.Bench` | The measurements quoted in chapter 12. |
| `clients/python` | A standard-library Python client of `gridsim rpc --listen`, with its tests. |
| `Dockerfile` | The container image (build from the repository root). |
| `check_listings.py` | Checks that every code listing in `docs/integration` is taken from this folder. |

The sample is not part of `GridSim.slnx`, so it does not change the GridSim build. It has its own solution, built and
tested by its own workflow, `.github/workflows/sample.yml`:

    dotnet build samples/AspNetCore/GridSimSample.slnx
    dotnet test samples/AspNetCore/GridSimSample.slnx --no-build
    cd samples/AspNetCore/clients/python && python -m unittest -v

The tests build and start the real `gridsim` CLI and the real GridSim web host as child processes (the project references
to `src/GridSim.Cli` and `src/GridSim.Web` only make the build compile them first).

Run it:

    dotnet run --project samples/AspNetCore/src/GridSimSample --urls http://127.0.0.1:5581
    curl -X POST -H "Content-Type: application/json" -d "{\"case\":\"case9\"}" http://127.0.0.1:5581/api/pf
