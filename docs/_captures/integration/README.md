# Integration guide captures

Real answers of the integration sample (`samples/AspNetCore`), quoted by `docs/integration`. Produced on the machine
named in chapter 12 by running the sample (`dotnet samples/AspNetCore/src/GridSimSample/bin/Debug/net10.0/GridSimSample.dll
--urls http://127.0.0.1:5581`) and calling it with `curl`; JSON answers are shown through `python -m json.tool --indent 2`.
`pf-not-converged.txt` is the first 700 bytes of its answer.

`rpc-stdio.jsonl` is the standard output of `gridsim rpc` fed six request lines (hello, load case9, solve case-1, solve
case-7, stats, shutdown). `rpc-run-verb.txt` is the status, exit code, document members and first stdout line of two
`run-verb` requests (`nminus1 case9`, and `pf case9 --json x.json`), printed by a short Python loop over the response
lines. `python-client.txt` is `python gridsim_socket.py <gridsim.dll>` from `samples/AspNetCore/clients/python`.
