#!/usr/bin/env bash
# Build the packed CLR frontend stdlib KLIB used by kotc's common/metadata frontend.
# This replaces the old JVM frontend JAR path: kotc now resolves kotlin.* from
# a metadata KLIB and runs FIR2IR explicitly on the common side.
source "$(dirname "$0")/lib.sh"

usage() {
	cat <<EOF
usage: $SCRIPT_NAME
Builds $FE_KLIB from the libraries/stdlib sources. -h for this help.
Exits nonzero if kotc fails or the KLIB was not produced.
EOF
}
while (( $# )); do
	case "$1" in
		-h|--help) usage; exit 0 ;;
		*) usage_error "unknown argument '$1'" ;;
	esac
done

need_kotc
need_stdlib_ref
cd "$ROOT"
OUT="$STDLIB_BUILD_ROOT/clr-stdlib-frontend-klib"
KLIB="$FE_KLIB"
rm -rf "$OUT"; mkdir -p "$OUT"

# The frontend KLIB must carry the ACTUALIZED clr fragment (libraries/stdlib/clr/), not just the
# common/expect sources: without it, every kotlin.* builtin an app resolves from the klib is an
# unactualized `expect` (no @ClrTypeAlias/@ClrIntrinsic metadata, no compiled const value) — see
# task #80. Reuses the SAME common+clr HMPP-fragment mechanism as build-stdlib-rt.sh
# (collect_stdlib_sources + stdlib_fragment_args in lib.sh): common = expect/impl multiplatform
# sources, clr = the actual CLR builtins/platform actuals that refine it.
#
# Run kotc's HMPP-aware frontend (DOTKT_BUILD_KLIB=1). ClrMetadataKlibPipeline
# uses the upstream Fir2KlibMetadataSerializer with the Fir2Ir actualization result
# so the KLIB does not publish both an expect and its actual declaration.
collect_stdlib_sources
# Compile-time declarations need to resolve for consumers but have no
# declaration in the stdlib implementation or its CLR reference assembly.
mapfile -t frontend_declarations < <(find "$ROOT/libraries/stdlib/frontend" -name '*.kt' | LC_ALL=C sort)
STDLIB_CLR+=("${frontend_declarations[@]}")
stdlib_fragment_args
stdlib_reference_args

info "frontend klib sources: ${#STDLIB_COMMON[@]}+${#STDLIB_SRC[@]}+${#STDLIB_UNSIGNED[@]} common + ${#STDLIB_CLR[@]} clr"
DOTKT_STDLIB_ROWS="$STDLIB_REF_DLL.definitions" DOTKT_BUILD_KLIB=1 run_stdlib_stage "$OUT/kotc.err" "$KOTC" \
	"${STDLIB_COMMON[@]}" "${STDLIB_SRC[@]}" "${STDLIB_UNSIGNED[@]}" "${STDLIB_CLR[@]}" \
	-Xallow-kotlin-package -Xexpect-actual-classes -Xstdlib-compilation -Xcollection-literals \
	-Xreturn-value-checker=check -XXLanguage:+UnnamedLocalVariables \
	-Xcommon-sources="$STDLIB_COMMON_CSV" $STDLIB_OPTIN \
	"${STDLIB_FRAGMENT_ARGS[@]}" \
	"${STDLIB_REFERENCE_ARGS[@]}" \
	-d "$KLIB"

[[ -f "$KLIB" ]] || die "expected packed KLIB at $KLIB (see $OUT/kotc.err)"
info "frontend klib: $KLIB ($(du -sh "$KLIB" | awk '{print $1}'))"
