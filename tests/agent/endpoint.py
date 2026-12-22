"""The bench endpoint as a child process: Belay's signed command in, the endpoint's result out."""

from __future__ import annotations

import json
import os
import subprocess
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
DLL = ROOT / "tests/BelayConnect.Bench/bin/Release/net10.0/BelayConnect.Bench.dll"
#: What NOCA 0.0.1's controller took per node to walk a window (README.md, "Real controller").
MS_PER_NODE = 0.85


class Endpoint:
    def __init__(self, scenario="normal", ms_per_node=MS_PER_NODE, real=(), dll=DLL):
        dotnet = os.environ.get("DOTNET", "dotnet")
        self.process = subprocess.Popen([dotnet, str(dll), *real], stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True)
        self.commands, self.ms = 0, 0.0
        self.ask({"op": "reset", "scenario": scenario, "ms_per_node": ms_per_node})

    def ask(self, request):
        self.process.stdin.write(json.dumps(request) + "\n")
        self.process.stdin.flush()
        line = self.process.stdout.readline()
        if not line:
            raise RuntimeError("the bench endpoint ended")
        return json.loads(line)

    def send(self, command):
        """One command. A malformed one is refused before it is signed, as Belay's own API would."""
        # Belay's API names the clinic's mode on every change; the bench is a clinic that lets Belay work and file.
        if act := command.get("act"):
            command = {**command, "act": {"mode": "auto_no_rx", **act}}
        answer = self.ask({"op": "send", "command": command})
        self.commands += 1
        if "error" in answer:
            return {"outcome": "refused", "code": answer["error"], "detail": answer["detail"][:200]}
        self.ms += answer["ms"]
        return {k: v for k, v in answer["result"].items() if v is not None}

    def state(self):
        return self.ask({"op": "state"})["state"]

    def close(self):
        self.process.stdin.close()
        self.process.wait(timeout=20)
