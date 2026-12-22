#!/usr/bin/env python3
"""Publish both programs and lay out exactly what the installer will hold, then list it (``SHA256SUMS``, ``bom.json``).

    python build/stage.py --out artifacts/stage [--dotnet dotnet]

The same source and SDK give the same files: ``build/reproduce.sh`` publishes twice, from two directories, and compares.
"""

import argparse
import hashlib
import json
import os
import shutil
import subprocess
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
PROJECTS = ("BelayConnect.Service", "BelayConnect.Desktop")


def sha256(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


def bom(stage: Path) -> dict:
    """CycloneDX: every package either program was restored with, by its lock file's hash, and the two native parts."""
    parts: dict[str, dict] = {}
    for project in PROJECTS:
        lock = json.loads((ROOT / "src" / project / "packages.lock.json").read_text())
        for packages in lock["dependencies"].values():
            for name, entry in packages.items():
                if entry["type"] != "Project":
                    parts[f"{name}@{entry['resolved']}"] = {
                        "type": "library", "name": name, "version": entry["resolved"],
                        "purl": f"pkg:nuget/{name}@{entry['resolved']}",
                        "properties": [{"name": "nuget:contentHash", "value": entry.get("contentHash", "")}],
                    }  # fmt: skip
    pinned = json.loads((ROOT / "src/BelayConnect.Windows/components.json").read_text())
    for name, entry in pinned.items():
        parts[name] = {
            "type": "application", "name": name, "version": entry["version"],
            "hashes": [{"alg": "SHA-256", "content": entry["sha256"]}],
            "externalReferences": [{"type": "distribution", "url": entry["url"]}],
        }  # fmt: skip
    return {
        "bomFormat": "CycloneDX", "specVersion": "1.6", "version": 1,
        "metadata": {"component": {"type": "application", "name": "Belay Connect", "version": version()}},
        "components": [parts[key] for key in sorted(parts)],
    }  # fmt: skip


def version() -> str:
    text = (ROOT / "Directory.Build.props").read_text()
    return text.split("<Version>")[1].split("</Version>")[0]


def main() -> None:
    options = argparse.ArgumentParser()
    options.add_argument("--out", type=Path, default=ROOT / "artifacts/stage")
    options.add_argument("--vendor", type=Path, default=ROOT / "vendor")
    options.add_argument("--dotnet", default="dotnet")
    chosen = options.parse_args()
    stage = chosen.out.resolve()
    shutil.rmtree(stage, ignore_errors=True)
    stage.mkdir(parents=True)
    for project in PROJECTS:
        subprocess.run(
            [chosen.dotnet, "publish", ROOT / "src" / project, "-c", "Release", "-o", stage, "--nologo", "-v", "q"],
            check=True, env={**os.environ, "BELAY_RELEASE": "1"},
        )  # fmt: skip
    pinned = json.loads((ROOT / "src/BelayConnect.Windows/components.json").read_text())
    for name, target in (("wireguard", "wireguard.dll"), ("noca", "noca/computer_controller.exe")):
        source = chosen.vendor / name / Path(target).name
        if sha256(source) != pinned[name]["sha256"]:
            raise SystemExit(f"{name}: not the pinned file; run build/fetch_components.py")
        (stage / target).parent.mkdir(exist_ok=True)
        shutil.copyfile(source, stage / target)
        for notice in ("LICENSE.txt", "NOTICE.txt", "THIRD-PARTY.txt"):
            if (chosen.vendor / name / notice).exists():
                (stage / "licenses" / name).mkdir(parents=True, exist_ok=True)
                shutil.copyfile(chosen.vendor / name / notice, stage / "licenses" / name / notice)
    for notice in ("LICENSE.md", "NOTICE", "THIRD-PARTY-NOTICES.md"):
        shutil.copyfile(ROOT / notice, stage / "licenses" / notice)
    # Whatever else a controller package holds, no shell or browser controller is ever shipped.
    unexpected = [path for path in stage.rglob("*") if "terminal_controller" in path.name or "browser_controller" in path.name]
    if unexpected:
        raise SystemExit(f"must not ship: {unexpected}")
    (stage / "licenses/bom.json").write_text(json.dumps(bom(stage), indent=1) + "\n")
    files = sorted(path for path in stage.rglob("*") if path.is_file())
    (stage.parent / "SHA256SUMS").write_text("".join(f"{sha256(p)}  {p.relative_to(stage).as_posix()}\n" for p in files))
    print(f"{len(files)} files, {sum(p.stat().st_size for p in files) / 1e6:.0f} MB, version {version()}")


if __name__ == "__main__":
    main()
