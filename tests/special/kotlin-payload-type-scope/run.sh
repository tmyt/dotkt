#!/usr/bin/env bash
set -euo pipefail
HERE="$(cd "$(dirname "$0")" && pwd)"
ROOT="$(cd "$HERE/../../.." && pwd)"
OUT="$ROOT/build/tests-kotlin-payload-type-scope"

for codec in json msgpack; do
    build=(-c Release -v:q "-p:DotKtBirFormat=$codec" "-p:DotKtCirFormat=$codec")
    producer="$OUT/$codec/producer"
    consumer="$OUT/$codec/consumer"
    dotnet build "$HERE/producer/PayloadProducer.ktproj" "${build[@]}" -o "$producer" \
        "-p:BaseIntermediateOutputPath=$OUT/$codec/obj/producer/" "$@"
    dotnet build "$HERE/consumer/PayloadConsumer.ktproj" "${build[@]}" -o "$consumer" \
        "-p:BaseIntermediateOutputPath=$OUT/$codec/obj/consumer/" "-p:PayloadScopeFixture=$producer" "$@"
    dotnet "$consumer/PayloadConsumer.dll"
done
