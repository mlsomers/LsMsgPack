#!/usr/bin/env bash
# A/B harness for the explorers' loading (LsMsgPack.Inspector's InspectorDocument over LsMsgPackDebug and ObjectDebugger): the working tree ("new") against a git ref ("base", default origin/master).
# Usage: explorer/setup.sh <work dir outside the repo> [base ref]
set -euo pipefail
WORK=$(realpath -m "${1:?Usage: explorer/setup.sh <work dir> [base ref]}")
BASE_REF=${2:-origin/master}
SRC=$(cd "$(dirname "$0")" && pwd)
REPO=$(git -C "$SRC" rev-parse --show-toplevel)
git -C "$REPO" cat-file -e "$BASE_REF:LsMsgPack.Inspector" 2>/dev/null || { echo "$BASE_REF has no LsMsgPack.Inspector"; exit 1; }
mkdir -p "$WORK"
rm -rf "$WORK/baseline" && mkdir -p "$WORK/baseline"
PATHS="LsMsgPack.Inspector ObjectDebugger LsMsgPackDebug LsMsgPackCore LsMsgPack.Lz4 LsMsgPack.Analyzers LsMsgPack.Analyzers.CodeFixes CommonAssemblyInfo.cs Packaging.props"
# The analyzers link the member rules of the generator (since the shared Roslyn rules)
if [ -n "$(git -C "$REPO" ls-tree --name-only "$BASE_REF" LsMsgPack.Generator)" ]; then PATHS="$PATHS LsMsgPack.Generator"; fi
git -C "$REPO" archive "$BASE_REF" $PATHS | tar -x -C "$WORK/baseline"
echo "$BASE_REF ($(git -C "$REPO" rev-parse --short "$BASE_REF"))" > "$WORK/baseline/REF"
for v in new base; do
  ROOT=$REPO; [ $v = base ] && ROOT=$WORK/baseline
  rm -rf "$WORK/explorer-$v" && mkdir -p "$WORK/explorer-$v"
  cp "$SRC/ExplorerBench.cs" "$WORK/explorer-$v/"
  # net8.0 rolled forward to the newest runtime, as the explorer and the inspector server run
  cat > "$WORK/explorer-$v/explorer-$v.csproj" <<PROJ
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><RollForward>Major</RollForward><Nullable>disable</Nullable><ImplicitUsings>disable</ImplicitUsings></PropertyGroup>
  <ItemGroup><ProjectReference Include="$ROOT/LsMsgPack.Inspector/LsMsgPack.Inspector.csproj" /></ItemGroup>
</Project>
PROJ
  dotnet build "$WORK/explorer-$v" -c Release -nr:false 2>&1 | grep -E " error |rror\(s\)" | sort -u
done
dotnet "$WORK/explorer-new/bin/Release/net8.0/explorer-new.dll" data "$WORK/explorer-data" "$REPO"
rm -rf "$WORK/explorer-dump-base"
echo "Harness in $WORK, base: $(cat "$WORK/baseline/REF")"
