# Source from the prepared dll2klib e2e harness. Two references declare the same CLR type names with different
# members; Kotlin sees only ScopedOwnerSelected. Every use must keep that declaration's assembly through BIR, CIR and
# IL, a consumer declaration with a referenced FQN must stay local, and a type that loses its scope must fail.
verify_scoped_owner_identity() (
    local out="$1" classpath="$2" dll2klib="$3"
    local fixture="$ROOT/tests/special/dll2klib-e2e/scoped-owner-identity"
    local frameworks
    frameworks="$(refset_join "$FRAMEWORK_COMPILE_REFS" "$STDLIB_REF_DLL" "$STDLIB_RT_DLL")"
    mkdir -p "$out"
    emit_module() {
        local assembly="$1" klibs="$2" refs="$3" runtime="$4"
        shift 4
        DOTKT_DECLARATION_MODULE="$assembly" "$KOTC" "$@" -no-stdlib -classpath "$klibs" -d "$out/$assembly-bir"
        dotnet "$BIR2CIR_DLL" "$out/$assembly-cir" --compile-refs "$refs" "$out/$assembly-bir/"*.bir.json
        dotnet "$ILEMIT_DLL" "$out" "$assembly" --compile-refs "$refs" --runtime-refs "$runtime" \
            --target-framework-moniker "$DOTKT_TARGET_FRAMEWORK_MONIKER" "$out/$assembly-cir/"*.cir.json
    }
    emit_module ScopedOwnerSelected "$classpath" "$frameworks" "$STDLIB_RT_DLL" "$fixture/Selected.kt"
    emit_module ScopedOwnerNamesake "$classpath" "$frameworks" "$STDLIB_RT_DLL" "$fixture/Namesake.kt"
    local selected="$out/ScopedOwnerSelected.dll" namesake="$out/ScopedOwnerNamesake.dll"
    printf '%s\n' "${FRAMEWORK_COMPILE_REF_PATHS[@]}" "$STDLIB_REF_DLL" "$STDLIB_RT_DLL" "$selected" > "$out/refs.rsp"
    dotnet "$dll2klib" --out "$out/klib" --jobs 0 @"$out/refs.rsp"

    # The namesake precedes the selected reference in both reference sets.
    local refs runtime consumer_classpath="$classpath$KLIB_CP_SEP$out/klib/ScopedOwnerSelected.klib"
    refs="$(refset_join "$frameworks" "$namesake" "$selected")"
    runtime="$(refset_join "$STDLIB_RT_DLL" "$namesake" "$selected")"
    emit_module ScopedOwnerConsumer "$consumer_classpath" "$refs" "$runtime" "$fixture/Consumer.kt"
    local bir="$out/ScopedOwnerConsumer-bir/Consumer.bir.json" cir="$out/ScopedOwnerConsumer-cir/Consumer.cir.json"

    # BIR: kotc names the selected producer on every referenced classifier; the local Twin stays unscoped.
    jq -e '[.. | objects | select(.t? == "fqn" and (.name == "scoped.owner.Item" or .name == "scoped.owner.Holder"
            or .name == "scoped.owner.Base" or .name == "scoped.owner.Box"))]
        | length > 0 and all(.[]; .kotlinAssembly == "ScopedOwnerSelected" or .assembly == "ScopedOwnerSelected")' \
        "$bir" >/dev/null || die "a referenced classifier lost its selected assembly in BIR"
    jq -e '[.. | objects | select(.t? == "fqn" and .name == "scoped.owner.Twin")]
        | length > 0 and all(.[]; .kotlinAssembly == null and .assembly == null)' \
        "$bir" >/dev/null || die "the consumer Twin was scoped to a reference"
    # CIR: members, bases and companion carriers link to the selected assembly, never the namesake.
    jq -e '[.. | objects | .memberRef? | select(. != null and (.declaringType.name | startswith("scoped.owner.")))]
        | length > 0 and all(.[]; .assembly == "ScopedOwnerSelected")' \
        "$cir" >/dev/null || die "a member reference left the selected assembly"
    jq -e '[.. | objects | select(.t? == "fqn" and .assembly? == "ScopedOwnerNamesake")] | length == 0' \
        "$cir" >/dev/null || die "a type node linked to the namesake reference"
    jq -e '.types[] | select(.name == "scoped.owner.Derived") | .base
        | .name == "scoped.owner.Base" and .assembly == "ScopedOwnerSelected"' \
        "$cir" >/dev/null || die "the referenced base type lost its selected assembly"
    write_runtimeconfig "$out" ScopedOwnerConsumer
    cp "$STDLIB_RT_DLL" "$out/"
    [[ "$(dotnet "$out/ScopedOwnerConsumer.dll")" == "scoped owner identity: OK" ]] \
        || die "the consumer did not run against the selected declarations"
    bash "$ROOT/tests/run-ilverify.sh" "$selected" "$namesake" "$out/ScopedOwnerConsumer.dll"

    # Both types exist. Neither an instance call nor a static owner rewrite
    # may erase the contradiction between its selected TypeDef and method.
    local method
    for method in call selectedTwin; do
        jq --arg method "$method" 'walk(if type == "object" and .method? == $method and .target.ownerType.kotlinAssembly == "ScopedOwnerSelected"
            then .target.ownerType = {t:"fqn",name:"scoped.owner.Item",kotlinAssembly:"ScopedOwnerNamesake"} else . end)' \
            "$bir" > "$out/wrong-owner.bir.json"
        if dotnet "$BIR2CIR_DLL" "$out/wrong-cir" --compile-refs "$refs" "$out/wrong-owner.bir.json" \
            > "$out/wrong-owner.log" 2>&1; then
            die "a declaration ID overrode the selected owner of $method"
        fi
        grep -Fq 'outside the selected owner' "$out/wrong-owner.log" || die "unexpected owner failure for $method"
    done

    # Mutated inputs are not compiler output for the corpus schema gate.
    local invalid
    invalid="$(mktemp -d)"
    trap 'rm -f -- "$invalid/wrong-scope.cir.json" "$invalid/source-owner.cir.json" "$invalid/conflict.cir.json"; rmdir "$invalid"' EXIT
    reject_cir() {
        local reason="$1"
        shift
        if dotnet "$ILEMIT_DLL" "$out" Inconsistent --compile-refs "$refs" --runtime-refs "$runtime" \
            --target-framework-moniker "$DOTKT_TARGET_FRAMEWORK_MONIKER" "$@" > "$out/inconsistent.log" 2>&1; then
            die "accepted inconsistent CIR: $reason"
        fi
        grep -Fq "$reason" "$out/inconsistent.log" || die "unexpected CIR failure: $reason"
    }
    jq 'walk(if type == "object" and .memberRef?.name? == "call" and .memberRef.declaringType.name == "scoped.owner.Item"
            then .memberRef.declaringType.assembly = "ScopedOwnerNamesake" else . end)' "$cir" > "$invalid/wrong-scope.cir.json"
    local attrs="$out/ScopedOwnerConsumer-cir/000-dotkt-roundtrip-attrs.cir.json"
    reject_cir 'conflicting declaring type scopes' "$attrs" "$invalid/wrong-scope.cir.json"

    jq 'walk(if type == "object" and .memberRef?.name? == "call" and .memberRef.declaringType.name == "scoped.owner.Item"
            then .memberRef.declaringType.kotlinAssembly = "ScopedOwnerSelected" else . end)' "$cir" > "$invalid/source-owner.cir.json"
    reject_cir 'without a physical owner' "$attrs" "$invalid/source-owner.cir.json"

    # Both documents contribute to the same facade. Neither table can be discarded.
    jq '{fileClass, methods:[], fields:[], types:[], properties:[], wellKnownRefs}
        | .wellKnownRefs["Object.ToString"] = .wellKnownRefs["Object.GetHashCode"]' "$cir" > "$invalid/conflict.cir.json"
    reject_cir 'two documents name different members' "$cir" "$invalid/conflict.cir.json"
    reject_cir 'two documents name different members' "$invalid/conflict.cir.json" "$cir"

    # A referenced type that arrives without its assembly is a producer drop: bir2cir fails instead of choosing.
    jq 'walk(if type == "object" and .t? == "fqn" and .name? == "scoped.owner.Item"
            then del(.kotlinAssembly) | del(.assembly) else . end)' "$bir" > "$out/dropped-scope.bir.json"
    if dotnet "$BIR2CIR_DLL" "$out/dropped-cir" --compile-refs "$refs" "$out/dropped-scope.bir.json" \
        > "$out/dropped-scope.log" 2>&1; then
        die "a referenced type without its assembly reached CIR"
    fi
    grep -Fq "the producer dropped its assembly scope" "$out/dropped-scope.log" \
        || die "a dropped assembly scope did not fail at the vocabulary boundary"
)
