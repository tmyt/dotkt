# Source from the prepared dll2klib e2e harness. Only the selected DLL's
# KLIB is visible to kotc, while bir2cir sees both same-named CLR TypeDefs.
verify_scoped_indexer_overrides() (
    local out="$OUT/scoped-indexer-overrides"
    local selected="$out/SelectedIndexers.dll" namesake="$out/NamesakeIndexers.dll"
    local klib="$OUT/consumer-klib" refs cir
    mkdir -p "$out"
    dotnet "$OUT/tools/transitive-reference/TransitiveReferenceGenerator.dll" \
        --scoped-indexers "$out" "$DOTNET_REFPACK_DIR"
    { sed -n '1,$p' "$OUT/consumer-references.rsp"; printf '%s\n' "$selected"; } > "$out/refs.rsp"
    dotnet "$OUT/tools/dll2klib.dll" --out "$klib" --jobs 0 @"$out/refs.rsp"
    "$KOTC" "$ROOT/tests/special/dll2klib-e2e/scoped-indexer-overrides.kt" -no-stdlib \
        -classpath "$consumer_classpath$KLIB_CP_SEP$klib/SelectedIndexers.klib" -d "$out/bir"
    local input="$out/bir/scoped-indexer-overrides.bir.json"
    jq -e '.types[] | select(.name == "SelectedOverride") | [.methods[].overrides[]? | select(.nativeMethodKey != null)]
        | length == 2 and all(.[]; .kind == "method" and .owner.name == "ScopedIndexers.Indexed"
            and .owner.assembly == "SelectedIndexers" and (.nativeMethodKey | length > 0))' "$input" >/dev/null \
        || die "the inherited indexer lost the selected CLR accessor"
    refs="$(refset_join "$FRAMEWORK_COMPILE_REFS" "$STDLIB_REF_DLL" "$STDLIB_RT_DLL" "$namesake" "$selected")"
    dotnet "$BIR2CIR_DLL" "$out/cir" --compile-refs "$refs" "$input"
    cir="$out/cir/scoped-indexer-overrides.cir.json"
    jq -e '.types[] | select(.name == "SelectedOverride") | [.methods[] | select(.override)] |
        (map(.name) | sort) == ["get_Selected","set_Selected"] and
        ([.[].body[]? | .. | objects | .memberRef? // empty
            | select(.assembly == "SelectedIndexers") | .name] | sort) == ["get_Selected","set_Selected"]' \
        "$cir" >/dev/null || die "the indexer override or super call lost its selected CLR slot"
    jq -e '[.types[] | select(.name == "InterfaceFirst" or .name == "BaseFirst") |
        .methods[] | select(.override)] |
        length == 2 and all(.[]; .name == "get_Selected" and
            [.clrInterfaceImpls[]?.memberRef | [.assembly, .name]] == [["SelectedIndexers", "get_Face"]])' \
        "$cir" >/dev/null || die "the class indexer and interface indexer must both be implemented"
    jq '(.types[] | select(.name == "SelectedOverride") | .methods[].overrides[]
        | select(.owner.assembly == "SelectedIndexers" and .nativeMethodKey != null) | .owner.assembly) = "NamesakeIndexers"' \
        "$input" > "$out/wrong-owner.bir.json"
    if dotnet "$BIR2CIR_DLL" "$out/wrong-owner" --compile-refs "$refs" "$out/wrong-owner.bir.json" \
        > "$out/wrong-owner.log" 2>&1; then
        die "a native override whose MethodDef key belongs to another assembly must not reach CIR"
    fi
    grep -Fq "is not declared on its selected owner" "$out/wrong-owner.log" \
        || die "mismatched native override was rejected outside the selected-method boundary"
    dotnet "$ILEMIT_DLL" "$out" ScopedIndexerOverrides \
        --compile-refs "$(refset_join "$FRAMEWORK_COMPILE_REFS" "$STDLIB_RT_DLL" "$namesake" "$selected")" \
        --runtime-refs "$(refset_join "$STDLIB_RT_DLL" "$selected")" \
        --target-framework-moniker "$DOTKT_TARGET_FRAMEWORK_MONIKER" "$out/cir/"*.cir.json
    cp "$STDLIB_RT_DLL" "$out/"
    write_runtimeconfig "$out" ScopedIndexerOverrides
    dotnet "$out/ScopedIndexerOverrides.dll"
    bash "$ROOT/tests/run-ilverify.sh" "$out/ScopedIndexerOverrides.dll"
)
