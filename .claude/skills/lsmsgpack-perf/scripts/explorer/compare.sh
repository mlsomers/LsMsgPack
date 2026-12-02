#!/usr/bin/env bash
# Rebuilds explorer-new and compares what InspectorDocument gives (LoadResult as JSON, searches, assessments) on a corpus in several settings with the base.
# Equal except for the source paths in stack traces of error values (the repository builds with deterministic /_/ paths, the base copy does not).
# Usage: explorer/compare.sh <work dir>   (run in a scope of 8 GB: the unlimited results of the invoices are large)
set -euo pipefail
WORK=$(realpath "${1:?Usage: explorer/compare.sh <work dir>}")
dotnet build "$WORK/explorer-new" -c Release -nr:false 2>&1 | grep -E " error |rror\(s\)" | sort -u
[ -d "$WORK/explorer-dump-base" ] || dotnet "$WORK/explorer-base/bin/Release/net8.0/explorer-base.dll" dump "$WORK/explorer-data" "$WORK/explorer-dump-base"
rm -rf "$WORK/explorer-dump-new"
dotnet "$WORK/explorer-new/bin/Release/net8.0/explorer-new.dll" dump "$WORK/explorer-data" "$WORK/explorer-dump-new"
same=0; paths=0; different=0
for f in "$WORK"/explorer-dump-base/*.json; do
  b=$(basename "$f")
  if cmp -s "$f" "$WORK/explorer-dump-new/$b"; then same=$((same+1)); continue; fi
  x=$(sed -E 's# in [^:"]*\.cs:line [0-9]+##g' "$f" | md5sum); y=$(sed -E 's# in [^:"]*\.cs:line [0-9]+##g' "$WORK/explorer-dump-new/$b" | md5sum)
  if [ "$x" = "$y" ]; then paths=$((paths+1)); else different=$((different+1)); echo "DIFFERENT: $b"; fi
done
echo "Against $(cat "$WORK/baseline/REF"): $same identical, $paths only in stack trace paths, $different different"
[ $different -eq 0 ]
