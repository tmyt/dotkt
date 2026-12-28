#!/usr/bin/env bash
# A Kotlin friend path and an exact CLR friend grant are independent.
set -euo pipefail
fixture="$(cd "$(dirname "$0")" && pwd)"
config=$1 version=$2 work=$3
mkdir -p "$work"
cp "$config" "$work/nuget.config"
cd "$work"
cat > global.json <<EOF
{"sdk":{"version":"10.0.100","rollForward":"latestFeature"},"msbuild-sdks":{"DotKt.Sdk":"$version"}}
EOF
for variant in friend wrong-grant; do
    mkdir -p "$variant"
    cp -R "$fixture/client" "$fixture/library" "$variant/"
done

client="friend/client/Client.ktproj"
dotnet build "$client" --nologo
dotnet msbuild "$client" -nologo -t:DotKtResolveReferenceSets -getItem:_DotKtCompileReference \
    | jq -e 'any(.Items._DotKtCompileReference[]; .FullPath | endswith("/obj/Debug/net8.0/ref/FriendLibrary.dll"))'
result="$(dotnet friend/client/bin/Debug/net8.0/FriendClient.dll)"
if [[ "$result" != $'42\n42' ]]; then
    printf 'Expected both generic friend accesses to return 42, got:\n%s\n' "$result" >&2
    exit 1
fi

# Only the Kotlin side changes here; the referenced producer still grants CLR access.
if dotnet build "$client" --no-restore -p:DisableKotlinFriend=true --nologo > nonfriend.log 2>&1; then
    echo 'Kotlin internal declarations were accepted without -Xfriend-paths.' >&2
    exit 1
fi
if ! grep -Eq 'error INVISIBLE_REFERENCE:.*GenericSecret' nonfriend.log ||
   ! grep -Eq 'error INVISIBLE_REFERENCE:.*makeSecret' nonfriend.log; then
    cat nonfriend.log >&2
    exit 1
fi

# The grant names the project stem, not the assembly being emitted.
if dotnet build wrong-grant/client/Client.ktproj -p:WrongFriendGrant=true --nologo > wrong-grant.log 2>&1; then
    echo 'Generic friend access was accepted with a grant to the wrong CLR assembly.' >&2
    exit 1
fi
if ! grep -Eq 'DOTKTFRIEND001:.*InternalsVisibleTo.*FriendClient' wrong-grant.log; then
    cat wrong-grant.log >&2
    exit 1
fi
