#!/usr/bin/env bash
set -euo pipefail
HERE="$(cd "$(dirname "$0")" && pwd)"
SCRIPT_NAME=scoped-physical-signatures
source "$HERE/../../../scripts/lib.sh"

need_tool bir2cir
need_tool ilemit
need_dotnet_reference_sets
need_stdlib_ref
need_stdlib_rt
OUT="$(mktemp -d "$ROOT/build/scoped-physical-signatures.XXXXXX")"
trap 'rm -rf -- "$OUT"' EXIT
probe="$OUT/probe"
for scope in ScopeLeft ScopeRight; do
    dotnet build "$HERE/producer/ScopePayload.csproj" -c Release -v:q -o "$probe" \
        -p:AssemblyName="$scope" -p:BaseIntermediateOutputPath="$OUT/obj/${scope}/"
done
dotnet build "$HERE/forwarder/Forwarder.csproj" -c Release -v:q -o "$probe" \
    -p:ScopeProbeDirectory="$probe" -p:BaseIntermediateOutputPath="$OUT/obj/forwarder/"
cp "$STDLIB_RT_DLL" "$probe/"
refs="$(refset_join "$FRAMEWORK_COMPILE_REFS" "$STDLIB_REF_DLL" "$probe/ScopeLeft.dll" "$probe/ScopeRight.dll" "$probe/ScopeForwarder.dll")"
runtime="$(refset_join "$STDLIB_RT_DLL" "$probe/ScopeLeft.dll" "$probe/ScopeRight.dll")"
dotnet "$BIR2CIR_DLL" "$OUT/cir" --compile-refs "$refs" "$HERE/methods.bir.json"
emit=(dotnet "$ILEMIT_DLL" "$probe" ScopeProbe --compile-refs "$refs" --runtime-refs "$runtime")
"${emit[@]}" "$OUT/cir/"*.cir.json
dotnet build "$HERE/runner/Runner.csproj" -c Release -v:q -o "$OUT/runner" \
    -p:ScopeProbeDirectory="$probe" -p:BaseIntermediateOutputPath="$OUT/obj/runner/"
dotnet "$OUT/runner/Runner.dll"
bash "$ROOT/tests/run-ilverify.sh" "$OUT/runner/ScopeProbe.dll" "$OUT/runner/Runner.dll"

# The second parameter now refers to the first TypeDef through a forwarder.
# Distinct reference assembly names do not make distinct CLR signatures.
jq '.methods[1].params[0].type.assembly = "ScopeForwarder"' "$HERE/methods.bir.json" > "$OUT/duplicate.bir.json"
if result="$(dotnet "$BIR2CIR_DLL" "$OUT/duplicate" --compile-refs "$refs" "$OUT/duplicate.bir.json" 2>&1)"; then
    die "bir2cir accepted explicitly named methods with the same CLR signature"
fi
grep -qiF 'physical signature' <<<"$result" || die "unexpected duplicate BIR failure: $result"
jq '(.methods[] | select(.name == "Choose" and .params[0].type.assembly == "ScopeRight")
    | .params[0].type.assembly) = "ScopeForwarder"' \
    "$OUT/cir/methods.cir.json" > "$OUT/duplicate.cir.json"
if result="$("${emit[@]}" "$OUT/cir/000-dotkt-roundtrip-attrs.cir.json" "$OUT/duplicate.cir.json" 2>&1)"; then
    die "ilemit accepted a duplicate physical signature"
fi
grep -qF 'duplicate physical method signature' <<<"$result" || die "unexpected duplicate CIR failure: $result"
