#!/usr/bin/env bash
set -euo pipefail
HERE="$(cd "$(dirname "$0")" && pwd)"
ROOT="$(cd "$HERE/../../.." && pwd)"
OUT="$ROOT/build/tests-kotlin-callable-scope"

dotnet build "$HERE/a/ProducerA.ktproj" -c Release -o "$OUT/a" -v:q -p:BaseIntermediateOutputPath="$OUT/obj/a/"
dotnet build "$HERE/b/ProducerB.ktproj" -c Release -o "$OUT/b" -v:q -p:BaseIntermediateOutputPath="$OUT/obj/b/"
dotnet build "$HERE/app/Consumer.ktproj" -c Release -o "$OUT/app" -v:q \
    -p:BaseIntermediateOutputPath="$OUT/obj/app/" -p:CallableScopeFixture="$OUT"
dotnet "$OUT/app/Consumer.dll"
