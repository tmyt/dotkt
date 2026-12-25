#!/usr/bin/env bash
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
SCRIPT_NAME=target-universe
source "$ROOT/scripts/lib.sh"

OUT="$ROOT/build/tests-target-universe"
rm -rf "$OUT"
mkdir -p "$OUT"

need_tool ilemit
need_tool bir2cir
need_dotnet_reference_sets
need_fe_klib
need_stdlib_ref
need_stdlib_rt

bash "$ROOT/tests/special/kotlin-callable-scope/run.sh"
bash "$ROOT/tests/special/kotlin-payload-type-scope/run.sh"

cli_fixture="$ROOT/tests/ir/selftest/accept-lowered-suspension.cir.json"
if cli_out="$(dotnet "$ILEMIT_DLL" "$OUT/cli-missing" MissingCompileRefs --runtime-refs "" "$cli_fixture" 2>&1)"; then
    die "ilemit accepted an invocation with no --compile-refs"
fi
grep -qF -- '--compile-refs is required' <<<"$cli_out" \
    || die "missing --compile-refs did not produce the calibrated diagnostic"
if cli_out="$(dotnet "$ILEMIT_DLL" "$OUT/cli-empty" EmptyCompileRefs --compile-refs "" --runtime-refs "" "$cli_fixture" 2>&1)"; then
    die "ilemit accepted an empty --compile-refs set"
fi
grep -qF 'the compile reference set is empty' <<<"$cli_out" \
    || die "empty --compile-refs did not fail at target-universe validation"

dotnet build "$ROOT/tests/target-universe/TargetUniverseProbe.ktproj" \
    -c Release -v:minimal --nologo -p:Deterministic=true \
    -p:BaseIntermediateOutputPath="$OUT/obj/" \
    -p:BaseOutputPath="$OUT/bin/" >/dev/null

# Configuration validation must fail before invoking the compiler, even on an incremental build.
if invalid_out="$(dotnet msbuild "$ROOT/tests/target-universe/TargetUniverseProbe.ktproj" \
    -t:DotKtComputeCompileOptions -p:Configuration=Release -p:DotKtBirFormat=invalid \
    -p:BaseIntermediateOutputPath="$OUT/obj/" -p:BaseOutputPath="$OUT/bin/" 2>&1)"; then
    die "SDK accepted an unknown BIR format"
fi
grep -qF 'DotKtBirFormat must be json or msgpack.' <<<"$invalid_out" \
    || die "invalid BIR format did not produce its configuration diagnostic"

probe_dir="$OUT/bin/Release/net10.0"
raw="$OUT/TargetUniverseProbe.raw.dll"
cp "$probe_dir/TargetUniverseProbe.dll" "$raw"

actual="$(dotnet "$probe_dir/TargetUniverseProbe.dll")"
[[ "$actual" == "target-universe" ]] || die "raw emitted probe returned '$actual'"

# Reuse the Kotlin DLL above; only the tiny C# driver needs to be compiled for publish.
dotnet publish "$ROOT/tests/ilverify/trimmed-control-flow/TrimmedFlow.csproj" -c Release \
    --use-current-runtime --self-contained true -p:ProbeDirectory="$probe_dir" -o "$OUT/trimmed"
"$OUT/trimmed/TrimmedFlow"

# Reuse this real Kotlin compilation for the alternate codec and mixed-input probe.
# Both emitters receive the same physical graph, assembly identity and target universe.
python3 - "$OUT/obj/Release/net10.0" <<'PY'
from pathlib import Path
import sys, zlib
for kind in ("bir", "cir"):
    path = Path(sys.argv[1]) / kind / f"TargetUniverseProbe.{kind}.msgpack"
    data = path.read_bytes()
    header = f"DOTKT\0{kind.upper()}\0MSGPACK+DEFLATE\0".encode("ascii")
    if not data.startswith(header):
        raise SystemExit(f"{path}: missing DEFLATE frame")
    size = int.from_bytes(data[len(header):len(header)+4], "big")
    stream = zlib.decompressobj(-zlib.MAX_WBITS)
    payload = stream.decompress(data[len(header)+4:])
    if not stream.eof or stream.unused_data or len(payload) != size:
        raise SystemExit(f"{path}: incomplete or inconsistent raw DEFLATE payload")
PY
dotnet "$BIR2CIR_DLL" "$OUT/json-cir" --cir-format=json --configuration Release \
    --compile-refs "$(refset_join "$FRAMEWORK_COMPILE_REFS" "$STDLIB_REF_DLL" "$STDLIB_RT_DLL")" \
    "$OUT"/obj/Release/net10.0/bir/*.bir.msgpack
for format in json msgpack; do
    if [[ "$format" == json ]]; then inputs=("$OUT"/json-cir/*.cir.json)
    else inputs=("$OUT"/obj/Release/net10.0/cir/*.cir.msgpack); fi
    dotnet "$ILEMIT_DLL" "$OUT/codec-$format" CodecProbe \
        --compile-refs "$(refset_join "$FRAMEWORK_COMPILE_REFS" "$STDLIB_RT_DLL")" \
        --runtime-refs "$STDLIB_RT_DLL" --target-framework-moniker "$DOTKT_TARGET_FRAMEWORK_MONIKER" \
        --assembly-options "$OUT/obj/Release/net10.0/dotkt-resolved-emit-options.json" \
        "${inputs[@]}"
    cp "$STDLIB_RT_DLL" "$OUT/codec-$format/"
    write_runtimeconfig "$OUT/codec-$format" CodecProbe
    [[ "$(dotnet "$OUT/codec-$format/CodecProbe.dll")" == target-universe ]] || die "CIR $format runtime differs"
done
cmp "$OUT/codec-json/CodecProbe.dll" "$OUT/codec-msgpack/CodecProbe.dll" \
    || die "CIR codecs changed deterministic CIL/metadata"
echo "CIR JSON/MessagePack: identical deterministic assembly and runtime result"

# Changing transport invalidates only lowering/emission, including when switching back.
bir_stamp="$(stat -c '%y' "$OUT/obj/Release/net10.0/bir/.stamp")"
for format in json MsgPack; do
    dotnet build "$ROOT/tests/target-universe/TargetUniverseProbe.ktproj" \
        -c Release --no-restore -v:q --nologo -p:Deterministic=true -p:DotKtCirFormat="$format" \
        -p:BaseIntermediateOutputPath="$OUT/obj/" -p:BaseOutputPath="$OUT/bin/" >/dev/null
    [[ -f "$OUT/obj/Release/net10.0/cir/.stamp.${format,,}.Release" ]] || die "CIR format stamp was not refreshed"
    [[ "$(stat -c '%y' "$OUT/obj/Release/net10.0/bir/.stamp")" == "$bir_stamp" ]] || die "CIR codec change recompiled Kotlin"
    [[ "$(dotnet "$probe_dir/TargetUniverseProbe.dll")" == target-universe ]] || die "SDK CIR $format runtime differs"
done

# BIR transport is a frontend output choice. Switching it recompiles Kotlin,
# replaces the old format cohort and retains identical deterministic output.
for format in json MsgPack; do
    prior_bir_stamp="$(stat -c '%y' "$OUT/obj/Release/net10.0/bir/.stamp")"
    dotnet build "$ROOT/tests/target-universe/TargetUniverseProbe.ktproj" \
        -c Release --no-restore -v:q --nologo -p:Deterministic=true -p:DotKtBirFormat="$format" -p:DotKtCirFormat="$format" \
        -p:BaseIntermediateOutputPath="$OUT/obj/" -p:BaseOutputPath="$OUT/bin/" >/dev/null
    [[ "$(stat -c '%y' "$OUT/obj/Release/net10.0/bir/.stamp")" != "$prior_bir_stamp" ]] || die "BIR codec change did not recompile Kotlin"
    [[ -f "$OUT/obj/Release/net10.0/bir/TargetUniverseProbe.bir.${format,,}" ]] || die "SDK did not select the BIR writer"
    if [[ "${format,,}" == msgpack ]]; then old_format=json; else old_format=msgpack; fi
    [[ -z "$(find "$OUT/obj/Release/net10.0/bir" -maxdepth 1 -name "*.bir.$old_format" -print -quit)" ]] || die "Stale BIR format survived recompilation"
    [[ "$(dotnet "$probe_dir/TargetUniverseProbe.dll")" == target-universe ]] || die "SDK BIR $format runtime differs"
    cmp "$raw" "$probe_dir/TargetUniverseProbe.dll" || die "BIR codecs changed deterministic CIL/metadata"
    if [[ "${format,,}" == json ]]; then
        cp "$OUT/obj/Release/net10.0/bir/PrimitiveNames.bir.json" "$OUT/"
    fi
    if [[ "${format,,}" == msgpack ]]; then
        stable_bir_stamp="$(stat -c '%y' "$OUT/obj/Release/net10.0/bir/.stamp")"
        stable_cir_stamp="$(stat -c '%y' "$OUT/obj/Release/net10.0/cir/.stamp.msgpack.Release")"
        dotnet build "$ROOT/tests/target-universe/TargetUniverseProbe.ktproj" \
            -c Release --no-restore -v:q --nologo -p:Deterministic=true \
            -p:BaseIntermediateOutputPath="$OUT/obj/" -p:BaseOutputPath="$OUT/bin/" >/dev/null
        [[ "$(stat -c '%y' "$OUT/obj/Release/net10.0/bir/.stamp")" == "$stable_bir_stamp" ]] || die "Unchanged binary BIR recompiled Kotlin"
        [[ "$(stat -c '%y' "$OUT/obj/Release/net10.0/cir/.stamp.msgpack.Release")" == "$stable_cir_stamp" ]] || die "Unchanged binary CIR reran lowering"
    fi
done

# Use fresh processes for byte comparisons: generated local names can differ across calls.
mixed="$OUT/mixed"
mkdir -p "$mixed"
python3 - "$OUT" <<'PY'
from pathlib import Path
import sys, zlib
out = Path(sys.argv[1])
bir = out / "obj/Release/net10.0/bir"
frame = (bir / "LocalFaces.bir.msgpack").read_bytes()
prefix = b"DOTKT\0BIR\0MSGPACK+DEFLATE\0"
payload = zlib.decompress(frame[len(prefix)+4:], -zlib.MAX_WBITS)
(out / "mixed/LocalFaces.bir.msgpack").write_bytes(b"DOTKT\0BIR\0MSGPACK\0" + payload)
encoder = zlib.compressobj(wbits=-zlib.MAX_WBITS)
json = (out / "PrimitiveNames.bir.json").read_bytes()
(out / "mixed/PrimitiveNames.bir.json.deflate").write_bytes(encoder.compress(json) + encoder.flush())
PY
cp "$OUT/obj/Release/net10.0/bir/TargetUniverseProbe.bir.msgpack" "$mixed/"
refs="$(refset_join "$FRAMEWORK_COMPILE_REFS" "$STDLIB_REF_DLL" "$STDLIB_RT_DLL")"
dotnet "$BIR2CIR_DLL" "$OUT/mixed-cir" --cir-format=json --configuration Release --compile-refs "$refs" "$mixed"/*.bir.*
diff -qr "$OUT/json-cir" "$OUT/mixed-cir"
dotnet run --project "$ROOT/tests/ir/bir-graph/Probe.csproj" --no-launch-profile \
    -p:DotKtBir2CirPath="$BIR2CIR_DLL" -- --lower "$OUT" "$refs"
tr ';' '\n' <<< "$refs" > "$OUT/backend-host-refs.txt"
printf '%s\n' "$STDLIB_RT_DLL" > "$OUT/backend-host-runtime-refs.txt"
dotnet run --project "$ROOT/tests/ir/backend-host/BackendHost.csproj" -c Release --no-launch-profile \
    --artifacts-path "$OUT/backend-host-build" \
    -p:DotKtBir2CirPath="$BIR2CIR_DLL" -p:DotKtIlEmitPath="$ILEMIT_DLL" \
    -- "$OUT/obj/Release/net10.0/bir" "$OUT/backend-host-refs.txt" "$OUT/backend-host-runtime-refs.txt" \
        "$OUT/backend-host" "$ILEMIT_DLL" "$DOTKT_TARGET_FRAMEWORK_MONIKER"
hosted="$OUT/backend-host/host"
cp "$STDLIB_RT_DLL" "$hosted/"
write_runtimeconfig "$hosted" HostedProbe
[[ "$(dotnet "$hosted/HostedProbe.dll")" == target-universe ]] || die "hosted executable differed from CLI"
bash "$ROOT/tests/run-ilverify.sh" "$hosted/HostedProbe.dll"

dotnet run --project "$ROOT/tests/target-universe/MetadataProbe.csproj" -c Release -- \
    "$raw" "$ILEMIT_DLL"

# Verify exact method and field links, including runtime MethodDef operands.
cir_sources=("$OUT"/json-cir/*.cir.json)
dotnet run --project "$ROOT/tests/target-universe/MetadataProbe.csproj" -c Release --no-build -- \
    --runtime-method-definitions "$OUT/method-definitions" "$ILEMIT_DLL" "$FRAMEWORK_COMPILE_REFS" "$STDLIB_RT_DLL" "${cir_sources[0]}"
bash "$ROOT/tests/run-ilverify.sh" "$OUT/method-definitions/SelectedDefinitions.dll"
dotnet run --project "$ROOT/tests/target-universe/MetadataProbe.csproj" -c Release --no-build -- \
    --per-call-link "$ILEMIT_DLL" "$FRAMEWORK_COMPILE_REFS" "${cir_sources[0]}" "$OUT/per-call-link"
bash "$ROOT/tests/run-ilverify.sh" "$OUT/per-call-link/Bound/Bound.dll"
dotnet run --project "$ROOT/tests/target-universe/MetadataProbe.csproj" -c Release --no-build -- \
    --field-links "$ILEMIT_DLL" "$FRAMEWORK_COMPILE_REFS" "${cir_sources[0]}" "$OUT/field-links"
bash "$ROOT/tests/run-ilverify.sh" "$OUT/field-links/FieldLinks/FieldLinks.dll"
dotnet run --project "$ROOT/tests/target-universe/MetadataProbe.csproj" -c Release --no-build -- \
    --scoped-methodimpls "$ILEMIT_DLL" "$FRAMEWORK_COMPILE_REFS" "${cir_sources[0]}" "$OUT/scoped-methodimpls"
python3 "$ROOT/scripts/verify-schema.py" "$OUT/scoped-methodimpls/ScopedMethodImpls.cir.json"
bash "$ROOT/tests/run-ilverify.sh" "$OUT/scoped-methodimpls/ScopedMethodImpls.dll"

# Preserve all physical generic-constraint rows, independently of Kotlin lowering choices.
constraint_project="$ROOT/tests/constraint-emission/ConstraintProbe.csproj"
dotnet run --project "$constraint_project" -c Release -- generate \
    "${cir_sources[0]}" "$OUT/constraints.cir.json"
dotnet "$ILEMIT_DLL" "$OUT/constraints" ConstraintEmission --compile-refs "$FRAMEWORK_COMPILE_REFS" \
    "$OUT/constraints.cir.json"
dotnet run --project "$constraint_project" -c Release -- verify "$OUT/constraints/ConstraintEmission.dll"
bash "$ROOT/tests/run-ilverify.sh" "$OUT/constraints/ConstraintEmission.dll"

# Signature identity includes custom modifiers even when runtime parameter types coincide.
signature_project="$ROOT/tests/signature-emission/SignatureProbe.csproj"
dotnet run --project "$signature_project" -c Release -- generate \
    "${cir_sources[0]}" "$OUT/signatures.cir.json"
dotnet "$ILEMIT_DLL" "$OUT/signatures" SignatureEmission --compile-refs "$FRAMEWORK_COMPILE_REFS" \
    --reference-assembly "$OUT/signatures/ref/SignatureEmission.dll" \
    "$OUT/signatures.cir.json"
dotnet run --project "$signature_project" -c Release -- verify "$OUT/signatures/SignatureEmission.dll"
bash "$ROOT/tests/run-ilverify.sh" "$OUT/signatures/SignatureEmission.dll"
# Entry markers belong to ordinary declarations in libraries. Only an
# executable needs a unique startup target.
jq '{fileClass:"MainsKt",types:[],fields:[],wellKnownRefs,methods:
    (["first","second"] | map({name:.,static:true,override:false,virtual:false,entryPoint:true,params:[],ret:{t:"fqn",name:"void"},body:[]}))}' \
    "$OUT/signatures.cir.json" > "$OUT/mains.cir.json"
jq '.OutputType="Library"' "$OUT/obj/Release/net10.0/dotkt-resolved-emit-options.json" > "$OUT/library.json"
dotnet "$ILEMIT_DLL" "$OUT/mains" Mains --compile-refs "$FRAMEWORK_COMPILE_REFS" \
    --assembly-options "$OUT/library.json" "$OUT/mains.cir.json"
if result="$(dotnet "$ILEMIT_DLL" "$OUT/mains-exe" Mains --compile-refs "$FRAMEWORK_COMPILE_REFS" \
        "$OUT/mains.cir.json" 2>&1)"; then
    die "ilemit accepted ambiguous executable entry points"
fi
grep -qF "multiple entry points" <<<"$result" || die "unexpected entry point failure: $result"
ordered_fields="$OUT/signatures/OrderedFieldRows.dll"
dotnet run --project "$signature_project" -c Release --no-build -- consumer \
    "$OUT/signatures.cir.json" "$OUT/signatures-consumer.cir.json" "$ordered_fields"
signature_consumer=(dotnet "$ILEMIT_DLL" "$OUT/signatures" SignatureConsumer
    --compile-refs "$(refset_join "$FRAMEWORK_COMPILE_REFS" "$OUT/signatures/ref/SignatureEmission.dll" "$ordered_fields")" \
    --runtime-refs "$(refset_join "$FRAMEWORK_COMPILE_REFS" "$OUT/signatures/SignatureEmission.dll" "$ordered_fields")")
"${signature_consumer[@]}" "$OUT/signatures-consumer.cir.json"
dotnet run --project "$signature_project" -c Release --no-build -- verify-consumer \
    "$OUT/signatures/SignatureConsumer.dll" "$OUT/signatures/SignatureEmission.dll"
bash "$ROOT/tests/run-ilverify.sh" "$OUT/signatures/SignatureConsumer.dll"

# Exercise native reference production, not only hand-authored CIR references.
need_kotc
need_tool dll2klib
printf '%s\n' "${FRAMEWORK_COMPILE_REF_PATHS[@]}" "$OUT/signatures/ref/SignatureEmission.dll" > "$OUT/signatures/imports.rsp"
dotnet "$DLL2KLIB_DLL" --out "$OUT/signatures/klib" --jobs 0 @"$OUT/signatures/imports.rsp" > "$OUT/signatures/projection.log"
case "${OS:-}" in Windows_NT) signature_cp_sep=';' ;; *) signature_cp_sep=':' ;; esac
"$KOTC" "$ROOT/tests/signature-emission/OrderedImports.kt" -no-stdlib \
    -classpath "$FE_KLIB$signature_cp_sep$OUT/signatures/klib/SignatureEmission.klib" -d "$OUT/signatures/import-bir"
dotnet "$BIR2CIR_DLL" "$OUT/signatures/import-cir" \
    --compile-refs "$(refset_join "$FRAMEWORK_COMPILE_REFS" "$STDLIB_REF_DLL" "$STDLIB_RT_DLL" "$OUT/signatures/ref/SignatureEmission.dll")" \
    "$OUT/signatures/import-bir/"*.bir.msgpack
dotnet "$ILEMIT_DLL" "$OUT/signatures" OrderedImportsConsumer \
    --compile-refs "$(refset_join "$FRAMEWORK_COMPILE_REFS" "$STDLIB_RT_DLL" "$OUT/signatures/ref/SignatureEmission.dll")" \
    --runtime-refs "$(refset_join "$STDLIB_RT_DLL" "$OUT/signatures/SignatureEmission.dll")" \
    --target-framework-moniker "$DOTKT_TARGET_FRAMEWORK_MONIKER" "$OUT/signatures/import-cir/"*.cir.msgpack
cp "$STDLIB_RT_DLL" "$OUT/signatures/"
write_runtimeconfig "$OUT/signatures" OrderedImportsConsumer
dotnet "$OUT/signatures/OrderedImportsConsumer.dll"
bash "$ROOT/tests/run-ilverify.sh" "$OUT/signatures/OrderedImportsConsumer.dll"
bash "$ROOT/tests/special/selected-clr-scope/run.sh"
bash "$ROOT/tests/special/scoped-physical-signatures/run.sh"
