#!/usr/bin/env bash
# Alternating base/new runs of InspectorDocument.Load (ms per load), each run in a fresh process.
# Usage: explorer/ab.sh <work dir> [seconds per run=8] [repeats=2] [cases="maps20k:1000 inv-indexed:1000 inv-names:1000 maps20k:0 inv-indexed:0"]   (file:display limit, 0 = no limit)
set -euo pipefail
WORK=$(realpath "${1:?Usage: explorer/ab.sh <work dir> [seconds] [repeats] [cases]}")
SECONDS_PER=${2:-8}; REPEATS=${3:-2}
CASES=${4:-"maps20k:1000 inv-indexed:1000 inv-names:1000 maps20k:0 inv-indexed:0"}
for r in $(seq "$REPEATS"); do
  for c in $CASES; do
    for v in base new; do
      printf "%-4s %-12s limit %-5s " $v "${c%%:*}" "${c##*:}"
      dotnet "$WORK/explorer-$v/bin/Release/net8.0/explorer-$v.dll" load "$WORK/explorer-data" "${c%%:*}" "${c##*:}" "$SECONDS_PER" | head -1
    done
  done
done
