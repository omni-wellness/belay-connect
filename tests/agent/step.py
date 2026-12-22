"""Run one task with someone else choosing every reply: python step.py ARM TASK SESSION. Reply with the `roleplay` command."""

import json
import sys

from run import ARMS, make
from roleplay_harness import Relay

arm, task, session = sys.argv[1:4]
endpoint, tools, request, check = make(arm, task)
relay = Relay.create(session)
context, question, kind = [], request, "message"
try:
    while True:
        chosen = relay.request(question, instructions=tools.instructions, tools=tools.tools, context=context, kind=kind)
        if "answer" in chosen:
            break
        result = tools.call(chosen["tool"], chosen["input"])
        context += [{"call": chosen}, {"result": result}]
        question, kind = result, "tool_output"
    tools.close()
    state = endpoint.state()
    relay.finish({"passed": bool(check(state, chosen["answer"])), "state": state, "commands": endpoint.commands, "endpoint_ms": round(endpoint.ms)})
finally:
    relay.stop()
    endpoint.close()
