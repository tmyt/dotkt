#!/usr/bin/env bash
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
out=${1:?test directory required}
kotc=${2:?kotc required}
klib=${3:?stdlib KLIB required}
refs=${4:?compile references required}
runtime=${5:?runtime references required}
framework=${6:?target framework required}
mkdir -p "$out"
for revision in before after; do
    if [[ $revision == before ]]; then
        cp "$here/Source.kt" "$out/Source.kt"
    else
        # Change literals (and their widths), not the surrounding syntax.
        sed -e 's/"first"/"changed overload"/' -e 's/"A /"updated /' \
            -e 's/"inline argument"/"changed argument"/' -e 's/"moved"/"moved body"/' "$here/Source.kt" > "$out/Source.kt"
    fi
    DOTKT_DECLARATION_MODULE=EditTest "$kotc" "$out/Source.kt" -no-stdlib -classpath "$klib" \
        -d "$out/$revision-bir" "-Xdotkt-edit-origins=$out/$revision.json"
done
dotnet run --project "$here/EditOriginsProbe.csproj" -c Release --no-launch-profile \
    --artifacts-path "$out/probe" -p:NuGetAudit=false -- "$out" "$refs" "$runtime" "$framework"
