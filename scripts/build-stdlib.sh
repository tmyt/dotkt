#!/usr/bin/env bash
# UNIFIED stdlib build (#66): ONE kotc frontend run producing a SHARED, substitute-independent BIR, then BOTH the
# REFERENCE (DotKt.Private.Stdlib.dll) and RUNTIME (DotKt.Stdlib.dll) assemblies emitted from that same BIR by bir2cir
# + ilemit. Since #66 kotc no longer reads DOTKT_STDLIB_SUBSTITUTE / DOTKT_STRIP_METADATA — the ref/rt divergence (BCL
# substitution, the kotlin.Comparable-bound + `in`-variance drops, the metadata strip, body-squash) is ENTIRELY
# bir2cir's + ilemit's — so the frontend runs exactly once and its BIR is cacheable/shared. This supersedes the
# separate build-stdlib-ref.sh + build-stdlib-rt.sh (each of which ran its own kotc); those remain until the gate
# confirms this unified path. Outputs to the CANONICAL locations (STDLIB_REF_DLL / STDLIB_RT_DLL) so all downstream
# consumers (dotkt.sh, verify-*.sh) find them unchanged. See docs/architecture.md.
source "$(dirname "$0")/lib.sh"

usage() {
	cat <<EOF
usage: $SCRIPT_NAME [--emit]
  --emit       also run bir2cir + ilemit to produce BOTH DotKt.Private.Stdlib.dll and DotKt.Stdlib.dll
               (default: ONE kotc frontend run producing the shared BIR only, for fast triage)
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

SHARED="$STDLIB_BUILD_ROOT/clr-stdlib-shared"; BIR="$SHARED/bir"
REF_OUT="$STDLIB_BUILD_ROOT/clr-stdlib";    REF_CIR="$REF_OUT/cir"; REF_DLL="$REF_OUT/dll"
RT_OUT="$STDLIB_BUILD_ROOT/clr-stdlib-rt";  RT_CIR="$RT_OUT/cir";   RT_DLL="$RT_OUT/dll"
need_kotc
rm -rf "$BIR"; mkdir -p "$BIR"

collect_stdlib_sources
stdlib_fragment_args
stdlib_reference_args
FLAGS=(-no-stdlib -Xallow-kotlin-package -Xexpect-actual-classes -Xstdlib-compilation -Xcollection-literals -Xreturn-value-checker=check -XXLanguage:+UnnamedLocalVariables -Xcommon-sources="$STDLIB_COMMON_CSV" $STDLIB_OPTIN)

# ONE frontend run — substitute-independent (kotc ignores SUBSTITUTE/STRIP since #66). This single BIR feeds BOTH the
# ref and rt emits below.
info "kotc (ONE run): ${#STDLIB_COMMON[@]} common + ${#STDLIB_SRC[@]} src + ${#STDLIB_UNSIGNED[@]} unsigned + ${#STDLIB_CLR[@]} clr -> SHARED BIR"
run_stdlib_stage "$SHARED/kotc.err" "$KOTC" -P plugin:dotkt:bir-format=json \
	"${STDLIB_COMMON[@]}" "${STDLIB_SRC[@]}" "${STDLIB_UNSIGNED[@]}" "${STDLIB_CLR[@]}" \
	"${FLAGS[@]}" "${STDLIB_FRAGMENT_ARGS[@]}" "${STDLIB_REFERENCE_ARGS[@]}" -d "$BIR"
bir_count="$(ls "$BIR"/*.bir.json 2>/dev/null | wc -l)"
echo "BIR files: $bir_count"
(( bir_count > 0 )) || die "frontend produced no BIR (see $SHARED/kotc.err)"

if (( do_emit )); then
	need_tool bir2cir; need_tool ilemit
	need_stdlib_reference_set

	# --- REFERENCE assembly (DotKt.Private.Stdlib.dll): bir2cir refBuild (kotlin.* verbatim + @Clr metadata, bodies
	#     squashed to `throw`) -> ilemit. Self-contained (no runtime ref).
	rm -rf "$REF_CIR" "$REF_DLL"; mkdir -p "$REF_CIR" "$REF_DLL"
	info "REF: bir2cir -> CIR"
	run_stdlib_stage "$REF_OUT/bir2cir.err" dotnet "$BIR2CIR_DLL" "$REF_CIR" --cir-format=json --compile-refs "$STDLIB_FRAMEWORK_COMPILE_REFS" --build-stdlib=metadata --configuration "$(stdlib_build_configuration)" \
		--target-framework-moniker "$STDLIB_TARGET_FRAMEWORK_MONIKER" \
		"$BIR"/*.bir.json
	echo "REF CIR files: $(ls "$REF_CIR"/*.cir.json 2>/dev/null | wc -l)"
	info "REF: ilemit -> DotKt.Private.Stdlib.dll"
	run_stdlib_stage "$REF_OUT/ilemit.err" dotnet "$ILEMIT_DLL" "$REF_DLL" DotKt.Private.Stdlib --compile-refs "$STDLIB_FRAMEWORK_COMPILE_REFS" --runtime-refs "" --target-framework-moniker "$STDLIB_TARGET_FRAMEWORK_MONIKER" \
		--assembly-options "$STDLIB_ASSEMBLY_OPTIONS" --build-stdlib=metadata "$REF_CIR"/*.cir.json | tail -2
	grep -vE '^\s+at ' "$REF_OUT/ilemit.err" | grep -iE 'exception|KeyNot|unresolved|no matching' | head -3 || true
	[[ -f "$REF_DLL/DotKt.Private.Stdlib.dll" ]] || die "DotKt.Private.Stdlib.dll was not emitted (see $REF_OUT/ilemit.err)"
	info "*** DotKt.Private.Stdlib.dll emitted ***"

	# --- RUNTIME assembly (DotKt.Stdlib.dll): bir2cir substitute (@Clr ACTIVE — BCL substitution, Comparable-bound +
	#     `in`-variance drops), reading the JUST-BUILT ref.dll for the @ClrTypeAlias/@ClrIntrinsic labels -> ilemit
	#     (metadata-stripped). Same SHARED BIR as the ref emit above.
	rm -rf "$RT_CIR" "$RT_DLL"; mkdir -p "$RT_CIR" "$RT_DLL"
	rt_compile_refs="$(refset_join "$STDLIB_FRAMEWORK_COMPILE_REFS" "$STDLIB_REF_DLL")"
	info "RT: bir2cir (substitute) -> CIR"
	run_stdlib_stage "$RT_OUT/bir2cir.err" dotnet "$BIR2CIR_DLL" "$RT_CIR" --cir-format=json --compile-refs "$rt_compile_refs" --build-stdlib=runtime --configuration "$(stdlib_build_configuration)" \
		--target-framework-moniker "$STDLIB_TARGET_FRAMEWORK_MONIKER" \
		"$BIR"/*.bir.json | tail -1
	echo "RT CIR files: $(ls "$RT_CIR"/*.cir.json 2>/dev/null | wc -l)"
	info "RT: ilemit (substitute) -> DotKt.Stdlib.dll"
	run_stdlib_stage "$RT_OUT/ilemit.err" dotnet "$ILEMIT_DLL" "$RT_DLL" DotKt.Stdlib --compile-refs "$STDLIB_FRAMEWORK_COMPILE_REFS" --runtime-refs "" --target-framework-moniker "$STDLIB_TARGET_FRAMEWORK_MONIKER" \
		--assembly-options "$STDLIB_ASSEMBLY_OPTIONS" --build-stdlib=runtime "$RT_CIR"/*.cir.json | tail -2
	grep -vE '^\s+at ' "$RT_OUT/ilemit.err" | grep -iE 'exception|error|unresolved|no matching|not found|cannot' | head -3 || true
	[[ -f "$RT_DLL/DotKt.Stdlib.dll" ]] || die "DotKt.Stdlib.dll was not emitted (see $RT_OUT/ilemit.err)"
	dotnet "$BIR2CIR_DLL" --link-stdlib "$STDLIB_REF_DLL" "$STDLIB_RT_DLL"
	# The frontend KLIB needs these very rows. Rebuilding only the reference
	# image would invalidate both the KLIB bindings and the paired runtime map.
	_toolstamp_ref > "$STDLIB_REF_DLL.toolstamp"
	_toolstamp_rt > "$STDLIB_RT_DLL.toolstamp"
	info "*** DotKt.Stdlib.dll emitted ***"
	info "*** unified stdlib build complete (ONE kotc run -> ref + rt) ***"
fi
