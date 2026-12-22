"""The endpoint against NOCA's real controller on a disposable desktop: python real.py https://localhost:PORT [BENCH_DLL]"""

import statistics
import sys

from endpoint import DLL, Endpoint

url, dll = sys.argv[1], sys.argv[2] if len(sys.argv) > 2 else DLL
CHECK = {"patient_ref": "patient-1", "identifiers": [{"kind": "mrn", "expected": "SYN-000123"}, {"kind": "dob", "expected": "1960-01-02"}]}
e = Endpoint(real=(url, "obs", "act"), dll=dll)


def send(command):
    before = e.ms
    got = e.send(command)
    return got, e.ms - before


print("lease", send({"kind": "lease.acquire", "lease": {"purpose": "t", "run_ref": "r", "scopes": ["desktop.observe", "desktop.act"], "ttl_seconds": 600, "patient_ref": "patient-1"}})[0]["code"])
window = send({"kind": "observe.windows"})[0]["windows"][0]["window_id"]


def field(value, name="Systolic", within="Vitals today"):
    control = {"role": "text", "name": name, "within": within}
    return {"kind": "act", "act": {"app_id": "records", "window_id": window, "control": control, "action": "set_text", "text": value,
                                   "patient": CHECK, "readback": {"control": control, "expect": "value_equals", "value": value}}}


reads, acts = [], []
for i in range(6):
    got, ms = send({"kind": "observe.window", "observe": {"app_id": "records", "window_id": window, "max_nodes": 500}})
    reads.append(ms)
print("read", got["outcome"], got["code"], "nodes", len(got.get("nodes") or []), "truncated", got.get("truncated"), "chars", len(str(got.get("nodes"))),
      f"median {statistics.median(reads):.0f} ms range {min(reads):.0f}-{max(reads):.0f}")
for i in range(6):
    got, ms = send(field(str(130 + i)))
    acts.append(ms)
    if got["outcome"] != "verified":
        break
print("act", got["outcome"], got["code"], f"median {statistics.median(acts):.0f} ms range {min(acts):.0f}-{max(acts):.0f}", "n", len(acts))
wrong = field("999")
wrong["act"]["patient"] = {**CHECK, "identifiers": [{"kind": "mrn", "expected": "SYN-9"}, {"kind": "dob", "expected": "1960-01-02"}]}
print("wrong patient:", send(wrong)[0]["code"], "| no group:", send({**field("1"), "act": {k: v for k, v in field("1")["act"].items() if k != "control"} | {"control": {"role": "text", "name": "Systolic"}}})[0]["code"],
      "| password:", send(field("x", "Password", "Visit note"))[0]["code"])
e.close()
