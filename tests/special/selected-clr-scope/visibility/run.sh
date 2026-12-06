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
        "$output/relay/ScopeRelay.dll" "${FRAMEWORK_COMPILE_REF_PATHS[@]}")

public="$output/klibs/ScopePublic.klib"
friend="$output/klibs/ScopeLibrary.klib"
base="$FE_KLIB"
for klib in "$output/klibs/"*.klib; do
    case "$klib" in "$public"|"$friend") ;; *) base="$base:$klib" ;; esac
done
for order in friend-first public-first; do
    if [[ "$order" == friend-first ]]; then pair="$friend:$public"; else pair="$public:$friend"; fi
    cp="$base:$pair"
    DOTKT_DECLARATION_MODULE=ScopeClient "$KOTC" "$fixture/Client.kt" -classpath "$cp" \
        "-Xfriend-paths=$friend" -d "$output/$order" -P plugin:dotkt:bir-format=json
    jq -e '[.. | objects | select(.method? == "marker" or .method? == "NativeMarker") |
        [.method, .ownerType.kotlinAssembly, .ownerType.assembly]] ==
        [["marker", "ScopeLibrary", null], ["NativeMarker", null, "ScopePublic"], ["NativeMarker", null, "ScopePublic"]]' \
        "$output/$order/Client.bir.json" >/dev/null
    DOTKT_DECLARATION_MODULE=ScopeClient "$KOTC" "$fixture/Ordinary.kt" -classpath "$cp" \
        -d "$output/$order" -P plugin:dotkt:bir-format=json
done
cmp "$output/"{friend-first,public-first}/Client.bir.json
cmp "$output/"{friend-first,public-first}/Ordinary.bir.json
DOTKT_DECLARATION_MODULE=ScopeClient "$KOTC" "$fixture/Common.kt" "$fixture/Platform.kt" \
    -classpath "$base:$public:$friend" "-Xcommon-sources=$fixture/Common.kt" \
    -Xmulti-platform -Xexpect-actual-classes -d "$output/mpp" -P plugin:dotkt:bir-format=json
jq -e '.methods[] | select(.name == "dependencyAuthoredValue")
    | [.. | objects | select(.t? == "fqn" and .name? == "ScopeCase.Authored`2")] as $types
    | ($types | length) > 0 and all($types[]; .kotlinAssembly == "ScopeLibrary")' \
    "$output/mpp/Common.bir.json" >/dev/null
jq -e '.methods[] | select(.name == "localAuthoredValue")
    | [.. | objects | select(.t? == "fqn" and .name? == "ScopeCase.Authored")] as $types
    | ($types | length) > 0 and all($types[]; .kotlinAssembly == null and .assembly == null)' \
    "$output/mpp/Platform.bir.json" >/dev/null
if DOTKT_DECLARATION_MODULE=Unrelated "$KOTC" "$fixture/Client.kt" -classpath "$base:$friend:$public" \
    -d "$output/not-friend" -P plugin:dotkt:bir-format=json >"$output/not-friend.log" 2>&1; then
    die "friend alias unexpectedly accessible without a friend path"
fi
grep -q "cannot access.*it is internal" "$output/not-friend.log"
