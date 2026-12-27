#!/usr/bin/env bash
# Build the stdlib REFERENCE assembly (DotKt.Private.Stdlib.dll): compile the real pure-Kotlin stdlib
# (libraries/stdlib/{common,src,unsigned}/src + the clr/ actuals) in ref mode (bir2cir/ilemit
# `--build-stdlib=metadata`, no SUBSTITUTE — @Clr stays metadata) to BIR, then with --emit bir2cir -> ilemit. The ref is
# compile-time only (bir2cir's --compile-refs, sourcing the @ClrTypeAlias/@ClrIntrinsic labels), never loaded at
# runtime — fully substituted away at app-emit; the shipping RUNTIME assembly is DotKt.Stdlib.dll
# (build-stdlib-rt.sh). The 'Private' name marks it as an internal reference face, not an external
# artifact. Inputs: libraries/stdlib sources + kotc + the bir2cir/ilemit dlls. Outputs:
# build/clr-stdlib/{bir,cir,dll} + *.err logs. Framework declaration KLIBs supply the native types exposed by CLR
# actuals. The reference twin does not depend on the executable runtime stdlib.
source "$(dirname "$0")/lib.sh"

usage() {
	cat <<EOF
usage: $SCRIPT_NAME [--emit]
  --emit       also run bir2cir + ilemit to produce DotKt.Private.Stdlib.dll
               (default: frontend + BIR only, for fast triage)
  -h, --help   this help
Exits nonzero if any compiler stage fails or its required output is missing.
EOF
}

do_emit=0
while (( $# )); do
	case "$1" in
		--emit) do_emit=1; shift ;;
		-h|--help) usage; exit 0 ;;
		*) usage_error "unknown argument '$1'" ;;
	esac
done

OUT="$STDLIB_BUILD_ROOT/clr-stdlib"; BIR="$STDLIB_BUILD_ROOT/clr-stdlib-shared/bir"; CIR="$OUT/cir"; DLL="$OUT/dll"
need_kotc
rm -rf "$BIR"; mkdir -p "$BIR" "$OUT"

collect_stdlib_sources
stdlib_fragment_args
stdlib_reference_args
FLAGS=(-no-stdlib -Xallow-kotlin-package -Xexpect-actual-classes -Xstdlib-compilation -Xcollection-literals -Xreturn-value-checker=check -XXLanguage:+UnnamedLocalVariables -Xcommon-sources="$STDLIB_COMMON_CSV" $STDLIB_OPTIN)

info "kotc: ${#STDLIB_COMMON[@]} common + ${#STDLIB_SRC[@]} src + ${#STDLIB_UNSIGNED[@]} unsigned + ${#STDLIB_CLR[@]} clr -> BIR (ref mode)"
run_stdlib_stage "$OUT/kotc.err" "$KOTC" -P plugin:dotkt:bir-format=json \
	"${STDLIB_COMMON[@]}" "${STDLIB_SRC[@]}" "${STDLIB_UNSIGNED[@]}" "${STDLIB_CLR[@]}" \
	"${FLAGS[@]}" "${STDLIB_FRAGMENT_ARGS[@]}" "${STDLIB_REFERENCE_ARGS[@]}" -d "$BIR"
bir_count="$(ls "$BIR"/*.bir.json 2>/dev/null | wc -l)"
echo "BIR files: $bir_count"
(( bir_count > 0 )) || die "frontend produced no BIR (see $OUT/kotc.err)"

if (( do_emit )); then
	need_tool bir2cir; need_tool ilemit
	need_stdlib_reference_set
	rm -rf "$CIR" "$DLL"; mkdir -p "$CIR" "$DLL"
	info "bir2cir -> CIR (ref mode)"
	run_stdlib_stage "$OUT/bir2cir.err" dotnet "$BIR2CIR_DLL" "$CIR" --cir-format=json --compile-refs "$STDLIB_FRAMEWORK_COMPILE_REFS" --build-stdlib=metadata --configuration "$(stdlib_build_configuration)" \
		--target-framework-moniker "$STDLIB_TARGET_FRAMEWORK_MONIKER" \
		"$BIR"/*.bir.json
	echo "CIR files: $(ls "$CIR"/*.cir.json 2>/dev/null | wc -l)"
	info "ilemit(CIR) -> DotKt.Private.Stdlib.dll"
	run_stdlib_stage "$OUT/ilemit.err" dotnet "$ILEMIT_DLL" "$DLL" DotKt.Private.Stdlib --compile-refs "$STDLIB_FRAMEWORK_COMPILE_REFS" --runtime-refs "" --target-framework-moniker "$STDLIB_TARGET_FRAMEWORK_MONIKER" \
		--assembly-options "$STDLIB_ASSEMBLY_OPTIONS" --build-stdlib=metadata "$CIR"/*.cir.json | tail -2
	grep -vE '^\s+at ' "$OUT/ilemit.err" | grep -iE 'exception|KeyNot|unresolved|no matching' | head -3 || true
	[[ -f "$DLL/DotKt.Private.Stdlib.dll" ]] || die "DotKt.Private.Stdlib.dll was not emitted (see $OUT/ilemit.err)"
	ls -la "$DLL/DotKt.Private.Stdlib.dll"
	info "*** DotKt.Private.Stdlib.dll emitted ***"
fi
