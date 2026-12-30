#!/usr/bin/env bash
# gate.sh — the CHANGE-AWARE gate wrapper.
#
# The canonical suites under tests/ each rebuild + gate a WHOLE stage from scratch; running the
# complete set still rebuilds the stdlib and the categorized compiler projects. This wrapper reads
# the set of CHANGED paths and runs the MINIMAL CORRECT rebuild + suite
# subset for exactly those changes. It does NOT reimplement any suite — it selects which of the existing
# Make suite targets to invoke and whether to force a clean stdlib rebuild first.
#
# It is a SELECTOR, not a new gate: --full runs verify-core with a clean stdlib rebuild;
# --release adds packaged SDK and matches canonical `make verify`, required before merge.
# The change-aware subset is a DEV convenience. Unrecognized inputs fall back to the complete core set,
# retaining any explicitly selected packaged consumers. A wrong skip is worse than a slow gate.
#
# CHANGE SOURCE (default): the union of committed diff vs main (git diff main...HEAD), staged, unstaged,
# and untracked paths. Override by passing explicit paths as arguments (e.g. `gate.sh toolchain/ilemit`).
#
# SELECTION RULES (each changed path contributes; the union is run; any UNMATCHED path forces --full):
#   README/getting-started version guards,
#     packaged *.md                    -> verify-packaged-sdk
#   global.json / packaging/**         -> FULL + verify-packaged-sdk
#   BIR/CIR spec/schema + architecture docs -> verify-schema + DLL-to-KLIB E2E
#   other *.md / docs/** / CHANGELOG*  -> nothing
#   tests/<suite>/**                   -> that suite
#   shared MSBuild scenario fixtures  -> MSBuild + packaged SDK
#   scripts/gate.sh                    -> verify-gate-selection
#   eng/KotlinClr.targets               -> MSBuild + target-universe
#   eng/DotKt.StdlibFamily.props       -> MSBuild + target-universe + DLL-to-KLIB E2E + packaged SDK
#   scripts/{lib,build-stdlib*,dotkt,  -> FULL   (shared build machinery — affects every stage)
#     gen-*}.sh
#   scripts/pack-nuget.sh              -> FULL + verify-packaged-sdk
#   toolchain/bir2cir/** | ilemit/**   -> clean stdlib + compiler tests + schema/sanity + lowering +
#                                          MSBuild + target-universe + P/Invoke + DLL-to-KLIB E2E + packaged SDK
#                                          (the unchanged kotc launcher is reused)
#   toolchain/{ir,bir-common,cir-common,kotc,dll2klib}/** | libraries/stdlib/**
#                                       -> FULL + packaged SDK + clean stdlib (shared/upstream compiler inputs)
#   tests/{basic,interop,coroutines,roundtrip}/** -> compiler tests
#   tests/run-ilverify.sh              -> compiler tests + C# ABI + P/Invoke + DLL-to-KLIB E2E + packaged SDK
#   anything else                      -> FULL
#
# CLEAN STDLIB REBUILD (make clean-stdlib) happens iff a stdlib-BAKING axis changed
# (kotc / bir2cir / ilemit / stdlib sources / --full) — the exact axes the cache-masking
# landmine names. On every other selection the stdlib artifacts are reused (lib.sh need_* + the #13
# toolstamp still rebuild them if their fingerprint drifted, so reuse is safe).
source "$(dirname "$0")/lib.sh"

usage() { cat <<EOF
usage: $SCRIPT_NAME [--full] [--release] [--dry-run] [PATH...]
Change-aware wrapper over the tests/ suites: runs the minimal correct rebuild + suite
subset for the changed paths (default: git-detected). Prints exactly what it chose and WHY.

  --full        run the complete verify-core set with a clean stdlib rebuild (core gates only)
  --release     --full plus the packaged-SDK gate (matches \`make verify\`)
  -n, --dry-run print the selected rebuilds + suites and exit WITHOUT running anything
  PATH...       classify these explicit paths instead of the git-detected change set
  -h, --help    this help
EOF
}

FULL=0; RELEASE=0; DRYRUN=0; EXPLICIT_PATHS=()
while (( $# )); do
	case "$1" in
		--full) FULL=1 ;;
		--release) FULL=1; RELEASE=1 ;;
		-n|--dry-run) DRYRUN=1 ;;
		-h|--help) usage; exit 0 ;;
		-*) usage_error "unknown argument '$1'" ;;
		*) EXPLICIT_PATHS+=("$1") ;;
	esac
	shift
done

# ---- change set -----------------------------------------------------------------------------------
collect_changes() {
	if (( ${#EXPLICIT_PATHS[@]} )); then
		printf '%s\n' "${EXPLICIT_PATHS[@]}"
		return
	fi
	local base
	base="$(git -C "$ROOT" merge-base main HEAD 2>/dev/null || echo main)"
	{
		# Disable rename folding so both the removed producer path and the added consumer path are
		# classified. A move out of packaging must not disappear behind its docs-only destination.
		git -C "$ROOT" diff --no-renames --name-only "$base"...HEAD 2>/dev/null || true   # committed since main
		git -C "$ROOT" diff --no-renames --name-only 2>/dev/null || true                  # unstaged
		git -C "$ROOT" diff --no-renames --name-only --cached 2>/dev/null || true         # staged
		git -C "$ROOT" ls-files --others --exclude-standard 2>/dev/null || true  # untracked
	} | sed '/^$/d' | sort -u
}

# ---- selection state ------------------------------------------------------------------------------
declare -A WANT=()          # suite -> 1 (compiler_tests schema sanity msbuild targetuniverse packagedsdk)
declare -a REASONS=()       # human-readable "path -> decision" lines
CLEAN=0                     # force a clean stdlib rebuild
NEED_FULL=0                 # an unmatched/broad path forces the complete set
want() { WANT["$1"]=1; }
reason() { REASONS+=("$1"); }

classify() { # <path>
	local p="$1"
	case "$p" in
		# ---- release/package inputs --------------------------------------------------------------
		README.md|docs/user/getting-started.md)
			want packagedsdk; reason "$p -> verify-packaged-sdk (package-version guard input)" ;;
		THIRD-PARTY-NOTICES.md|packaging/*.md)
			want packagedsdk; reason "$p -> verify-packaged-sdk (packaged documentation)" ;;
		# FULL names the core gates; packaged SDK is selected separately for inputs with packaged consumers.
		# --release adds that gate unconditionally, while these package inputs also require all core gates.
		global.json|packaging/*)
			NEED_FULL=1; want packagedsdk; reason "$p -> FULL + verify-packaged-sdk (release/package input)" ;;
		# ---- docs / changelog -------------------------------------------------------------------
		docs/bir-cir-spec.md|docs/bir-cir.schema.json|docs/kotlin-typealias.schema.json|docs/architecture.md)
			want schema; want dll2klib; reason "$p -> schema consumers (corpus and fresh DLL-to-KLIB E2E)" ;;
		*.md|docs/*|CHANGELOG*)
			reason "$p -> (no gate: docs)" ;;
		# ---- shared build/validation scripts ------------------------------------------------------
		scripts/gate.sh)
			want gate_selection; reason "$p -> verify-gate-selection" ;;
		scripts/verify-schema.py) want schema; want dll2klib; reason "$p -> schema consumers (corpus and fresh DLL-to-KLIB E2E)" ;;
		scripts/verify-sanity.py) want sanity; reason "$p -> verify-sanity" ;;
		scripts/pack-nuget.sh)
			NEED_FULL=1; want packagedsdk; reason "$p -> FULL + verify-packaged-sdk (package assembly)" ;;
		scripts/lib.sh|scripts/build-stdlib*.sh|scripts/dotkt.sh|scripts/gen-*|scripts/hooks/*)
			NEED_FULL=1; reason "$p -> FULL (shared build machinery)" ;;
		# ---- toolchain --------------------------------------------------------------------------
		toolchain/edits|toolchain/edits/*|toolchain/service|toolchain/service/*|toolchain/watch|toolchain/watch/*)
			want packagedsdk; reason "$p -> compiler session hosted against the packaged SDK" ;;
		toolchain/msbuild|toolchain/msbuild/*|toolchain/backend|toolchain/backend/*)
			want msbuild; want targetuniverse; want packagedsdk
			reason "$p -> MSBuild task consumers: dev pipeline + target-universe + packaged SDK" ;;
		toolchain/bir2cir|toolchain/bir2cir/*|toolchain/ilemit|toolchain/ilemit/*)
			want compiler_tests; want schema; want sanity; want lowering; want msbuild; want targetuniverse
			want stdlib_source_array
			want pinvoke; want dll2klib; want packagedsdk; CLEAN=1
			reason "$p -> bir2cir/ilemit consumers: clean stdlib + compiler tests + schema/sanity + lowering + MSBuild + target-universe + P/Invoke + DLL-to-KLIB E2E + packaged SDK" ;;
		toolchain/ir|toolchain/ir/*|toolchain/bir-common|toolchain/bir-common/*|toolchain/cir-common|toolchain/cir-common/*)
			NEED_FULL=1; CLEAN=1; want packagedsdk
			reason "$p -> FULL + packaged SDK (shared IR and compiler sources)" ;;
		toolchain/kotc|toolchain/kotc/*|toolchain/dll2klib|toolchain/dll2klib/*|libraries/stdlib|libraries/stdlib/*)
			NEED_FULL=1; CLEAN=1; want packagedsdk
			reason "$p -> FULL + packaged SDK + clean stdlib (upstream compiler/stdlib input)" ;;
		# ---- tests ------------------------------------------------------------------------------
		tests/run-ilverify.sh)
			want compiler_tests; want stdlib_source_array; want csharp14; want pinvoke; want dll2klib; want packagedsdk
			reason "$p -> all shared ILVerify consumers, including packaged SDK" ;;
		tests/ir/run-schema.sh|tests/ir/test-corpus.py) want schema; reason "$p -> verify-schema" ;;
		tests/ir/corpus.py) want schema; want sanity; reason "$p -> shared IR corpus selection" ;;
		tests/ir/run-sanity.sh) want sanity; reason "$p -> verify-sanity" ;;
		tests/ir/edit-origins|tests/ir/edit-origins/*) want targetuniverse; reason "$p -> edit origins" ;;
		tests/ir/backend-host|tests/ir/backend-host/*)
			want targetuniverse; want dll2klib; want packagedsdk
			reason "$p -> shared backend host consumers: target-universe + dll2klib + packaged SDK" ;;
		tests/ir/backend-session|tests/ir/backend-session/*)
			want targetuniverse; reason "$p -> hosted backend session test" ;;
		tests/msbuild/incremental-emission.sh|tests/msbuild/carrier-compression.sh|tests/msbuild/carrier-inspector|tests/msbuild/carrier-inspector/*)
			want msbuild; want packagedsdk; reason "$p -> stateful MSBuild matrix and packaged smoke" ;;
		tests/roundtrip/metadata-inspector/Program.cs|tests/roundtrip/metadata-inspector/CompanionMetadataInspector.csproj)
			want compiler_tests; want msbuild; reason "$p -> categorized compiler tests and the MSBuild carrier ABI probe" ;;
		tests/msbuild/*) want msbuild; reason "$p -> stateful MSBuild tests" ;;
		tests/packaged-sdk/*) want packagedsdk; reason "$p -> packaged SDK tests" ;;
		tests/gate-selection/*) want gate_selection; reason "$p -> gate selector policy tests" ;;
		tests/stdlib-common-upstream/*) want stdlib_upstream; reason "$p -> upstream stdlib snapshot gate" ;;
		tests/stdlib-source-array/*) want stdlib_source_array; reason "$p -> source-owned stdlib array contracts" ;;
		tests/support/nunit/*|tests/run-nunit-tests.sh)
			want compiler_tests; want schema; want sanity
			reason "$p -> NUnit cohort lifecycle and recorded IR consumers" ;;
		tests/target-universe/*|tests/ilverify/trimmed-control-flow/*)
			want targetuniverse; reason "$p -> host/target metadata-universe calibration" ;;
		tests/basic/*|tests/coroutines/*|tests/interop/*|tests/roundtrip/*|tests/support/*|tests/ilverify/*)
			want compiler_tests; reason "$p -> categorized compiler tests" ;;
		eng/KotlinClr.targets)
			want msbuild; want targetuniverse
			reason "$p -> in-repo MSBuild + target-universe consumers" ;;
		eng/DotKt.StdlibFamily.props)
			want msbuild; want targetuniverse; want dll2klib; want packagedsdk
			reason "$p -> in-repo MSBuild, target-universe, and direct-driver consumers" ;;
		# ---- anything else ----------------------------------------------------------------------
		*)
			NEED_FULL=1; reason "$p -> FULL (unrecognized path: conservative fallback)" ;;
	esac
}

# ---- suite targets --------------------------------------------------------------------------------
declare -a RUN_ORDER=(compiler_tests nunit_corpus schema sanity lowering stdlib_upstream stdlib_source_array msbuild targetuniverse csharp14 pinvoke dll2klib gate_selection packagedsdk)
declare -A SUITE_TARGET=(
	[compiler_tests]=verify-tests [schema]=verify-schema [sanity]=verify-sanity
	[nunit_corpus]=verify-nunit
	[msbuild]=verify-msbuild
	[targetuniverse]=verify-target-universe [gate_selection]=verify-gate-selection
	[stdlib_upstream]=verify-stdlib-upstream
	[stdlib_source_array]=verify-stdlib-source-array
	[lowering]=verify-lowering [csharp14]=verify-csharp14-extension-abi
	[pinvoke]=verify-pinvoke [dll2klib]=dll2klib-e2e
	[packagedsdk]=verify-packaged-sdk
)

FULL_SUITES=(compiler_tests schema sanity lowering stdlib_upstream stdlib_source_array msbuild targetuniverse csharp14 pinvoke dll2klib gate_selection)

# ---- compute the plan -----------------------------------------------------------------------------
mapfile -t CHANGES < <(collect_changes)

if (( FULL )); then
	CLEAN=1
	for s in "${FULL_SUITES[@]}"; do want "$s"; done
	(( RELEASE )) && want packagedsdk
	reason "--full: complete verify-core set + clean stdlib rebuild"
	(( RELEASE )) && reason "--release: + verify-packaged-sdk"
elif (( ${#CHANGES[@]} == 0 )); then
	reason "(no changes detected vs main and no explicit paths given)"
else
	for c in "${CHANGES[@]}"; do classify "$c"; done
	if (( NEED_FULL )); then
		CLEAN=1   # a broad fallback must also rebuild the stdlib (defeat cache-masking)
		for s in "${FULL_SUITES[@]}"; do want "$s"; done
		reason "==> a broad/unmatched path was seen: escalated to the FULL verify-core set + clean stdlib rebuild"
	fi
fi

# Default IR consumers require the completed producer cohort. Do not repeat it when compiler_tests already owns
# that work, and do not pull the unrelated compile-fail lane into a corpus-only dependency.
if { [[ -v WANT[schema] ]] || [[ -v WANT[sanity] ]]; } && [[ ! -v WANT[compiler_tests] ]]; then
	want nunit_corpus
	reason "schema/sanity -> build the NUnit IR cohort once before its consumers"
fi

# ---- print the plan -------------------------------------------------------------------------------
selected=()
for s in "${RUN_ORDER[@]}"; do [[ -v WANT[$s] ]] && selected+=("$s"); done

echo "== gate.sh plan =="
if (( ${#CHANGES[@]} )); then
	echo "changed paths (${#CHANGES[@]}):"
	printf '  %s\n' "${CHANGES[@]}"
else
	echo "changed paths: (none)"
fi
echo "decisions:"
printf '  %s\n' "${REASONS[@]}"
echo "clean stdlib rebuild: $( ((CLEAN)) && echo YES || echo no )"
if (( ${#selected[@]} )); then
	echo "suites to run: ${selected[*]}"
	targets=()
	for s in "${selected[@]}"; do targets+=("${SUITE_TARGET[$s]}"); done
	echo "make targets to run: ${targets[*]}"
else
	echo "suites to run: (none)"
fi
echo "=================="

if (( DRYRUN )); then
	echo "gate.sh: --dry-run, not executing."
	exit 0
fi

# ---- execute --------------------------------------------------------------------------------------
if (( CLEAN )); then
	echo "gate.sh: clean stdlib rebuild — clearing both built stdlib families"
	make -C "$ROOT" clean-stdlib
fi

if (( ${#selected[@]} == 0 )); then
	echo "gate.sh: nothing to run for this change set — OK."
	exit 0
fi

rc=0; FAILED=(); PASSED=()
for s in "${selected[@]}"; do
	echo
	echo "########## gate.sh: running make ${SUITE_TARGET[$s]} ##########"
	if make -C "$ROOT" "${SUITE_TARGET[$s]}"; then
		PASSED+=("$s")
	else
		FAILED+=("$s"); rc=1
	fi
done

echo
echo "== gate.sh summary =="
echo "passed: ${PASSED[*]:-(none)}"
echo "failed: ${FAILED[*]:-(none)}"
(( rc == 0 )) && echo "gate.sh: GREEN" || echo "gate.sh: RED"
exit $rc
