"""Pokemon Showdown in Chrome on Windows, by the same tools a clinic's program is used with: a test of general ability."""

from __future__ import annotations

import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "adapter"))
from desktop_tools import DesktopTools  # noqa: E402
from windows import WindowsEndpoint  # noqa: E402


class Player(WindowsEndpoint):
    """One Chrome window. Two of these share a runner, so each speaks on a connection it opens for the moment."""

    def __init__(self, name: str):
        self.name, self.commands, self.ms = name, 0, 0.0

    def ask(self, request):
        self.connect()
        try:
            return super().ask({**request, "web": self.name})
        finally:
            WindowsEndpoint.close(self)

    def open(self, address: str, left: int):
        return self.ask({"op": "web", "name": self.name, "address": address, "left": left})

    def close(self):
        pass


def tools(player: Player, purpose: str) -> DesktopTools:
    return DesktopTools(player.send, run_ref="run-" + player.name, purpose=purpose, programs={"records": "Showdown"}, patient=None)


def controls(view: str) -> list[str]:
    """The buttons of a turn that can be used now: moves first, or who to send out."""
    import re

    part = view.partition("Battle controls")[2].partition("<Chat log>")[0]
    names = [name for name, off in re.findall(r"<([^<>]+)>( \([^)]*\))?", part) if not off]
    if any(name.startswith("Skip") for name in names):
        return []  # The last turn is still being shown.
    names = [name for name in names if name not in ("Cancel", "Timer") and names.count(name) == 1]
    return [name for name in names if re.search(r" \d+/\d+$", name)] or names


def told(view: str) -> str:
    """The battle without the page around it: both sides, the controls, and the log of the last turns."""
    battle, _, log = view.partition("Active Pok")[2].partition("<Chat log>")
    turns = log.partition("← ")[0].split("Turn ")
    return "Active Pok" + battle + "Log:" + "Turn ".join(["", *turns[-2:]])
