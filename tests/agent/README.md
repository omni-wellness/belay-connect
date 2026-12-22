# From a person's words to a verified action

`adapter/desktop_tools.py` is the desktop as Belay's agent sees it. This directory measures it: 15 plain requests against a
made-up program (`tests/BelayConnect.Bench/Records.cs`) behind the endpoint's own processor, IPC, executor and controller client.
Everything is synthetic. Tasks named `held_` were never used to tune the interface; keep it that way, or rename them.

    dotnet build tests/BelayConnect.Bench -c Release
    cd tests/agent
    # Choose the replies yourself, through roleplay-harness (put its src on PYTHONPATH):
    python step.py after_preread add_allergy /new/session/dir     # then: roleplay --session ... next | reply
    # A live model, metered. One ledger a directory; a run starts only when the most it can cost still fits the cap.
    python live.py --arms after_preread --models claude-haiku-5-5 --runs 5 --out /new/dir --cap 1.00
    python report.py /new/dir

Live, 2026-12-22, last wording: Haiku 5.5 70 of 75 and Sonnet 5.5 14 of 15. Every miss is `held_stamped`, a button whose result
cannot be worded in advance. A task takes 1.7 to 10 seconds. Haiku costs about $0.0004 a task and Sonnet $0.004.

`before` is protocol v1 offered as it is (`wire_tools.py`). It ran on the endpoint as it was
then, whose build `BELAY_BENCH_BEFORE` names; that tree is not in this repository. `DOTNET` names the dotnet to use.

## Real controller

`real/run.sh /path/to/NOCA` starts its controller from source on a disposable Linux desktop and runs this endpoint against it. NOCA at 1bcba60, AT-SPI, 2026-12-21, in a container on an M5 Max:

| | 211 nodes | 1651 nodes |
| --- | --- | --- |
| one snapshot | 175 ms | 1315 ms |
| one action, as NOCA times it | 220 ms | 1500 ms |
| one checked step, end to end | 643 ms | 4305 ms |

It walks the window at about 0.85 ms a node, whatever `view`, `query` or field limits are asked for. NOCA is no longer asked to walk it
again after it acts, and a step that follows at once does without our first walk: two walks instead of four. On a Windows laptop
in other use, NOCA's walk of 75 nodes took 370 to 970 ms.
