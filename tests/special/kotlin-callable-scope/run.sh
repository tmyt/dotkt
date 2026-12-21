#!/usr/bin/env bash
set -euo pipefail
HERE="$(cd "$(dirname "$0")" && pwd)"
ROOT="$(cd "$HERE/../../.." && pwd)"
OUT="$ROOT/build/tests-kotlin-callable-scope"

dotnet build -p:DotKtBirFormat=json -p:DotKtCirFormat=json "$HERE/a/ProducerA.ktproj" -c Release -o "$OUT/a" -v:q -p:BaseIntermediateOutputPath="$OUT/obj/a/"
dotnet build -p:DotKtBirFormat=json -p:DotKtCirFormat=json "$HERE/b/ProducerB.ktproj" -c Release -o "$OUT/b" -v:q -p:BaseIntermediateOutputPath="$OUT/obj/b/"
jq -es 'map([.methods[] | select(.generated == true)]) | (.[0]|length) == 1 and (.[1]|length) == 1
    and .[0][0].name == .[1][0].name and .[0][0].declarationId != .[1][0].declarationId' \
    "$OUT/obj/a/Release/net10.0/bir/Lifted.bir.json" "$OUT/obj/b/Release/net10.0/bir/Lifted.bir.json" > /dev/null
dotnet build -p:DotKtBirFormat=json -p:DotKtCirFormat=json "$HERE/app/Consumer.ktproj" -c Release -o "$OUT/app" -v:q \
    -p:BaseIntermediateOutputPath="$OUT/obj/app/" -p:CallableScopeFixture="$OUT"
jq -es 'any(.[] | .. | objects | .memberRef?;
    .name == "dotktCreateFunctionView" and .assembly == "DotKt.Stdlib"
    and .declaringType.name == "DotKt.Runtime.CompilerServices.KotlinFunctionSource")' \
    "$OUT/obj/app/Release/net10.0/cir/"*.cir.json >/dev/null
# MapsKt exists both in ProducerA and the stdlib. The imported call and
# the regular map operators must keep their separate selected declarations.
jq -e 'any(.. | objects; .k? == "callStatic" and .method? == "iterator"
    and .target.ownerType.kotlinAssembly == "ProducerA" and (.target.declarationId | type) == "string")' \
    "$OUT/obj/app/Release/net10.0/bir/SelectedMapIterator.bir.json" >/dev/null
jq -es '[.[] | .. | objects | .memberRef? | select(.declaringType.name? == "kotlin.collections.MapsKt")
    | [.assembly, .name]] | sort == [
        ["DotKt.Stdlib", "iterator"], ["DotKt.Stdlib", "mutableIterator"],
        ["DotKt.Stdlib", "mutableIterator"], ["ProducerA", "iterator"]]' \
    "$OUT/obj/app/Release/net10.0/cir/SelectedMapIterator.cir.json" \
    "$OUT/obj/app/Release/net10.0/cir/OrdinaryMapIterator.cir.json" >/dev/null
# A DLL's same-named iterator is not a stdlib value protocol. Genuine
# mutable iterators still bind both directions to the runtime slots.
jq -e '
    def refs($methods): [
        .methods[] | select(.name as $method | $methods | index($method))
        | .. | objects | .memberRef?
        | select(.name? == "next" or .name? == "previous"
            or .name? == "dotktNextValue" or .name? == "dotktPreviousValue")
        | [.assembly, .name]
    ] | sort;
    refs(["readAlias", "readInherited"]) == [["ProducerA", "next"], ["ProducerA", "next"]]
    and refs(["readNext"]) == [["DotKt.Stdlib", "next"]]
    and (refs(["readMutable", "readPrevious"]) | map(select(.[1] | startswith("dotkt"))))
        == [["DotKt.Stdlib", "dotktNextValue"], ["DotKt.Stdlib", "dotktPreviousValue"]]
' "$OUT/obj/app/Release/net10.0/cir/SelectedIteratorValues.cir.json" >/dev/null
dotnet "$OUT/app/Consumer.dll"
bash "$ROOT/tests/run-ilverify.sh" "$OUT/a/ProducerA.dll" "$OUT/app/Consumer.dll"
