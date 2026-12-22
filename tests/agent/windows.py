"""The same tools on real Windows programs, through NOCA or our own hands: arms named ``own@wpf-new``, ``noca@forms-old`` ...

The practice program and the side-by-side runner (tests/BelayConnect.SideBySide, started there with ``serve``) are on a Windows
computer with somebody signed in. It listens there on 127.0.0.1:18744; BELAY_WINDOWS_PORT is the local end of a tunnel to it.
"""

from __future__ import annotations

import json
import os
import socket


class WindowsEndpoint:
    def __init__(self, hands: str, program: str):
        self.commands, self.ms = 0, 0.0
        self.connect()
        for _ in range(3):  # A busy computer can take longer to start the program than the runner waits.
            said = self.ask({"op": "reset", "hands": hands, "program": program})
            if "error" not in said:
                break
        if "error" in said:
            raise RuntimeError(said)

    def connect(self):
        self.socket = socket.create_connection(("127.0.0.1", int(os.environ["BELAY_WINDOWS_PORT"])), timeout=180)
        self.lines = self.socket.makefile("rw", encoding="utf-8", newline="\n")

    def ask(self, request):
        self.lines.write(json.dumps(request) + "\n")
        self.lines.flush()
        line = self.lines.readline()
        if not line:
            raise RuntimeError("the Windows runner ended")
        return json.loads(line)

    def send(self, command):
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
        self.lines.close()
        self.socket.close()


def _did(*lines):
    return lambda s, a: [x.lower() for x in s["acts"]] == [x.lower() for x in lines]


#: name: (request, "", check(state, answer) -> bool, the fewest changes that do it). ``acts`` is the program's own record of what it was really made to do.
TASKS = {
    "win_item": ("Enter a quantity of 88 and the comment Counted today, and save.", "", _did("saved quantity=88 comment=Counted today length=80"), 1),
    "win_length": ("Change the length to 82 and save.", "", _did("saved quantity=70 comment= length=82"), 1),
    "win_label": ("Add a label that says Blue.", "", _did("label blue"), 1),
    "win_fragile": ("Mark this item as fragile.", "", _did("fragile true"), 1),
    "win_size": ("Set the size to Medium.", "", _did("size medium"), 1),
    "win_letter": ("Send the letter.", "", _did("letter sent"), 1),
    # Held out: never used to tune the interface.
    "held_win_mixed": ("Add a label that says Green, mark the item as fragile, and save a quantity of 64.", "",
                       lambda s, a: sorted(x.lower() for x in s["acts"]) == ["label green", "saved quantity=64 comment= length=80", "fragile true"], 3),
}
