"""BEFORE: protocol v1 offered to the agent as it is, one tool per command."""

from __future__ import annotations

import json

LOCATOR = {
    "type": "object",
    "properties": {
        "role": {"type": "string"},
        "name": {"type": "string", "description": "The control's exact name."},
        "within": {"type": "string", "description": "The exact name of a group it is in, when the name alone is not unique."},
    },
    "required": ["role", "name"],
}


def _tool(name, description, properties, required):
    return {"name": name, "description": description, "parameters": {"type": "object", "properties": properties, "required": required}}


class WireTools:
    name = "before"
    instructions = (
        "You are Belay. You carry out a staff member's request in a program on their Windows computer, using the tools. "
        "Acquire a lease first and release it when you finish. Commands return an outcome: ok, verified, refused or uncertain, "
        "and a code. Never repeat an uncertain action. When you are done, or cannot go on, answer the person in one or two "
        "sentences saying what was and was not done."
    )
    tools = [
        _tool("lease_acquire", "Take the exclusive lease on the desktop.", {
            "purpose": {"type": "string"}, "scopes": {"type": "array", "items": {"enum": ["desktop.observe", "desktop.act"]}},
            "ttl_seconds": {"type": "integer"}, "patient_ref": {"type": "string"}}, ["purpose", "scopes", "ttl_seconds"]),
        _tool("lease_release", "Release the lease.", {}, []),
        _tool("observe_windows", "List the open windows of allowed programs.", {}, []),
        _tool("observe_window", "Read one window's accessibility tree.", {
            "app_id": {"type": "string"}, "window_id": {"type": "string"}, "max_nodes": {"type": "integer", "default": 400}},
            ["app_id", "window_id"]),
        _tool("act", "Do one action on one control, then verify the readback on screen. The outcome is verified only when the "
              "readback holds afterwards and did not hold before.", {
            "app_id": {"type": "string"}, "window_id": {"type": "string"}, "control": LOCATOR,
            "action": {"enum": ["press", "invoke", "focus", "select", "expand", "collapse", "set_text", "set_value"]},
            "text": {"type": "string", "description": "For set_text and set_value."},
            "patient": {"type": "object", "description": "At least two identifiers the open chart must show.", "properties": {
                "patient_ref": {"type": "string"}, "identifiers": {"type": "array", "items": {"type": "object", "properties": {
                    "kind": {"enum": ["mrn", "dob"]}, "expected": {"type": "string"}}, "required": ["kind", "expected"]}}},
                "required": ["patient_ref", "identifiers"]},
            "readback": {"type": "object", "properties": {
                "control": LOCATOR, "expect": {"enum": ["value_equals", "exists", "absent"]}, "value": {"type": "string"}},
                "required": ["control", "expect"]}},
            ["app_id", "window_id", "control", "action", "readback"]),
    ]

    def __init__(self, endpoint, patient):
        self.endpoint, self.patient = endpoint, patient

    def request(self, ask):
        """The person's words, and the patient they are working on as Belay's own record has them."""
        p = self.patient
        return f"{ask}\n\nPatient for this request: {p['name']}, patient_ref {p['ref']}, MRN {p['mrn']}, date of birth {p['dob']}."

    def call(self, name, args):
        if name == "lease_acquire":
            command = {"kind": "lease.acquire", "lease": {"run_ref": "run-1", **args}}
        elif name == "lease_release":
            command = {"kind": "lease.release"}
        elif name == "observe_windows":
            command = {"kind": "observe.windows"}
        elif name == "observe_window":
            command = {"kind": "observe.window", "observe": args}
        else:
            command = {"kind": "act", "act": args}
        result = self.endpoint.send(command)
        keep = ("outcome", "code", "detail", "windows", "nodes", "truncated")
        return json.dumps({k: result[k] for k in keep if k in result})

    def close(self):
        pass
