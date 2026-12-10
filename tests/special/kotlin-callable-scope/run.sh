#!/usr/bin/env bash
set -euo pipefail
HERE="$(cd "$(dirname "$0")" && pwd)"
ROOT="$(cd "$HERE/../../.." && pwd)"
OUT="$ROOT/build/tests-kotlin-callable-scope"

dotnet build "$HERE/a/ProducerA.ktproj" -c Release -o "$OUT/a" -v:q -p:BaseIntermediateOutputPath="$OUT/obj/a/"
dotnet build "$HERE/b/ProducerB.ktproj" -c Release -o "$OUT/b" -v:q -p:BaseIntermediateOutputPath="$OUT/obj/b/"
jq -es 'map([.methods[] | select(.generated == true)]) | (.[0]|length) == 1 and (.[1]|length) == 1
    and .[0][0].name == .[1][0].name and .[0][0].declarationId != .[1][0].declarationId' \
    "$OUT/obj/a/Release/net10.0/bir/Lifted.bir.json" "$OUT/obj/b/Release/net10.0/bir/Lifted.bir.json" > /dev/null
dotnet build "$HERE/app/Consumer.ktproj" -c Release -o "$OUT/app" -v:q \
    -p:BaseIntermediateOutputPath="$OUT/obj/app/" -p:CallableScopeFixture="$OUT"
jq -es 'any(.[] | .. | objects | .memberRef?;
    .name == "dotktCreateFunctionView" and .assembly == "DotKt.Stdlib"
    and .declaringType.name == "DotKt.Runtime.CompilerServices.KotlinFunctionSource")' \
    "$OUT/obj/app/Release/net10.0/cir/"*.cir.json >/dev/null
dotnet "$OUT/app/Consumer.dll"
