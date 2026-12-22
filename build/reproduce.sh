#!/usr/bin/env bash
# Publishes the same source twice, from two different directories, and compares every file.
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"; dotnet="${1:-dotnet}"; work="$(mktemp -d)"; trap 'rm -rf "$work"' EXIT
for copy in one "two/deeper"; do
  mkdir -p "$work/$copy"
  tar -C "$root" --exclude bin --exclude obj --exclude artifacts --exclude .git -cf - . | tar -C "$work/$copy" -xf -
  python3 "$work/$copy/build/stage.py" --dotnet "$dotnet" --out "$work/$copy/artifacts/stage"
done
diff "$work/one/artifacts/SHA256SUMS" "$work/two/deeper/artifacts/SHA256SUMS" && echo "identical"
