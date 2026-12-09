# Source from the prepared dll2klib e2e harness.
verify_scoped_return_carrier() (
    local out="$1" classpath="$2" dll2klib="$3"
    local fixture="$ROOT/tests/special/dll2klib-e2e/scoped-return-carrier"
    local frameworks producer refs
    frameworks="$(refset_join "$FRAMEWORK_COMPILE_REFS" "$STDLIB_REF_DLL" "$STDLIB_RT_DLL")"
    producer="$out/ScopedReturnProducer.dll"
    mkdir -p "$out"
    DOTKT_DECLARATION_MODULE=ScopedReturnProducer "$KOTC" "$fixture/Producer.kt" -no-stdlib \
        -classpath "$classpath" -d "$out/producer-bir"
    dotnet "$BIR2CIR_DLL" "$out/producer-cir" --compile-refs "$frameworks" "$out/producer-bir/"*.bir.json
    dotnet "$ILEMIT_DLL" "$out" ScopedReturnProducer --compile-refs "$frameworks" --runtime-refs "$STDLIB_RT_DLL" \
        --target-framework-moniker "$DOTKT_TARGET_FRAMEWORK_MONIKER" "$out/producer-cir/"*.cir.json

    printf '%s\n' "${FRAMEWORK_COMPILE_REF_PATHS[@]}" "$STDLIB_REF_DLL" "$STDLIB_RT_DLL" "$producer" > "$out/refs.rsp"
    dotnet "$dll2klib" --out "$out/klib" --jobs 0 @"$out/refs.rsp"
    # First select the imported declarations in Kotlin, then add separately
    # authored BIR that emits the same carrier name in the consumer assembly.
    DOTKT_DECLARATION_MODULE=ScopedReturnConsumer "$KOTC" "$fixture/Consumer.kt" -no-stdlib \
        -classpath "$classpath$KLIB_CP_SEP$out/klib/ScopedReturnProducer.klib" -d "$out/consumer-bir"
    DOTKT_DECLARATION_MODULE=ScopedReturnConsumer "$KOTC" "$fixture/Producer.kt" -no-stdlib \
        -classpath "$classpath" -d "$out/local-bir"
    refs="$(refset_join "$frameworks" "$producer")"
    dotnet "$BIR2CIR_DLL" "$out/consumer-cir" --compile-refs "$refs" \
        "$out/consumer-bir/"*.bir.json "$out/local-bir/"*.bir.json
    jq -es '
        ([.[] | .types[]? | select(.name == "scoped.returncarrier.Token$star")] | length == 1)
        and ([.[] | .. | objects | select(.memberRef.name? == "get_projected"
            and .memberRef.declaringType.name? == "scoped.returncarrier.Provider")]
            | length == 1 and .[0].memberRef.assembly == "ScopedReturnProducer"
            and .[0].ret == .[0].memberRef.returnType
            and .[0].ret.name == "scoped.returncarrier.Token$star"
            and .[0].ret.assembly == "ScopedReturnProducer")' "$out/consumer-cir/"*.cir.json >/dev/null \
        || die "an imported getter lost its selected return carrier"

    dotnet "$ILEMIT_DLL" "$out" ScopedReturnConsumer --compile-refs "$refs" \
        --runtime-refs "$(refset_join "$STDLIB_RT_DLL" "$producer")" \
        --target-framework-moniker "$DOTKT_TARGET_FRAMEWORK_MONIKER" "$out/consumer-cir/"*.cir.json
    cp "$STDLIB_RT_DLL" "$out/"
    write_runtimeconfig "$out" ScopedReturnConsumer
    dotnet "$out/ScopedReturnConsumer.dll"
    bash "$ROOT/tests/run-ilverify.sh" "$producer" "$out/ScopedReturnConsumer.dll"
)
