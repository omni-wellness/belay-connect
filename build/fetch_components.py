#!/usr/bin/env python3
"""Fetch WireGuardNT and NOCA's controller exactly as pinned in src/BelayConnect.Windows/components.json.

Each archive must have the pinned SHA-256. NOCA's is our fork's build, so GitHub's signed attestation must also say that the
fork's build workflow made it from the pinned commit, on GitHub's own machine.
Only one file is taken from NOCA's archive: its terminal and browser controllers are never unpacked.

    python -I build/fetch_components.py [destination]        (needs the GitHub CLI, signed in)
"""

import hashlib
import io
import json
import subprocess
import sys
import tempfile
import urllib.request
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
PINNED = json.loads((ROOT / "src/BelayConnect.Windows/components.json").read_text())


def fetch(url: str) -> bytes:
    if not url.startswith("https://"):
        sys.exit("not https: " + url)
    with urllib.request.urlopen(url, timeout=120) as response:
        return response.read()


def checked(raw: bytes, sha256: str, what: str) -> bytes:
    found = hashlib.sha256(raw).hexdigest()
    if found != sha256:
        sys.exit(f"{what}: expected {sha256}, found {found}")
    return raw


def verify_noca(archive: bytes, pinned: dict) -> None:
    with tempfile.TemporaryDirectory() as folder:
        file = Path(folder) / "noca.zip"
        file.write_bytes(archive)
        said = subprocess.run(
            ["gh", "attestation", "verify", str(file), "--repo", pinned["repository"], "--source-digest", pinned["source_commit"],
             "--signer-workflow", pinned["repository"] + "/" + pinned["workflow"], "--deny-self-hosted-runners"],
            capture_output=True, text=True,
        )  # fmt: skip
    if said.returncode:
        sys.exit("noca: GitHub's attestation does not match this archive\n" + said.stderr.strip())


def main() -> None:
    destination = Path(sys.argv[1] if len(sys.argv) > 1 else ROOT / "vendor")
    for name, pinned in PINNED.items():
        archive = checked(fetch(pinned["url"]), pinned["archive_sha256"], name)
        if name == "noca":
            verify_noca(archive, pinned)
        folder = destination / name
        folder.mkdir(parents=True, exist_ok=True)
        with zipfile.ZipFile(io.BytesIO(archive)) as files:
            (folder / Path(pinned["member"]).name).write_bytes(checked(files.read(pinned["member"]), pinned["sha256"], name))
            (folder / "LICENSE.txt").write_bytes(files.read(pinned["license_member"]))
            if name == "noca":
                (folder / "THIRD-PARTY.txt").write_bytes(files.read("THIRD-PARTY.txt"))
                (folder / "NOTICE.txt").write_bytes(files.read("NOTICE"))
        print(f"{name} {pinned['version']} ok")


if __name__ == "__main__":
    main()
