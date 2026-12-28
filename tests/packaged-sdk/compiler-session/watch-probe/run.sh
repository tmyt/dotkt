#!/usr/bin/env bash
set -euo pipefail
here="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
root="$(cd -- "$here/../../../.." && pwd)"
agent="${1:-$root/build/agent-bin/DotKt.UpdateAgent.dll}"
[[ -f "$agent" ]] || { echo "watch probe: agent not found: $agent" >&2; exit 1; }
mkdir -p "$root/build"
work="$(mktemp -d "$root/build/watch-probe.XXXXXXXX")"
dotnet build "$here/WatchProbe.csproj" -c Release -o "$work/probe" \
    "-p:BaseIntermediateOutputPath=$work/obj/" -p:NuGetAudit=false --nologo
dotnet "$work/probe/WatchProbe.dll" "$agent" "$work/apps"
