#!/usr/bin/env bash
set -euo pipefail
fixture=$(cd "$(dirname "$0")" && pwd)
source "$fixture/../../../../scripts/lib.sh"
scope_outputs=$1
output="$scope_outputs/visibility"
mkdir -p "$output"
dotnet build "$fixture/relay/ScopeRelay.ktproj" -c Release -o "$output/relay" -v:q \
    -p:ScopeFixture="$scope_outputs"
need_dotnet_reference_sets
dotnet "$DLL2KLIB_DLL" --out "$output/klibs" \
    @<(printf '%s\n' "$scope_outputs/public/ScopePublic.dll" "$scope_outputs/library/ScopeLibrary.dll" \
        "$output/relay/ScopeRelay.dll" "$STDLIB_REF_DLL" "$STDLIB_RT_DLL" "${FRAMEWORK_COMPILE_REF_PATHS[@]}")

public="$output/klibs/ScopePublic.klib"
friend="$output/klibs/ScopeLibrary.klib"
base="$FE_KLIB"
for klib in "$output/klibs/"*.klib; do
    case "$klib" in "$public"|"$friend") ;; *) base="$base:$klib" ;; esac
done
for order in friend-first public-first; do
    if [[ "$order" == friend-first ]]; then pair="$friend:$public"; else pair="$public:$friend"; fi
    cp="$base:$pair"
    DOTKT_DECLARATION_MODULE=ScopeClient "$KOTC" "$fixture/Client.kt" "$fixture/CompanionProbe.kt" -classpath "$cp" \
        "-Xfriend-paths=$friend" -d "$output/$order" -P plugin:dotkt:bir-format=json
    jq -e '[.. | objects | select(.method? == "marker" or .method? == "NativeMarker") |
        [.method, .target.ownerType.kotlinAssembly, .target.ownerType.assembly]] ==
        [["marker", "ScopeLibrary", null], ["NativeMarker", null, "ScopePublic"], ["NativeMarker", null, "ScopePublic"]]' \
        "$output/$order/Client.bir.json" >/dev/null
    jq -e '[.. | objects | .companionReceiver? | select(.) | fromjson] as $receivers
        | ($receivers | length) == 2 and all($receivers[];
            .name == "ScopeFriend.ITag`1" and .kotlinAssembly == "ScopeLibrary")' \
        "$output/$order/CompanionProbe.bir.json" >/dev/null
    DOTKT_DECLARATION_MODULE=ScopeClient "$KOTC" "$fixture/Ordinary.kt" -classpath "$cp" \
        -d "$output/$order" -P plugin:dotkt:bir-format=json
done
# Either ITag can own FIR's canonical key. The serialized header can retain
# different unused string-table entries after qualification; compare the
# selected executable BIR, not the opaque upstream serialization.
cmp <(jq -S 'del(.kotlinMetadata)' "$output/friend-first/Client.bir.json") \
    <(jq -S 'del(.kotlinMetadata)' "$output/public-first/Client.bir.json")
cmp "$output/"{friend-first,public-first}/CompanionProbe.bir.json
cmp "$output/"{friend-first,public-first}/Ordinary.bir.json
need_tool bir2cir
compile_refs=$(refset_join "$STDLIB_REF_DLL" "$STDLIB_RT_DLL" "$FRAMEWORK_COMPILE_REFS" \
    "$scope_outputs/public/ScopePublic.dll" "$scope_outputs/library/ScopeLibrary.dll")
dotnet "$BIR2CIR_DLL" "$output/companion-cir" --cir-format=json --compile-refs "$compile_refs" \
    "$output/public-first/CompanionProbe.bir.json"
jq -e '[.types[].methods[] | select(.name == "<Extension>$") | .params[].type] as $types
    | ($types | length) == 1 and ($types[0] | .name == "ScopeFriend.ITag`1" and .assembly == "ScopeLibrary")' \
    "$output/companion-cir/CompanionProbe.cir.json" >/dev/null
DOTKT_DECLARATION_MODULE=ScopeClient "$KOTC" "$fixture/Common.kt" "$fixture/Platform.kt" \
    -classpath "$base:$public:$friend" "-Xcommon-sources=$fixture/Common.kt" \
    -Xmulti-platform -Xexpect-actual-classes -d "$output/mpp" -P plugin:dotkt:bir-format=json
jq -e '.methods[] | select(.name == "dependencyAuthoredValue")
    | [.. | objects | select(.t? == "fqn" and .name? == "ScopeCase.Authored`1")] as $types
    | ($types | length) > 0 and all($types[]; .kotlinAssembly == "ScopeLibrary")' \
    "$output/mpp/Common.bir.json" >/dev/null
jq -e '.methods[] | select(.name == "dependencyInlineValue")
    | [.. | objects | select(.k? == "callInline")] as $calls
    | ($calls | length) == 1 and ($calls[0]
        | .callee == "ScopeCase.Authored.use" and .owner.kotlinAssembly == "ScopeLibrary"
        and (.declarationId | type == "string" and length > 0))' \
    "$output/mpp/Common.bir.json" >/dev/null
jq -e '.methods[] | select(.name == "localAuthoredValue")
    | [.. | objects | select(.t? == "fqn" and .name? == "ScopeCase.Authored")] as $types
    | ($types | length) > 0 and all($types[]; .kotlinAssembly == null and .assembly == null)' \
    "$output/mpp/Platform.bir.json" >/dev/null
DOTKT_BUILD_KLIB=1 DOTKT_DECLARATION_MODULE=ScopeMetadata "$KOTC" "$fixture/Common.kt" "$fixture/Platform.kt" \
    -classpath "$base:$public:$friend" "-Xcommon-sources=$fixture/Common.kt" \
    -Xmulti-platform -Xexpect-actual-classes -d "$output/mpp/ScopeMetadata.klib"
"$KOTC" "$fixture/Published.kt" -classpath "$base:$output/mpp/ScopeMetadata.klib:$public:$friend" \
    -d "$output/published" -P plugin:dotkt:bir-format=json
jq -e 'any(.. | objects; .method? == "value" and .target.ownerType.kotlinAssembly == "ScopeLibrary"
    and .target.ownerType.name == "ScopeCase.Authored`1")' "$output/published/Published.bir.json" >/dev/null
if DOTKT_DECLARATION_MODULE=Unrelated "$KOTC" "$fixture/Client.kt" -classpath "$base:$friend:$public" \
    -d "$output/not-friend" -P plugin:dotkt:bir-format=json >"$output/not-friend.log" 2>&1; then
    die "friend alias unexpectedly accessible without a friend path"
fi
grep -q "cannot access.*FriendTag.*it is internal" "$output/not-friend.log"

# The selected storage and constructor are assembly-visible in CLR. Kotlin friendship
# comes from the KLIB; access must work through direct fields and lifted references.
fields="$output/friend-fields"
DOTKT_DECLARATION_MODULE=ScopeFieldClient "$KOTC" "$fixture/FieldClient.kt" -classpath "$base:$public:$friend" \
    "-Xfriend-paths=$friend" -d "$fields/bir" -P plugin:dotkt:bir-format=json
dotnet "$BIR2CIR_DLL" "$fields/cir" --cir-format=json --compile-refs "$compile_refs" "$fields/bir/FieldClient.bir.json"
# The declaration tokens describe the selected overloads, independently of invocation via the accessor.
jq -e '
    [.methods[] | select(.name == "main") | .. | objects | select(.k? == "constructorDefinition"
        and .memberRef.declaringType.name == "scope.friendfields.PublicRestricted")
        | .memberRef | [.assembly, .name, [.parameterTypes[].name]]]
        == [["ScopeLibrary", ".ctor", ["System.Int32"]], ["ScopeLibrary", ".ctor", ["System.String"]]]
    and ([.methods[] | select(.ret.name? == "scope.friendfields.PublicRestricted"
        and [.params[].type.name] == ["System.Int32"] and any(.attrs[]?;
            .attr.name == "System.Runtime.CompilerServices.UnsafeAccessorAttribute" and .args[0].value == 0))
        | .localMethodDefinitionSlot] as $accessors | ($accessors | length) == 1
        and any(.methods[] | .. | objects; .k? == "callStatic" and .localMethodDefinitionSlot == $accessors[0]))
' "$fields/cir/FieldClient.cir.json" >/dev/null
need_tool ilemit
runtime_refs=$(refset_join "$STDLIB_RT_DLL" "$scope_outputs/library/ScopeLibrary.dll")
dotnet "$ILEMIT_DLL" "$fields" ScopeFieldClient --compile-refs "$compile_refs" --runtime-refs "$runtime_refs" \
    --target-framework-moniker "$DOTKT_TARGET_FRAMEWORK_MONIKER" "$fields/cir/"*.cir.json
write_runtimeconfig "$fields" ScopeFieldClient
cp "$STDLIB_RT_DLL" "$scope_outputs/library/ScopeLibrary.dll" "$fields/"
dotnet "$fields/ScopeFieldClient.dll"
if DOTKT_DECLARATION_MODULE=ScopeFieldClient "$KOTC" "$fixture/FieldClient.kt" -classpath "$base:$public:$friend" \
    -d "$fields/not-friend" >"$fields/not-friend.log" 2>&1; then
    die "internal fields or constructor unexpectedly accessible without a friend path"
fi
grep -q "cannot access.*initial.*it is internal" "$fields/not-friend.log"
grep -q "cannot access.*mutable.*it is internal" "$fields/not-friend.log"
# Without the internal Int constructor, only the public String overload is visible.
grep -Eq 'INITIALIZER_TYPE_MISMATCH:.*expected.*Int.*PublicRestricted.*actual.*String.*PublicRestricted' "$fields/not-friend.log"

if "$KOTC" "$fixture/IncompleteChoice.kt" -classpath "$base:$friend:$public" \
    -d "$output/incomplete-choice" >"$output/incomplete-choice.log" 2>&1; then
    die "when incorrectly considered exhaustive after projecting a sealed classifier"
fi
grep -Eq 'exhaustive.*SecondChoice' "$output/incomplete-choice.log"

# A selected projected classifier can legitimately keep its logical FIR key.
# An earlier ordinary metadata KLIB must not be another declaration for that key.
classifiers="$fixture/classifiers"
mkdir -p "$output/classifiers"
java -cp "${KOTC%/bin/kotc}/lib/*" org.jetbrains.kotlin.cli.metadata.KotlinMetadataCompiler \
    -Xmetadata-klib -module-name OrdinaryClassifiers -classpath "$FE_KLIB" \
    -d "$output/classifiers/ordinary.klib" "$classifiers/Ordinary.kt"
DOTKT_BUILD_KLIB=1 DOTKT_DECLARATION_MODULE=SelectedClassifiers "$KOTC" "$classifiers/Projected.kt" \
    -no-stdlib -module-name SelectedClassifiers -classpath "$FE_KLIB" -d "$output/classifiers/selected.klib"
for order in selected-only ordinary-first selected-first; do
    case "$order" in
        selected-only) deps=selected.klib ;;
        ordinary-first) deps="ordinary.klib:$output/classifiers/selected.klib" ;;
        selected-first) deps="selected.klib:$output/classifiers/ordinary.klib" ;;
    esac
    "$KOTC" "$classifiers/Consumer.kt" -no-stdlib \
        -classpath "$FE_KLIB:$output/classifiers/$deps" \
        -d "$output/classifiers/$order" -P plugin:dotkt:bir-format=json
    jq -e '[.. | objects | select(.method? == "selected") | .target.ownerType] as $owners
        | ([$owners[].name] | sort) == ["scope.classifiers.AliasTarget", "scope.classifiers.Peer", "scope.classifiers.Peer",
            "scope.classifiers.Peer.Nested", "scope.classifiers.Peer.Nested"]
          and all($owners[]; .kotlinAssembly == "SelectedClassifiers")' \
        "$output/classifiers/$order/Consumer.bir.json" >/dev/null
done
for order in ordinary-first selected-first; do
    cmp "$output/classifiers/selected-only/Consumer.bir.json" "$output/classifiers/$order/Consumer.bir.json"
done
cp "$output/classifiers/selected.klib" "$output/classifiers/copied.klib"
"$KOTC" "$classifiers/Consumer.kt" -no-stdlib \
    -classpath "$FE_KLIB:$output/classifiers/selected.klib:$output/classifiers/copied.klib" \
    -d "$output/classifiers/selected-copy" -P plugin:dotkt:bir-format=json
cmp "$output/classifiers/selected-only/Consumer.bir.json" "$output/classifiers/selected-copy/Consumer.bir.json"

# Local declarations win unqualified source lookup, but cannot rebind a
# projected function's already-selected return classifier or typealias.
DOTKT_DECLARATION_MODULE=LocalNamesake "$KOTC" "$classifiers/LocalNamesake.kt" -no-stdlib \
    -classpath "$FE_KLIB:$output/classifiers/ordinary.klib:$output/classifiers/selected.klib" \
    -d "$output/classifiers/local-namesake" -P plugin:dotkt:bir-format=json
jq -e '[.. | objects | select(.method? == "local" or .method? == "selected") | .target.ownerType + {method}]
    | group_by(.method) as $calls
    | all($calls[]; ([.[].name] | sort) == ["scope.classifiers.AliasTarget", "scope.classifiers.Peer", "scope.classifiers.Peer.Nested"])
      and all($calls[][]; .kotlinAssembly == (if .method == "selected" then "SelectedClassifiers" else null end))
      and ([$calls[][]] | length) == 6' "$output/classifiers/local-namesake/LocalNamesake.bir.json" >/dev/null

# A public constructor or member still needs a CLR-accessible declaring TypeDef.
declaring="$output/friend-declaring-type"
DOTKT_DECLARATION_MODULE=ScopeDeclaringTypeClient "$KOTC" "$fixture/DeclaringTypeClient.kt" -classpath "$base:$public:$friend" \
    "-Xfriend-paths=$friend" -d "$declaring/bir" -P plugin:dotkt:bir-format=json
dotnet "$BIR2CIR_DLL" "$declaring/cir" --cir-format=json --compile-refs "$compile_refs" \
    "$declaring/bir/DeclaringTypeClient.bir.json"
jq -e 'any(.. | objects; .k? == "new" and .memberRef.declaringType.name? == "scope.friendowner.PublicOwner"
    and .memberRef.assembly == "ScopeLibrary")' "$declaring/cir/DeclaringTypeClient.cir.json" >/dev/null
need_tool ilemit
declaring_runtime_refs=$(refset_join "$STDLIB_RT_DLL" "$scope_outputs/library/ScopeLibrary.dll")
dotnet "$ILEMIT_DLL" "$declaring" ScopeDeclaringTypeClient --compile-refs "$compile_refs" --runtime-refs "$declaring_runtime_refs" \
    --target-framework-moniker "$DOTKT_TARGET_FRAMEWORK_MONIKER" "$declaring/cir/"*.cir.json
write_runtimeconfig "$declaring" ScopeDeclaringTypeClient
cp "$STDLIB_RT_DLL" "$scope_outputs/library/ScopeLibrary.dll" "$declaring/"
dotnet "$declaring/ScopeDeclaringTypeClient.dll"
if DOTKT_DECLARATION_MODULE=ScopeDeclaringTypeClient "$KOTC" "$fixture/DeclaringTypeClient.kt" -classpath "$base:$public:$friend" \
    -d "$declaring/not-friend" >"$declaring/not-friend.log" 2>&1; then
    die "internal declaring type unexpectedly accessible without a friend path"
fi
grep -q "cannot access.*HiddenOwner.*it is internal" "$declaring/not-friend.log"
