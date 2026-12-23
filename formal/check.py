"""Checks the models here with TLC: ``python -I formal/check.py [name ...] [--traces]``.

``<Module>_<what>.cfg`` is one run of ``<Module>.tla``. One that ends in ``_defect`` is EXPECTED to break the one property it
names: it is the code as it was, so the model is known to see that fault. Uses ``java`` when there is one, otherwise a container
that is removed. ``tla2tools.jar`` is fetched once and compared with its SHA-256.
"""

from __future__ import annotations

import hashlib
import os
import re
import shutil
import subprocess
import sys
import tempfile
import urllib.request
from concurrent.futures import ThreadPoolExecutor
from datetime import datetime, timezone
from pathlib import Path

HERE = Path(__file__).resolve().parent
JAR_URL = "https://github.com/tlaplus/tlaplus/releases/download/v1.7.4/tla2tools.jar"
JAR_SHA256 = "936a262061c914694dfd669a543be24573c45d5aa0ff20a8b96b23d01e050e88"
IMAGE = "eclipse-temurin:21-jre"
BROKEN = re.compile(r"^Error: (?:Invariant (\w+) is violated|Action property (\w+) is violated|Temporal properties)", re.M)


def jar() -> Path:
    path = Path(os.environ.get("FORMAL_TLA_CACHE") or Path.home() / ".cache/belay-formal") / "tla2tools.jar"
    if not path.exists():
        path.parent.mkdir(parents=True, exist_ok=True)
        partial = path.with_suffix(".partial")
        urllib.request.urlretrieve(JAR_URL, partial)
        partial.replace(path)
    if hashlib.sha256(path.read_bytes()).hexdigest() != JAR_SHA256:
        raise SystemExit(f"{path} is not the pinned tla2tools.jar; delete it and run again")
    return path


def run(tools: Path, name: str) -> tuple[str, str, str]:
    module = name.split("_")[0]
    arguments = ["tlc2.TLC", "-workers", "2", "-nowarning", "-config", f"{name}.cfg", f"{module}.tla", "-metadir"]
    # Finding "java" is not enough: macOS has one that only says there is none.
    if shutil.which("java") and subprocess.run(["java", "-version"], capture_output=True).returncode == 0:
        with tempfile.TemporaryDirectory() as work:
            made = subprocess.run(["java", "-XX:+UseParallelGC", "-cp", str(tools), *arguments, work], cwd=HERE, capture_output=True, text=True)
    else:
        labels = ["belay.formal=tlc", "belay.disposable=true", "belay.created_at=" + datetime.now(timezone.utc).isoformat()]
        made = subprocess.run(
            ["docker", "run", "--rm", "--network", "none", *(part for label in labels for part in ("--label", label)),
             "-v", f"{tools}:/tla2tools.jar:ro", "-v", f"{HERE}:/models:ro", "-w", "/models",
             IMAGE, "java", "-XX:+UseParallelGC", "-cp", "/tla2tools.jar", *arguments, "/tmp/states"],
            capture_output=True, text=True)  # fmt: skip
    said = made.stdout + made.stderr
    broken = {a or b or "<temporal>" for a, b in BROKEN.findall(said)}
    states = (re.findall(r"([\d,]+) distinct states found", said) or ["?"])[-1]
    if not name.endswith("_defect"):
        good = "Model checking completed. No error has been found." in said and not broken
        return name, f"holds, {states} states" if good else "FAILED", "" if good else said
    named = set(re.findall(r"^(?:INVARIANT|PROPERTY) (\w+)$", (HERE / f"{name}.cfg").read_text(), re.M))
    if broken and broken <= named:
        return name, f"breaks {', '.join(broken)}, as it must", said if "--traces" in sys.argv else ""
    return name, "FAILED: " + ("broke something else" if broken else "did not break, or did not run"), said


def main() -> int:
    picked = [name for name in sys.argv[1:] if not name.startswith("--")]
    names = sorted(path.stem for path in HERE.glob("*.cfg") if not picked or path.stem.startswith(tuple(picked)))
    if not names:
        raise SystemExit("no such model")
    tools, bad = jar(), 0
    with ThreadPoolExecutor(3) as pool:
        for name, verdict, said in pool.map(lambda name: run(tools, name), names):
            bad += verdict.startswith("FAILED")
            print(f"{name}: {verdict}", *([said] if said else []), sep="\n")
    return 1 if bad else 0


if __name__ == "__main__":
    raise SystemExit(main())
