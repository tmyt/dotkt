# Source from the prepared dll2klib e2e harness. Compile two separate Kotlin
# modules so their authored declarations and generated factories belong to
# their own assemblies, even though their source and CLR type names agree.
verify_scoped_constructors() (
    local out="$1" classpath="$2" dll2klib="$3"
    local fixture="$ROOT/tests/special/dll2klib-e2e/scoped-constructors"
    local frameworks
    frameworks="$(refset_join "$FRAMEWORK_COMPILE_REFS" "$STDLIB_REF_DLL" "$STDLIB_RT_DLL")"
    mkdir -p "$out"
    for assembly in ScopedConstructorProducer ScopedConstructorNamesake; do
        DOTKT_DECLARATION_MODULE="$assembly" "$KOTC" "$fixture/Producer.kt" \
            -no-stdlib -classpath "$classpath" -d "$out/$assembly-bir"
        dotnet "$BIR2CIR_DLL" "$out/$assembly-cir" --compile-refs "$frameworks" "$out/$assembly-bir/"*.bir.json
        dotnet "$ILEMIT_DLL" "$out" "$assembly" --compile-refs "$frameworks" --runtime-refs "$STDLIB_RT_DLL" \
            --target-framework-moniker "$DOTKT_TARGET_FRAMEWORK_MONIKER" "$out/$assembly-cir/"*.cir.json
    done

    local producer="$out/ScopedConstructorProducer.dll" namesake="$out/ScopedConstructorNamesake.dll"
    printf '%s\n' "${FRAMEWORK_COMPILE_REF_PATHS[@]}" "$STDLIB_REF_DLL" "$STDLIB_RT_DLL" "$producer" > "$out/refs.rsp"
    dotnet "$dll2klib" --out "$out/klib" --jobs 0 @"$out/refs.rsp"
    # Only the selected producer is visible when Kotlin selects the overload.
    "$KOTC" "$fixture/Consumer.kt" -no-stdlib \
        -classpath "$classpath$KLIB_CP_SEP$out/klib/ScopedConstructorProducer.klib" -d "$out/consumer-bir"
    local both
    both="$(refset_join "$frameworks" "$namesake" "$producer")"
    dotnet "$BIR2CIR_DLL" "$out/consumer-cir" --compile-refs "$both" "$out/consumer-bir/"*.bir.json
    jq -e '[.. | objects | select(.k? == "callStatic" and .memberRef.declaringType.name? == "scoped.constructor.Holder$star")]
        | length == 3 and all(.[]; .memberRef.assembly == "ScopedConstructorProducer")
        and ([.[] | .memberRef.parameterTypes | length] | sort) == [0,1,1]' \
        "$out/consumer-cir/Consumer.cir.json" >/dev/null || die "projected constructors lost their selected CLR overload or assembly"
    dotnet "$ILEMIT_DLL" "$out" ScopedConstructorConsumer --compile-refs "$both" \
        --runtime-refs "$(refset_join "$STDLIB_RT_DLL" "$namesake" "$producer")" \
        --target-framework-moniker "$DOTKT_TARGET_FRAMEWORK_MONIKER" "$out/consumer-cir/"*.cir.json
    write_runtimeconfig "$out" ScopedConstructorConsumer
    cp "$STDLIB_RT_DLL" "$out/"
    dotnet "$out/ScopedConstructorConsumer.dll"
    bash "$ROOT/tests/run-ilverify.sh" "$producer" "$out/ScopedConstructorConsumer.dll"
)
