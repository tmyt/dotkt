#!/usr/bin/env bash
source "$(cd "$(dirname "$0")/../../.." && pwd)/scripts/lib.sh"
HERE="$ROOT/tests/special/clr-class"
OUT="$ROOT/build/clr-class"
mkdir -p "$OUT"
need_kotc
need_tool dll2klib
need_tool bir2cir
need_tool ilemit
need_fe_klib
need_stdlib_ref
need_stdlib_rt
need_dotnet_reference_sets
case "${OS:-}" in Windows_NT) cp_sep=';' ;; *) cp_sep=':' ;; esac

dotnet build "$HERE/Stock.csproj" -c Release -o "$OUT/stock" --nologo -v:q
dotnet build "$HERE/Inspect.csproj" -c Release -o "$OUT/inspect" --nologo -v:q
stock="$OUT/stock/Stock.dll"
impl="$OUT/impl/Mixed.dll"
ref="$OUT/ref/Mixed.dll"

lowering_refs="$(refset_join "$FRAMEWORK_COMPILE_REFS" "$STDLIB_REF_DLL" "$STDLIB_RT_DLL")"
emission_refs="$(refset_join "$FRAMEWORK_COMPILE_REFS" "$STDLIB_RT_DLL")"
classpath() {
    local dll="$1" view="$2" klib
    local -a references=("${FRAMEWORK_COMPILE_REF_PATHS[@]}" "$STDLIB_REF_DLL" "$STDLIB_RT_DLL")
    if [[ -n "$dll" ]]; then references+=("$dll"); fi
    mkdir -p "$view"
    printf '%s\n' "${references[@]}" > "$view/references.rsp"
    dotnet "$DLL2KLIB_DLL" --out "$view/klibs" --jobs 0 @"$view/references.rsp" > "$view/projection.log" || return
    printf '%s' "$FE_KLIB"
    while IFS= read -r klib; do printf '%s%s' "$cp_sep" "$klib"; done < <(
        find "$view/klibs" -maxdepth 1 -name '*.klib' -type f | LC_ALL=C sort)
}

project() {
    local dir="$1" cp="$2" compile_dll="$3"
    shift 3
    mkdir -p "$dir/bir" "$dir/cir"
    "$KOTC" "$@" -no-stdlib -classpath "$cp" -d "$dir/bir"
    dotnet "$BIR2CIR_DLL" "$dir/cir" --compile-refs "$(refset_join "$lowering_refs" "$compile_dll")" "$dir/bir/"*.bir.msgpack
}

emit_and_run() {
    local dir="$1" compile_dll="$2" implementation_dll="$3" expected="$4"
    dotnet "$ILEMIT_DLL" "$dir" Consumer --compile-refs "$(refset_join "$emission_refs" "$compile_dll")" \
        --runtime-refs "$(refset_join "$STDLIB_RT_DLL" "$implementation_dll")" \
        --target-framework-moniker "$DOTKT_TARGET_FRAMEWORK_MONIKER" "$dir/cir/"*.cir.msgpack
    write_runtimeconfig "$dir" Consumer
    cp "$STDLIB_RT_DLL" "$dir"
    if [[ -n "$implementation_dll" ]]; then cp "$implementation_dll" "$dir"; fi
    local actual
    actual="$(dotnet "$dir/Consumer.dll")"
    [[ "$actual" == "$expected" ]] || die "$dir: unexpected consumer output: $actual"
}

base_cp="$(classpath '' "$OUT/local")"
project "$OUT/local" "$base_cp" '' "$HERE/Producer.kt" "$HERE/Consumer.kt"
mkdir -p "$OUT/ref"
# FIR fragments and their declaration bindings belong to the compilation as
# a whole. Build the standalone library independently of the local consumer.
project "$OUT/producer" "$base_cp" '' "$HERE/Producer.kt"
dotnet "$ILEMIT_DLL" "$OUT/impl" Mixed --compile-refs "$emission_refs" --runtime-refs "$STDLIB_RT_DLL" \
    --reference-assembly "$ref" "$OUT/producer/cir/"*.cir.msgpack
emit_and_run "$OUT/local" '' '' ORDINARY_CLR_CLASS_OK
dotnet "$OUT/inspect/Inspect.dll" "$stock"
dotnet "$OUT/inspect/Inspect.dll" "$impl"
dotnet "$OUT/inspect/Inspect.dll" "$ref" "$DOTNET_REFPACK_DIR"

for view in stock ref impl; do
    case "$view" in
        stock) compile_dll="$stock"; implementation_dll="$stock" ;;
        ref) compile_dll="$ref"; implementation_dll="$impl" ;;
        impl) compile_dll="$impl"; implementation_dll="$impl" ;;
    esac
    consumer="$OUT/$view/consumer"
    cp="$(classpath "$compile_dll" "$consumer")"
    project "$consumer" "$cp" "$compile_dll" "$HERE/Consumer.kt"
    emit_and_run "$consumer" "$compile_dll" "$implementation_dll" ORDINARY_CLR_CLASS_OK
    if [[ "$view" == ref ]]; then
        neighbor="$OUT/ref/kotlin-neighbor"
        project "$neighbor" "$cp" "$ref" "$HERE/NeighborConsumer.kt"
        emit_and_run "$neighbor" "$ref" "$impl" KOTLIN_NEIGHBOR_OK
    fi
done

cp "$STDLIB_RT_DLL" "$OUT/impl"
bash "$ROOT/tests/run-ilverify.sh" "$impl" "$OUT/ref/consumer/Consumer.dll" "$OUT/ref/kotlin-neighbor/Consumer.dll"
info 'PASS ordinary CLR class ABI and mixed Kotlin assembly round trip'
