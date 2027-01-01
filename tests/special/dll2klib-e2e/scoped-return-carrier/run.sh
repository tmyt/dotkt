# Source from the prepared dll2klib e2e harness.
verify_scoped_return_carrier() (
    local out="$1" classpath="$2" dll2klib="$3" inspector="$4"
    local fixture="${BASH_SOURCE[0]%/*}"
    local frameworks producer refs
    producer="$out/ScopedReturnProducer.dll"
    mkdir -p "$out"
    # An unused reference with framework homonyms must not bind a compiler-authored suspend bridge.
    dotnet build "$fixture/framework-namesakes/FrameworkNamesakes.csproj" -c Release -o "$out/namesakes" -v:q
    frameworks="$(refset_join "$out/namesakes/FrameworkNamesakes.dll" "$FRAMEWORK_COMPILE_REFS" "$STDLIB_REF_DLL" "$STDLIB_RT_DLL")"
    DOTKT_DECLARATION_MODULE=ScopedReturnProducer "$KOTC" -P plugin:dotkt:bir-format=json "$fixture/Producer.kt" "$fixture/DefaultProducer.kt" -no-stdlib \
        -classpath "$classpath" -d "$out/producer-bir"
    dotnet "$BIR2CIR_DLL" "$out/producer-cir" --cir-format=json --compile-refs "$frameworks" "$out/producer-bir/"*.bir.json
    local cancellation='["System.OperationCanceledException", "System.Threading.CancellationToken", "System.Threading.Tasks.TaskCompletionSource`1", "System.Threading.Tasks.Task`1"]'
    assert_framework_types() {
        local names="$1"; shift
        jq -es --argjson names "$names" '
            . as $cir | all($names[]; . as $name
                | [$cir | paths(objects | select(.t?=="fqn" and .name==$name))] as $uses
                | ($uses|length)>0 and all($uses[]; . as $p
                    | ($cir | getpath($p)).assembly=="System.Runtime"
                        or ($p[-1]=="declaringType"
                            and ($cir | getpath($p[0:-1])).assembly=="System.Runtime")))
        ' "$@" >/dev/null || die "a compiler-authored suspend ABI type lost its selected framework declaration"
    }
    assert_framework_types "$(jq -cn --argjson names "$cancellation" '$names + ["System.Threading.Tasks.Task"]')" "$out/producer-cir/"*.cir.json
    jq -e 'any(.methods[]; .name == "producerUnit"
            and .ret == {"t":"fqn", "name":"System.Threading.Tasks.Task", "assembly":"System.Runtime"})
        and any(.methods[]; .name == "producerText" and .ret.name == "System.Threading.Tasks.Task`1"
            and .ret.assembly == "System.Runtime")' "$out/producer-cir/DefaultProducer.cir.json" >/dev/null \
        || die "the public suspend bridges did not emit the selected generic and non-generic Task results"
    # Express existing local parents with their exact CLR TypeDef names and
    # place their dependents first. The selected ctor and interface must survive.
    local producer_cir="$out/producer-cir/Producer.cir.json"
    jq -e '
        (.types[] | select(.name == "scoped.returncarrier.Parent")) as $parent
        | if ([.types[] | select(.name == "scoped.returncarrier.Derived"
              and .base.name == $parent.name)] | length) != 1 then error("missing local base") else . end
        | if ([.types[] | select(.name == "scoped.returncarrier.Container.Entry") | .interfaces[]
              | select(.name == "scoped.returncarrier.Container.Entry$star")] | length) != 1
          then error("missing local interface") else . end
        | (.types[] | select(.name == "scoped.returncarrier.Derived") | .base) |=
            (.name = ($parent.name + "`" + ($parent.typeParams | length | tostring))
             | .assembly = "ScopedReturnProducer")
        | (.types[] | select(.name == "scoped.returncarrier.Container.Entry") | .interfaces[]
            | select(.name == "scoped.returncarrier.Container.Entry$star")) |=
            (.name = "scoped.returncarrier.Container+Entry$star" | .assembly = "ScopedReturnProducer")
        | .types |= sort_by(if .name == "scoped.returncarrier.Derived"
            or .name == "scoped.returncarrier.Container.Entry" then 0 else 1 end)' \
        "$producer_cir" > "$out/with-scoped-parent.json"
    mv "$out/with-scoped-parent.json" "$producer_cir"
    dotnet "$ILEMIT_DLL" "$out" ScopedReturnProducer --compile-refs "$frameworks" --runtime-refs "$STDLIB_RT_DLL" \
        --target-framework-moniker "$DOTKT_TARGET_FRAMEWORK_MONIKER" "$out/producer-cir/"*.cir.json

    printf '%s\n' "${FRAMEWORK_COMPILE_REF_PATHS[@]}" "$STDLIB_REF_DLL" "$STDLIB_RT_DLL" "$producer" > "$out/refs.rsp"
    dotnet "$dll2klib" --out "$out/klib" --jobs 0 @"$out/refs.rsp"
    dotnet "$inspector" --klib-class-supertypes "$out/klib/ScopedReturnProducer.klib" \
        scoped.returncarrier.NullableList kotlin.collections.List
    # Kotlin sees both classifier declarations before it selects either label.
    DOTKT_DECLARATION_MODULE=ScopedReturnConsumer "$KOTC" -P plugin:dotkt:bir-format=json "$fixture/Consumer.kt" -no-stdlib \
        -classpath "$classpath$KLIB_CP_SEP$out/klib/ScopedReturnProducer.klib" -d "$out/consumer-bir"
    jq -e 'def retainsOwners($method; $imported):
        [.. | objects | select(.k? == "callInstance" and .method? == $method) | .target]
        | length == ($imported + 1) and (map(.declarationId) | unique | length) == 2
        and (map(.ownerType.kotlinAssembly) | sort) ==
            ([null] + [range(0; $imported) | "ScopedReturnProducer"]);
        retainsOwners("label"; 1) and retainsOwners("read"; 2)' \
        "$out/consumer-bir/Consumer.bir.json" >/dev/null \
        || die "Kotlin selected the local namesake for the producer classifier"
    refs="$(refset_join "$frameworks" "$producer")"
    dotnet "$BIR2CIR_DLL" "$out/consumer-cir" --cir-format=json --compile-refs "$refs" "$out/consumer-bir/"*.bir.json
    assert_framework_types "$(jq -cn --argjson names "$cancellation" '$names + ["System.Runtime.CompilerServices.TaskAwaiter`1"]')" "$out/consumer-cir/"*.cir.json
    jq -e '
        [.methods[] | select(.entryPoint == true)
            | .. | objects | select(.k? == "clrInstance" and .method? == "GetAwaiter")]
        | length == 1 and (.[0]
            | .memberRef.declaringType.args as $arguments
            | .memberRef.assembly == "System.Runtime"
            and .memberRef.returnType == {"t":"fqn","name":"System.Runtime.CompilerServices.TaskAwaiter`1",
                "assembly":"System.Runtime","args":[{"t":"tv","scope":"type","i":0}]}
            and .ret == (.memberRef.returnType | .args = $arguments))
    ' "$out/consumer-cir/Consumer.cir.json" >/dev/null \
        || die "the suspend drain did not close the selected GetAwaiter return"
    jq -es '
        ([.[] | .types[]? | select(.name == "scoped.returncarrier.Token$star")] | length == 1)
        and ([.[] | .. | objects | select(.memberRef.name? == "get_projected"
            and .memberRef.declaringType.name? == "scoped.returncarrier.Provider")]
            | length == 1 and .[0].memberRef.assembly == "ScopedReturnProducer"
            and .[0].ret == .[0].memberRef.returnType
            and .[0].ret.name == "scoped.returncarrier.Token$star"
            and .[0].ret.assembly == "ScopedReturnProducer")
        and ([.[] | .. | objects | select(.memberRef.name? == "read") | .memberRef]
            | length == 2 and all(.[]; .assembly == "ScopedReturnProducer"
            and .declaringType.name == "scoped.returncarrier.Container+Entry$star"))
        and ([.[] | .. | objects | select(.memberRef.name? == "companionLabel") | .memberRef]
            | length == 1 and .[0].assembly == "ScopedReturnProducer"
            and .[0].declaringType.name == "scoped.returncarrier.Container+$Companion")' \
        "$out/consumer-cir/"*.cir.json >/dev/null \
        || die "an imported getter lost its selected return carrier"

    dotnet "$ILEMIT_DLL" "$out" ScopedReturnConsumer --compile-refs "$refs" \
        --runtime-refs "$(refset_join "$STDLIB_RT_DLL" "$producer")" \
        --target-framework-moniker "$DOTKT_TARGET_FRAMEWORK_MONIKER" "$out/consumer-cir/"*.cir.json
    cp "$STDLIB_RT_DLL" "$out/"
    write_runtimeconfig "$out" ScopedReturnConsumer
    dotnet "$out/ScopedReturnConsumer.dll"
    dotnet build "$fixture/task-consumer/TaskConsumer.csproj" -c Release -o "$out/task-consumer" -v:q \
        -p:ScopedReturnProducer="$producer" -p:ScopedReturnConsumer="$out/ScopedReturnConsumer.dll" \
        -p:DotKtRuntimeStdlib="$STDLIB_RT_DLL"
    dotnet "$out/task-consumer/TaskConsumer.dll"
    bash "$ROOT/tests/run-ilverify.sh" "$producer" "$out/ScopedReturnConsumer.dll"
)
