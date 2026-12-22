#!/usr/bin/env bash
# NOCA's real controller, from its source, on a disposable Linux desktop, with this tree's endpoint in front of it.
#   tests/agent/real/run.sh /path/to/NOCA [rows]
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"; noca="$1"; rows="${2:-40}"; run="belay-noca-$$-$RANDOM"
work="$(mktemp -d)"
clean() { docker rm -fv "$run" >/dev/null 2>&1 || true; docker image rm -f "$run" >/dev/null 2>&1 || true; rm -rf "$work"; }
trap clean EXIT INT TERM
cp "$here"/{Dockerfile,app.py,start.sh} "$work/"; mkdir "$work/controllers"
cp -R "$noca/controllers/." "$work/controllers/"; rm -rf "$work"/controllers/{terminal_controller,browser_controller}
docker build -q --label com.omni.disposable=true --label "com.omni.owner=$run" -t "$run" "$work" >/dev/null
docker run -d --name "$run" --label com.omni.disposable=true --label "com.omni.owner=$run" -e ROWS="$rows" -p 127.0.0.1::8000 "$run" >/dev/null
port="$(docker port "$run" 8000 | sed 's/.*://')"
for _ in $(seq 40); do curl -sk -o /dev/null -H "Authorization: Bearer obs" "https://127.0.0.1:$port/health/ready" --fail && break; sleep 1; done
cd "$here/.." && python3 real.py "https://localhost:$port"
