#!/usr/bin/env bash
# Called with the current frontend and matched stdlib artifacts by the target-universe gate.
source "$(cd "$(dirname "$0")/../../.." && pwd)/scripts/lib.sh"
out=$(realpath -m "${1:?output directory required}")
compiler=${2:?kotc required}
frontend_klib=${3:?stdlib KLIB required}
stdlib_ref=${4:?stdlib reference image required}
stdlib_rt=${5:?stdlib runtime image required}
here="$ROOT/tests/ir/backend-session"
mkdir -p "$out"
need_dotnet_reference_sets
need_tool dll2klib

references=("${FRAMEWORK_COMPILE_REF_PATHS[@]}" "$stdlib_ref" "$stdlib_rt")
refs="$(refset_join "${references[@]}")"
printf '%s\n' "${references[@]}" > "$out/references.txt"
printf '%s\n' '{"outputType":"Library","deterministic":true,"attributes":[{"type":"System.Runtime.CompilerServices.InternalsVisibleToAttribute","value":"SessionClient"}]}' > "$out/provider-options.json"
sed -e 's/FirstSelection/SecondSelection/' -e 's/"first:"/"second:"/' "$here/Provider.kt" > "$out/Provider.kt"
for version in first second; do
    provider="$here/Provider.kt"
    if [[ "$version" == second ]]; then provider="$out/Provider.kt"; fi
    dir="$out/$version"
    DOTKT_DECLARATION_MODULE=SessionProvider "$compiler" "$provider" -no-stdlib -classpath "$frontend_klib" -d "$dir/bir"
    dotnet "$BIR2CIR_DLL" "$dir/cir" --compile-refs "$refs" "$dir/bir/Provider.bir.msgpack"
    dotnet "$ILEMIT_DLL" "$dir" SessionProvider --compile-refs "$refs" --runtime-refs "$stdlib_rt" \
        --assembly-options "$out/provider-options.json" "$dir"/cir/*.cir.msgpack
done

# Kotlin friend visibility and the CLR friend grant let the consumer name and call the internal generic member.
project_provider() {
    printf '%s\n' "${references[@]}" "$out/$1/SessionProvider.dll" > "$out/references-$1.rsp"
    dotnet "$DLL2KLIB_DLL" --out "$out/klib" --jobs 2 \
        @"$out/references-$1.rsp" > "$out/projection-$1.log"
}
friend="$out/klib/SessionProvider.klib"
compile_client() {
    DOTKT_DECLARATION_MODULE=SessionClient "$compiler" "$here/$1.kt" -no-stdlib \
        -classpath "$frontend_klib:$friend" "-Xfriend-paths=$friend" -d "$out/$2"
}
project_provider first
for variant in A B; do
    compile_client "$variant" "$variant"
done
DOTKT_DECLARATION_MODULE=SessionClient "$compiler" "$ROOT/tests/compile-fail/PInvokeUnsupportedType.kt" \
    -no-stdlib -classpath "$frontend_klib:$out/klib/System.Runtime.InteropServices.klib" -d "$out/failure"
project_provider second
compile_client A next-A-bir

dotnet run --project "$here/BackendSessionProbe.csproj" -c Release --no-launch-profile \
    --artifacts-path "$out/probe-build" -p:NuGetAudit=false -- \
    "$out" "$stdlib_rt" "$DOTKT_TARGET_FRAMEWORK_MONIKER"
jq -e 'any(.. | objects; .k? == "callStatic" and .memberRef.assembly? == "SessionProvider"
    and .memberRef.name? == "FirstSelection")' "$out/warm-A/cir/A.cir.json" >/dev/null
