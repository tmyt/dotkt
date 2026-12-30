#!/usr/bin/env bash
# Regression gate for #223. The caller has just completed one successful pack, so every baked artifact and
# sidecar must be current. Prove both halves of the contract:
#   1. the content fingerprint ignores metadata-only touches but changes for real content/path changes;
#   2. preparing unchanged standalone pack inputs does not rebuild the frontend KLIB or either stdlib DLL;
#   3. Make's prerequisite path and standalone pack share the same stamp-aware builders.
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
SCRIPT_NAME=pack-idempotency
export DOTKT_BUILD_CONFIGURATION="${DOTKT_BUILD_CONFIGURATION:-Release}"
source "$ROOT/scripts/lib.sh"

usage() {
	cat <<EOF
usage: $SCRIPT_NAME
Checks content-fingerprint semantics and rechecks pack inputs without reassembling NuGet packages.
EOF
}
while (( $# )); do
	case "$1" in
		-h|--help) usage; exit 0 ;;
		*) usage_error "unknown argument '$1'" ;;
	esac
done

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

# Unit-level signal: same path+bytes after touch is stable; a same-size byte change and a path-set change are not.
mkdir -p "$work/inputs"
printf 'alpha\n' > "$work/inputs/tool.bin"
fp_initial="$(_toolstamp "$work/inputs")"
touch "$work/inputs/tool.bin"
fp_touched="$(_toolstamp "$work/inputs")"
[[ "$fp_touched" == "$fp_initial" ]] ||
	die "metadata-only touch changed the content fingerprint"

printf 'bravo\n' > "$work/inputs/tool.bin" # same byte count as alpha
fp_changed="$(_toolstamp "$work/inputs")"
[[ "$fp_changed" != "$fp_initial" ]] ||
	die "same-size content change did not invalidate the fingerprint"

printf 'extra\n' > "$work/inputs/second.bin"
fp_added="$(_toolstamp "$work/inputs")"
[[ "$fp_added" != "$fp_changed" ]] ||
	die "adding an input path did not invalidate the fingerprint"

artifact="$work/artifact"
printf 'artifact\n' > "$artifact"
printf '%s\n' "$fp_added" > "$artifact.toolstamp"
_stamp_fresh "$artifact" "$fp_added" ||
	die "matching artifact content stamp was not accepted"
if _stamp_fresh "$artifact" "$fp_changed"; then
	die "stale artifact content stamp was accepted"
fi

# Integration signal: the caller's pack wrote fresh sidecars. Preparing the same inputs again must not invoke
# any of the three expensive baked-artifact builders. No assertion requires a second set of nupkgs.
families=(net8.0 net10.0)
artifacts=()
for family in "${families[@]}"; do
	select_stdlib_family "$family"
	artifacts+=("$FE_KLIB" "$STDLIB_REF_DLL" "$STDLIB_RT_DLL")
	[[ -f "$FE_KLIB" ]] || die "frontend stdlib KLIB is not a packed file: $FE_KLIB"
	unzip -tqq "$FE_KLIB" || die "frontend stdlib KLIB is not a valid ZIP archive: $FE_KLIB"
	unzip -Z1 "$FE_KLIB" | grep -qx 'default/manifest' ||
		die "packed frontend stdlib KLIB has no default/manifest: $FE_KLIB"
done
declare -a stamp_times=()
for a in "${artifacts[@]}"; do
	[[ -e "$a" ]] || die "first pack did not produce $a"
	[[ -f "$a.toolstamp" ]] || die "first pack did not produce $a.toolstamp"
	stamp_times+=("$(stat -c '%y' "$a.toolstamp")")
done

# Guard the actual shipping shape: one packed frontend KLIB per family, no loose metadata or legacy path.
mapfile -t toolchain_packages < <(find "$ROOT/build/nuget-feed" -maxdepth 1 -type f -name 'DotKt.Toolchain.*.nupkg')
[[ ${#toolchain_packages[@]} -eq 1 ]] ||
	die "expected exactly one DotKt.Toolchain nupkg, found ${#toolchain_packages[@]}"
toolchain_entries="$(unzip -Z1 "${toolchain_packages[0]}")"
shipped_klib_entries="$(grep '/kotlin-stdlib-clr-frontend\.klib' <<< "$toolchain_entries" | LC_ALL=C sort)"
expected_klib_entries="$(printf 'tools/stdlib/%s/kotlin-stdlib-clr-frontend.klib\n' "${families[@]}" | LC_ALL=C sort)"
[[ "$shipped_klib_entries" == "$expected_klib_entries" ]] ||
	die "DotKt.Toolchain must ship exactly one packed frontend KLIB per family (found: $shipped_klib_entries)"
for asset in hosting/{DotKt.Watch,DotKt.Debugger}.{dll,deps.json,runtimeconfig.json} \
             hosting/DotKt.Service.{dll,pdb} \
             hosting/{DotKt.Build,DotKt.Backend,DotKt.Ir,DotKt.Edits,bir2cir,ilemit}.dll \
             watch/agent/DotKt.UpdateAgent.dll; do
	grep -Fxq "tools/$asset" <<< "$toolchain_entries" ||
		die "DotKt.Toolchain is missing tools/$asset"
done
[[ "$(grep -E '(^|/)DotKt\.Service\.dll$' <<< "$toolchain_entries")" == 'tools/hosting/DotKt.Service.dll' ]] ||
	die 'DotKt.Toolchain must ship exactly one compiler service assembly'
if grep -Eq '^tools/watch/(cli|debugger|compose)/' <<< "$toolchain_entries"; then
	die 'DotKt.Toolchain must ship the watch launcher and debugger only in tools/hosting, and must not ship Compose'
fi

log="$work/prepare-pack.log"
if ! bash "$ROOT/scripts/pack-nuget.sh" --prepare-only >"$log" 2>&1; then
	tail -80 "$log" >&2
	die "preparing unchanged pack inputs failed"
fi

if grep -E 'building CLR frontend stdlib klib|building stdlib (REFERENCE|RUNTIME) dll' "$log" >&2; then
	die "preparing unchanged pack inputs rebuilt a fingerprinted stdlib artifact"
fi

for i in "${!artifacts[@]}"; do
	a="${artifacts[$i]}"
	after="$(stat -c '%y' "$a.toolstamp")"
	[[ "$after" == "${stamp_times[$i]}" ]] ||
		die "preparing unchanged pack inputs rewrote $a.toolstamp"
done

# Exercise Make's stale-target recipes without changing any content. Before #223's fresh-Make follow-up those
# recipes invoked build-stdlib-*.sh directly (which deleted/no longer wrote the sidecars), then pack-nuget rebuilt
# the same three artifacts again. The unified recipes call need_* instead: the metadata-only touch is accepted by
# the content stamp both here and during the real pack above.
touch "$ROOT/scripts/lib.sh"
for i in "${!artifacts[@]}"; do
	stamp_times[$i]="$(stat -c '%y' "${artifacts[$i]}.toolstamp")"
done

make_log="$work/make-stdlib.log"
for family in "${families[@]}"; do
	if ! make -C "$ROOT" toolchain stdlib "DOTKT_STDLIB_FAMILY=$family" >>"$make_log" 2>&1; then
		tail -80 "$make_log" >&2
		die "Make failed for $family after metadata-only dependency touch"
	fi
done

if grep -E 'building CLR frontend stdlib klib|building stdlib (REFERENCE|RUNTIME) dll|^bash scripts/build-stdlib-(klib|ref|rt)\.sh' "$make_log" >&2; then
	die "Make pack prerequisites rebuilt a content-stable stdlib artifact"
fi

for i in "${!artifacts[@]}"; do
	a="${artifacts[$i]}"
	after="$(stat -c '%y' "$a.toolstamp")"
	[[ "$after" == "${stamp_times[$i]}" ]] ||
		die "Make pack prerequisites rewrote $a.toolstamp after a metadata-only dependency touch"
done

info "PASS: content changes invalidate stamps; standalone and Make pack paths reuse content-stable artifacts"
