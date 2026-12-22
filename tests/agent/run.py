"""The two interfaces under test, and how one task is set up with either."""

import os
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "adapter"))
from desktop_tools import DesktopTools  # noqa: E402
from endpoint import DLL, Endpoint  # noqa: E402
from tasks import PATIENT, TASKS  # noqa: E402
from windows import TASKS as WINDOWS, WindowsEndpoint  # noqa: E402
from wire_tools import WireTools  # noqa: E402

#: The endpoint as it was, for the "before" arm: BELAY_BENCH_BEFORE names its built BelayConnect.Bench.dll.
BEFORE = os.environ.get("BELAY_BENCH_BEFORE")
ARMS = ("before", "after", "after_preread")


class After(DesktopTools):
    def __init__(self, endpoint, ask, arm):
        super().__init__(
            endpoint.send, run_ref="run-1", purpose=ask, programs={"records": "Synthetic Records"},
            patient={"ref": PATIENT["ref"], "name": PATIENT["name"], "identifiers": {"mrn": PATIENT["mrn"], "dob": PATIENT["dob"]}})
        self._ask, self._pre = ask, arm == "after_preread"

    def request(self, ask):
        text = f"{ask}\n\nPatient for this request: {PATIENT['name']}."
        return text + f"\n\nOn the screen now:\n{self.call('desktop_read', {})}" if self._pre else text


class Plain(DesktopTools):
    """A program with nobody's record in it."""

    def __init__(self, endpoint, ask, program="Practice Stock"):
        super().__init__(endpoint.send, run_ref="run-1", purpose=ask, programs={"records": program}, patient=None)

    def request(self, ask):
        return f"{ask}\n\nOn the screen now:\n{self.call('desktop_read', {})}"


def make(arm, task):
    ask, scenario, check, _ = {**TASKS, **WINDOWS}[task]
    if "@" in arm:
        endpoint = WindowsEndpoint(*arm.split("@"))
        tools = Plain(endpoint, ask)
        return endpoint, tools, tools.request(ask), check
    if arm == "before":
        endpoint = Endpoint(scenario, dll=BEFORE or DLL)
        tools = WireTools(endpoint, PATIENT)
    else:
        endpoint = Endpoint(scenario)
        tools = After(endpoint, ask, arm)
    return endpoint, tools, tools.request(ask), check
