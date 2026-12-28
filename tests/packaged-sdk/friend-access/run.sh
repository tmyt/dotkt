#!/usr/bin/env bash
# KotlinFriend and an exact CLR friend grant are independent.
set -euo pipefail
fixture="$(cd "$(dirname "$0")" && pwd)"
config=$1 version=$2 work=$3
mkdir -p "$work"
cp "$config" "$work/nuget.config"
cd "$work"
cat > global.json <<EOF
{"sdk":{"version":"10.0.100","rollForward":"latestFeature"},"msbuild-sdks":{"DotKt.Sdk":"$version"}}
EOF
for variant in friend wrong-grant no-grant; do
    mkdir -p "$variant"
    cp -R "$fixture/library" "$variant/"
done
cp -R "$fixture/client" friend/

single_case() {
    local directory=$1 source=$2 access=$3
    mkdir -p "$directory"
    cp "$fixture/client/Client.ktproj" "$fixture/client/$source.kt" "$directory/"
    printf 'fun main() { println(%s()) }\n' "$access" > "$directory/Use.kt"
}
single_case wrong-grant/owner Owner hiddenOwner
single_case wrong-grant/argument Argument hiddenArgument
single_case no-grant/client Owner hiddenOwner

client="friend/client/Client.ktproj"
dotnet build "$client" --nologo
dotnet msbuild "$client" -nologo -getTargetResult:DotKtResolveFrontendClasspath \
    | jq -e '[.TargetResults.DotKtResolveFrontendClasspath.Items[] | select(.KotlinFriend == "true")]
        | length == 1 and (.[0] | .Kind == "Reference"
            and (.Identity | startswith("/") and endswith(".klib"))
            and (.SourceAssembly | endswith("/obj/Debug/net8.0/ref/FriendLibrary.dll")))'
result="$(dotnet friend/client/bin/Debug/net8.0/FriendClient.dll)"
if [[ "$result" != $'42\n42' ]]; then
    printf 'Expected both generic friend accesses to return 42, got:\n%s\n' "$result" >&2
    exit 1
fi

# Only the Kotlin side changes here; the referenced producer still grants CLR access.
if dotnet build "$client" --no-restore -p:DisableKotlinFriend=true --nologo > nonfriend.log 2>&1; then
    echo 'Kotlin internal declarations were accepted without KotlinFriend.' >&2
    exit 1
fi
if ! grep -Eq 'error INVISIBLE_REFERENCE:.*GenericSecret' nonfriend.log ||
   ! grep -Eq 'error INVISIBLE_REFERENCE:.*makeSecret' nonfriend.log; then
    cat nonfriend.log >&2
    exit 1
fi

# The grant names the project stem, not the assembly being emitted. Test each
# access on its own so the first diagnostic cannot hide the second.
expect_wrong_grant() {
    local variant=$1 missing=$2 log="wrong-$1.log"
    if dotnet build "wrong-grant/$variant/Client.ktproj" -p:WrongFriendGrant=true --nologo > "$log" 2>&1; then
        echo "Generic friend access ($variant) was accepted with a grant to the wrong CLR assembly." >&2
        exit 1
    fi
    local arity='(`[0-9]+)?'
    if ! grep -Eq "DOTKTFRIEND001: Generic access to 'friendaccess\.${missing}${arity}' requires CLR friendship\. Add <InternalsVisibleTo Include=\"FriendClient\" /> to the 'FriendLibrary' project" "$log"; then
        cat "$log" >&2
        exit 1
    fi
}
expect_wrong_grant owner GenericSecret
expect_wrong_grant argument Secret

# .NET 10 can use a generic accessor on the internal owner without a CLR grant.
dotnet build no-grant/client/Client.ktproj -p:FriendTargetFramework=net10.0 -p:NoFriendGrant=true --nologo
result="$(dotnet exec no-grant/client/bin/Debug/net10.0/FriendClient.dll)"
if [[ "$result" != 42 ]]; then
    printf 'Expected generic friend access without a CLR grant to return 42, got:\n%s\n' "$result" >&2
    exit 1
fi
