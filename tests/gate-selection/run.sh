#!/usr/bin/env bash
# Self-test the selector's public dry-run surface and canonical Make/CI gate composition.
set -euo pipefail

ROOT="$(cd -- "$(dirname -- "$0")/../.." && pwd -P)"
source "$ROOT/scripts/lib.sh"

suite_line() { # [gate.sh arguments...]
	bash "$ROOT/scripts/gate.sh" --dry-run "$@" | sed -n 's/^suites to run: //p'
}

FULL_SUITES="$(suite_line --full)"
[[ -n "$FULL_SUITES" && "$FULL_SUITES" != '(none)' ]] || die "could not obtain the FULL suite set"
[[ " $FULL_SUITES " != *' packagedsdk '* ]] || die "ordinary --full unexpectedly includes packagedsdk"
expected_full="compiler_tests schema sanity lowering stdlib_upstream stdlib_source_array msbuild targetuniverse csharp14 pinvoke dll2klib gate_selection"
[[ "$FULL_SUITES" == "$expected_full" ]] || die "FULL must cover every canonical core gate once: got '$FULL_SUITES'"

assert_suites() { # <fixture-name> <changed-path> <expected suites>
	local name="$1" path="$2" expected="$3" actual
	actual="$(suite_line "$path")"
	[[ "$actual" == "$expected" ]] || die "$name: expected suites '$expected', got '$actual'"
}

# Mechanical release/version bumps and package layout changes must exercise the nupkgs that consumers restore.
assert_suites version-bump global.json "$FULL_SUITES packagedsdk"
assert_suites package-version packaging/DotKt.Versions.props "$FULL_SUITES packagedsdk"
assert_suites nested-package-input packaging/DotKt.Sdk/Sdk/Sdk.targets "$FULL_SUITES packagedsdk"
assert_suites package-assembly scripts/pack-nuget.sh "$FULL_SUITES packagedsdk"

# Documentation consumed or guarded by package assembly needs the package gate, but not compiler FULL.
assert_suites readme-version-guard README.md packagedsdk
assert_suites getting-started-version-guard docs/user/getting-started.md packagedsdk
assert_suites packaged-readme packaging/DotKt.README.md packagedsdk
assert_suites packaged-notices THIRD-PARTY-NOTICES.md packagedsdk

# Conservative fallback remains the compiler FULL set; it must not silently become the release gate.
assert_suites unrelated-broad-change build-logic/unknown.input "$FULL_SUITES"
# Shared/upstream compiler inputs must retain the packaged consumer selected by direct backend edits.
for path in toolchain/ir/DotKt.Ir.csproj toolchain/ir toolchain/bir-common/TypeNode.cs toolchain/bir-common \
	toolchain/cir-common/Executable.Model.Generated.cs toolchain/cir-common \
	toolchain/kotc/build.gradle.kts toolchain/dll2klib/Program.cs libraries/stdlib/common/src/generated/_Arrays.kt \
	toolchain/kotc toolchain/dll2klib libraries/stdlib; do
	assert_suites compiler-input-consumers "$path" "$FULL_SUITES packagedsdk"
	plan="$(bash "$ROOT/scripts/gate.sh" --dry-run "$path")"
	grep -qx 'clean stdlib rebuild: YES' <<<"$plan" || die "$path must rebuild the baked stdlib"
done
assert_suites stdlib-snapshot-test tests/stdlib-common-upstream/upstream-v2.5.0.sha256 stdlib_upstream
assert_suites source-owned-array-test tests/stdlib-source-array/SourceArrayProbe.kt stdlib_source_array
assert_suites ilverify-harness tests/ilverify/test_harness.py compiler_tests
assert_suites trimmed-flow-driver tests/ilverify/trimmed-control-flow/Program.cs targetuniverse
assert_suites shared-backend-host tests/ir/backend-host/BackendHost.csproj 'targetuniverse dll2klib packagedsdk'
assert_suites hosted-backend-session tests/ir/backend-session/Program.cs targetuniverse
for path in tests/msbuild/incremental-emission.sh tests/msbuild/carrier-compression.sh \
	tests/msbuild/carrier-inspector tests/msbuild/carrier-inspector/Program.cs; do
	assert_suites shared-msbuild-scenario "$path" 'msbuild packagedsdk'
done
assert_suites carrier-abi-probe tests/msbuild/CarrierAbiDeltaInspector.cs msbuild
for path in tests/roundtrip/metadata-inspector/Program.cs tests/roundtrip/metadata-inspector/CompanionMetadataInspector.csproj; do
	assert_suites shared-carrier-abi-entrypoint "$path" 'compiler_tests msbuild'
done
for path in tests/support/nunit/cohort.sh tests/support/nunit/record-ir.targets tests/run-nunit-tests.sh; do
	assert_suites nunit-cohort "$path" 'compiler_tests schema sanity'
done
verifier_suites="compiler_tests stdlib_source_array csharp14 pinvoke dll2klib packagedsdk"
assert_suites shared-ilverify tests/run-ilverify.sh "$verifier_suites"
mixed_suites="$(suite_line tests/run-ilverify.sh tests/basic/fixtures/SomeTest.kt tests/packaged-sdk/run.sh)"
[[ "$mixed_suites" == "$verifier_suites" ]] || die "overlapping verifier consumers were duplicated: '$mixed_suites'"
assert_suites dll2klib-test tests/special/dll2klib-e2e/run.sh "$FULL_SUITES"
assert_suites schema-consumers scripts/verify-schema.py 'nunit_corpus schema dll2klib'
assert_suites schema-contract docs/bir-cir.schema.json 'nunit_corpus schema dll2klib'
assert_suites source-metadata-contract docs/kotlin-typealias.schema.json 'nunit_corpus schema dll2klib'
assert_suites sanity-corpus scripts/verify-sanity.py 'nunit_corpus sanity'
assert_suites schema-runner tests/ir/run-schema.sh 'nunit_corpus schema'
assert_suites sanity-runner tests/ir/run-sanity.sh 'nunit_corpus sanity'
assert_suites corpus-selection tests/ir/corpus.py 'nunit_corpus schema sanity'
mixed_corpus="$(suite_line scripts/verify-schema.py scripts/verify-sanity.py)"
[[ "$mixed_corpus" == 'nunit_corpus schema sanity dll2klib' ]] || die "IR consumers must share one NUnit producer"
mixed_corpus="$(suite_line tests/basic/fixtures/SomeTest.kt scripts/verify-sanity.py)"
[[ "$mixed_corpus" == 'compiler_tests sanity' ]] || die "compiler tests must not duplicate the NUnit producer"

# MSBuild and target-universe evaluate the in-repo targets; DLL-to-KLIB E2E invokes the tools directly.
targets_suites='msbuild targetuniverse'
assert_suites in-repo-targets-consumers eng/KotlinClr.targets "$targets_suites"
assert_suites in-repo-family-consumers eng/DotKt.StdlibFamily.props "$targets_suites dll2klib packagedsdk"
assert_suites msbuild-task-consumers toolchain/msbuild/WriteAssemblyOptions.cs 'msbuild targetuniverse packagedsdk'
assert_suites sdk-backend-consumers toolchain/backend/backend.csproj 'msbuild targetuniverse packagedsdk'
assert_suites sdk-backend-directory toolchain/backend 'msbuild targetuniverse packagedsdk'
assert_suites compiler-session toolchain/service/CompilerSession.cs 'packagedsdk'
assert_suites live-edits toolchain/edits/EditSession.cs 'packagedsdk'
assert_suites watch-agent toolchain/watch/agent/StartupHook.cs 'packagedsdk'
plan="$(bash "$ROOT/scripts/gate.sh" --dry-run eng/KotlinClr.targets)"
grep -qx 'clean stdlib rebuild: no' <<<"$plan" || die "in-repo targets do not bake the stdlib"
mixed_suites="$(suite_line eng/KotlinClr.targets tests/msbuild/run.sh tests/target-universe/run.sh \
	scripts/verify-schema.py)"
[[ "$mixed_suites" == "nunit_corpus schema $targets_suites dll2klib" ]] || die "overlapping in-repo targets consumers were lost or duplicated: '$mixed_suites'"

# Backend edits affect direct lowering, in-repo builds, CLR import and packaged consumers.
# The C#-only ABI oracle, upstream checksum and policy self-tests do not consume these tools.
compiler_suites='compiler_tests schema sanity lowering stdlib_source_array msbuild targetuniverse pinvoke dll2klib packagedsdk'
for path in toolchain/bir2cir/Program.cs \
	toolchain/bir2cir/Lowering/Generics/FBoundStarProjectionErasure/FBoundStarProjectionErasure.cs \
	toolchain/bir2cir/IR/Generated/BirGraph.Model.Generated.cs \
	toolchain/ilemit/Emitter.Expressions.cs toolchain/bir2cir toolchain/ilemit; do
	assert_suites backend-consumers "$path" "$compiler_suites"
	plan="$(bash "$ROOT/scripts/gate.sh" --dry-run "$path")"
	grep -qx 'clean stdlib rebuild: YES' <<<"$plan" || die "$path must rebuild the baked stdlib"
done
mixed_suites="$(suite_line toolchain/bir2cir/Program.cs toolchain/ilemit/Emitter.Expressions.cs \
	scripts/verify-schema.py tests/target-universe/run.sh)"
[[ "$mixed_suites" == "$compiler_suites" ]] || die "overlapping backend consumers were lost or duplicated: '$mixed_suites'"
mixed_suites="$(suite_line toolchain/bir2cir/Program.cs tests/run-ilverify.sh)"
[[ "$mixed_suites" == 'compiler_tests schema sanity lowering stdlib_source_array msbuild targetuniverse csharp14 pinvoke dll2klib packagedsdk' ]] ||
	die "backend/verifier union must retain the C#-only verifier consumer: '$mixed_suites'"
mixed_suites="$(suite_line toolchain/ilemit/Emitter.Expressions.cs build-logic/unknown.input)"
[[ "$mixed_suites" == "$FULL_SUITES packagedsdk" ]] || die "FULL fallback lost the packaged backend consumer: '$mixed_suites'"

make_plan() {
	make --no-print-directory -n -C "$ROOT" -o toolchain -o stdlib -o pack -o bir2cir -o stdlib-ref "$@"
}
test_commands() { sed -nE '/^(bash|python3) tests\//p' | LC_ALL=C sort; }
read -r -a full_targets <<<"$(bash "$ROOT/scripts/gate.sh" --dry-run --full | sed -n 's/^make targets to run: //p')"
canonical_commands="$(make_plan verify-core | test_commands)"
selected_commands="$(make_plan "${full_targets[@]}" | test_commands)"
[[ -n "$canonical_commands" && "$canonical_commands" == "$selected_commands" ]] ||
	die "FULL test-command multiset differs from canonical Make composition"
mapfile -t ci_targets < <(sed -nE '/(^[[:space:]]*target: verify-|^[[:space:]]*(- )?run: make verify-(nunit|schema|sanity)( |$))/{
	s/^[[:space:]]*(target:|(- )?run: make) //
	p
}' "$ROOT/.github/workflows/verify.yml" | tr ' ' '\n')
(( ${#ci_targets[@]} )) || die "no CI shard targets found"
ci_commands="$(make_plan "${ci_targets[@]}" | test_commands)"
[[ "$canonical_commands" == "$ci_commands" ]] || die "CI shard test-command multiset differs from canonical core"

# Inspect real Make composition without running tool builds or tests. The standalone E2E target
# runs on its own CI shard. It and the source-array consumer must also remain
# present exactly once in the unchanged local integration gate.
for target in verify verify-core "${ci_targets[@]}" verify-packaged-sdk; do
	plan="$(make_plan "$target")"
	count="$(grep -Fxc 'bash tests/special/dll2klib-e2e/run.sh' <<<"$plan" || true)"
	case "$target" in verify|verify-core|verify-integration|verify-dll2klib) expected_count=1 ;; *) expected_count=0 ;; esac
	[[ "$count" == "$expected_count" ]] || die "$target: expected $expected_count DLL-to-KLIB E2E invocation(s), got $count"
	count="$(grep -Fxc 'bash tests/stdlib-source-array/run.sh' <<<"$plan" || true)"
	case "$target" in verify|verify-core|verify-integration|verify-integration-projects) expected_count=1 ;; *) expected_count=0 ;; esac
	[[ "$count" == "$expected_count" ]] || die "$target: expected $expected_count source-array invocation(s), got $count"
done

# Exercise the default Git collector, not only explicit path classification. With rename folding enabled,
# Git reports only docs/moved.props and loses the removed packaging path, incorrectly selecting no gate.
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
mkdir -p "$work/scripts" "$work/packaging" "$work/docs"
cp "$ROOT/scripts/gate.sh" "$ROOT/scripts/lib.sh" "$work/scripts/"
cp "$ROOT/packaging/DotKt.Versions.props" "$work/packaging/moved.props"
git -C "$work" init -q -b main
git -C "$work" add .
git -C "$work" -c user.name=gate-selection -c user.email=gate-selection.invalid \
	-c commit.gpgsign=false commit -qm baseline
git -C "$work" switch -qc topic
git -C "$work" mv packaging/moved.props docs/moved.props
git -C "$work" -c user.name=gate-selection -c user.email=gate-selection.invalid \
	-c commit.gpgsign=false commit -qam rename
rename_suites="$(cd "$work" && bash scripts/gate.sh --dry-run | sed -n 's/^suites to run: //p')"
[[ "$rename_suites" == "$FULL_SUITES packagedsdk" ]] ||
	die "rename-out: expected suites '$FULL_SUITES packagedsdk', got '$rename_suites'"

echo "gate-selection: GREEN"
