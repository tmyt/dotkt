#!/usr/bin/env bash
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/../../.." && pwd)"
SCRIPT_NAME=selected-clr-scope
source "$ROOT/scripts/lib.sh"
OUT="$ROOT/build/tests-selected-clr-scope"
mkdir -p "$OUT"
dotnet build "$ROOT/tests/special/selected-clr-scope/public/Public.csproj" -c Release -o "$OUT/public" -v:q \
    -p:ScopeMarkerAssembly="$STDLIB_RT_DLL"
dotnet build "$ROOT/tests/special/selected-clr-scope/shadow/Shadow.csproj" -c Release -o "$OUT/shadow" -v:q
dotnet build "$ROOT/tests/special/selected-clr-scope/library/ScopeLibrary.ktproj" -c Release -o "$OUT/library" -v:q
dotnet build "$ROOT/tests/special/selected-clr-scope/shadow-kotlin/ScopeTagShadow.ktproj" -c Release -o "$OUT/shadow-kotlin" -v:q
dotnet build "$ROOT/tests/special/selected-clr-scope/alias/AliasNamesake.ktproj" -c Release -o "$OUT/alias" -v:q
dotnet build "$ROOT/tests/special/selected-clr-scope/runner/Runner.csproj" -c Release -o "$OUT/runner" -v:q
project="$ROOT/tests/special/selected-clr-scope/consumer/Consumer.ktproj"
for codec in json msgpack; do
    for public in true false; do
        if [[ "$public" == true ]]; then shadow=false; else shadow=true; fi
        output="$OUT/$codec-$public"
        dotnet build "$project" -c Release -v:minimal \
            -p:ScopeFixture="$OUT" -p:PublicCopyLocal="$public" -p:ShadowCopyLocal="$shadow" \
            -p:DotKtBirFormat="$codec" -p:DotKtCirFormat="$codec" \
            -p:BaseIntermediateOutputPath="$output/obj/" -p:BaseOutputPath="$output/bin/"
        if [[ "$codec" == json ]]; then
            jq -e 'any(.. | objects; .k? == "flagsOperation" and .op == "inv"
                and .ownerType.name == "ScopeCase.Mode" and .ownerType.assembly == "ScopePublic")' \
                "$output/obj/Release/net10.0/bir/SelectedScope.bir.json" >/dev/null
            jq -e '.types[] | select(.name == "scope.consumer.RuntimeDerivedList")
                | .base as $base
                | any(.methods[] | select(any(.clrInterfaceImpls[]?; .member == "dotktListUsesSourceGet"));
                    .body[-1].value | .virtual == false and .ownerType == $base
                    and .memberRef.assembly == "ScopeLibrary"
                    and (.memberRef.declaringType.name | startswith("scope.collections.LibraryList`"))
                    and .memberRef.declaringType.args[0].name == "System.Int32"
                    and (.memberRef.declaringType + {assembly: .memberRef.assembly}) == $base)' \
                "$output/obj/Release/net10.0/cir/RuntimeContractProviders.cir.json" >/dev/null
            jq -e '.types[] | select(.name == "scope.consumer.ScopedOverrideReader")
                | [.methods[].typeParams[]?.constraints[]? | select(.name | startswith("scope.overrideowner."))]
                | length > 0 and all(.[]; .name == "scope.overrideowner.SelectedBound" and .assembly == "ScopeLibrary")' \
                "$output/obj/Release/net10.0/cir/SelectedScope.cir.json" >/dev/null
            # FIR preserves the companion declaration. Both direct and inlined
            # reads lower to its singleton, not a second projected CLR field.
            jq -e 'any(.. | objects; .k? == "companionValue" and .ownerType.name == "ScopeCase.Authored`1"
                and .ownerType.kotlinAssembly == "ScopeLibrary" and .companionType.kotlinAssembly == "ScopeLibrary")' \
                "$output/obj/Release/net10.0/bir/SelectedScope.bir.json" >/dev/null
            jq -e '[.. | objects | .fieldRef? | select(.declaringType.name? == "ScopeCase.Authored$companion$Companion")]
                | length > 0 and all(.[]; .assembly == "ScopeLibrary" and .name == "$INSTANCE")' \
                "$output/obj/Release/net10.0/cir/SelectedScope.cir.json" >/dev/null
            jq -e '.methods | any(.[]; .name == "selectedStdlibRange"
                and .ret.name == "kotlin.ranges.IntRange" and .ret.kotlinAssembly == "DotKt.Stdlib")' \
                "$output/obj/Release/net10.0/bir/SelectedScope.bir.json" >/dev/null
            jq -e '([.methods[] | select(.name == "selectedStdlibRange" or .name == "selectedRangeNamesake")
                | select(.ret.name == "kotlin.ranges.IntRange") | .ret.assembly] | sort) == ["DotKt.Stdlib", "ScopePublic"]
                and any(.. | objects | .memberRef?; .name == "get_first" and .assembly == "DotKt.Stdlib"
                    and .declaringType.name == "kotlin.ranges.IntProgression")' \
                "$output/obj/Release/net10.0/cir/SelectedScope.cir.json" >/dev/null
            jq -e '.methods[] | select(.name == "selectedArrayNamesake")
                | [.. | objects | .memberRef? | select(.name != null)] as $calls
                | any($calls[]; .name == "Read" and .assembly == "ScopeShadow"
                    and .parameterTypes[0].name == "System.Array" and .parameterTypes[0].assembly == "ScopeShadow")
                    and all($calls[]; .name | startswith("exposeProjected") | not)' \
                "$output/obj/Release/net10.0/cir/SelectedScope.cir.json" >/dev/null
            jq -e '[.methods[] | select(.name == "selectedClassifier" or .name == "keepPointer") | .ret]
                | any(.[]; .name == "System.Object" and .assembly == null)
                    and any(.[]; .t == "ptr" and .of.name == "System.Int32")' \
                "$output/obj/Release/net10.0/cir/SelectedScope.cir.json" >/dev/null
            jq -e '.types[] | select(.name == "scope.consumer.SelectedMarker")
                | any(.attrs[]; .attr.name == "kotlin.annotation.Target" and .attr.kotlinAssembly == "DotKt.Stdlib")' \
                "$output/obj/Release/net10.0/bir/SelectedScope.bir.json" >/dev/null
            jq -e '.types[] | select(.name == "scope.consumer.SelectedMarker")
                | any(.attrs[]; .memberRef.declaringType.name == "kotlin.annotation.Target"
                    and .memberRef.assembly == "DotKt.Stdlib")' \
                "$output/obj/Release/net10.0/cir/SelectedScope.cir.json" >/dev/null
            jq -e '
                [.. | objects | select(.k? == "newSuspendLambda")] as $lambdas
                | any($lambdas[]; .restrictedSuspension == true and .funcType.recv.name == "ScopeCase.RestrictedReceiver")
                and any($lambdas[]; .restrictedSuspension == true and .funcType.recv.name == "ScopeCase.InheritedRestrictedReceiver")
                and any($lambdas[]; .restrictedSuspension != true and .funcType.recv.t == "tv")
                and any($lambdas[]; .restrictedSuspension != true and .funcType.recv.name == "kotlin.coroutines.KotlinNamesakeSuspendReceiver")
                and all($lambdas[] | select(.restrictedSuspension == true); .funcType.recv != null)
            ' \
                "$output/obj/Release/net10.0/bir/Suspension.bir.json" >/dev/null
            jq -e '
                def continuation: .name == "kotlin.coroutines.Continuation$star" and .assembly == "DotKt.Stdlib";
                [.types[] | select((.base.name // "") | endswith("SuspendLambda"))] as $machines
                | any($machines[]; .base.name == "kotlin.coroutines.clr.internal.SuspendLambda")
                and all($machines[];
                    ([.methods[] | select(.name == "create")]
                        | length == 1 and (.[0].ret | continuation)
                            and (.[0].params[-1].type | .t == "mod" and .req == false
                                and .m.assembly == "DotKt.Stdlib" and (.of | continuation)))
                    and (.ctors | length == 1 and (.[0].params[-1].type | continuation)))
                and ([$machines[] | select(.base.name == "kotlin.coroutines.clr.internal.RestrictedSuspendLambda")] as $restricted
                    | all($restricted[];
                        all(.. | objects | .memberRef? | objects;
                            .declaringType.name != "kotlin.coroutines.clr.internal.ContinuationImpl"))
                    and any($restricted[].methods[] | select(.name | startswith("$awaitOnDone$"));
                        any(.. | objects | .memberRef? | objects;
                            .name == "resumeWith" and .assembly == "DotKt.Stdlib"
                            and .declaringType.name == "kotlin.coroutines.Continuation`1"
                            and .declaringType.args[0].name == "System.Object")))
            ' "$output/obj/Release/net10.0/cir/Suspension.cir.json" >/dev/null
            # Check the selected context slot, not the carrier's generated getter name.
            jq -es --slurpfile suspension "$output/obj/Release/net10.0/cir/Suspension.cir.json" '
                def context: .name == "kotlin.coroutines.CoroutineContext" and .assembly == "DotKt.Stdlib";
                any($suspension[] | .. | objects;
                    .k? == "callInstance" and .virtual == true and (.ret | context)
                    and (.memberRef | .assembly == "DotKt.Stdlib"
                        and .declaringType.name == "kotlin.coroutines.Continuation$star"
                        and .callingConvention == "instance" and .genericArity == 0
                        and .parameterTypes == [] and (.returnType | context)))
                and any(.[] | .types[] | select(.name == "kotlin.coroutines.clr.internal.RootContinuation");
                    any(.interfaces[]; .name == "kotlin.coroutines.Continuation`1" and .assembly == "DotKt.Stdlib")
                    and any(.properties[] | select(.name == "context"); .type | context)
                    and any(.. | objects; .k? == "isInst"
                        and .type.name == "kotlin.coroutines.cancellation.CancellationException"
                        and .type.assembly == "DotKt.Stdlib"))
            ' "$output/obj/Release/net10.0/cir/"*.cir.json >/dev/null
            jq -e '.methods[] | select(.name == "readCapturedWitness")
                | [.. | objects | select(.k? == "classRef" and .type.name? == "ScopeCase.Witness`1") | .type.assembly]
                == ["ScopePublic"]' "$output/obj/Release/net10.0/cir/SelectedScope.cir.json" >/dev/null
            jq -e '[.. | objects | select(.k? == "callInstance") | .memberRef?
                | select(.declaringType.name? == "ScopeCase.ScopeSelector$selection`1") | .assembly] == ["ScopeLibrary"]' \
                "$output/obj/Release/net10.0/cir/SelectedScope.cir.json" >/dev/null
            jq -e '[.. | objects | .memberRef? | select(.name? == "ReadParcel" or .name? == "MakeParcel")]
                | length == 2 and all(.[]; .assembly == "ScopePublic")
                    and any(.[]; .name == "MakeParcel" and .returnType.assembly == "ScopePublic"
                        and .returnType.name == "ScopeCase.NativeParcel`1")' \
                "$output/obj/Release/net10.0/cir/SelectedScope.cir.json" >/dev/null
            jq -e '.types[] | select(.name == "scope.consumer.InheritedText")
                | [.inheritedClassMethods[] | select(.member == "ReadText" or .member == "ReadValue")
                    | .inheritedImplementation.owner | .assembly == "ScopePublic" and .args == null] == [true, true]' \
                "$output/obj/Release/net10.0/bir/SelectedScope.bir.json" >/dev/null
            jq -e '.types[] | select(.name == "scope.consumer.DefaultWithCollision")
                | [.inheritedDefaultAccessors[].implementation, .inheritedDefaultMethods[].implementation]
                | length == 4 and all(.[]; .owner.assembly == "ScopePublic" and .owner.args == null)
                    and (([.[] | select((.nativeMethodKey | type) == "string") | .member] | sort)
                        == ["ReadDefault", "Value", "get_ClosedCollision", "get_Collision"])' \
                "$output/obj/Release/net10.0/bir/SelectedScope.bir.json" >/dev/null
            jq -e '.types[] | select(.name == "scope.consumer.DefaultWithCollision")
                | [.methods[].clrInterfaceImpls[]?
                    | select(.member == "get_Value" or .member == "get_Collision" or .member == "get_ClosedCollision")]
                | ([.[].member] | sort) == ["get_Collision", "get_Value"]
                    and all(.[]; .memberRef.assembly == "ScopePublic"
                        and .memberRef.declaringType.name == "ScopeCase.ISelectedDefault")' \
                "$output/obj/Release/net10.0/cir/SelectedScope.cir.json" >/dev/null
            jq -e '.types[] | select(.name == "scope.consumer.NativeTag$projected")
                | [.interfaces[] | select(.assembly == "ScopeLibrary" and .name == "ScopeCase.KotlinPeer`1") | .args]
                == [[{"t": "tv", "scope": "type", "i": 0}]]' \
                "$output/obj/Release/net10.0/cir/NativeTag.cir.json" >/dev/null
            jq -e '.methods[] | select(.name == "keepNativeSource")
                | any(.typeParams[].constraints[]?; .name == "ScopeCase.ISource`1" and .assembly == "ScopePublic")' \
                "$output/obj/Release/net10.0/cir/SelectedScope.cir.json" >/dev/null
            jq -e '.methods[] | select(.name == "listOfWitnessProjected")
                | any(.typeParams[]; .name == "$native$0")' \
                "$output/obj/Release/net10.0/cir/SelectedScope.cir.json" >/dev/null
            # The suspend bridge's Task runtime (and the root continuation's
            # cancellation types) is the core assembly's even though ScopeShadow
            # defines namesakes: every use is scoped to System.Runtime, directly
            # or through the MemberRef that declares it.
            jq -e '
                . as $cir
                | [paths(objects | select(.t? == "fqn" and (.name? // "" | test(
                    "^System\\.Threading\\.Tasks\\.(Task|Task`1|TaskCompletionSource`1)$|^System\\.OperationCanceledException$|^System\\.Threading\\.CancellationToken$"))))] as $uses
                | ([$uses[] | . as $p | $cir | getpath($p) | .name] | unique) == [
                    "System.OperationCanceledException", "System.Threading.CancellationToken",
                    "System.Threading.Tasks.TaskCompletionSource`1", "System.Threading.Tasks.Task`1"]
                    and all($uses[];
                        . as $p
                        | ($cir | getpath($p)).assembly == "System.Runtime"
                            or ($p[-1] == "declaringType" and ($cir | getpath($p[0:-1])).assembly == "System.Runtime"))
            ' "$output/obj/Release/net10.0/cir/SelectedScope.cir.json" >/dev/null
            # MemberRef carries the scope beside its declaring type, but a
            # standalone carrier operand must carry its own selected scope.
            jq -e '
                . as $cir
                | [paths(objects | select(.t? == "fqn" and .name? == "ScopeCase.Authored$star"))] as $uses
                | ($uses | length) > 0
                    and all($uses[];
                        . as $p
                        | ($cir | getpath($p)).assembly == "ScopeLibrary"
                            or ($p[-1] == "declaringType" and ($cir | getpath($p[0:-1])).assembly == "ScopeLibrary"))
            ' "$output/obj/Release/net10.0/cir/SelectedScope.cir.json" >/dev/null
        fi
        # Run with the same dependencies in both cases: CopyLocal above only changes the compilation's runtime refs.
        runtime="$output/bin/Release/net10.0"
        dotnet "$OUT/runner/Runner.dll" "$runtime/Consumer.dll" "$runtime/DotKt.Stdlib.dll" \
            "$OUT/public/ScopePublic.dll" "$OUT/shadow/ScopeShadow.dll" "$OUT/library/ScopeLibrary.dll" \
            "$OUT/shadow-kotlin/ScopeTagShadow.dll" "$OUT/alias/AliasNamesake.dll"
    done
done
bash "$ROOT/tests/special/selected-clr-scope/visibility/run.sh" "$OUT"
bash "$ROOT/tests/special/selected-clr-scope/constraints/run.sh" "$OUT"
