# Source from the prepared dll2klib e2e harness. The namesake publishes its
# own factory, class bound, and both interface bounds under the same CLR
# names as the selected producer and its imported contract.
verify_scoped_constructors() (
    local out="$1" classpath="$2" dll2klib="$3"
    local fixture="$ROOT/tests/special/dll2klib-e2e/scoped-constructors"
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

    local producer="$out/ScopedConstructorProducer.dll" namesake="$out/ScopedConstructorNamesake.dll"
    local contract="$out/ScopedConstructorContract.dll"
    emit_module ScopedConstructorContract "$classpath" "$frameworks" "$STDLIB_RT_DLL" "$fixture/Contract.kt"
    printf '%s\n' "${FRAMEWORK_COMPILE_REF_PATHS[@]}" "$STDLIB_REF_DLL" "$STDLIB_RT_DLL" "$contract" > "$out/refs.rsp"
    dotnet "$dll2klib" --out "$out/klib" --jobs 0 @"$out/refs.rsp"
    local selected_classpath="$classpath$KLIB_CP_SEP$out/klib/ScopedConstructorContract.klib"
    emit_module ScopedConstructorProducer "$selected_classpath" "$(refset_join "$frameworks" "$contract")" \
        "$(refset_join "$STDLIB_RT_DLL" "$contract")" "$fixture/Producer.kt" "$fixture/SelectedDefault.kt"
    emit_module ScopedConstructorNamesake "$classpath" "$frameworks" "$STDLIB_RT_DLL" \
        "$fixture/Producer.kt" "$fixture/Contract.kt" "$fixture/NamesakeDefault.kt"

    printf '%s\n' "$producer" >> "$out/refs.rsp"
    dotnet "$dll2klib" --out "$out/klib" --jobs 0 @"$out/refs.rsp"
    # Only the selected producer and contract are visible to Kotlin.
    "$KOTC" "$fixture/Consumer.kt" -no-stdlib \
        -classpath "$selected_classpath$KLIB_CP_SEP$out/klib/ScopedConstructorProducer.klib" -d "$out/consumer-bir"
    local both
    both="$(refset_join "$frameworks" "$namesake" "$contract" "$producer")"
    dotnet "$BIR2CIR_DLL" "$out/consumer-cir" --compile-refs "$both" "$out/consumer-bir/"*.bir.json
    jq -e '[.. | objects | select(.k? == "new" and .memberRef.declaringType.name? == "scoped.constructor.DefaultChoice")]
        | length == 1 and .[0].memberRef.assembly == "ScopedConstructorProducer" and .[0].args[0].value.value == 17' \
        "$out/consumer-cir/Consumer.cir.json" >/dev/null || die "constructor and its default value came from different declarations"
    jq -e '[.. | objects | select(.k? == "callStatic" and .memberRef.declaringType.name? == "scoped.constructor.Holder$star")]
        | length == 3 and all(.[]; .memberRef.assembly == "ScopedConstructorProducer")
        and ([.[] | .memberRef.parameterTypes | length] | sort) == [0,1,1]' \
        "$out/consumer-cir/Consumer.cir.json" >/dev/null || die "projected constructors lost their selected CLR overload or assembly"
    jq -e 'def selectedSlots: map(.memberRef | select(.name == "pick" or .name == "pick$dotkt_suspend"));
        def checkSlots: length == 4 and (group_by(.name) | map(length)) == [2,2]
            and ([.[] | [.name,.parameterTypes]] | unique | length) == 4
            and all(.[]; .assembly == "ScopedConstructorProducer"
                and ([.parameterTypes[] | .. | objects | select(.t == "fqn" and (.name | contains("$Signature$")))]
                     | length > 0 and all(.[]; .assembly == "ScopedConstructorProducer")));
        .types[] | select(.name == "SuspendImplementation") | .methods
        | ([.[].clrInterfaceImpls[]?] | selectedSlots | checkSlots)
          and ([.[].clrBaseImpls[]?] | selectedSlots | checkSlots)' \
        "$out/consumer-cir/Consumer.cir.json" >/dev/null || die "suspend overrides lost their selected CLR slots or signature markers"
    jq -e '.types[] | select(.name == "EventImplementation")
        | [.methods[].clrBaseImpls[]?.memberRef]
        | (map(.name) | sort) == ["add_Changed", "raise_Changed", "remove_Changed"]
          and all(.[]; .assembly == "ScopedConstructorProducer"
            and .declaringType.name == "scoped.constructor.EventBase`2"
            and (.declaringType.args | map(.name)) == ["System.Int32", "System.String"])' \
        "$out/consumer-cir/Consumer.cir.json" >/dev/null || die "event overrides lost the selected CLR declaration or its inherited frame"
    dotnet "$ILEMIT_DLL" "$out" ScopedConstructorConsumer --compile-refs "$both" \
        --runtime-refs "$(refset_join "$STDLIB_RT_DLL" "$namesake" "$contract" "$producer")" \
        --target-framework-moniker "$DOTKT_TARGET_FRAMEWORK_MONIKER" "$out/consumer-cir/"*.cir.json
    write_runtimeconfig "$out" ScopedConstructorConsumer
    cp "$STDLIB_RT_DLL" "$out/"
    dotnet "$out/ScopedConstructorConsumer.dll"
    bash "$ROOT/tests/run-ilverify.sh" "$contract" "$producer" "$out/ScopedConstructorConsumer.dll"
)
