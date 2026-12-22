#!/usr/bin/env python3
"""Sign an update manifest with the offline release key. Run on the release computer; the key is never on a build host.

    python -I build/sign_update.py --key release.seed --msi BelayConnect-0.2.0.msi --version 0.2.0 --sequence 2 \
        --url https://.../BelayConnect-0.2.0.msi --publisher <certificate thumbprint> --days 30 > update.json
    python -I build/sign_update.py --new-key release.seed        (prints the public key for release.json)
"""

import argparse
import base64
import hashlib
import json
import os
import re
import secrets
import time
from pathlib import Path

from cryptography.hazmat.primitives.asymmetric.ed25519 import Ed25519PrivateKey


def b64(raw: bytes) -> str:
    return base64.urlsafe_b64encode(raw).decode().rstrip("=")


def main() -> None:
    options = argparse.ArgumentParser()
    options.add_argument("--new-key", type=Path)
    for name in ("key", "msi"):
        options.add_argument("--" + name, type=Path)
    for name in ("version", "url", "publisher", "notes"):
        options.add_argument("--" + name, default="")
    options.add_argument("--sequence", type=int, default=0)
    options.add_argument("--days", type=int, default=30)
    chosen = options.parse_args()
    if chosen.new_key:
        seed = secrets.token_bytes(32)
        with os.fdopen(os.open(chosen.new_key, os.O_CREAT | os.O_EXCL | os.O_WRONLY, 0o600), "wb") as file:
            file.write(seed)
        print(b64(Ed25519PrivateKey.from_private_bytes(seed).public_key().public_bytes_raw()))
        return
    if not (re.fullmatch(r"\d+\.\d+\.\d+", chosen.version) and re.fullmatch(r"[0-9A-Fa-f]{40}", chosen.publisher)
            and chosen.url.startswith("https://") and chosen.sequence > 0 and 0 < chosen.days <= 90):  # fmt: skip
        raise SystemExit("version, publisher, url, sequence and days (90 at most) are needed")
    key, msi = Ed25519PrivateKey.from_private_bytes(chosen.key.read_bytes()), chosen.msi.read_bytes()
    body = {
        "v": 1, "version": chosen.version, "sequence": chosen.sequence, "msi_url": chosen.url,
        "msi_sha256": hashlib.sha256(msi).hexdigest(), "msi_size": len(msi), "publisher_thumbprint": chosen.publisher.upper(),
        "expires_at": int((time.time() + chosen.days * 86400) * 1000), "notes": chosen.notes,
    }  # fmt: skip
    payload = json.dumps(body, sort_keys=True, separators=(",", ":")).encode()
    public = key.public_key().public_bytes_raw()
    print(json.dumps({
        "key_id": "k1-" + hashlib.sha256(public).hexdigest()[:32], "payload": b64(payload),
        "signature": b64(key.sign(b"belay-connect/update/v1\0" + payload)),
    }))  # fmt: skip


if __name__ == "__main__":
    main()
