#!/usr/bin/env bash
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/../../.." && pwd)"
SCRIPT_NAME=native-function-pointer-diagnostics
source "$ROOT/scripts/lib.sh"
OUT="$ROOT/build/tests-native-function-pointers/diagnostics"
mkdir -p "$OUT"
need_dotnet_reference_sets
core_reference="$DOTNET_REFPACK_DIR/System.Runtime.dll"
dotnet run --project "$ROOT/tests/special/native-function-pointers/diagnostics/Diagnostics.csproj" -c Release -- \
    "$OUT/input" "$core_reference"
for name in NativeVararg NativeGeneric; do
    printf '%s\n' "$OUT/input/$name.dll" "$core_reference" > "$OUT/$name.rsp"
    if dotnet "$DLL2KLIB_DLL" --out "$OUT/$name-klib" @"$OUT/$name.rsp" > "$OUT/$name.log" 2>&1; then
        die "$name was projected without its unsupported-convention diagnostic"
    fi
    grep -q 'Unsupported generic/vararg/instance CLR function-pointer calling convention' "$OUT/$name.log" \
        || die "$name failed outside the supported-signature diagnostic boundary"
done
printf '%s\n' "$OUT/input/NativeModifiers.dll" "$core_reference" > "$OUT/modifiers.rsp"
dotnet "$DLL2KLIB_DLL" --out "$OUT/modifiers-klib" @"$OUT/modifiers.rsp"
separator=:
[[ "${OS:-}" != Windows_NT ]] || separator=';'
"$KOTC" "$ROOT/tests/special/native-function-pointers/unsupported.kt" -no-stdlib \
    -classpath "$FE_KLIB$separator$OUT/modifiers-klib/NativeModifiers.klib$separator$OUT/modifiers-klib/System.Runtime.klib" \
    -d "$OUT/bir"
if dotnet "$BIR2CIR_DLL" "$OUT/cir" \
    --compile-refs "$(refset_join "$FRAMEWORK_COMPILE_REFS" "$STDLIB_REF_DLL" "$STDLIB_RT_DLL" "$OUT/input/NativeModifiers.dll")" \
    "$OUT/bir/unsupported.bir.msgpack" > "$OUT/modifiers.log" 2>&1; then
    die "Unrepresentable custom-modifier order reached CIR without a diagnostic"
fi
grep -q 'required/optional native modifier order is not supported' "$OUT/modifiers.log" \
    || die "Native modifier order failed outside its representability diagnostic boundary"
"$KOTC" "$ROOT/tests/special/native-function-pointers/unsupported-box.kt" \
    "$ROOT/tests/special/native-function-pointers/unsupported-concat.kt" \
    "$ROOT/tests/special/native-function-pointers/unsupported-object.kt" \
    "$ROOT/tests/special/native-function-pointers/unsupported-pointer-cast.kt" \
    "$ROOT/tests/special/native-function-pointers/unsupported-safe-cast.kt" -no-stdlib \
    -classpath "$FE_KLIB$separator$ROOT/build/tests-native-function-pointers/klib/NativePointers.klib$separator$ROOT/build/tests-native-function-pointers/klib/System.Runtime.klib" \
    -d "$OUT/value-bir"
for name in box concat object safe-cast pointer-cast; do
    if dotnet "$BIR2CIR_DLL" "$OUT/$name-cir" \
        --compile-refs "$(refset_join "$FRAMEWORK_COMPILE_REFS" "$STDLIB_REF_DLL" "$STDLIB_RT_DLL" "$ROOT/tests/special/native-function-pointers/reference/obj/Release/net10.0/ref/NativePointers.dll")" \
        "$OUT/value-bir/unsupported-$name.bir.msgpack" > "$OUT/$name.log" 2>&1; then
        die "A native function pointer was admitted to an incompatible representation ($name)"
    fi
    grep -q 'native function-pointer value requires its exact signature' "$OUT/$name.log" \
        || die "Native $name failed outside its representation diagnostic boundary"
done
echo "Unsupported current native signatures: PASS"
