# scripts/lib.sh — shared conventions for build helpers and shell-based test suites. Source it, never execute it:
#
#   source "$ROOT/scripts/lib.sh"
#
# Provides, in order: strict mode (set -euo pipefail); ROOT; the canonical toolchain/artifact paths (the single source —
# the Makefile mirrors these, do not re-derive them in a script); log helpers info/warn/die with
# a uniform "<script>:" prefix; usage_error() (scripts define usage()); and lazy need_*() builders
# that build a missing tool/artifact, loudly.

[[ -n "${BASH_VERSION:-}" ]] || { echo "lib.sh: bash required" >&2; exit 2; }
set -euo pipefail

export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1

SCRIPT_NAME="${SCRIPT_NAME:-$(basename -- "$0")}"
ROOT="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd -P)"

# --- canonical artifact paths (single source) ------------------------------------------------------
KOTC="$ROOT/toolchain/kotc/build/install/kotc/bin/kotc"
ILEMIT_DLL="$ROOT/build/ilemit-bin/ilemit.dll"
BIR2CIR_DLL="$ROOT/build/bir2cir-bin/bir2cir.dll"
DLL2KLIB_DLL="$ROOT/build/dll2klib-bin/dll2klib.dll"
DOTKT_TFM="${DOTKT_TFM:-net10.0}"
dotkt_target_version="${DOTKT_TFM#net}"
DOTKT_TARGET_FRAMEWORK_MONIKER="${DOTKT_TARGET_FRAMEWORK_MONIKER:-.NETCoreApp,Version=v$dotkt_target_version}"
DOTKT_RUNTIME_FRAMEWORK_NAME="${DOTKT_RUNTIME_FRAMEWORK_NAME:-Microsoft.NETCore.App}"
DOTKT_RUNTIME_FRAMEWORK_VERSION="${DOTKT_RUNTIME_FRAMEWORK_VERSION:-$dotkt_target_version.0}"

# Locate only a compile-time contract. Neither the application reference set nor the stdlib floor
# depends on the installed execution runtime.
dotnet_reference_pack() { # <tfm>
	local tfm="$1" sdk_root dotnet_root pack
	sdk_root="$(dotnet --list-sdks | sed -n 's/^.*\[\(.*\)\]$/\1/p' | tail -1)"
	[[ -n "$sdk_root" ]] || die "could not locate the dotnet SDK root"
	dotnet_root="$(dirname "$sdk_root")"
	pack="$(find "$dotnet_root/packs/Microsoft.NETCore.App.Ref" -type d -path "*/ref/$tfm" 2>/dev/null | sort -V | tail -1)"
	[[ -d "$pack" ]] || die "Microsoft.NETCore.App.Ref for $tfm is not installed under $dotnet_root/packs"
	printf '%s\n' "$pack"
}

reference_pack_files() { # <exact pack directory>
	find "$1" -maxdepth 1 -type f -name '*.dll' | LC_ALL=C sort
}

# The direct-run scripts do not receive MSBuild's @(ReferencePath); enumerate the application's own pack.
need_dotnet_reference_sets() {
	DOTNET_REFPACK_DIR="${DOTNET_REFPACK_DIR:-$(dotnet_reference_pack "$DOTKT_TFM")}" || return $?
	if [[ -n "${FRAMEWORK_COMPILE_REFS:-}" ]]; then
		IFS=';' read -r -a FRAMEWORK_COMPILE_REF_PATHS <<< "$FRAMEWORK_COMPILE_REFS"
		return 0
	fi
	mapfile -t FRAMEWORK_COMPILE_REF_PATHS < <(reference_pack_files "$DOTNET_REFPACK_DIR")
	(( ${#FRAMEWORK_COMPILE_REF_PATHS[@]} )) || die "no compile references in $DOTNET_REFPACK_DIR"
	FRAMEWORK_COMPILE_REFS="$(refset_join "${FRAMEWORK_COMPILE_REF_PATHS[@]}")"
}

# Execution and verification select a runtime separately, by its declared major/minor family.
dotnet_runtime_directory() { # <major.minor, e.g. 8.0>
	local version="$1" found
	found="$(dotnet --list-runtimes | awk -v version="$version" '
		$1 == "Microsoft.NETCore.App" && index($2, version ".") == 1 {
			runtime = $2; sub(/^.*\[/, ""); sub(/\]$/, ""); print runtime "\t" $0 "/" runtime
		}' | sort -V | tail -1 | cut -f2-)" || return $?
	[[ -d "$found" ]] || die "Microsoft.NETCore.App runtime $version is not installed"
	printf '%s\n' "$found"
}

refset_join() { # <path-or-semicolon-set>... -> one normalized semicolon list
	local result="" part
	for part in "$@"; do
		[[ -n "$part" ]] || continue
		part="${part#;}"; part="${part%;}"
		[[ -n "$part" ]] || continue
		result+="${result:+;}$part"
	done
	printf '%s' "$result"
}

# Direct shell drivers own executable scaffolding explicitly. MSBuild generates its own runtimeconfig from the
# project TFM; ilemit emits only the assembly and never infers a target from its host runtime.
write_runtimeconfig() { # <output-dir> <assembly-name>
	local output_dir="$1" assembly_name="$2"
	printf '{"runtimeOptions":{"tfm":"%s","framework":{"name":"%s","version":"%s"}}}\n' \
		"$DOTKT_TFM" "$DOTKT_RUNTIME_FRAMEWORK_NAME" "$DOTKT_RUNTIME_FRAMEWORK_VERSION" \
		> "$output_dir/$assembly_name.runtimeconfig.json"
}

# --- logging ---------------------------------------------------------------------------------------
info() { echo "$SCRIPT_NAME: $*"; }
warn() { echo "$SCRIPT_NAME: warning: $*" >&2; }
die()  { echo "$SCRIPT_NAME: error: $*" >&2; exit 1; }
# Flag-parsing convention: usage() prints a heredoc; parse with `while (( $# )); do case ... esac; done`;
# every script answers -h|--help; unknown flags go through usage_error.
usage_error() { echo "$SCRIPT_NAME: $*" >&2; usage >&2; exit 2; }

select_stdlib_family() {
	local family="$1"
	case "$family" in
		net10.0)
			STDLIB_BUILD_ROOT="$ROOT/build"
			STDLIB_TARGET_FRAMEWORK_MONIKER='.NETCoreApp,Version=v10.0'
			STDLIB_REFPACK_OVERRIDE="${DOTKT_NET10_REFPACK_DIR:-}"
			;;
		net8.0)
			STDLIB_BUILD_ROOT="$ROOT/build/stdlib-families/$family"
			STDLIB_TARGET_FRAMEWORK_MONIKER='.NETCoreApp,Version=v8.0'
			STDLIB_REFPACK_OVERRIDE="${DOTKT_NET8_REFPACK_DIR:-}"
			;;
		*) die "unknown stdlib family '$family'" ;;
	esac
	export DOTKT_STDLIB_FAMILY="$family"
	FE_KLIB="$STDLIB_BUILD_ROOT/clr-stdlib-frontend-klib/kotlin-stdlib-clr-frontend.klib"
	STDLIB_REF_DLL="$STDLIB_BUILD_ROOT/clr-stdlib/dll/DotKt.Private.Stdlib.dll"
	STDLIB_RT_DLL="$STDLIB_BUILD_ROOT/clr-stdlib-rt/dll/DotKt.Stdlib.dll"
	STDLIB_FRAMEWORK_COMPILE_REFS=""
}
select_stdlib_family "${DOTKT_STDLIB_FAMILY:-net10.0}"

need_stdlib_reference_set() {
	[[ -n "$STDLIB_FRAMEWORK_COMPILE_REFS" ]] && return 0
	local pack refs=()
	pack="${STDLIB_REFPACK_OVERRIDE:-$(dotnet_reference_pack "$DOTKT_STDLIB_FAMILY")}" || return $?
	mapfile -t refs < <(reference_pack_files "$pack")
	(( ${#refs[@]} )) || die "no stdlib compile references in $pack"
	STDLIB_FRAMEWORK_COMPILE_REFS="$(refset_join "${refs[@]}")"
}

# --- lazy builders (loud when they fire) -----------------------------------------------------------
run_stdlib_stage() { # <stderr-log> <command> [args...] — partial output never overrides process failure
	local log="$1"; shift
	"$@" 2>"$log" || {
		local status=$?
		warn "compiler stage failed (exit $status); see $log"
		return "$status"
	}
}
need_kotc() {
	[[ -x "$KOTC" ]] || { info "building kotc (gradlew :kotc:installDist)" >&2; (cd "$ROOT" && ./gradlew -q :kotc:installDist); }
}
need_tool() { # <name> — ensure build/<name>-bin/<name>.dll exists; lazy
	local t="$1" bin="$ROOT/build/$1-bin"
	if [[ -f "$bin/$t.dll" ]]; then
		case "$t" in
			bir2cir|ilemit|dll2klib) [[ ! -f "$bin/DotKt.Ir.dll" ]] || return 0 ;;
			*) return 0 ;;
		esac
	fi
	info "building $t" >&2
	build_tool "$t"
}
build_tool() { # <name> — UNCONDITIONAL build (the verify gates use this: they must test the CURRENT sources)
	dotnet build "$ROOT/toolchain/$1" -c Release -o "$ROOT/build/$1-bin" -v q --nologo >/dev/null
}
# --- toolchain fingerprint: rebuild a stdlib artifact when the toolchain that BAKED it changed --------
# (GitHub #13) need_fe_klib/need_stdlib_ref/need_stdlib_rt used to rebuild ONLY when the artifact was
# MISSING — so a kotlin-stdlib-clr-frontend.klib / DotKt.Private.Stdlib.dll / DotKt.Stdlib.dll baked by an
# OLDER toolchain (or left by another branch's build) was silently reused against a NEWER compile: a
# false-RED, and — worse — a silent stale-GREEN (a case passing against a stale bake, breaking on the next
# fresh one). Each of the three artifacts is a deterministic function of its INPUTS (the installed kotc, the
# relevant native tool dlls, and the stdlib source tree); we hash those inputs into a sidecar
# '<artifact>.toolstamp' and rebuild on MISMATCH, not just absence. The hash covers CONTENT+PATH, never mtime:
# installDist/dotnet build may replace an unchanged output and refresh its mtime on every pack invocation.
# An mtime stamp therefore invalidates itself after pack rebuilds the tools (#223), while a content stamp keeps
# unchanged packs idempotent and still rejects every actual tool/source/reference-pack content change.
KOTC_INSTALL_DIR="$ROOT/toolchain/kotc/build/install/kotc"
STDLIB_SRC_DIR="$ROOT/libraries/stdlib"
STDLIB_BUILD_LIB="$ROOT/scripts/lib.sh"
DOTKT_VERSIONS_PROPS="$ROOT/packaging/DotKt.Versions.props"
STDLIB_VERSION_GENERATOR="$ROOT/scripts/build-stdlib-version.py"
STDLIB_BUILD_INPUTS=("$STDLIB_SRC_DIR" "$STDLIB_BUILD_LIB" "$DOTKT_VERSIONS_PROPS" "$STDLIB_VERSION_GENERATOR")

# Use the same evaluated properties as the pack projects, without restoring or
# building one. Bare props evaluation keeps this usable in standalone builds.
dotkt_release_properties() {
	(cd "$ROOT" && dotnet msbuild "$DOTKT_VERSIONS_PROPS" -nologo \
		-getProperty:DotKtVersionCore,DotKtVersionSuffix,DotKtKotlinVersion,DotKtStdlibAssemblyVersion,FileVersion,InformationalVersion)
}

read_dotkt_release_versions() {
	local values
	values="$(dotkt_release_properties | python3 -c '
import json, sys
props = json.load(sys.stdin)["Properties"]
for name in ("DotKtVersionCore", "DotKtVersionSuffix", "DotKtKotlinVersion"):
    print(props[name])
')" || return $?
	{
		IFS= read -r DOTKT_RELEASE_CORE
		IFS= read -r DOTKT_RELEASE_SUFFIX
		IFS= read -r DOTKT_KOTLIN_VERSION
	} <<< "$values"
}

# _toolstamp <path>... — fingerprint the given input files/dirs. Missing paths contribute nothing (a build
# that truly lacks an input fails loudly on its own). Sort the NUL-delimited absolute paths, hash each file,
# then hash that ordered manifest. `sha256sum` records both content digest and path, so additions/removals and
# path changes invalidate the stamp without treating a metadata-only touch as a compiler change.
_toolstamp() {
	find "$@" -type f -print0 2>/dev/null \
		| LC_ALL=C sort -z \
		| xargs -0 -r sha256sum \
		| sha256sum \
		| awk '{print $1}'
}
# Every stdlib artifact includes the exact framework declaration catalog and its dll2klib projector.
# klib also uses bir2cir's target declaration capability query, but does not emit IL. ref adds the emitter;
# rt also consumes the REF dll through bir2cir's compile-reference set.
_stdlib_reference_stamp() {
	need_tool dll2klib
	need_stdlib_reference_set
	local refs=()
	IFS=';' read -r -a refs <<< "$STDLIB_FRAMEWORK_COMPILE_REFS"
	{ printf '%s\n' "$STDLIB_FRAMEWORK_COMPILE_REFS"; _toolstamp "$ROOT/build/dll2klib-bin" "${refs[@]}"; } | sha256sum | awk '{print $1}'
}
_toolstamp_with_stdlib_references() {
	{ _stdlib_reference_stamp; _toolstamp "$@"; } | sha256sum | awk '{print $1}'
}
stdlib_build_configuration() {
	local configuration="${DOTKT_BUILD_CONFIGURATION:-Debug}"
	if [[ "${configuration,,}" == release ]]; then printf 'Release\n'; else printf 'Debug\n'; fi
}
_toolstamp_with_configuration() {
	{ stdlib_build_configuration; printf '%s\n' "$STDLIB_TARGET_FRAMEWORK_MONIKER"; _toolstamp_with_stdlib_references "$@"; } \
		| sha256sum | awk '{print $1}'
}
_toolstamp_klib() { _toolstamp_with_stdlib_references "$KOTC_INSTALL_DIR" "$STDLIB_REF_DLL.definitions" "$BIR2CIR_DLL" "${BIR2CIR_DLL%/*}/DotKt.Ir.dll" "${STDLIB_BUILD_INPUTS[@]}" "$ROOT/scripts/build-stdlib-klib.sh"; }
_toolstamp_backend() {
	# Fingerprint the dependencies loaded by each CLI, not the shared project's build output.
	_toolstamp_with_configuration "$KOTC_INSTALL_DIR" \
		"$BIR2CIR_DLL" "${BIR2CIR_DLL%/*}/DotKt.Ir.dll" "$ILEMIT_DLL" "${ILEMIT_DLL%/*}/DotKt.Ir.dll" \
		"${STDLIB_BUILD_INPUTS[@]}" "$@"
}
_toolstamp_ref()  { _toolstamp_backend "$ROOT/scripts/build-stdlib-ref.sh" "$ROOT/scripts/build-stdlib.sh"; }
_toolstamp_rt()   { _toolstamp_backend "$STDLIB_REF_DLL" "$STDLIB_REF_DLL.links" "$ROOT/scripts/build-stdlib-rt.sh" "$ROOT/scripts/build-stdlib.sh"; }
# _stamp_fresh <artifact> <fingerprint>: true iff the artifact exists AND its sidecar records this fingerprint.
_stamp_fresh() { [[ -e "$1" && -f "$1.toolstamp" && "$(cat "$1.toolstamp" 2>/dev/null)" == "$2" ]]; }

need_fe_klib() { # the CLR frontend stdlib KLIB (kotc -classpath input); rebuild if missing OR toolchain changed
	need_stdlib_reference_set || return $?
	need_stdlib_ref || return $?
	_stamp_fresh "$FE_KLIB" "$(_toolstamp_klib)" && return 0
	info "building CLR frontend stdlib klib (missing or toolchain fingerprint changed)" >&2
	# Explicitly propagate failure even when a caller tests this function (disabling Bash errexit).
	bash "$ROOT/scripts/build-stdlib-klib.sh" >/dev/null 2>&1 || return $?
	# Recompute post-build: build-stdlib-klib.sh may itself build kotc (need_kotc), moving input mtimes.
	_toolstamp_klib > "$FE_KLIB.toolstamp"
}
need_stdlib_ref() { # the stdlib REFERENCE dll; rebuild if missing OR toolchain changed
	need_stdlib_reference_set || return $?
	[[ -f "$STDLIB_REF_DLL.definitions" ]] && _stamp_fresh "$STDLIB_REF_DLL" "$(_toolstamp_ref)" && return 0
	info "building stdlib REFERENCE dll (missing or toolchain fingerprint changed)" >&2
	bash "$ROOT/scripts/build-stdlib-ref.sh" --emit >/dev/null 2>&1 || return $?
	_toolstamp_ref > "$STDLIB_REF_DLL.toolstamp"
}
need_stdlib_rt() { # the stdlib RUNTIME dll; rebuild if missing OR toolchain changed (the ref dll is an input)
	need_stdlib_reference_set || return $?
	[[ -f "$STDLIB_REF_DLL.links" ]] && _stamp_fresh "$STDLIB_RT_DLL" "$(_toolstamp_rt)" && return 0
	info "building stdlib RUNTIME dll (missing or toolchain fingerprint changed)" >&2
	bash "$ROOT/scripts/build-stdlib-rt.sh" --emit >/dev/null 2>&1 || return $?
	_toolstamp_rt > "$STDLIB_RT_DLL.toolstamp"
}

# Package production uses one Kotlin-to-BIR build for each matched reference/runtime pair.
need_stdlib_family() {
	need_stdlib_reference_set || return $?
	if ! { [[ -f "$STDLIB_REF_DLL.definitions" && -f "$STDLIB_REF_DLL.links" ]] \
		&& _stamp_fresh "$STDLIB_REF_DLL" "$(_toolstamp_ref)" \
		&& _stamp_fresh "$STDLIB_RT_DLL" "$(_toolstamp_rt)"; }; then
		info "building stdlib REFERENCE and RUNTIME dlls for $DOTKT_STDLIB_FAMILY (missing or stale)" >&2
		bash "$ROOT/scripts/build-stdlib.sh" --emit >/dev/null 2>&1 || return $?
	fi
	need_fe_klib
}

# --- stdlib source sets (shared by build-stdlib-ref.sh / build-stdlib-rt.sh) -----------------------
# CLR actuals may expose real projected native types. Project the complete exact framework
# reference catalog, independently per assembly, using the same reference-KLIB path as apps.
# No native declaration is duplicated in the frontend stdlib, and no dependency graph is embedded.
stdlib_reference_args() {
	need_tool dll2klib
	need_stdlib_reference_set
	local base="$ROOT/build/clr-stdlib-reference-klibs" out stamp refs=()
	IFS=';' read -r -a refs <<< "$STDLIB_FRAMEWORK_COMPILE_REFS"
	stamp="$(_stdlib_reference_stamp)"
	# Different catalogs never share mutable output. Equal catalogs can project concurrently:
	# dll2klib stages uniquely and atomically publishes each complete per-assembly KLIB.
	out="$base/$stamp"
	if ! _stamp_fresh "$out" "$stamp"; then
		rm -f "$out.toolstamp"
		mkdir -p "$out"
		# Response files, logs and stamp staging belong to this invocation, not another builder.
		local response
		response="$(mktemp "$out/references.XXXXXX.rsp")"
		printf '%s\n' "${refs[@]}" > "$response"
		dotnet "$DLL2KLIB_DLL" --out "$out" --jobs 24 @"$response" > "$response.log" 2>&1 || return $?
		local reference
		for reference in "${refs[@]}"; do
			[[ -f "$out/$(basename "${reference%.dll}").klib" ]] || die "missing projected framework KLIB for $reference"
		done
		printf '%s\n' "$stamp" > "$response.toolstamp"
		mv -f "$response.toolstamp" "$out.toolstamp"
	fi
	local klibs=("$out"/*.klib)
	STDLIB_REFERENCE_ARGS=(-classpath "$(IFS=:; echo "${klibs[*]}")")
}

# Sets the source arrays, STDLIB_COMMON_CSV and STDLIB_ASSEMBLY_OPTIONS.
# Common = the multiplatform expect/impl source; Platform(CLR) = the clr/ actuals (NOT common sources).
collect_stdlib_sources() {
	local template="$STDLIB_SRC_DIR/src/kotlin/util/KotlinVersion.kt" generated
	local -a version_files
	generated="$(dotkt_release_properties | python3 "$STDLIB_VERSION_GENERATOR" "$template" \
		"$STDLIB_BUILD_ROOT/clr-stdlib-version")" || die "could not prepare stdlib version inputs"
	mapfile -t version_files <<< "$generated"
	STDLIB_ASSEMBLY_OPTIONS="${version_files[1]}"
	mapfile -t STDLIB_COMMON   < <(find "$ROOT/libraries/stdlib/common/src" -name '*.kt')
	mapfile -t STDLIB_CLR_COMMON < <(find "$ROOT/libraries/stdlib/clr/common" -name '*.kt')
	STDLIB_COMMON+=("${STDLIB_CLR_COMMON[@]}")
	mapfile -t STDLIB_SRC      < <(find "$ROOT/libraries/stdlib/src" -name '*.kt' ! -samefile "$template")
	STDLIB_SRC+=("${version_files[0]}")
	mapfile -t STDLIB_UNSIGNED < <(find "$ROOT/libraries/stdlib/unsigned/src" -name '*.kt')
	mapfile -t STDLIB_CLR      < <(find "$ROOT/libraries/stdlib/clr" -name '*.kt' ! -path "$ROOT/libraries/stdlib/clr/common/*")
	need_tool bir2cir
	need_stdlib_reference_set
	local ordered_dictionary
	ordered_dictionary="$(dotnet "$BIR2CIR_DLL" --stdlib-ordered-dictionary --compile-refs "$STDLIB_FRAMEWORK_COMPILE_REFS")" \
		|| die "could not inspect the target OrderedDictionary contract"
	case "$ordered_dictionary" in
		present)
			local source="$STDLIB_SRC_DIR/clr/kotlin/collections/NativeMapCopies.kt"
			local fragment="${source%.kt}.OrderedDictionary.kt.inc"
			local selected="$STDLIB_BUILD_ROOT/clr-stdlib-sources/NativeMapCopies.kt"
			local staged
			mkdir -p "${selected%/*}"
			staged="$(mktemp "$selected.XXXXXX")"
			# Keep the existing NativeMapCopiesKt facade; expose one source to FIR.
			if ! cat "$source" "$fragment" > "$staged"; then
				rm -f "$staged"
				die "could not assemble the stdlib map copy declarations"
			fi
			mv -f "$staged" "$selected"
			local index
			for index in "${!STDLIB_CLR[@]}"; do
				if [[ "${STDLIB_CLR[index]}" == "$source" ]]; then
					STDLIB_CLR[index]="$selected"
					break
				fi
			done
			;;
		absent) ;;
		*) die "unrecognized target OrderedDictionary capability result: $ordered_dictionary" ;;
	esac
	local all=("${STDLIB_COMMON[@]}" "${STDLIB_SRC[@]}" "${STDLIB_UNSIGNED[@]}")
	STDLIB_COMMON_CSV="$(IFS=,; echo "${all[*]}")"
}
stdlib_fragment_args() {
	STDLIB_FRAGMENT_ARGS=(-Xfragments=common,clr -Xfragment-refines=clr:common)
	local f
	for f in "${STDLIB_COMMON[@]}" "${STDLIB_SRC[@]}" "${STDLIB_UNSIGNED[@]}"; do
		STDLIB_FRAGMENT_ARGS+=("-Xfragment-sources=common:$f")
	done
	for f in "${STDLIB_CLR[@]}"; do
		STDLIB_FRAGMENT_ARGS+=("-Xfragment-sources=clr:$f")
	done
}
# The stdlib compile's opt-ins + frontend flags (identical for the ref and rt builds).
# Upstream uses square-bracket destructuring and collection literals. Enable these only for stdlib self-builds.
STDLIB_OPTIN="-opt-in=kotlin.ExperimentalUnsignedTypes,kotlin.experimental.ExperimentalTypeInference,kotlin.contracts.ExperimentalContracts,kotlin.ExperimentalMultiplatform,kotlin.ExperimentalStdlibApi,kotlin.ExperimentalSubclassOptIn,kotlin.io.encoding.ExperimentalEncodingApi,kotlin.time.ExperimentalTime,kotlin.uuid.ExperimentalUuidApi -Xname-based-destructuring=complete"
