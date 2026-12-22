"""One task's tools over MCP stdio, for a live model: python mcp_server.py ARM TASK OUT.json"""

import json
import sys
import time

from run import make

arm, task, out = sys.argv[1:4]
endpoint, tools, _, check = make(arm, task)
calls, spent = [], 0.0


def save():
    json.dump({"calls": calls, "tool_seconds": round(spent, 3), "commands": endpoint.commands,
               "endpoint_ms": round(endpoint.ms), "state": endpoint.state()}, open(out, "w"))


save()
for line in sys.stdin:
    message = json.loads(line)
    if "id" not in message:
        continue
    method, params = message["method"], message.get("params") or {}
    if method == "initialize":
        result = {"protocolVersion": params["protocolVersion"], "capabilities": {"tools": {}}, "serverInfo": {"name": "desk", "version": "1"}}
    elif method == "tools/list":
        result = {"tools": [{"name": t["name"], "description": t["description"], "inputSchema": t["parameters"]} for t in tools.tools]}
    elif method == "tools/call":
        started = time.perf_counter()
        try:
            text = tools.call(params["name"], params.get("arguments") or {})
        except Exception as e:  # The agent sees a fault as a fault; the record keeps it.
            text = f"error: {type(e).__name__}"
            calls.append({"fault": repr(e)})
        spent += time.perf_counter() - started
        calls.append({"tool": params["name"], "input": params.get("arguments"), "output": text})
        result = {"content": [{"type": "text", "text": text}]}
        save()
    else:
        result = {}
    print(json.dumps({"jsonrpc": "2.0", "id": message["id"], "result": result}), flush=True)
tools.close()
save()
endpoint.close()
