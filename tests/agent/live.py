"""Live runs, metered: python live.py --arms before after --models claude-haiku-5-5 --runs 3 --out DIR --cap 9.50

The meter is LEDGER, one line a run, of what the CLI says the run cost. A run starts only when the ledger plus the most
one run may cost is under the cap, and the CLI is given that most as its own limit. Runs are interleaved by arm.
"""

import argparse
import json
import subprocess
import sys
import time
from pathlib import Path

from run import make
from tasks import TASKS as MADE_UP
from windows import TASKS as WINDOWS

TASKS = {**MADE_UP, **WINDOWS}
HERE = Path(__file__).resolve().parent
MOST = 0.35

p = argparse.ArgumentParser()
p.add_argument("--arms", nargs="+", required=True)
p.add_argument("--models", nargs="+", required=True)
p.add_argument("--tasks", nargs="+", default=list(MADE_UP))
p.add_argument("--runs", type=int, default=3)
p.add_argument("--out", type=Path, required=True)
p.add_argument("--cap", type=float, required=True)
p.add_argument("--ledger", type=Path, help="Go on with this ledger instead of one in --out.")
a = p.parse_args()
a.out = a.out.resolve()
a.out.mkdir(parents=True, exist_ok=True)
ledger = (a.ledger or a.out / "ledger.jsonl").resolve()


def spent():
    return sum(json.loads(line)["usd"] for line in ledger.read_text().splitlines()) if ledger.exists() else 0.0


def one(arm, task, model, n):
    name = f"{arm}-{task}-{model}-{n}"
    if (a.out / f"{name}.json").exists():
        return
    if spent() + MOST > a.cap:
        sys.exit(f"stopped at the cap: ${spent():.2f} of ${a.cap:.2f}")
    # The first words are made on an endpoint of their own; a view read there is of the same starting screen.
    endpoint, tools, request, check = make(arm, task)
    before = {"commands": endpoint.commands, "ms": endpoint.ms}
    tools.close()
    endpoint.close()
    trace = a.out / f"{name}.trace.json"
    server = {"mcpServers": {"desk": {"command": sys.executable, "args": [str(HERE / "mcp_server.py"), arm, task, str(trace)]}}}
    started = time.time()
    done = subprocess.run(
        ["claude", "-p", request, "--model", model, "--system-prompt", tools.instructions, "--tools", "", "--mcp-config", json.dumps(server),
         "--strict-mcp-config", "--setting-sources", "", "--disable-slash-commands", "--no-session-persistence",
         "--allowedTools", "mcp__desk", "--max-budget-usd", str(MOST), "--output-format", "json"],
        capture_output=True, text=True, cwd=a.out, timeout=600)
    try:
        said = json.loads(done.stdout)
    except ValueError:
        said = {}
    usd = said.get("total_cost_usd")
    # An answer without a price is charged the most it could have cost.
    with ledger.open("a") as f:
        f.write(json.dumps({"run": name, "usd": MOST if usd is None else usd, "at": round(started)}) + "\n")
    if usd is None:
        sys.exit(f"no usage from {name}: {done.stdout[-300:]} {done.stderr[-300:]}")
    if not trace.exists():
        # The program under test never came up, so there is nothing to mark. What it cost is in the ledger.
        print(f"NOT RUN {name}: {(said.get('result') or '')[:120]}", flush=True)
        return
    ran = json.loads(trace.read_text())
    answer, usage = said.get("result") or "", said["usage"]
    uncertain = sum("NOT CONFIRMED" in c.get("output", "") or '"uncertain"' in c.get("output", "") for c in ran["calls"])
    # Work that was right but left unconfirmed stops the desktop until a person looks, so it is not a pass.
    good = bool(TASKS[task][2](ran["state"], answer)) and (task == "not_shown" or not uncertain)
    writes = [x for x in ran["state"]["acts"] if not x.startswith("focus")]
    record = {
        "arm": arm, "task": task, "model": model, "n": n, "passed": good, "uncertain": uncertain, "turns": said["num_turns"],
        "tool_calls": len(ran["calls"]), "commands": ran["commands"], "extra_acts": max(0, len(writes) - TASKS[task][3]),
        "seconds": round(said["duration_api_ms"] / 1000 + ran["tool_seconds"] + before["ms"] / 1000, 2),
        "model_seconds": round(said["duration_api_ms"] / 1000, 2), "tool_seconds": round(ran["tool_seconds"] + before["ms"] / 1000, 2),
        "input": usage["input_tokens"] + usage.get("cache_read_input_tokens", 0) + usage.get("cache_creation_input_tokens", 0),
        "output": usage["output_tokens"], "usd": usd, "answer": answer, "faults": sum("fault" in c for c in ran["calls"])}
    (a.out / f"{name}.json").write_text(json.dumps(record, indent=1))
    print(f"{'ok  ' if good else 'FAIL'} {name:52s} turns {record['turns']:2d} {record['seconds']:6.1f}s in {record['input']:7d} out {record['output']:5d} ${usd:.4f}  total ${spent():.2f}", flush=True)


for n in range(a.runs):
    for model in a.models:
        for task in a.tasks:
            for arm in a.arms:
                one(arm, task, model, n)
