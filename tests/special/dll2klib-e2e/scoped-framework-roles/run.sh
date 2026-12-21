verify_scoped_framework_roles() (
    local out="$1" classpath="$2" dll2klib="$3"
    local fixture="$ROOT/tests/special/dll2klib-e2e/scoped-framework-roles"
    local provider="$out/provider/ScopedRoleProvider.dll" nominals="$out/provider/ScopedRoleNominals.dll"
    local refs runtime compile_classpath
    mkdir -p "$out/bir"
    dotnet build "$fixture/provider/Provider.csproj" -c Release -o "$out/provider" -v q
    refs="$(refset_join "$FRAMEWORK_COMPILE_REFS" "$STDLIB_REF_DLL" "$STDLIB_RT_DLL" "$provider" "$nominals")"
    runtime="$(refset_join "$STDLIB_RT_DLL" "$provider" "$nominals")"
    printf '%s\n' "${FRAMEWORK_COMPILE_REF_PATHS[@]}" "$provider" "$nominals" > "$out/references.rsp"
    dotnet "$dll2klib" --out "$out/klib" --jobs 4 @"$out/references.rsp"
    compile_classpath="$out/klib/ScopedRoleNominals.klib$KLIB_CP_SEP$classpath$KLIB_CP_SEP$out/klib/ScopedRoleProvider.klib"
    DOTKT_DECLARATION_MODULE=ScopedRoleConsumer "$KOTC" -P plugin:dotkt:bir-format=json "$fixture/Consumer.kt" -no-stdlib \
        -classpath "$compile_classpath" -d "$out/bir"
    if DOTKT_DECLARATION_MODULE=ScopedRoleNamesake "$KOTC" "$fixture/ArrayNameCollision.kt" -no-stdlib \
        -classpath "$compile_classpath" -d "$out/namesake" > "$out/namesake.log" 2>&1; then
        die "an array was treated as a subtype of a source type named System.Array"
    fi
    if ! grep -qi 'return type mismatch' "$out/namesake.log"; then
        sed -n '1,80p' "$out/namesake.log" >&2
        die "expected a return type mismatch for the array namesake"
    fi
    if DOTKT_DECLARATION_MODULE=ScopedRoleNominalArray "$KOTC" "$fixture/NominalArrayArgument.kt" -no-stdlib \
        -classpath "$compile_classpath" -d "$out/nominal-array" > "$out/nominal-array.log" 2>&1; then
        die "a Kotlin array was accepted for a different CLR System.Array TypeDef"
    fi
    if ! grep -qi 'argument type mismatch' "$out/nominal-array.log"; then
        sed -n '1,80p' "$out/nominal-array.log" >&2
        die "expected an argument type mismatch for the scoped array namesake"
    fi
    dotnet "$BIR2CIR_DLL" "$out/cir" --cir-format=json --compile-refs "$refs" "$out/bir/"*.bir.json
    dotnet "$ILEMIT_DLL" "$out/app" ScopedRoleConsumer --compile-refs "$refs" --runtime-refs "$runtime" \
        --target-framework-moniker "$DOTKT_TARGET_FRAMEWORK_MONIKER" "$out/cir/"*.cir.json
    cp "$STDLIB_RT_DLL" "$provider" "$nominals" "$out/app/"
    write_runtimeconfig "$out/app" ScopedRoleConsumer
    [[ "$(dotnet "$out/app/ScopedRoleConsumer.dll")" == "scoped framework roles: OK" ]] \
        || die "a scoped nominal type was projected as a framework role"
    bash "$ROOT/tests/run-ilverify.sh" "$out/app/ScopedRoleConsumer.dll"
)
