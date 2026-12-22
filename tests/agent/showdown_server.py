"""One battle over MCP stdio: the model has the desktop tools for one window; the other side plays at random, by the same tools.

python showdown_server.py OUT.json
"""

import json
import random
import sys
import time

from showdown import Player, controls, told, tools

out = sys.argv[1]
mine, theirs = tools(Player("a"), "Play this battle"), tools(Player("b"), "Play the other side")
calls, chance = [], random.Random(7341)
OVER = ("won the battle", "tied", "forfeited")


def other_side():
    view = theirs.call("desktop_read", {})
    able = controls(view)
    if able and "Waiting for opponent" not in view:
        pick = chance.choice(able)
        said = theirs.call("desktop_do", {"steps": [{"control": pick, "shows": {"control": pick, "gone": True}}]})
        calls.append({"other": pick, "said": said.split("\n")[0], "at": round(time.time(), 1)})


def next_turn(seconds=60):
    """Lets the other side choose and waits until there is something to choose here again."""
    until = time.time() + seconds
    while time.time() < until:
        view = mine.call("desktop_read", {})
        if any(word in view for word in OVER):
            return "The battle is over.\n" + told(view)
        if controls(view) and "Waiting for opponent" not in view:
            return "Your turn.\n" + told(view)
        other_side()
        time.sleep(1)
    return "Nothing to choose yet.\n" + told(view)


def save():
    json.dump(calls, open(out, "w"), indent=1)


save()
for line in sys.stdin:
    message = json.loads(line)
    if "id" not in message:
        continue
    method, params = message["method"], message.get("params") or {}
    if method == "initialize":
        result = {"protocolVersion": params["protocolVersion"], "capabilities": {"tools": {}}, "serverInfo": {"name": "desk", "version": "1"}}
    elif method == "tools/list":
        result = {"tools": [{"name": t["name"], "description": t["description"], "inputSchema": t["parameters"]} for t in mine.tools]}
    elif method == "tools/call":
        started = time.time()
        text = mine.call(params["name"], params.get("arguments") or {})
        took = time.time() - started
        if params["name"] == "desktop_do" and text.startswith("Done"):
            text = text.split("\n")[0] + "\n" + next_turn()
        elif params["name"] == "desktop_read" and "Battle controls" in text:
            text = next_turn()
        calls.append({"tool": params["name"], "input": params.get("arguments"), "output": text, "seconds": round(took, 2), "at": round(started, 1)})
        result = {"content": [{"type": "text", "text": text}]}
        save()
    else:
        result = {}
    print(json.dumps({"jsonrpc": "2.0", "id": message["id"], "result": result}), flush=True)
save()
