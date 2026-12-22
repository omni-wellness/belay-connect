"""One task, set up: the program on a Windows computer, through one kind of hands, and the agent's tools for it."""

import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "adapter"))
from desktop_tools import DesktopTools  # noqa: E402
from windows import TASKS, WindowsEndpoint  # noqa: E402


class Plain(DesktopTools):
    """A program with nobody's record in it."""

    def __init__(self, endpoint, ask, program="Practice Stock"):
        super().__init__(endpoint.send, run_ref="run-1", purpose=ask, programs={"records": program}, patient=None)

    def request(self, ask):
        return f"{ask}\n\nOn the screen now:\n{self.call('desktop_read', {})}"


def make(arm, task):
    """``arm``: ``own@wpf-new``, ``noca@forms-old`` ..."""
    ask, _, check, _ = TASKS[task]
    endpoint = WindowsEndpoint(*arm.split("@"))
    tools = Plain(endpoint, ask)
    return endpoint, tools, tools.request(ask), check
