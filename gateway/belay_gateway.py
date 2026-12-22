#!/usr/bin/env python3
"""Belay Connect tunnel gateway: keeps WireGuard's peers equal to the computers Belay says are active.

Standard library only. Reads ``GET <api>/gateway/peers`` every few seconds and applies the difference with ``wg``. Each
peer may use exactly one address, so a computer can speak only as itself, and ``nftables`` (gateway/nftables.conf)
drops everything a computer starts, towards another computer or towards the clinic cloud network.

If the list cannot be read for ``MAX_AGE`` every peer is removed: a gateway that has lost touch with Belay must not
keep a revoked computer connected.
"""

from __future__ import annotations

import base64
import ipaddress
import json
import os
import signal
import subprocess
import sys
import time
import urllib.error
import urllib.request

INTERVAL = 3.0
MAX_AGE = 120.0
MAX_ANSWER = 16 * 1024 * 1024


class _NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *_args, **_kwargs):
        return None


def wanted(answer: bytes, pool: ipaddress.IPv4Network, reserved: ipaddress.IPv4Address) -> dict[str, str]:
    """The peer list as ``{public key: address}``. Anything odd refuses the whole list rather than part of it."""
    peers: dict[str, str] = {}
    for item in json.loads(answer)["peers"]:
        key, address = item["public_key"], ipaddress.IPv4Address(item["address"])
        raw = base64.b64decode(key, validate=True)
        if len(raw) != 32 or base64.b64encode(raw).decode() != key:
            raise ValueError("key")
        if address not in pool or address == reserved or key in peers or f"{address}/32" in peers.values():
            raise ValueError("address")
        peers[key] = f"{address}/32"
    return peers


def current(dump: str) -> dict[str, str]:
    """``wg show <interface> allowed-ips``: one peer per line, its key and its addresses."""
    found = {}
    for line in dump.splitlines():
        key, _, addresses = line.partition("\t")
        found[key] = addresses.strip()
    return found


def changes(have: dict[str, str], want: dict[str, str]) -> list[list[str]]:
    """Arguments for one ``wg set``. Removals come first, so an address is free before another key is given it."""
    removed = [["peer", key, "remove"] for key in have if key not in want]
    added = [["peer", key, "allowed-ips", address] for key, address in want.items() if have.get(key) != address]
    return removed + added


def _wg(*arguments: str) -> str:
    return subprocess.run(["wg", *arguments], check=True, capture_output=True, text=True, timeout=20).stdout


def _apply(interface: str, want: dict[str, str]) -> int:
    steps = changes(current(_wg("show", interface, "allowed-ips")), want)
    for start in range(0, len(steps), 200):
        _wg("set", interface, *[word for step in steps[start : start + 200] for word in step])
    return len(steps)


def main() -> int:
    api, interface = os.environ["BELAY_API"].rstrip("/"), os.environ.get("BELAY_INTERFACE", "belay0")
    if not api.startswith("https://"):
        sys.exit("BELAY_API must be https")
    with open(os.environ["BELAY_TOKEN_FILE"], encoding="ascii") as file:
        token = file.read().strip()
    pool = ipaddress.IPv4Network(os.environ["BELAY_POOL"])
    reserved = ipaddress.IPv4Address(os.environ["BELAY_GATEWAY_ADDRESS"])
    opener = urllib.request.build_opener(_NoRedirect)
    stopping = False

    def stop(*_: object) -> None:
        nonlocal stopping
        stopping = True

    signal.signal(signal.SIGTERM, stop)
    good, cleared = time.monotonic(), False
    while not stopping:
        try:
            request = urllib.request.Request(api + "/gateway/peers", headers={"Authorization": "Bearer " + token})
            with opener.open(request, timeout=10) as response:
                want = wanted(response.read(MAX_ANSWER), pool, reserved)
            count = _apply(interface, want)
            good, cleared = time.monotonic(), False
            if count:
                print(f"peers={len(want)} changed={count}", flush=True)
        except (OSError, ValueError, KeyError, TypeError, subprocess.SubprocessError) as error:
            print(f"peer list not applied: {type(error).__name__}", file=sys.stderr, flush=True)
            if not cleared and time.monotonic() - good > MAX_AGE:
                try:
                    _apply(interface, {})
                    cleared = True
                    print("no peer list for too long: every computer disconnected", file=sys.stderr, flush=True)
                except (OSError, subprocess.SubprocessError):
                    pass
        time.sleep(INTERVAL)
    return 0


if __name__ == "__main__":
    sys.exit(main())
