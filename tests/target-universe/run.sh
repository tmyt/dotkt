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

# Reuse this real Kotlin compilation: only lower once more for the alternate codec.
# Both emitters receive the same physical graph, assembly identity and target universe.
dotnet "$BIR2CIR_DLL" "$OUT/msgpack-cir" --cir-format=msgpack --configuration Release \
    --compile-refs "$(refset_join "$FRAMEWORK_COMPILE_REFS" "$STDLIB_REF_DLL" "$STDLIB_RT_DLL")" \
    "$OUT"/obj/Release/net10.0/bir/*.bir.json
for format in json msgpack; do
    if [[ "$format" == json ]]; then inputs=("$OUT"/obj/Release/net10.0/cir/*.cir.json)
    else inputs=("$OUT"/msgpack-cir/*.cir.msgpack); fi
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
for format in MsgPack json; do
    dotnet build "$ROOT/tests/target-universe/TargetUniverseProbe.ktproj" \
        -c Release --no-restore -v:q --nologo -p:Deterministic=true -p:DotKtCirFormat="$format" \
        -p:BaseIntermediateOutputPath="$OUT/obj/" -p:BaseOutputPath="$OUT/bin/" >/dev/null
    [[ -f "$OUT/obj/Release/net10.0/cir/.stamp.${format,,}.Release" ]] || die "CIR format stamp was not refreshed"
    [[ "$(stat -c '%y' "$OUT/obj/Release/net10.0/bir/.stamp")" == "$bir_stamp" ]] || die "CIR codec change recompiled Kotlin"
    [[ "$(dotnet "$probe_dir/TargetUniverseProbe.dll")" == target-universe ]] || die "SDK CIR $format runtime differs"
done

# BIR transport is a frontend output choice. Switching it recompiles Kotlin,
# replaces the old format cohort and retains identical deterministic output.
for format in MsgPack json; do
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
    if [[ "${format,,}" == msgpack ]]; then
        stable_bir_stamp="$(stat -c '%y' "$OUT/obj/Release/net10.0/bir/.stamp")"
        stable_cir_stamp="$(stat -c '%y' "$OUT/obj/Release/net10.0/cir/.stamp.msgpack.Release")"
        dotnet build "$ROOT/tests/target-universe/TargetUniverseProbe.ktproj" \
            -c Release --no-restore -v:q --nologo -p:Deterministic=true -p:DotKtBirFormat=msgpack -p:DotKtCirFormat=msgpack \
            -p:BaseIntermediateOutputPath="$OUT/obj/" -p:BaseOutputPath="$OUT/bin/" >/dev/null
        [[ "$(stat -c '%y' "$OUT/obj/Release/net10.0/bir/.stamp")" == "$stable_bir_stamp" ]] || die "Unchanged binary BIR recompiled Kotlin"
        [[ "$(stat -c '%y' "$OUT/obj/Release/net10.0/cir/.stamp.msgpack.Release")" == "$stable_cir_stamp" ]] || die "Unchanged binary CIR reran lowering"
    fi
done

dotnet run --project "$ROOT/tests/target-universe/MetadataProbe.csproj" -c Release -- \
    "$raw" "$ILEMIT_DLL"

# Verify exact method and field links, including runtime MethodDef operands.
cir_sources=("$OUT"/obj/Release/net10.0/cir/*.cir.json)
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
# A constructor token is not sufficient without its exact constructed parent.
# Conflicting TypeDefs must not be silently collapsed before this check.
for fault in wrong-frame dual duplicate sibling-arity base-arity new-arity new-owner newClr-owner; do
    case "$fault" in
        wrong-frame) expected="does not target the constructed direct base" ;;
        dual) expected="inconsistent constructor delegation links" ;;
        duplicate) expected="duplicate CIR type declaration" ;;
        sibling-arity|base-arity|new-arity) expected="argument count mismatch" ;;
        new-owner|newClr-owner) expected="construction does not target the selected constructed type" ;;
    esac
    jq --arg fault "$fault" '
        (.types[] | select(.name == "ModifiedConstructors")) as $source |
        {t:"fqn",name:"System.Collections.Generic.List`1",assembly:"System.Collections",
            args:[{t:"fqn",name:"System.String"}]} as $parent |
        ($source | .generated=true | .base=$parent | .ctors=[{params:[],body:[],baseCtorRef:
            (.ctors[0].baseCtorRef | .assembly=$parent.assembly | .declaringType=$parent)}]) as $g |
        .types = (if $fault == "new-arity" then [$source]
            elif ($fault | endswith("-owner")) then []
            elif $fault == "duplicate" then [$g, ($g | .final=true)]
            elif $fault == "dual" then [$g | .ctors[0] += {thisArgs:[],localCtorIndex:0}]
            elif $fault == "sibling-arity" then [$source | .ctors += [{params:[],body:[],thisArgs:[],localCtorIndex:0}]]
            elif $fault == "base-arity" then [$g | .ctors[0].baseCtorRef.parameterTypes=[{t:"fqn",name:"System.Int32"}]]
            else [$g | .ctors[0].baseCtorRef.declaringType.args[0].name="System.Object"] end) |
        (if $fault == "new-arity" then {k:"new",type:{t:"fqn",name:$source.name},args:[],localCtorIndex:0}
            elif ($fault | endswith("-owner")) then {k:($fault | split("-")[0]),type:$parent,args:[],
                memberRef:($g.ctors[0].baseCtorRef | .declaringType.args[0].name="System.Object")}
            else null end) as $new |
        {fileClass:"ProbeKt",methods:(if $new then [{name:"create",static:true,override:false,virtual:false,
            params:[],ret:$new.type,body:[{k:"return",value:$new}]}] else [] end),fields:[],types,wellKnownRefs}' \
        "$OUT/signatures.cir.json" > "$OUT/ctor-$fault.cir.json"
    if result="$(dotnet "$ILEMIT_DLL" "$OUT/ctor-$fault" Probe --compile-refs "$FRAMEWORK_COMPILE_REFS" \
            "$OUT/ctor-$fault.cir.json" 2>&1)"; then
        die "ilemit accepted $fault constructor linkage"
    fi
    grep -qF "$expected" <<<"$result" || die "unexpected $fault failure: $result"
done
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
jq '(.types[].methods[]? | select(.name=="NestedOverride") | .params[0].type.elem) |= .of' \
    "$OUT/signatures.cir.json" > "$OUT/wrong-methodimpl.cir.json"
if result="$(dotnet "$ILEMIT_DLL" "$OUT/wrong-methodimpl" SignatureEmission --compile-refs "$FRAMEWORK_COMPILE_REFS" \
        "$OUT/wrong-methodimpl.cir.json" 2>&1)"; then
    die "ilemit accepted a MethodImpl body without the selected array element modifier"
fi
grep -qF "NestedOverride' does not match" <<<"$result" || die "unexpected MethodImpl failure: $result"
# A selected ordinary call cannot consult the still-present overload name
# when its current CIR operand omits the declaration or states a different owner.
for fault in missing wrong-owner; do
    if [[ $fault == missing ]]; then
        jq 'del(.methods[] | select(.name=="CallInt") | .body[0].value.localMethodDefinitionSlot)' \
            "$OUT/signatures.cir.json" > "$OUT/static-$fault.cir.json"
        expected="'callStatic' must carry exactly one selected declaration link"
    else
        jq '(.methods[] | select(.name=="CallInt") | .body[0].value.owner.name) = "DeclarationSlots"' \
            "$OUT/signatures.cir.json" > "$OUT/static-$fault.cir.json"
        expected="callStatic application disagrees with its selected local MethodDef"
    fi
    if dotnet "$ILEMIT_DLL" "$OUT/static-$fault" SignatureEmission --compile-refs "$FRAMEWORK_COMPILE_REFS" \
        "$OUT/static-$fault.cir.json" > "$OUT/static-$fault.log" 2>&1; then
        die "ilemit accepted a $fault static call selection"
    fi
    grep -Fq "$expected" "$OUT/static-$fault.log" || { tail -8 "$OUT/static-$fault.log"; exit 1; }
done
wrong_owner="$OUT/fixed-constructor-wrong-owner"
jq '.wellKnownRefs["NullableT.ctor"] = .wellKnownRefs["IndexOutOfRangeException.ctor"]' \
    "$OUT/signatures.cir.json" > "$wrong_owner.cir.json"
if dotnet "$ILEMIT_DLL" "$wrong_owner" SignatureEmission --compile-refs "$FRAMEWORK_COMPILE_REFS" \
    "$wrong_owner.cir.json" > "$wrong_owner.log" 2>&1; then
    die "ilemit accepted a fixed constructor from another declaring type"
fi
grep -Fq "cannot apply the selected constructor" "$wrong_owner.log" || { tail -8 "$wrong_owner.log"; exit 1; }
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
jq '(.methods[] | select(.name == "ReadField2") | .body[0].value.fieldRef.returnType.of.of.lowerBounds) = [-1, 0]' \
    "$OUT/signatures-consumer.cir.json" > "$OUT/signatures-missing-field.cir.json"
if result="$("${signature_consumer[@]}" "$OUT/signatures-missing-field.cir.json" 2>&1)"; then
    die "ilemit accepted an ArrayShape that identifies neither same-named field"
fi
grep -qF 'no member of the target reference set matches OrderedFieldRows!' <<<"$result" \
    || die "unexpected exact physical field signature failure: $result"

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
    "$OUT/signatures/import-bir/"*.bir.json
dotnet "$ILEMIT_DLL" "$OUT/signatures" OrderedImportsConsumer \
    --compile-refs "$(refset_join "$FRAMEWORK_COMPILE_REFS" "$STDLIB_RT_DLL" "$OUT/signatures/ref/SignatureEmission.dll")" \
    --runtime-refs "$(refset_join "$STDLIB_RT_DLL" "$OUT/signatures/SignatureEmission.dll")" \
    --target-framework-moniker "$DOTKT_TARGET_FRAMEWORK_MONIKER" "$OUT/signatures/import-cir/"*.cir.json
cp "$STDLIB_RT_DLL" "$OUT/signatures/"
write_runtimeconfig "$OUT/signatures" OrderedImportsConsumer
dotnet "$OUT/signatures/OrderedImportsConsumer.dll"
bash "$ROOT/tests/run-ilverify.sh" "$OUT/signatures/OrderedImportsConsumer.dll"
# A dangling or cross-owner MethodDef link must not pick a same-shaped accessor.
for fault in missing wrong-owner; do
    if [[ $fault == missing ]]; then
        jq 'del(.properties[0].getSlot)' "$OUT/signatures.cir.json" > "$OUT/property-$fault.cir.json"
        expected="has no selected accessor"
    else
        jq '.properties[0].getSlot = (.types[] | select(.name=="DeclarationSlots") | .methods[0].localMethodDefinitionSlot)' \
            "$OUT/signatures.cir.json" > "$OUT/property-$fault.cir.json"
        expected="has no selected property get accessor"
    fi
    if dotnet "$ILEMIT_DLL" "$OUT/property-$fault" SignatureEmission --compile-refs "$FRAMEWORK_COMPILE_REFS" \
        "$OUT/property-$fault.cir.json" > "$OUT/property-$fault.log" 2>&1; then
        die "ilemit accepted a $fault property accessor link"
    fi
    grep -Fq "$expected" "$OUT/property-$fault.log" || { tail -8 "$OUT/property-$fault.log"; exit 1; }
done
for fault in missing wrong-owner; do
    if [[ $fault == missing ]]; then
        jq 'del(.assemblyAttrs[0].localCtorIndex)' "$OUT/signatures.cir.json" > "$OUT/attribute-$fault.cir.json"
    else
        jq '.assemblyAttrs[0].attr.assembly = "UnrelatedAssembly"' "$OUT/signatures.cir.json" > "$OUT/attribute-$fault.cir.json"
    fi
    if dotnet "$ILEMIT_DLL" "$OUT/attribute-$fault" SignatureEmission --compile-refs "$FRAMEWORK_COMPILE_REFS" \
        "$OUT/attribute-$fault.cir.json" > "$OUT/attribute-$fault.log" 2>&1; then
        die "ilemit accepted a $fault attribute constructor link"
    fi
    grep -Fq "has no selected local constructor" "$OUT/attribute-$fault.log" || { tail -8 "$OUT/attribute-$fault.log"; exit 1; }
done
bash "$ROOT/tests/special/selected-clr-scope/run.sh"
bash "$ROOT/tests/special/scoped-physical-signatures/run.sh"
