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

    # Both the operator owner and its Kotlin parameter have a same-named
    # TypeDef. The source parameter has two arguments, the CLR signature three.
    compare_module() {
        local assembly="$1" operand="$2" constants="${3:-}"
        dotnet build "$fixture/operators/Comparison.csproj" -c Release --nologo -v:q -o "$out" \
            -p:AssemblyName="$assembly" -p:OperandProducer="$operand" -p:DotKtStdlib="$STDLIB_RT_DLL" \
            -p:DefineConstants="$constants" -p:BaseIntermediateOutputPath="$out/$assembly-obj/" \
            -p:MSBuildProjectExtensionsPath="$out/$assembly-obj/"
    }
    compare_module ScopedComparisonProducer "$producer"
    compare_module ScopedComparisonNamesake "$namesake" COMPARISON_DECOY
    local comparison="$out/ScopedComparisonProducer.dll" comparison_namesake="$out/ScopedComparisonNamesake.dll"
    printf '%s\n' "$producer" "$comparison" >> "$out/refs.rsp"
    dotnet "$dll2klib" --out "$out/klib" --jobs 0 @"$out/refs.rsp"
    # Only the selected producer and contract are visible to Kotlin.
    local consumer_classpath="$selected_classpath$KLIB_CP_SEP$out/klib/ScopedConstructorProducer.klib$KLIB_CP_SEP$out/klib/ScopedComparisonProducer.klib"
    "$KOTC" "$fixture/Consumer.kt" -no-stdlib -classpath "$consumer_classpath" -d "$out/consumer-bir"
    local producer_ctor
    producer_ctor="$(jq -er '.types[] | select(.name == "scoped.constructor.SelectedLabel") | .ctors[0].declarationId' \
        "$out/ScopedConstructorProducer-bir/Producer.bir.json")"
    jq -e --arg id "$producer_ctor" '[.. | objects | select(.attr.name? == "scoped.constructor.SelectedLabel")]
        | length == 2 and all(.[]; .constructorDeclarationId == $id)
          and ([.[] | select(.args[0].k? == "defaultArg")] | length) == 1' \
        "$out/consumer-bir/Consumer.bir.json" >/dev/null || die "frontend did not carry the selected annotation constructor"
    local both runtime
    both="$(refset_join "$frameworks" "$comparison_namesake" "$namesake" "$contract" "$producer" "$comparison")"
    runtime="$(refset_join "$STDLIB_RT_DLL" "$comparison_namesake" "$namesake" "$contract" "$producer" "$comparison")"
    dotnet "$BIR2CIR_DLL" "$out/consumer-cir" --compile-refs "$both" "$out/consumer-bir/"*.bir.json
    jq -e '[.. | objects | select(.kind? == "method" and (.name == "op_LessThan" or .name == "op_GreaterThan"))]
        | length == 4 and (group_by(.name) | map(length)) == [2,2]
          and all(.[]; .assembly == "ScopedComparisonProducer"
            and .declaringType.name == "ScopedComparison.OrderValue"
            and .parameterTypes[1].assembly == "ScopedConstructorProducer"
            and (.parameterTypes[1].args | map(.name)) == ["System.String", "System.Int32", "System.Object"])' \
        "$out/consumer-cir/Consumer.cir.json" >/dev/null || die "projected comparison lost a selected predicate or physical parameter"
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
    jq -e '[.. | objects | select(.attr.name? == "scoped.constructor.SelectedLabel")]
        | length == 2 and all(.[]; .memberRef.kind == "ctor" and .memberRef.assembly == "ScopedConstructorProducer")
          and ([.[] | .args[0].value] | sort) == ["explicit", "selected"]' \
        "$out/consumer-cir/Consumer.cir.json" >/dev/null || die "applied annotation constructor or default lost its selected declaration"
    local namesake_ctor
    namesake_ctor="$(jq -er '.types[] | select(.name == "scoped.constructor.SelectedLabel") | .ctors[0].declarationId' \
        "$out/ScopedConstructorNamesake-bir/Producer.bir.json")"
    jq -e --arg id "$namesake_ctor" 'walk(if type == "object" and .attr.name? == "scoped.constructor.SelectedLabel" and .args[0].k? != "defaultArg"
        then .constructorDeclarationId = $id else . end)' "$out/consumer-bir/Consumer.bir.json" > "$out/mismatched-attribute.bir.json"
    if dotnet "$BIR2CIR_DLL" "$out/mismatched-cir" --compile-refs "$both" "$out/mismatched-attribute.bir.json" \
        > "$out/mismatched-attribute.log" 2>&1; then
        die "a namesake annotation constructor identity must not be replaced by argument-shape binding"
    fi
    grep -Fq "Physical declaration identity '$namesake_ctor' selects 0 runtime declarations" "$out/mismatched-attribute.log" \
        || die "mismatched annotation did not reach the selected-constructor boundary"
    jq -e '.types[] | select(.name == "EventImplementation")
        | [.methods[].clrBaseImpls[]?.memberRef]
        | (map(.name) | sort) == ["add_Changed", "raise_Changed", "remove_Changed"]
          and all(.[]; .assembly == "ScopedConstructorProducer"
            and .declaringType.name == "scoped.constructor.EventBase`2"
            and (.declaringType.args | map(.name)) == ["System.Int32", "System.String"])' \
        "$out/consumer-cir/Consumer.cir.json" >/dev/null || die "event overrides lost the selected CLR declaration or its inherited frame"
    dotnet "$ILEMIT_DLL" "$out" ScopedConstructorConsumer --compile-refs "$both" \
        --runtime-refs "$runtime" \
        --target-framework-moniker "$DOTKT_TARGET_FRAMEWORK_MONIKER" "$out/consumer-cir/"*.cir.json
    write_runtimeconfig "$out" ScopedConstructorConsumer
    cp "$STDLIB_RT_DLL" "$out/"
    dotnet "$out/ScopedConstructorConsumer.dll"

    # Both references are valid and have the same closed signature. Only the
    # agreement between the selected reference and its slot distinguishes them.
    mkdir -p "$out/wrong-event"
    cp "$out/consumer-cir/"*.cir.json "$out/wrong-event/"
    jq -e '(.types[] | select(.name == "EventImplementation") | .methods[].clrBaseImpls[]?
        | select(.member == "add_Changed").memberRef) = (.types[] | select(.name == "EventImplementation")
        | .methods[].clrBaseImpls[]?.memberRef | select(.name == "remove_Changed"))' \
        "$out/consumer-cir/Consumer.cir.json" > "$out/wrong-event/Consumer.cir.json"
    if dotnet "$ILEMIT_DLL" "$out" WrongEvent --compile-refs "$both" --runtime-refs "$runtime" \
        --target-framework-moniker "$DOTKT_TARGET_FRAMEWORK_MONIKER" "$out/wrong-event/"*.cir.json \
        > "$out/mismatched-event.log" 2>&1; then
        die "a valid remove accessor was accepted as an add slot"
    fi
    grep -Fq "base MethodImpl disagrees with its selected reference" "$out/mismatched-event.log" \
        || die "mismatched event did not reach the selected MethodImpl boundary"

    emit_module ScopedInheritedFrameConsumer "$consumer_classpath" "$both" "$runtime" "$fixture/InheritedFrame.kt"
    jq -e '[.types[] | select(.name == "scoped.consumer.ConsumerOwner.Derived") | .methods[]
            | select(any(.clrBaseImpls[]?; .memberRef.name == "identifyProjected"
                and .memberRef.assembly == "ScopedConstructorProducer"))]
        | length == 1 and ([.[0].typeParams[].constraints[]?
                | select(.name? == "scoped.constructor.FrameItem")]
            | length > 0 and all(.[]; .assembly == "ScopedConstructorProducer"))' \
        "$out/ScopedInheritedFrameConsumer-cir/InheritedFrame.cir.json" >/dev/null \
        || die "a reflected generic bound lost its selected TypeDef"
    jq -e '[.types[].typeParams[]?.constraints[]? | select(.name? == "Probe.Scope.IFrameItem")]
        | length > 0 and all(.[]; .assembly == "ScopedComparisonProducer")' \
        "$out/ScopedInheritedFrameConsumer-cir/InheritedFrame.cir.json" >/dev/null \
        || die "the captured call adapter lost its selected CLR constraint"
    write_runtimeconfig "$out" ScopedInheritedFrameConsumer
    dotnet "$out/ScopedInheritedFrameConsumer.dll"
    bash "$ROOT/tests/run-ilverify.sh" "$contract" "$producer" "$out/ScopedConstructorConsumer.dll" "$out/ScopedInheritedFrameConsumer.dll"
)
