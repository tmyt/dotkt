#!/usr/bin/env bash
set -euo pipefail
fixture=$(cd "$(dirname "$0")" && pwd)
source "$fixture/../../../../scripts/lib.sh"
public="$1/public/ScopePublic.dll"
shadow="$1/shadow/ScopeShadow.dll"
output="$1/constraints"
mkdir -p "$output"
need_dotnet_reference_sets
dotnet "$DLL2KLIB_DLL" --out "$output/klibs" \
    @<(printf '%s\n' "$public" "$shadow" "$STDLIB_REF_DLL" "$STDLIB_RT_DLL" "${FRAMEWORK_COMPILE_REF_PATHS[@]}")
classpath="$FE_KLIB"
for klib in "$output/klibs/"*.klib; do classpath+=":$klib"; done
DOTKT_DECLARATION_MODULE=SelectedConstraints "$KOTC" -no-stdlib -module-name SelectedConstraints \
    -classpath "$classpath" -d "$output/bir" -P plugin:dotkt:bir-format=json "$fixture/Accepted.kt" "$fixture/Rejected.kt"
base=$(refset_join "$STDLIB_REF_DLL" "$STDLIB_RT_DLL" "$FRAMEWORK_COMPILE_REFS")
for order in public-first shadow-first; do
    if [[ "$order" == public-first ]]; then refs=$(refset_join "$base" "$public" "$shadow")
    else refs=$(refset_join "$base" "$shadow" "$public"); fi
    dotnet "$BIR2CIR_DLL" "$output/$order" --compile-refs "$refs" "$output/bir/Accepted.bir.json"
    if dotnet "$BIR2CIR_DLL" "$output/reject-$order" --compile-refs "$refs" "$output/bir/Rejected.bir.json" > "$output/$order.log" 2>&1; then
        die "the selected Ticket cannot satisfy new() through a namesake declaration ($order)"
    fi
    grep -Eq "ScopedConstraints.ConstraintApi.Create.*ScopedConstraints.Ticket.*requires a public parameterless constructor" "$output/$order.log"
done
cmp "$output/"{public-first,shadow-first}/Accepted.cir.json
