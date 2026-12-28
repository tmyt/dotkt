#!/usr/bin/env bash
# NUnit gate driver for the Basic, Interop, Coroutines, and Roundtrip suites.
# See docs/design-nunit-test-harness.md.
#
# It drives the test projects against the LOCALLY-BUILT DotKt SDK (build/nuget-feed via tests/nuget.config,
# design D4) and enforces the audit's machine-readable governance:
#
#   TASK 1 (local SDK): resolves DotKt.Sdk from the local feed, not a published nuget — so the suite tests the
#     compiler in THIS working tree. Requires `make pack` (build/nuget-feed) first.
#   TASK 2 (verdict = dotnet test $? + exact discovery + ilverify): the gate reddens iff a project fails to
#     build, `dotnet test` returns non-zero, the TRX discovery count differs from the reviewed baseline, or ILVerify
#     finds an issue. Exact counts make test additions and removals visible in the same review as their rationale;
#     they also catch VSTest exiting zero after matching an empty or stale test assembly.
#
# Order: recreate DotKt.* in the isolated cache -> restore and clean every project graph -> independent consumer
# builds with shared producers reused -> dotnet test --no-build -> ilverify. The clean cohort is mandatory after
# same-version SDK repacks; no prior-cohort compiler outputs may survive. Green (exit 0) iff
# every project builds, discovers at least one test, every `dotnet test` exits 0, and ILVerify is clean
# against tests/run-ilverify.sh's baseline.
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
source "$ROOT/tests/support/nunit/cohort.sh"
# Invalidate even if feed setup, metadata checks, restore or a later build fails before a new cohort completes.
nunit_discard_corpus "$ROOT"
rm -f -- "$ROOT/build/nunit-ilverify.list"
FEED="$ROOT/build/nuget-feed"
CACHE="$ROOT/build/test-package-cache"
CONFIGURATION="Debug"
METADATA_INSPECTOR_PROJECT="$ROOT/tests/roundtrip/metadata-inspector/CompanionMetadataInspector.csproj"
export PYTHONPATH="$ROOT/tests/roundtrip${PYTHONPATH:+:$PYTHONPATH}"
export METADATA_INSPECTOR_DLL="$ROOT/tests/roundtrip/metadata-inspector/bin/$CONFIGURATION/net10.0/CompanionMetadataInspector.dll"
STDLIB_REF_DLL="$ROOT/build/clr-stdlib/dll/DotKt.Private.Stdlib.dll"
STDLIB_RT_DLL="$ROOT/build/clr-stdlib-rt/dll/DotKt.Stdlib.dll"

# --- the suite projects to build / test / ilverify. Verdict is per-project `dotnet test` $? + exact discovery
#     count + ilverify (see TASK 2). ---------------------------------------------------------------------------
PROJECTS=(
	"tests/basic"
	# Coroutine / suspend lane (docs/design-nunit-test-harness.md §4 "coroutine (+ the one shared harness)"): its
	# OWN suite project (subject-split: basic · interop · coroutines · roundtrip) for the cold-core state-machine
	# family. tests/support/coroutines provides the shared dotkt.support.blockOn drive imported by the fixtures.
	"tests/coroutines"
	# ProjectReference round-trip lane (docs/design-nunit-test-harness.md §3; playbook §3): a producer DotKt library
	# is consumed via <ProjectReference> as its BUILT dll (dll2klib re-import, NOT source) by this NUnit consumer.
	"tests/roundtrip/consumer"
	# Exercise the same producer in a second assembly that also defines a local CharSequence.
	"tests/roundtrip/charsequence-polymorphic-consumer"
	# Bidirectional ProjectReference: Kotlin consumes C#, then a C# NUnit project consumes the emitted Kotlin library
	# at compile time. This also supersedes the former reflection-only reverse-interop case.
	"tests/roundtrip/bidirectional/consumer"
	# C#-PRODUCER interop lane: the CLR-interop cases
	# that shipped a `runtime.cs` (a separately-compiled C# assembly the DotKt code references — cross-module BY
	# CONSTRUCTION) become a PLAIN C# producer csproj (tests/interop/producer) <ProjectReference>'d by this NUnit
	# consumer, which imports the built C# dll through its generated reference KLIB (`import <Ns>.<Type>`).
	"tests/interop/consumer"
)

# Keep consumers that share ProjectReference outputs on the same runner. The
# post-build IR/IL gate consumes both groups; a normal local run still checks all.
shard="${DOTKT_NUNIT_SHARD:-all}"
case "$shard" in
	all) ;;
	core|roundtrip)
		selected=()
		for proj in "${PROJECTS[@]}"; do
			if [[ "$shard" == roundtrip && "$proj" == tests/roundtrip/* ||
			      "$shard" == core && "$proj" != tests/roundtrip/* ]]; then
				selected+=("$proj")
			fi
		done
		PROJECTS=("${selected[@]}")
		;;
	*) echo "run-nunit-tests: unrecognized NUnit shard: $shard" >&2; exit 2 ;;
esac

# Reviewed on the v0.9.8 main baseline at the start of #227. Updating a suite requires updating this number in
# the same change, making otherwise-silent test proliferation or accidental deletion an explicit review event.
declare -A EXPECTED_DISCOVERED=(
	["tests/basic"]=1126
	["tests/coroutines"]=310
	["tests/roundtrip/consumer"]=880
	["tests/roundtrip/charsequence-polymorphic-consumer"]=5
	["tests/roundtrip/bidirectional/consumer"]=80
	["tests/interop/consumer"]=606
)

# Validate the baseline map before doing any expensive work. A new/renamed suite without a reviewed count is a
# harness configuration error, not an observed count change.
for proj in "${PROJECTS[@]}"; do
	if [[ ! -v EXPECTED_DISCOVERED[$proj] ]]; then
		echo "run-nunit-tests: HARNESS ERROR — no EXPECTED_DISCOVERED baseline for $proj"
		exit 1
	fi
done

# Extra DotKt-emitted assemblies (beyond the .ktproj-named one) to ALSO run ilverify over, per consumer project.
# Space-separated list per project. The round-trip consumer copies its referenced DotKt producer DLLs into
# its bin; verify each producer as well as the consumer (§5 order).
declare -A EXTRA_EMIT=(
	["tests/coroutines"]="DotKt.Tests.CoroutineSupport.dll"
	["tests/roundtrip/consumer"]="RoundtripProducer.dll RoundtripProducerMpp.dll RoundtripDefaultPropertySlot.dll UpstreamStdlibProducer.dll RoundtripCompanionExtensions.dll"
	["tests/roundtrip/charsequence-polymorphic-consumer"]="UpstreamStdlibProducer.dll"
	["tests/roundtrip/bidirectional/consumer"]="BidirectionalKotlin.dll"
	["tests/interop/consumer"]="DotKt.Tests.EventSupport.dll"
	# The C#-producer dll is csc-emitted (not ilemit), so it needs no DotKt ilverify of its own; ilverify over the
	# CONSUMER assembly (the .ktproj-named dll) is what proves the emitted interop IL is clean. Its EXTRA_EMIT entry
	# verifies only the Kotlin event-value support DLL, not the plain C# producer.
)

# Read the packed SDK version from the single source of truth so a version bump needs no edit here.
VER_PREFIX="$(grep -oE '<DotKtVersionPrefix>[^<]+' "$ROOT/packaging/DotKt.Versions.props" | sed 's/.*>//')"
VER_SUFFIX="$(grep -oE '<DotKtVersionSuffix>[^<]*' "$ROOT/packaging/DotKt.Versions.props" | sed 's/.*>//')"
VER="$VER_PREFIX${VER_SUFFIX:+-$VER_SUFFIX}"

[[ -d "$FEED" ]] || { echo "run-nunit-tests: local feed $FEED missing — run 'make pack' first"; exit 1; }
ls "$FEED"/DotKt.Sdk.*.nupkg >/dev/null 2>&1 || { echo "run-nunit-tests: no DotKt.Sdk nupkg in $FEED — run 'make pack'"; exit 1; }
echo "run-nunit-tests: local SDK version $VER  (feed: $FEED)"

# Build the shared metadata inspector once. Individual artifact checks execute this exact binary so they neither
# repeat MSBuild/restore work nor depend on the order in which the NUnit projects happen to run.
if [[ "${DOTKT_VERIFY_PREBUILT_TOOLS:-0}" == 1 ]]; then
	export METADATA_INSPECTOR_DLL="$ROOT/build/nunit-metadata-inspector/CompanionMetadataInspector.dll"
	[[ -s "$METADATA_INSPECTOR_DLL" ]] || { echo 'Missing prebuilt NUnit metadata inspector' >&2; exit 1; }
elif ! dotnet build "$METADATA_INSPECTOR_PROJECT" -c "$CONFIGURATION" --no-incremental -v:q --nologo \
	>"$ROOT/build/nunit-metadata-inspector.build.log" 2>&1; then
	echo "run-nunit-tests: METADATA INSPECTOR BUILD FAIL — see build/nunit-metadata-inspector.build.log"
	tail -25 "$ROOT/build/nunit-metadata-inspector.build.log"
	exit 1
fi

# Consumer verification does not inspect the bodies of referenced stdlib methods.
if [[ "$shard" != roundtrip ]]; then
	python3 "$ROOT/tests/assert-charsequence-stdlib-il.py" \
		"$ROOT/build/clr-stdlib-rt/dll/DotKt.Stdlib.dll" \
		"$ROOT/build/nunit-charsequence-stdlib-il.log"
	python3 "$ROOT/tests/assert-coroutine-lexical-self.py" \
		"$ROOT/build/clr-stdlib-rt/dll/DotKt.Stdlib.dll" \
		"$ROOT/build/clr-stdlib-rt/cir" "$ROOT/build/clr-stdlib/cir" \
		"$ROOT/build/nunit-coroutine-lexical-self-il.log"
	python3 "$ROOT/tests/assert-uuid-entropy.py" \
		"$STDLIB_RT_DLL" "$ROOT/build/clr-stdlib-rt/cir" \
		"$ROOT/build/nunit-uuid-entropy-il.log"
fi

# Build the tiny local package used by PackageReferenceTests. It deliberately reaches the Kotlin consumer as a
# NuGet package (not a ProjectReference), replacing the former Avalonia-specific surrogate with the exact contract
# under test: a virtual member from a PackageReference can be overridden by Kotlin.
if [[ "$shard" != roundtrip ]]; then
	dotnet pack "$ROOT/tests/interop/package-producer/PackageInterop.csproj" -o "$FEED" -v q --nologo >/dev/null
fi

# A fresh SDK extraction and transitive clean form one cohort. NUnit/test-sdk packages stay cached.
nunit_prepare_cohort "$ROOT" "$CACHE" "$CONFIGURATION" "${PROJECTS[@]}"

rc=0
declare -a EMITTED=()
for proj in "${PROJECTS[@]}"; do
	dir="$ROOT/$proj"
	# Several projects are named `consumer`; derive log names from the full suite path so their diagnostics never
	# overwrite one another (roundtrip-consumer, roundtrip-bidirectional-consumer, interop-consumer).
	name="${proj//\//-}"
	echo "=========================================================="
	echo "NUnit suite: $proj"

	# Build against the already restored local SDK. A build failure is a red gate.
	if ! nunit_build_project "$ROOT" "$CONFIGURATION" "$proj"; then
		echo "  BUILD FAIL — see build/nunit-$name.build.log"
		# MSBuild's warning summary can push the actual compiler failure out of the tail.
		grep -E 'bir2cir:|ilemit:' "$ROOT/build/nunit-$name.build.log" | tail -20 || true
		tail -25 "$ROOT/build/nunit-$name.build.log"
		rc=1
		continue
	fi
	case "$proj" in
		"tests/basic") inherited_lane=basic ;;
		"tests/roundtrip/consumer") inherited_lane=consumer ;;
		"tests/interop/consumer") inherited_lane=interop ;;
		*) inherited_lane="" ;;
	esac
	if [[ -n "$inherited_lane" ]]; then
		if python3 "$ROOT/tests/assert-inherited-carrier-cir.py" "$inherited_lane" \
			"$dir/obj/$CONFIGURATION/net10.0/cir/InheritedCarrierInterfaceTests.cir.json" \
			>"$ROOT/build/nunit-$name.inherited-carrier-cir.log" 2>&1; then
			echo "  inherited carrier interface contracts are exact and unique"
		else
			echo "  INHERITED CARRIER CIR FAIL — see build/nunit-$name.inherited-carrier-cir.log"
			tail -25 "$ROOT/build/nunit-$name.inherited-carrier-cir.log"; rc=1
		fi
	fi
	if [[ "$proj" == "tests/basic" || "$proj" == "tests/roundtrip/consumer" ]]; then
		if python3 "$ROOT/tests/assert-unit-call-values-cir.py" "${proj##*/}" \
			"$dir/obj/$CONFIGURATION/net10.0/cir/UnitCallValueTests.cir.json" \
			>"$ROOT/build/nunit-$name.unit-call-values-cir.log" 2>&1; then
			echo "  consumed Unit call values retain exact physical result contracts"
		else
			echo "  UNIT CALL VALUES CIR FAIL — see build/nunit-$name.unit-call-values-cir.log"
			tail -25 "$ROOT/build/nunit-$name.unit-call-values-cir.log"; rc=1
		fi
	fi
	if [[ "$proj" == "tests/basic" ]]; then
		python3 "$ROOT/tests/basic/assert-numeric-operands-cir.py" "$dir/obj/$CONFIGURATION/net10.0/cir/MathTests.cir.json" || rc=1
		python3 "$ROOT/tests/basic/assert-native-operands-cir.py" "$dir/obj/$CONFIGURATION/net10.0/cir/NativeOperands.cir.json" || rc=1
		python3 "$ROOT/tests/basic/assert-data-class-array-content-cir.py" "$dir/obj/$CONFIGURATION/net10.0/cir/DataClassArrayContentTests.cir.json" || rc=1
		python3 "$ROOT/tests/assert-protected-family-cir.py" basic "$dir/obj/$CONFIGURATION/net10.0/cir" || rc=1
		if python3 "$ROOT/tests/basic/assert-inherited-mutable-iterator-cir.py" \
			"$dir/obj/$CONFIGURATION/net10.0/bir/InheritedMutableIteratorSlotTests.bir.json" \
			"$dir/obj/$CONFIGURATION/net10.0/cir/InheritedMutableIteratorSlotTests.cir.json" \
			"$STDLIB_REF_DLL" \
			>"$ROOT/build/nunit-$name.inherited-mutable-iterator-cir.log" 2>&1; then
			echo "  inherited iterator operations bind exact local/reference carrier slots"
		else
			echo "  INHERITED ITERATOR SLOT FAIL — see build/nunit-$name.inherited-mutable-iterator-cir.log"
			tail -25 "$ROOT/build/nunit-$name.inherited-mutable-iterator-cir.log"; rc=1
		fi
		if python3 "$ROOT/tests/basic/assert-checked-reference-casts-bir.py" \
			"$dir/obj/$CONFIGURATION/net10.0/bir/CheckedReferenceCastTests.bir.json" \
			>"$ROOT/build/nunit-$name.checked-reference-casts-bir.log" 2>&1; then
			echo "  explicit non-null reference casts retain Kotlin null rejection"
		else
			echo "  CHECKED REFERENCE CAST BIR FAIL — see build/nunit-$name.checked-reference-casts-bir.log"
			tail -25 "$ROOT/build/nunit-$name.checked-reference-casts-bir.log"; rc=1
		fi
		if ! jq -e '
			(.types | INDEX(.name)) as $types
			| [.. | objects | select(.k == "new" and .propertyFunction != null)] as $uses
			| ($uses | map(.args | length) | unique) == [0, 1]
			and all($uses[]; . as $use
				| ($use.constructorDeclarationId | type) == "string"
				and ($types[$use.type.name].ctors | map(.declarationId)) == [$use.constructorDeclarationId])
			and ($uses | map(.constructorDeclarationId) | unique | length) == ($uses | length)
		' "$dir/obj/$CONFIGURATION/net10.0/bir/ReferencesPropertiesAndContractsTests.bir.json" >/dev/null; then
			echo "  LIFTED PROPERTY CONSTRUCTOR FAIL — construction did not retain its lifted declaration ID"; rc=1
		fi
		if python3 "$ROOT/tests/basic/assert-qualified-rich-enum-owners.py" \
			"$dir/obj/$CONFIGURATION/net10.0/bir/QualifiedRichEnumTests.bir.json" \
			"$dir/obj/$CONFIGURATION/net10.0/cir/QualifiedRichEnumTests.cir.json" \
			>"$ROOT/build/nunit-$name.qualified-rich-enum-owners.log" 2>&1; then
			echo "  local rich-enum metadata reads retain qualified declaration owners"
		else
			echo "  QUALIFIED RICH ENUM OWNER FAIL — see build/nunit-$name.qualified-rich-enum-owners.log"
			tail -25 "$ROOT/build/nunit-$name.qualified-rich-enum-owners.log"; rc=1
		fi
		if dotnet "$METADATA_INSPECTOR_DLL" --unsigned-array-identities "$STDLIB_REF_DLL" \
			"$ROOT/build/clr-stdlib-rt/dll/DotKt.Stdlib.dll" \
			"$dir/obj/$CONFIGURATION/net10.0/bir/ArrayIteratorCarrierTests.bir.json" \
			"$dir/obj/$CONFIGURATION/net10.0/bir/UnsignedArrayMemberTests.bir.json" \
			>"$ROOT/build/nunit-$name.unsigned-array-identities.log" 2>&1; then
			echo "  unsigned array declarations, calls and carrier members retain exact source identities"
		else
			echo "  UNSIGNED ARRAY IDENTITY FAIL — see build/nunit-$name.unsigned-array-identities.log"
			tail -25 "$ROOT/build/nunit-$name.unsigned-array-identities.log"; rc=1
		fi
		if python3 "$ROOT/tests/basic/assert-private-file-declaration-ids-bir.py" \
			"$dir/obj/$CONFIGURATION/net10.0/bir" \
			>"$ROOT/build/nunit-$name.private-file-identities.log" 2>&1; then
			echo "  source-file private declarations and selected calls retain separate identities"
		else
			echo "  PRIVATE FILE IDENTITY BIR FAIL — see build/nunit-$name.private-file-identities.log"
			tail -25 "$ROOT/build/nunit-$name.private-file-identities.log"; rc=1
		fi
		if python3 "$ROOT/tests/basic/assert-captured-local-extension-bir.py" \
			"$dir/obj/$CONFIGURATION/net10.0/bir/CapturedLocalExtensionReceiverTests.bir.json" \
			>"$ROOT/build/nunit-$name.captured-local-extension.log" 2>&1; then
			echo "  local extension receivers retain their authored argument identities"
		else
			echo "  CAPTURED LOCAL EXTENSION BIR FAIL — see build/nunit-$name.captured-local-extension.log"
			tail -25 "$ROOT/build/nunit-$name.captured-local-extension.log"; rc=1
		fi
		if python3 "$ROOT/tests/basic/assert-top-level-unchecked-generic-cir.py" \
			"$dir/obj/$CONFIGURATION/net10.0/bir/TopLevelUncheckedGenericCastTests.bir.json" \
			"$dir/obj/$CONFIGURATION/net10.0/bir/TopLevelUncheckedGenericReader.bir.json" \
			"$dir/obj/$CONFIGURATION/net10.0/cir/TopLevelUncheckedGenericCastTests.cir.json" \
			>"$ROOT/build/nunit-$name.top-level-unchecked-generic.log" 2>&1; then
			echo "  selected top-level unchecked results retain deferred storage and concrete checks"
		else
			echo "  TOP-LEVEL UNCHECKED GENERIC FAIL — see build/nunit-$name.top-level-unchecked-generic.log"
			tail -25 "$ROOT/build/nunit-$name.top-level-unchecked-generic.log"; rc=1
		fi
		if python3 "$ROOT/tests/basic/assert-unit-block-values-bir.py" "$dir/obj/$CONFIGURATION/net10.0/bir/UnitBlockValueTests.bir.json" \
			>"$ROOT/build/nunit-$name.unit-block-values-bir.log" 2>&1; then
			echo "  Unit blocks retain ordered statements and their Kotlin result"
		else
			echo "  UNIT BLOCK VALUES BIR FAIL — see build/nunit-$name.unit-block-values-bir.log"
			tail -25 "$ROOT/build/nunit-$name.unit-block-values-bir.log"; rc=1
		fi
		if python3 "$ROOT/tests/basic/assert-local-subject-identity-bir.py" "$dir/obj/$CONFIGURATION/net10.0/bir/LocalSubjectIdentityTests.bir.json" \
			>"$ROOT/build/nunit-$name.local-subject-identity-bir.log" 2>&1; then
			echo "  ordinary local declarations retain their branch assignment identity"
		else
			echo "  LOCAL SUBJECT IDENTITY BIR FAIL — see build/nunit-$name.local-subject-identity-bir.log"
			tail -25 "$ROOT/build/nunit-$name.local-subject-identity-bir.log"; rc=1
		fi
		if python3 "$ROOT/tests/basic/assert-unit-try-values-bir.py" "$dir/obj/$CONFIGURATION/net10.0/bir/UnitTryValueTests.bir.json" \
			>"$ROOT/build/nunit-$name.unit-try-values-bir.log" 2>&1; then
			echo "  Unit try branches explicitly assign their Kotlin result"
		else
			echo "  UNIT TRY VALUES BIR FAIL — see build/nunit-$name.unit-try-values-bir.log"
			tail -25 "$ROOT/build/nunit-$name.unit-try-values-bir.log"; rc=1
		fi
		default_vararg_bir="$dir/obj/$CONFIGURATION/net10.0/bir/VarargOmissionTests.bir.json"
		if python3 "$ROOT/tests/basic/assert-inherited-default-vararg-bir.py" "$default_vararg_bir" \
			>"$ROOT/build/nunit-$name.inherited-default-vararg.log" 2>&1; then
			echo "  inherited default varargs retain their array slot"
		else
			echo "  INHERITED DEFAULT VARARG FAIL — see build/nunit-$name.inherited-default-vararg.log"
			tail -25 "$ROOT/build/nunit-$name.inherited-default-vararg.log"; rc=1
		fi
		projected_array_cir="$dir/obj/$CONFIGURATION/net10.0/cir/GenericsTests.cir.json"
		if python3 "$ROOT/tests/basic/assert-projected-covariant-array-cir.py" "$projected_array_cir" "$METADATA_INSPECTOR_DLL" \
			>"$ROOT/build/nunit-$name.projected-covariant-array.log" 2>&1; then
			echo "  projected covariant arrays use exact CLR carriers"
		else
			echo "  PROJECTED COVARIANT ARRAY FAIL — see build/nunit-$name.projected-covariant-array.log"
			tail -25 "$ROOT/build/nunit-$name.projected-covariant-array.log"; rc=1
		fi
		constrained_carrier_cir="$dir/obj/$CONFIGURATION/net10.0/cir/ConstrainedCarrierTests.cir.json"
		constrained_carrier_bir="$dir/obj/$CONFIGURATION/net10.0/bir/ConstrainedCarrierTests.bir.json"
		if python3 "$ROOT/tests/basic/assert-constrained-carrier-cir.py" "$constrained_carrier_cir" "$constrained_carrier_bir" \
			>"$ROOT/build/nunit-$name.constrained-carrier.log" 2>&1; then
			echo "  constrained generic carrier calls preserve source bounds and direct dispatch"
		else
			echo "  CONSTRAINED CARRIER FAIL — see build/nunit-$name.constrained-carrier.log"
			tail -25 "$ROOT/build/nunit-$name.constrained-carrier.log"; rc=1
		fi
		star_copy_cir="$dir/obj/$CONFIGURATION/net10.0/cir/DefaultArgumentTests.cir.json"
		if python3 "$ROOT/tests/basic/assert-star-copy-default-fields-cir.py" "$star_copy_cir" "$METADATA_INSPECTOR_DLL" \
			>"$ROOT/build/nunit-$name.star-copy-default-fields.log" 2>&1; then
			echo "  star-projected copy defaults use existential getter slots"
		else
			echo "  STAR COPY DEFAULT FIELD BINDING FAIL — see build/nunit-$name.star-copy-default-fields.log"
			tail -25 "$ROOT/build/nunit-$name.star-copy-default-fields.log"; rc=1
		fi
		abstract_super_bir="$dir/obj/$CONFIGURATION/net10.0/bir/RuntimeTypesVisibilityAndCrossFileTests.bir.json"
		abstract_super_cir="$dir/obj/$CONFIGURATION/net10.0/cir/RuntimeTypesVisibilityAndCrossFileTests.cir.json"
		if python3 "$ROOT/tests/basic/assert-abstract-super-binding.py" \
			"$abstract_super_bir" "$abstract_super_cir" \
			>"$ROOT/build/nunit-$name.abstract-super-binding.log" 2>&1; then
			echo "  abstract slots bodyless + class-super declaration binding OK"
		else
			echo "  ABSTRACT/SUPER BINDING FAIL — see build/nunit-$name.abstract-super-binding.log"
			tail -25 "$ROOT/build/nunit-$name.abstract-super-binding.log"; rc=1
		fi
		if python3 "$ROOT/tests/basic/assert-existential-return-cir.py" "$abstract_super_cir" "$METADATA_INSPECTOR_DLL" \
			>"$ROOT/build/nunit-$name.existential-return.log" 2>&1; then
			echo "  existential calls state physical returns + semantic projections"
		else
			echo "  EXISTENTIAL RETURN BINDING FAIL — see build/nunit-$name.existential-return.log"
			tail -25 "$ROOT/build/nunit-$name.existential-return.log"; rc=1
		fi
		nullable_cir="$dir/obj/$CONFIGURATION/net10.0/cir/NullableTests.cir.json"
		if python3 "$ROOT/tests/basic/assert-nullable-array-unsafe-accessor-cir.py" "$nullable_cir" \
			>"$ROOT/build/nunit-$name.nullable-array-unsafe-accessor.log" 2>&1; then
			echo "  inherited nullable-generic arrays state physical access + concrete projection"
		else
			echo "  NULLABLE ARRAY UNSAFEACCESSOR FAIL — see build/nunit-$name.nullable-array-unsafe-accessor.log"
			tail -25 "$ROOT/build/nunit-$name.nullable-array-unsafe-accessor.log"; rc=1
		fi
		unchecked_cir="$dir/obj/$CONFIGURATION/net10.0/cir/UncheckedGenericCastReturnTests.cir.json"
		if python3 "$ROOT/tests/basic/assert-unchecked-generic-unsafe-accessor-cir.py" "$unchecked_cir" "$METADATA_INSPECTOR_DLL" \
			>"$ROOT/build/nunit-$name.unchecked-generic-unsafe-accessor.log" 2>&1; then
			echo "  unchecked generic object ABI keeps concrete UnsafeAccessor use projections"
		else
			echo "  UNCHECKED GENERIC UNSAFEACCESSOR FAIL — see build/nunit-$name.unchecked-generic-unsafe-accessor.log"
			tail -25 "$ROOT/build/nunit-$name.unchecked-generic-unsafe-accessor.log"; rc=1
		fi
		inherited_callable_cir="$dir/obj/$CONFIGURATION/net10.0/cir/InheritedProtectedCallableTests.cir.json"
		if python3 "$ROOT/tests/basic/assert-inherited-protected-callable-cir.py" "$inherited_callable_cir" \
			>"$ROOT/build/nunit-$name.inherited-protected-callable.log" 2>&1; then
			echo "  inherited protected callable uses its local base owner + physical ABI"
		else
			echo "  INHERITED PROTECTED CALLABLE FAIL — see build/nunit-$name.inherited-protected-callable.log"
			tail -25 "$ROOT/build/nunit-$name.inherited-protected-callable.log"; rc=1
		fi
	fi
	if [[ "$proj" == "tests/roundtrip/charsequence-polymorphic-consumer" ]]; then
		if ! jq -e '
			[.. | objects | select(.k == "new"
				and .memberRef.assembly == "RoundtripProducer"
				and (.memberRef.declaringType.name | contains("CharSequenceSupertypesKt")
					and contains("$PropRef")))] as $constructors
			| ($constructors | length) == 2
			and ($constructors | map(.memberRef.declaringType.name) | unique | length) == 1
			and ($constructors | map(.memberRef.declaringType.args) | unique | length) == 2
			and ([.. | objects | select(.memberRef.name? == "liftedPropertyReference")] | length) == 0
		' "$dir/obj/$CONFIGURATION/net10.0/cir/CharSequenceConstructorTests.cir.json" >/dev/null; then
			echo "  INLINE PROPERTY CONSTRUCTOR FAIL — missing selected producer constructor"; rc=1
		fi
		if python3 "$ROOT/tests/roundtrip/assert-charsequence-boundary-inline.py" --polymorphic \
			"$ROOT/tests/roundtrip/upstream-stdlib-producer/obj/$CONFIGURATION/net10.0/cir/CharSequenceBoundaries.cir.json" \
			"$dir/obj/$CONFIGURATION/net10.0/bir/CharSequencePolymorphicInlineTests.bir.json" \
			"$dir/obj/$CONFIGURATION/net10.0/cir/CharSequencePolymorphicInlineTests.cir.json" \
			"$METADATA_INSPECTOR_DLL" \
			>"$ROOT/build/nunit-$name.charsequence-boundary-inline.log" 2>&1; then
			echo "  spliced CharSequence receivers retain native and nominal dispatch"
		else
			echo "  POLYMORPHIC CHARSEQUENCE INLINE RECEIVER FAIL"
			tail -25 "$ROOT/build/nunit-$name.charsequence-boundary-inline.log"; rc=1
		fi
	fi
	if [[ "$proj" == "tests/coroutines" ]]; then
		if python3 "$ROOT/tests/coroutines/assert-default-frame-bir.py" \
			"$dir/obj/$CONFIGURATION/net10.0/bir/LocalSuspendDefaultFrameTests.bir.json" \
			>"$ROOT/build/nunit-$name.default-frame.log" 2>&1; then
			echo "  default closures retain caller-owned generic bounds"
		else
			echo "  DEFAULT FRAME BIR FAIL — see build/nunit-$name.default-frame.log"
			tail -25 "$ROOT/build/nunit-$name.default-frame.log"; rc=1
		fi
	fi
	# The companion round-trip fixture has two independent metadata contracts in addition to execution: the producer
	# DLL must carry an explicit trusted owner/name/representation record, and dll2klib must wire that record into the
	# standard KLIB companion_object_name + nested class graph. Inspect both artifacts so a mutually-compatible
	# producer/consumer bug cannot make the behavioral test pass while either interchange boundary is malformed.
	if [[ "$proj" == "tests/roundtrip/consumer" ]]; then
		# Exact MethodDef binding can mask a setter signature written in the child's frame.
		jq -e '
			[.. | objects | select(.k? == "callInstance" and .method == "Value" and .prop == "set")]
			| length == 2 and all(.[];
				.target.nativeMethodKey != null and .target.ownerType.name == "InheritedGenericOwners.Base`1"
				and .sig[0].of == {"t":"tv","scope":"type","i":0})
		' "$dir/obj/$CONFIGURATION/net10.0/bir/InheritedGenericOwnerTests.bir.json" >/dev/null || {
			echo "  Lifted property setter lost its declaring frame"; rc=1
		}
		companion_owner="$(jq -er '.types[] | select(.nestedIn == null)
			| select(.methods | any(.name == "get_relocatedContextField")) | .name' \
			"$ROOT/tests/roundtrip/producer/obj/$CONFIGURATION/net10.0/cir/Ctxparams.cir.json")"
		getter_ref="$(dotnet "$METADATA_INSPECTOR_DLL" --fixture-method \
			"$ROOT/tests/roundtrip/producer/obj/$CONFIGURATION/net10.0/RoundtripProducer.dll" "$companion_owner" get_relocatedContextField)"
		if jq -e --arg getter "$getter_ref" '
			($getter | length > 0)
			and ([.. | objects | select(.method? == "relocatedContextField" or .name? == "relocatedContextField")]
				| any(.k == "callStatic" and .prop == "get" and .target.declarationId == $getter and .companionReceiver == null)
				and all(.k != "staticField"))
		' "$dir/obj/$CONFIGURATION/net10.0/bir/KotlinMetadataRoundtripTests.bir.json" \
			>"$ROOT/build/nunit-$name.relocated-companion-getter.log" 2>&1; then
			echo "  relocated companion property preserves its producer-selected getter ID"
		else
			echo "  RELOCATED COMPANION GETTER IDENTITY FAIL"
			tail -25 "$ROOT/build/nunit-$name.relocated-companion-getter.log"; rc=1
		fi
		# Inherited calls select the constructed public owner. The authored
		# override's lineage is relative to the declaration (IndexedRows<K,T>).
		jq -e '[.. | objects | select(.target.ownerType.classifier.name? == "IndexedRows"
			and (.method? == "removeAt" or (.method? == "set" and .prop? == "index-set")))
			| .method as $method | .target.overrides[] | select(.owner.name == "kotlin.collections.MutableList")
			| [$method, .selectedPublicDeclaration == true, .owner.args]] | sort_by(.[0], .[2][0].t)
			| . == [["removeAt", true, [{"t":"fqn","name":"kotlin.String"}]],
			        ["removeAt", true, [{"t":"tv","scope":"type","i":0}]],
			        ["set", false, [{"t":"tv","scope":"type","i":1}]]]' \
			"$dir/obj/$CONFIGURATION/net10.0/bir/InheritedAbstractCollectionTests.bir.json" >/dev/null || {
			echo "  IMPORTED MUTATION FAIL — list element escaped its selected frame"; rc=1; }
		if jq -e --slurpfile cir "$dir/obj/$CONFIGURATION/net10.0/cir/PortableMutableRenderingTests.cir.json" '
			([.. | objects | select(.k? == "callInline" and
				.callee? == "roundtrip.mutablepolicy.renderMutableInline")] | length >= 2) and
			($cir[0] | [.. | objects | select(.method? == "renderMutableInline" and
				(.k? == "callStatic" or .k? == "callInstance"))] | length == 0)
		' "$dir/obj/$CONFIGURATION/net10.0/bir/PortableMutableRenderingTests.bir.json" \
			>"$ROOT/build/nunit-$name.object-slot-inline.log" 2>&1; then
			echo "  Object-slot tests materialize imported inline payloads rather than calling wrappers"
		else
			echo "  OBJECT SLOT INLINE COVERAGE FAIL"
			tail -25 "$ROOT/build/nunit-$name.object-slot-inline.log"; rc=1
		fi
		if python3 "$ROOT/tests/roundtrip/assert-coroutine-lexical-inline.py" \
			"$ROOT/tests/roundtrip/producer/obj/$CONFIGURATION/net10.0/cir/CoroutineLexicalSelfFrames.cir.json" \
			"$dir/obj/$CONFIGURATION/net10.0/bir/CoroutineLexicalSelfFrameTests.bir.json" \
			"$dir/obj/$CONFIGURATION/net10.0/cir/CoroutineLexicalSelfFrameTests.cir.json" \
			>"$ROOT/build/nunit-$name.coroutine-lexical-inline.log" 2>&1; then
			echo "  imported coroutine lexical aliases and captures retain consistent physical carriers"
		else
			echo "  COROUTINE LEXICAL INLINE FAIL"
			tail -25 "$ROOT/build/nunit-$name.coroutine-lexical-inline.log"; rc=1
		fi
		if python3 "$ROOT/tests/roundtrip/assert-native-value-contracts-cir.py" \
			"$ROOT/tests/roundtrip/producer/obj/$CONFIGURATION/net10.0/cir/ConstructorCarrierStorage.cir.json" \
			"$dir/obj/$CONFIGURATION/net10.0/cir/NativeValueFramePreservationTests.cir.json" \
			"$dir/obj/$CONFIGURATION/net10.0/cir/DependentCallableFrameTests.cir.json" \
			>"$ROOT/build/nunit-$name.native-value-contracts.log" 2>&1; then
			echo "  native locations and demanded constraints retain their exact physical contracts"
		else
			echo "  NATIVE VALUE CONTRACTS FAIL"
			tail -25 "$ROOT/build/nunit-$name.native-value-contracts.log"; rc=1
		fi
		if python3 "$ROOT/tests/roundtrip/assert-inherited-source-forwarder-cir.py" \
			"$ROOT/tests/roundtrip/producer/obj/$CONFIGURATION/net10.0/cir/Genq.cir.json" \
			"$dir/obj/$CONFIGURATION/net10.0/bir/CrossModuleMetadataTests.bir.json" \
			"$dir/obj/$CONFIGURATION/net10.0/cir/CrossModuleMetadataTests.cir.json" \
			>"$ROOT/build/nunit-$name.inherited-source-forwarder.log" 2>&1; then
			echo "  physical inherited forwarders retain source declaration and CLR slot identities"
		else
			echo "  INHERITED SOURCE FORWARDER FAIL"
			tail -25 "$ROOT/build/nunit-$name.inherited-source-forwarder.log"; rc=1
		fi
		if python3 "$ROOT/tests/roundtrip/assert-associated-generic-carrier-cir.py" \
			"$ROOT/tests/roundtrip/producer/obj/$CONFIGURATION/net10.0/cir/CapturedGenericInvocation.cir.json" \
			"$dir/obj/$CONFIGURATION/net10.0/bir/CapturedGenericInvocationTests.bir.json" \
			"$dir/obj/$CONFIGURATION/net10.0/cir/CapturedGenericInvocationTests.cir.json" \
			"$METADATA_INSPECTOR_DLL" \
			>"$ROOT/build/nunit-$name.associated-generic-carrier.log" 2>&1; then
			echo "  generic carrier calls retain exact source association and independent method frames"
		else
			echo "  ASSOCIATED GENERIC CARRIER FAIL"
			tail -25 "$ROOT/build/nunit-$name.associated-generic-carrier.log"; rc=1
		fi
		if python3 "$ROOT/tests/roundtrip/assert-imported-operator-carrier-cir.py" \
			"$ROOT/tests/roundtrip/producer/obj/$CONFIGURATION/net10.0/cir/ValueReturningOperators.cir.json" \
			"$dir/obj/$CONFIGURATION/net10.0/bir/ImportedSetResultTests.bir.json" \
			"$dir/obj/$CONFIGURATION/net10.0/cir/ImportedSetResultTests.cir.json" \
			>"$ROOT/build/nunit-$name.imported-operator-carrier.log" 2>&1; then
			echo "  imported operators retain selected carrier identity and exact lexical super frames"
		else
			echo "  IMPORTED OPERATOR CARRIER FAIL"
			tail -25 "$ROOT/build/nunit-$name.imported-operator-carrier.log"; rc=1
		fi
		if python3 "$ROOT/tests/roundtrip/assert-inherited-default-method-cir.py" \
			"$ROOT/tests/roundtrip/producer/obj/$CONFIGURATION/net10.0/bir/DefaultPropertySlot.bir.json" \
			"$ROOT/tests/roundtrip/producer/obj/$CONFIGURATION/net10.0/cir/DefaultPropertySlot.cir.json" \
			"$dir/obj/$CONFIGURATION/net10.0/cir/InheritedGenericDefaultCollisionTests.cir.json" \
			"$dir/obj/$CONFIGURATION/net10.0/bir/InheritedGenericDefaultCollisionTests.bir.json" \
			>"$ROOT/build/nunit-$name.inherited-default-method-cir.log" 2>&1; then
			echo "  inherited defaults retain exact source IDs and native ancestor MethodImpls"
		else
			echo "  INHERITED DEFAULT METHOD SLOT FAIL"
			tail -25 "$ROOT/build/nunit-$name.inherited-default-method-cir.log"; rc=1
		fi
		if python3 "$ROOT/tests/roundtrip/assert-array-content-inline-cir.py" \
			"$ROOT/tests/roundtrip/producer/obj/$CONFIGURATION/net10.0/cir/ArrayContent.cir.json" \
			"$dir/obj/$CONFIGURATION/net10.0/bir/ArrayContentTests.bir.json" \
			"$dir/obj/$CONFIGURATION/net10.0/cir/ArrayContentTests.cir.json" \
			"$METADATA_INSPECTOR_DLL" \
			>"$ROOT/build/nunit-$name.array-content-inline.log" 2>&1; then
			echo "  array-content metadata survives actual cross-DLL inline splicing"
		else
			echo "  ARRAY CONTENT INLINE METADATA FAIL"
			tail -25 "$ROOT/build/nunit-$name.array-content-inline.log"; rc=1
		fi
		if python3 "$ROOT/tests/roundtrip/assert-charsequence-boundary-inline.py" \
			"$ROOT/tests/roundtrip/upstream-stdlib-producer/obj/$CONFIGURATION/net10.0/cir/CharSequenceBoundaries.cir.json" \
			"$dir/obj/$CONFIGURATION/net10.0/bir/CharSequenceBoundaryTests.bir.json" \
			"$dir/obj/$CONFIGURATION/net10.0/cir/CharSequenceBoundaryTests.cir.json" \
			"$METADATA_INSPECTOR_DLL" \
			>"$ROOT/build/nunit-$name.charsequence-boundary-inline.log" 2>&1; then
			echo "  CharSequence inline metadata survives the actual DLL boundary"
		else
			echo "  CHARSEQUENCE INLINE METADATA FAIL"
			tail -25 "$ROOT/build/nunit-$name.charsequence-boundary-inline.log"; rc=1
		fi
		if python3 "$ROOT/tests/roundtrip/assert-enum-declarations.py" \
			"$dir/obj/$CONFIGURATION/net10.0/cir/PrivateRichEnumCollisionTests.cir.json" \
			"$dir/obj/$CONFIGURATION/net10.0/bir/PortableDurationUnitTests.bir.json" \
			"$dir/obj/$CONFIGURATION/net10.0/cir/PortableDurationUnitTests.cir.json" \
			>"$ROOT/build/nunit-$name.enum-declarations.log" 2>&1; then
			echo "  enum operations retain the selected declarations across KLIB and DLL boundaries"
		else
			echo "  ENUM DECLARATIONS FAIL"
			tail -25 "$ROOT/build/nunit-$name.enum-declarations.log"; rc=1
		fi
		producer_dll="$ROOT/tests/roundtrip/producer/bin/$CONFIGURATION/net10.0/RoundtripProducer.dll"
		producer_klib="$dir/obj/$CONFIGURATION/net10.0/klib/RoundtripProducer.klib"
		value_storage_log="$ROOT/build/nunit-$name.value-storage-identity.log"
		if ! dotnet "$METADATA_INSPECTOR_DLL" --value-storage-identity "$producer_dll" >"$value_storage_log" 2>&1; then
			echo "  VALUE STORAGE IDENTITY FAIL"
			tail -25 "$value_storage_log"; rc=1
		fi
		if ! dotnet "$METADATA_INSPECTOR_DLL" --klib-function-roles "$producer_dll" "$producer_klib" \
			"$dir/obj/$CONFIGURATION/net10.0/klib/RoundtripProducerMpp.klib" \
			>"$ROOT/build/nunit-$name.function-roles.log" 2>&1; then
			echo "  FUNCTION TYPE ROLES FAIL"
			tail -25 "$ROOT/build/nunit-$name.function-roles.log"; rc=1
		fi
		if ! python3 "$ROOT/tests/roundtrip/assert-fragment-constant.py" \
			"$ROOT/toolchain/kotc/build/install/kotc/bin/kotc" \
			"$ROOT/build/clr-stdlib-frontend-klib/kotlin-stdlib-clr-frontend.klib" "$producer_klib" \
			>"$ROOT/build/nunit-$name.fragment-constant.log" 2>&1; then
			echo "  FRAGMENT CONSTANT FAIL"; tail -25 "$ROOT/build/nunit-$name.fragment-constant.log"; rc=1
		fi
		if dotnet "$METADATA_INSPECTOR_DLL" --representation-types "$STDLIB_REF_DLL" "$STDLIB_RT_DLL" \
			"$ROOT/tests/roundtrip/upstream-stdlib-producer/bin/$CONFIGURATION/net10.0/UpstreamStdlibProducer.dll" \
			"$dir/obj/$CONFIGURATION/net10.0/klib/UpstreamStdlibProducer.klib" \
			"$dir/obj/$CONFIGURATION/net10.0/bir/RepresentationTypeTests.bir.json" \
			>"$ROOT/build/nunit-$name.representation-types.log" 2>&1; then
			echo "  trusted representation classifiers survive both twins and DLL projection"
		else
			echo "  REPRESENTATION TYPE METADATA FAIL"
			tail -25 "$ROOT/build/nunit-$name.representation-types.log"; rc=1
		fi
		if dotnet "$METADATA_INSPECTOR_DLL" --number-representation "$STDLIB_REF_DLL" "$producer_dll" "$producer_klib" \
			>"$ROOT/build/nunit-$name.number-representation.log" 2>&1; then
			echo "  Number slots and source bounds survive reference/DLL/KLIB boundaries"
		else
			echo "  NUMBER REPRESENTATION METADATA FAIL"
			tail -25 "$ROOT/build/nunit-$name.number-representation.log"; rc=1
		fi
		if dotnet "$METADATA_INSPECTOR_DLL" --projected-array-attributes "$producer_dll" \
			>"$ROOT/build/nunit-$name.projected-array-attributes.log" 2>&1; then
			echo "  projected array slots preserve native attribute declarations and blobs"
		else
			echo "  PROJECTED ARRAY ATTRIBUTE FAIL"
			tail -25 "$ROOT/build/nunit-$name.projected-array-attributes.log"; rc=1
		fi
		if dotnet "$METADATA_INSPECTOR_DLL" --projected-collection-returns "$producer_dll" "$producer_klib" --with-joined-return \
			>"$ROOT/build/nunit-$name.projected-collection-returns.log" 2>&1; then
			echo "  projected collection values preserve source signatures and exact native CLR declarations"
		else
			echo "  PROJECTED COLLECTION RETURN METADATA FAIL"
			tail -25 "$ROOT/build/nunit-$name.projected-collection-returns.log"; rc=1
		fi
		if bash "$ROOT/tests/roundtrip/assert-enum-callable-frame.sh" \
			>"$ROOT/build/nunit-$name.enum-callable-frame.log" 2>&1; then
			echo "  enum callable references preserve declaration-relative override facts"
		else
			echo "  ENUM CALLABLE FRAME FAIL"
			tail -25 "$ROOT/build/nunit-$name.enum-callable-frame.log"; rc=1
		fi
		if python3 "$ROOT/tests/roundtrip/assert-unchecked-top-level-identity.py" \
			"$ROOT/tests/roundtrip/producer/obj/$CONFIGURATION/net10.0/bir/UncheckedTopLevelIdentity.bir.json" \
			"$dir/obj/$CONFIGURATION/net10.0/bir/UncheckedTopLevelIdentityTests.bir.json" \
			"$dir/obj/$CONFIGURATION/net10.0/cir/UncheckedTopLevelIdentityTests.cir.json" \
			>"$ROOT/build/nunit-$name.unchecked-top-level-identity.log" 2>&1; then
			echo "  referenced generic results stay isolated from same-named local erased producers"
		else
			echo "  UNCHECKED TOP-LEVEL IDENTITY FAIL — see build/nunit-$name.unchecked-top-level-identity.log"
			tail -25 "$ROOT/build/nunit-$name.unchecked-top-level-identity.log"; rc=1
		fi
		if dotnet "$METADATA_INSPECTOR_DLL" --overload-priority "$producer_dll" "$producer_klib" \
			>"$ROOT/build/nunit-$name.overload-priority.log" 2>&1; then
			echo "  source function priority survives PE/KLIB projection"
		else
			echo "  SOURCE OVERLOAD PRIORITY FAIL"
			tail -25 "$ROOT/build/nunit-$name.overload-priority.log"; rc=1
		fi
		if dotnet "$METADATA_INSPECTOR_DLL" --charsequence-supertypes "$producer_dll" "$producer_klib" \
			>"$ROOT/build/nunit-$name.charsequence-supertypes.log" 2>&1; then
			echo "  Kotlin public supertype classifier identity preserved across DLL imports"
		else
			echo "  CHARSEQUENCE SUPERTYPE FAIL"
			tail -25 "$ROOT/build/nunit-$name.charsequence-supertypes.log"; rc=1
		fi
		if dotnet "$METADATA_INSPECTOR_DLL" --type-declaration-visibility "$producer_dll" "$producer_klib" \
			>"$ROOT/build/nunit-$name.type-visibility.log" 2>&1 \
			&& bash "$ROOT/tests/roundtrip/assert-published-api-visibility.sh" "$dir/obj/$CONFIGURATION/net10.0/klib" \
			>>"$ROOT/build/nunit-$name.type-visibility.log" 2>&1; then
			echo "  PublishedApi types retain source visibility and public inline ABI"
		else
			echo "  TYPE VISIBILITY FAIL"
			tail -25 "$ROOT/build/nunit-$name.type-visibility.log"; rc=1
		fi
		if dotnet "$METADATA_INSPECTOR_DLL" --constructor-kinds "$producer_klib" \
			>"$ROOT/build/nunit-$name.constructor-kinds.log" 2>&1; then
			echo "  exact source constructor kinds survive fresh DLL/KLIB projection"
		else
			echo "  CONSTRUCTOR KIND FAIL"; tail -25 "$ROOT/build/nunit-$name.constructor-kinds.log"; rc=1
		fi
		if dotnet "$METADATA_INSPECTOR_DLL" --callable-declaration-visibility "$producer_dll" "$producer_klib" \
			>"$ROOT/build/nunit-$name.callable-visibility.log" 2>&1 \
			&& dotnet "$METADATA_INSPECTOR_DLL" --inherited-callable-visibility \
				"$dir/obj/$CONFIGURATION/net10.0/klib/PropertyMetadata.klib" \
				>>"$ROOT/build/nunit-$name.callable-visibility.log" 2>&1 \
			&& bash "$ROOT/tests/roundtrip/assert-reference-callable-visibility.sh" \
				"$METADATA_INSPECTOR_DLL" >>"$ROOT/build/nunit-$name.callable-visibility.log" 2>&1; then
			echo "  callable source visibility survives public inline ABI and reference body stripping"
		else
			echo "  CALLABLE VISIBILITY FAIL — see build/nunit-$name.callable-visibility.log"
			tail -25 "$ROOT/build/nunit-$name.callable-visibility.log"; rc=1
		fi
		if bash "$ROOT/tests/roundtrip/assert-published-override-reference.sh" \
			"$dir/obj/$CONFIGURATION/net10.0/klib" "$producer_dll" "$METADATA_INSPECTOR_DLL" \
			>"$ROOT/build/nunit-$name.referenced-override.log" 2>&1; then
			echo "  internal override retains the exact referenced public CLR slot"
		else
			echo "  REFERENCED OVERRIDE FAIL"
			tail -25 "$ROOT/build/nunit-$name.referenced-override.log"; rc=1
		fi
		for alias_producer in RoundtripProducer RoundtripProducerMpp; do
			alias_consumer=()
			[[ "$alias_producer" != RoundtripProducer ]] || alias_consumer=("$dir/bin/$CONFIGURATION/net10.0/RoundtripConsumer.Tests.dll")
			if dotnet "$METADATA_INSPECTOR_DLL" --typealias-declarations \
				"$dir/bin/$CONFIGURATION/net10.0/$alias_producer.dll" \
				"$dir/obj/$CONFIGURATION/net10.0/klib/$alias_producer.klib" \
				"${alias_consumer[@]}" \
				>"$ROOT/build/nunit-$name.$alias_producer.typealiases.log" 2>&1; then
				echo "  $alias_producer assembly typealias carriers and KLIB declarations OK"
			else
				echo "  TYPEALIAS METADATA FAIL"
				tail -25 "$ROOT/build/nunit-$name.$alias_producer.typealiases.log"; rc=1
			fi
		done
		if dotnet "$METADATA_INSPECTOR_DLL" --throwable-source-identity "$producer_dll" "$producer_klib" \
			>"$ROOT/build/nunit-$name.throwable-source-identity.log" 2>&1; then
			echo "  Kotlin alias source identity and exact CLR exception signature OK"
		else
			echo "  THROWABLE SOURCE IDENTITY FAIL"
			tail -25 "$ROOT/build/nunit-$name.throwable-source-identity.log"; rc=1
		fi
		if dotnet "$METADATA_INSPECTOR_DLL" --continuation-source-supertypes "$producer_dll" "$producer_klib" \
			>"$ROOT/build/nunit-$name.continuation-source-supertypes.log" 2>&1; then
			echo "  Continuation source inheritance, member types and bounds are exact"
		else
			echo "  CONTINUATION SOURCE SUPERTYPES FAIL — see build/nunit-$name.continuation-source-supertypes.log"
			tail -25 "$ROOT/build/nunit-$name.continuation-source-supertypes.log"; rc=1
		fi
		if dotnet "$METADATA_INSPECTOR_DLL" --suspend-inline-declarations "$producer_dll" "$producer_klib" \
			>"$ROOT/build/nunit-$name.suspend-inline-declarations.log" 2>&1; then
			echo "  suspend inline source carrier and declaration flags are preserved"
		else
			echo "  SUSPEND INLINE DECLARATIONS FAIL"
			tail -25 "$ROOT/build/nunit-$name.suspend-inline-declarations.log"; rc=1
		fi
		if dotnet "$METADATA_INSPECTOR_DLL" --klib-nonnull-bounds "$producer_klib" \
			>"$ROOT/build/nunit-$name.nonnull-bounds.log" 2>&1; then
			echo "  non-null and nullable generic source bounds OK"
		else
			echo "  NONNULL BOUNDS FAIL"
			tail -25 "$ROOT/build/nunit-$name.nonnull-bounds.log"; rc=1
		fi
		if dotnet "$METADATA_INSPECTOR_DLL" --klib-inner-source-parameters "$producer_klib" \
			>"$ROOT/build/nunit-$name.inner-source-parameters.log" 2>&1; then
			echo "  inner source parameter indices, variance and bounds OK"
		else
			echo "  INNER SOURCE PARAMETERS FAIL"
			tail -25 "$ROOT/build/nunit-$name.inner-source-parameters.log"; rc=1
		fi
		producer_bir="$ROOT/tests/roundtrip/producer/obj/$CONFIGURATION/net10.0/bir/DispatchAndCompanion.bir.json"
		producer_cir="$ROOT/tests/roundtrip/producer/obj/$CONFIGURATION/net10.0/cir/DispatchAndCompanion.cir.json"
		ownership_bir="$ROOT/tests/roundtrip/producer/obj/$CONFIGURATION/net10.0/bir/NestedOwnership.bir.json"
		ownership_cir="$ROOT/tests/roundtrip/producer/obj/$CONFIGURATION/net10.0/cir/NestedOwnership.cir.json"
		if ! jq -e '[.. | objects | select(.k == "callStatic" and .memberRef.name? == "$ref$invoke"
			and (.memberRef.returnType.name? | strings | contains("ReferenceEntry$star")))]
			| length > 0 and all(.[]; .ret == .memberRef.returnType and .ret.assembly == "RoundtripProducer")' \
			"$dir/obj/$CONFIGURATION/net10.0/cir/NamedInnerConstructorSelectionTests.cir.json" >/dev/null; then
			echo "  REFERENCED INNER CONSTRUCTOR RETURN LOST ITS SELECTED TYPEDEF"; rc=1
		fi
		consumer_cir="$dir/obj/$CONFIGURATION/net10.0/cir/CrossModuleMetadataTests.cir.json"
		referenced_method_generic_cir="$dir/obj/$CONFIGURATION/net10.0/cir/ReferencedProtectedMethodGenericTests.cir.json"
		referenced_generic_owner_cir="$dir/obj/$CONFIGURATION/net10.0/cir/ReferencedProtectedGenericOwnerTests.cir.json"
		consumer_dll="$dir/bin/$CONFIGURATION/net10.0/RoundtripConsumer.Tests.dll"
		if dotnet "$METADATA_INSPECTOR_DLL" --nested-type-carriers "$consumer_dll" \
			>"$ROOT/build/nunit-$name.nested-type-carriers.log" 2>&1; then
			echo "  reexported nested source classifiers and argument order preserved"
		else
			echo "  NESTED TYPE CARRIER FAIL — see build/nunit-$name.nested-type-carriers.log"
			tail -25 "$ROOT/build/nunit-$name.nested-type-carriers.log"; rc=1
		fi
		if python3 "$ROOT/tests/roundtrip/assert-existential-return-cir.py" \
			"$dir/obj/$CONFIGURATION/net10.0/bir/CrossModuleMetadataTests.bir.json" "$consumer_cir" \
			"$METADATA_INSPECTOR_DLL" \
			>"$ROOT/build/nunit-$name.existential-return.log" 2>&1; then
			echo "  referenced existential calls state physical returns + semantic projections"
		else
			echo "  REFERENCED EXISTENTIAL RETURN BINDING FAIL — see build/nunit-$name.existential-return.log"
			tail -25 "$ROOT/build/nunit-$name.existential-return.log"; rc=1
		fi
		if python3 "$ROOT/tests/roundtrip/assert-referenced-method-generic-unsafe-accessor-cir.py" \
			"$referenced_method_generic_cir" \
			"$ROOT/tests/roundtrip/producer/obj/$CONFIGURATION/net10.0/cir/ReferencedProtectedMethodGeneric.cir.json" \
			>"$ROOT/build/nunit-$name.referenced-method-generic-unsafe-accessor.log" 2>&1; then
			echo "  referenced method-generic UnsafeAccessor target/value arity remains coherent"
		else
			echo "  REFERENCED METHOD-GENERIC UNSAFEACCESSOR FAIL — see build/nunit-$name.referenced-method-generic-unsafe-accessor.log"
			tail -25 "$ROOT/build/nunit-$name.referenced-method-generic-unsafe-accessor.log"; rc=1
		fi
		if python3 "$ROOT/tests/roundtrip/assert-referenced-generic-owner-unsafe-accessor-cir.py" \
			"$ROOT/tests/roundtrip/producer/obj/$CONFIGURATION/net10.0/cir/ReferencedProtectedGenericOwner.cir.json" \
			"$referenced_generic_owner_cir" \
			"$METADATA_INSPECTOR_DLL" \
			>"$ROOT/build/nunit-$name.referenced-generic-owner-unsafe-accessor.log" 2>&1; then
			echo "  referenced generic-owner UnsafeAccessor physical frame + use projection OK"
		else
			echo "  REFERENCED GENERIC-OWNER UNSAFEACCESSOR FAIL — see build/nunit-$name.referenced-generic-owner-unsafe-accessor.log"
			tail -25 "$ROOT/build/nunit-$name.referenced-generic-owner-unsafe-accessor.log"; rc=1
		fi
		if python3 "$ROOT/tests/roundtrip/assert-ordinary-parameter-slots-cir.py" \
			"$dir/obj/$CONFIGURATION/net10.0/cir/OrdinaryParameterSlotTests.cir.json" \
			>"$ROOT/build/nunit-$name.ordinary-parameter-slots.log" 2>&1; then
			echo "  shared Kotlin/native slots retain the selected physical forwarding signature"
		else
			echo "  ORDINARY PARAMETER SLOT FAIL — see build/nunit-$name.ordinary-parameter-slots.log"
			tail -25 "$ROOT/build/nunit-$name.ordinary-parameter-slots.log"; rc=1
		fi
		if python3 "$ROOT/tests/roundtrip/assert-source-result-identity-cir.py" \
			"$ROOT/tests/roundtrip/producer/obj/$CONFIGURATION/net10.0/cir/InheritedInnerResults.cir.json" \
			"$dir/obj/$CONFIGURATION/net10.0/cir/InheritedInnerResultTests.cir.json" \
			"$ROOT/tests/roundtrip/producer/obj/$CONFIGURATION/net10.0/cir/IterableIdentity.cir.json" \
			"$dir/obj/$CONFIGURATION/net10.0/cir/IterableIdentityTests.cir.json" \
			"$METADATA_INSPECTOR_DLL" \
			>"$ROOT/build/nunit-$name.source-result-identity.log" 2>&1; then
			echo "  caller-frame results and source iterable identities survive physical projection"
		else
			echo "  SOURCE RESULT/IDENTITY FAIL — see build/nunit-$name.source-result-identity.log"
			tail -25 "$ROOT/build/nunit-$name.source-result-identity.log"; rc=1
		fi
		python3 "$ROOT/tests/roundtrip/assert-list-forwarder-cir.py" \
			"$ROOT/tests/roundtrip/producer/obj/$CONFIGURATION/net10.0/cir/InheritedAbstractCollections.cir.json" || rc=1
		if python3 "$ROOT/tests/roundtrip/assert-default-companion-frame-cir.py" \
			"$dir/obj/$CONFIGURATION/net10.0/cir/DefaultCompanionCallbackTests.cir.json" \
			>"$ROOT/build/nunit-$name.default-companion-frame.log" 2>&1; then
			echo "  default closure representation metadata preserved"
		else
			echo "  DEFAULT COMPANION FRAME FAIL — see build/nunit-$name.default-companion-frame.log"
			tail -25 "$ROOT/build/nunit-$name.default-companion-frame.log"; rc=1
		fi
		if python3 "$ROOT/tests/roundtrip/assert-suspend-witness-metadata.py" \
			"$ROOT/tests/roundtrip/producer/obj/$CONFIGURATION/net10.0/cir/SuspendWitnessMetadata.cir.json" \
			"$dir/obj/$CONFIGURATION/net10.0/cir/SuspendWitnessMetadataTests.cir.json" \
			>"$ROOT/build/nunit-$name.suspend-witness-metadata.log" 2>&1; then
			echo "  suspend bridges retain hidden witness declaration metadata"
		else
			echo "  SUSPEND WITNESS METADATA FAIL — see build/nunit-$name.suspend-witness-metadata.log"
			tail -25 "$ROOT/build/nunit-$name.suspend-witness-metadata.log"; rc=1
		fi
		if bash "$ROOT/tests/roundtrip/run-flags-lookalike-negative.sh" "$METADATA_INSPECTOR_DLL" \
			>"$ROOT/build/nunit-$name.flags-lookalike.log" 2>&1; then
			echo "  same-FQN System.Enum/FlagsAttribute lookalikes do not project flags operations"
		else
			echo "  FLAGS LOOKALIKE NEGATIVE FAIL — see build/nunit-$name.flags-lookalike.log"
			tail -25 "$ROOT/build/nunit-$name.flags-lookalike.log"; rc=1
		fi
		if dotnet "$METADATA_INSPECTOR_DLL" \
			"$producer_dll" "$producer_klib" "$producer_bir" "$producer_cir" "$ownership_bir" "$ownership_cir" "$consumer_dll" \
			>"$ROOT/build/nunit-$name.metadata.log" 2>&1; then
			echo "  companion + nested-ownership BIR/CIR/DLL/KLIB metadata OK"
		else
			echo "  COMPANION METADATA FAIL — see build/nunit-$name.metadata.log"
			tail -25 "$ROOT/build/nunit-$name.metadata.log"; rc=1
		fi
		if dotnet "$METADATA_INSPECTOR_DLL" \
			--klib-package-properties "$producer_klib" "roundtrip.reifiednullability" \
			"contextPropertyMatches,ordinaryPropertyValue,propertyMatches,reifiedPropertyValue,secondPropertyMatches" \
			>"$ROOT/build/nunit-$name.reified-property-surface.log" 2>&1; then
			echo "  generic accessors remain package properties after DLL-to-KLIB projection"
		else
			echo "  GENERIC PROPERTY KLIB SHAPE FAIL — see build/nunit-$name.reified-property-surface.log"
			tail -25 "$ROOT/build/nunit-$name.reified-property-surface.log"; rc=1
		fi
		if dotnet "$METADATA_INSPECTOR_DLL" \
			--reified-witness-contract "$producer_dll" "$producer_klib" "roundtrip.reifiednullability" \
			>"$ROOT/build/nunit-$name.reified-witness-contract.log" 2>&1; then
			echo "  semantic reified and nullable-witness ABI remain independent"
		else
			echo "  REIFIED/WITNESS CONTRACT FAIL — see build/nunit-$name.reified-witness-contract.log"
			tail -25 "$ROOT/build/nunit-$name.reified-witness-contract.log"; rc=1
		fi
		if dotnet "$METADATA_INSPECTOR_DLL" --default-witness-contract "$producer_dll" \
			"$consumer_dll" \
			>"$ROOT/build/nunit-$name.default-witness-contract.log" 2>&1; then
			echo "  omitted defaults demand caller witnesses; explicit arguments do not"
		else
			echo "  DEFAULT WITNESS CONTRACT FAIL — see build/nunit-$name.default-witness-contract.log"
			tail -25 "$ROOT/build/nunit-$name.default-witness-contract.log"; rc=1
		fi
		annotation_project="$ROOT/tests/roundtrip/annotation-reference/AnnotationReference.ktproj"
		annotation_log="$ROOT/build/nunit-$name.declaration-annotations.log"
		annotation_obj="${annotation_project%/*}/obj/$CONFIGURATION/net10.0"
		annotation_impl="${annotation_project%/*}/bin/$CONFIGURATION/net10.0/AnnotationReference.dll"
		annotation_ref="$annotation_obj/ref/AnnotationReference.dll"
		annotation_klib="$annotation_obj/annotation-reference-probe/AnnotationReference.klib"
		annotation_native="$ROOT/tests/roundtrip/property-slot-producer/RoundtripPropertySlot.csproj"
		annotation_native_v2="$annotation_obj/native-v2"
		if dotnet build "$annotation_project" -c "$CONFIGURATION" -v:q --nologo >"$annotation_log" 2>&1 && \
			dotnet build "$annotation_native" -c "$CONFIGURATION" -v:q --nologo --no-restore \
				-p:AssemblyVersion=2.0.0.0 -p:IntermediateOutputPath="$annotation_obj/native-v2-intermediate/" \
				-o "$annotation_native_v2" >>"$annotation_log" 2>&1 && \
			(
				# Keep the producer's v1 AssemblyRef, but consume a resolved v2
				# of the same native attribute library.
				sed -E '/\/RoundtripPropertySlot\.dll\r?$/d' "$annotation_obj/dotkt-reference-klibs.rsp" \
					>"$annotation_obj/annotation-reference-probe.rsp"
				printf '\n%s\n' "$annotation_native_v2/RoundtripPropertySlot.dll" "$annotation_ref" \
					>>"$annotation_obj/annotation-reference-probe.rsp"
				dotnet "$ROOT/build/dll2klib-bin/dll2klib.dll" --out "$annotation_obj/annotation-reference-probe" \
					@"$annotation_obj/annotation-reference-probe.rsp"
			) >>"$annotation_log" 2>&1 && \
			dotnet "$METADATA_INSPECTOR_DLL" --overload-priority "$annotation_ref" "$annotation_klib" "$annotation_ref" \
				>>"$annotation_log" 2>&1 && \
			dotnet "$METADATA_INSPECTOR_DLL" --declaration-annotations "$producer_dll" \
				"$annotation_ref" "$producer_klib" "$annotation_klib" \
				>>"$annotation_log" 2>&1 && ( \
					out="$dir/obj/$CONFIGURATION/net10.0"; \
					{ cat "$out/dotkt-reference-klibs.rsp"; printf '\n%s\n' "$consumer_dll"; } >"$out/linked-reference-annotations.rsp"; \
					dotnet "$ROOT/build/dll2klib-bin/dll2klib.dll" --out "$out/linked-reference-annotations" @"$out/linked-reference-annotations.rsp" && \
					dotnet "$METADATA_INSPECTOR_DLL" --linked-reference-annotations "$consumer_dll" \
						"$out/linked-reference-annotations/RoundtripConsumer.Tests.klib" && \
					dotnet "$METADATA_INSPECTOR_DLL" --source-variance "$annotation_impl" "$annotation_ref" "$annotation_klib"; \
				) \
				>>"$annotation_log" 2>&1; then
			echo "  declaration annotations retain their exact CLR and Kotlin targets across assemblies"
			if ! dotnet "$METADATA_INSPECTOR_DLL" --native-callable-access "$annotation_impl" "$annotation_ref" "$annotation_klib" \
				>>"$annotation_log" 2>&1; then
				echo "  NATIVE CALLABLE ACCESS FAIL"
				tail -25 "$annotation_log"; rc=1
			fi
		else
			echo "  DECLARATION ANNOTATIONS FAIL"
			tail -25 "$ROOT/build/nunit-$name.declaration-annotations.log"; rc=1
		fi
		class_only="$ROOT/tests/roundtrip/default-property-slot-producer"
		if ! dotnet "$METADATA_INSPECTOR_DLL" --class-only-carriers \
			"$class_only/bin/$CONFIGURATION/net10.0/RoundtripDefaultPropertySlot.dll" \
			"$class_only/obj/$CONFIGURATION/net10.0/ref/RoundtripDefaultPropertySlot.dll"; then
			echo "  CLASS-ONLY COMPILER ATTRIBUTE DEFINITIONS FAIL"; rc=1
		fi
		if dotnet "$METADATA_INSPECTOR_DLL" --dsl-marker-values "$producer_klib" && \
			bash "$ROOT/tests/roundtrip/run-import-negative.sh" "$producer_klib" \
			>"$ROOT/build/nunit-$name.import-negative.log" 2>&1; then
			echo "  imported reified declarations and annotation targets enforce frontend restrictions"
		else
			echo "  IMPORTED FRONTEND NEGATIVE FAIL — see build/nunit-$name.import-negative.log"
			tail -25 "$ROOT/build/nunit-$name.import-negative.log"; rc=1
		fi
		if dotnet "$METADATA_INSPECTOR_DLL" \
			--klib-package-nullable-method-bound "$producer_klib" "starprojection" \
			"referencedNullableMethodBound" \
			>"$ROOT/build/nunit-$name.nullable-method-bound.log" 2>&1; then
			echo "  nullable method type-parameter bound survives DLL-to-KLIB projection"
		else
			echo "  NULLABLE METHOD BOUND KLIB SHAPE FAIL — see build/nunit-$name.nullable-method-bound.log"
			tail -25 "$ROOT/build/nunit-$name.nullable-method-bound.log"; rc=1
		fi
		if dotnet "$METADATA_INSPECTOR_DLL" \
			--klib-package-nullable-method-bound "$producer_klib" "starprojection" \
			"referencedNullableSuspendMethodBound" \
			>"$ROOT/build/nunit-$name.nullable-suspend-method-bound.log" 2>&1; then
			echo "  nullable suspend method type-parameter bound survives DLL-to-KLIB projection"
		else
			echo "  NULLABLE SUSPEND METHOD BOUND KLIB SHAPE FAIL — see build/nunit-$name.nullable-suspend-method-bound.log"
			tail -25 "$ROOT/build/nunit-$name.nullable-suspend-method-bound.log"; rc=1
		fi
		if dotnet "$METADATA_INSPECTOR_DLL" \
			--klib-class-declared-override-nullable-method-bound "$producer_klib" \
			"starprojection.ReferencedNullableMethodImplementation" \
			"inheritedNullableMethodBound" \
			>"$ROOT/build/nunit-$name.nullable-inherited-method-bound.log" 2>&1; then
			echo "  authored override preserves nullable owner-dependent method bound"
		else
			echo "  NULLABLE INHERITED METHOD BOUND KLIB SHAPE FAIL — see build/nunit-$name.nullable-inherited-method-bound.log"
			tail -25 "$ROOT/build/nunit-$name.nullable-inherited-method-bound.log"; rc=1
		fi
		if dotnet "$METADATA_INSPECTOR_DLL" \
			--klib-class-properties "$producer_klib" \
			"roundtrip.memberextensionsurface.GenericMemberPropertyHost" \
			"memberMatches,ordinaryMemberValue,ordinaryMemberCount" \
			>"$ROOT/build/nunit-$name.member-extension-property-surface.log" 2>&1; then
			echo "  generic member-extension accessors remain class properties after DLL-to-KLIB projection"
		else
			echo "  GENERIC MEMBER-EXTENSION PROPERTY KLIB SHAPE FAIL — see build/nunit-$name.member-extension-property-surface.log"
			tail -25 "$ROOT/build/nunit-$name.member-extension-property-surface.log"; rc=1
		fi
		if bash "$ROOT/tests/roundtrip/run-metadata-fixtures.sh" "$METADATA_INSPECTOR_DLL" \
			>"$ROOT/build/nunit-$name.metadata-fixtures.log" 2>&1; then
			echo "  companion, enum order and foreign attribute imports OK"
		else
			echo "  METADATA FIXTURE FAIL — see build/nunit-$name.metadata-fixtures.log"
			tail -25 "$ROOT/build/nunit-$name.metadata-fixtures.log"; rc=1
		fi
	fi
	if [[ "$proj" == "tests/coroutines" ]]; then
		owner_suspend_cir="$dir/obj/$CONFIGURATION/net10.0/cir/OwnerConstrainedSuspendTests.cir.json"
		if python3 "$ROOT/tests/coroutines/assert-owner-constrained-suspend-cir.py" "$owner_suspend_cir" "$METADATA_INSPECTOR_DLL" \
			>"$ROOT/build/nunit-$name.owner-constrained-suspend-cir.log" 2>&1; then
			echo "  owner-constrained suspend metadata and generic frames OK"
		else
			echo "  OWNER-CONSTRAINED SUSPEND CIR FAIL — see build/nunit-$name.owner-constrained-suspend-cir.log"
			tail -25 "$ROOT/build/nunit-$name.owner-constrained-suspend-cir.log"; rc=1
		fi
		coroutine_cir="$dir/obj/$CONFIGURATION/net10.0/cir/SuspendDispatchTests.cir.json"
		if python3 "$ROOT/tests/coroutines/assert-suspend-super-cir.py" "$coroutine_cir" \
			>"$ROOT/build/nunit-$name.suspend-super-cir.log" 2>&1; then
			echo "  suspend super-call cold-entry CIR dispatch OK"
		else
			echo "  SUSPEND SUPER CIR FAIL — see build/nunit-$name.suspend-super-cir.log"
			tail -25 "$ROOT/build/nunit-$name.suspend-super-cir.log"; rc=1
		fi
		generic_super_cir="$dir/obj/$CONFIGURATION/net10.0/cir/GenericSuspendSuperTests.cir.json"
		if python3 "$ROOT/tests/coroutines/assert-generic-suspend-super-cir.py" "$generic_super_cir" \
			>"$ROOT/build/nunit-$name.generic-suspend-super-cir.log" 2>&1; then
			echo "  generic suspend super receiver frames OK"
		else
			echo "  GENERIC SUSPEND SUPER CIR FAIL — see build/nunit-$name.generic-suspend-super-cir.log"
			tail -25 "$ROOT/build/nunit-$name.generic-suspend-super-cir.log"; rc=1
		fi
		inline_frame_cir="$dir/obj/$CONFIGURATION/net10.0/cir/CrossinlineSuspendObjectTests.cir.json"
		if python3 "$ROOT/tests/coroutines/assert-inline-suspend-frame-cir.py" "$inline_frame_cir" "$METADATA_INSPECTOR_DLL" \
			>"$ROOT/build/nunit-$name.inline-suspend-frame-cir.log" 2>&1; then
			echo "  inline suspend carrier generic frame OK"
		else
			echo "  INLINE SUSPEND FRAME CIR FAIL — see build/nunit-$name.inline-suspend-frame-cir.log"
			tail -25 "$ROOT/build/nunit-$name.inline-suspend-frame-cir.log"; rc=1
		fi
		materialized_frame_cir="$dir/obj/$CONFIGURATION/net10.0/cir/MaterializedLambdaCaptureTests.cir.json"
		if python3 "$ROOT/tests/coroutines/assert-materialized-constructed-frame-cir.py" "$materialized_frame_cir" \
			>"$ROOT/build/nunit-$name.materialized-constructed-frame-cir.log" 2>&1; then
			echo "  materialized constructed intrinsic generic frame OK"
		else
			echo "  MATERIALIZED CONSTRUCTED FRAME CIR FAIL — see build/nunit-$name.materialized-constructed-frame-cir.log"
			tail -25 "$ROOT/build/nunit-$name.materialized-constructed-frame-cir.log"; rc=1
		fi
	fi
	if [[ "$proj" == "tests/interop/consumer" ]]; then
		if python3 "$ROOT/tests/interop/assert-delegated-event-links.py" \
			"$dir/obj/$CONFIGURATION/net10.0/cir/ClrEventDelegationSupport.cir.json" \
			"$dir/obj/$CONFIGURATION/net10.0/cir/ClrEventTests.cir.json" \
			>"$ROOT/build/nunit-$name.delegated-event-links.log" 2>&1; then
			echo "  delegated event handles retain their local and external accessor identities"
		else
			echo "  DELEGATED EVENT LINK FAIL"
			tail -25 "$ROOT/build/nunit-$name.delegated-event-links.log"; rc=1
		fi
		if python3 "$ROOT/tests/interop/assert-projected-call-lifts-bir.py" \
			"$dir/obj/$CONFIGURATION/net10.0/bir/DelegateOverloadTests.bir.json" \
			"$dir/obj/$CONFIGURATION/net10.0/bir/ExtensionMethodTests.bir.json" \
			>"$ROOT/build/nunit-$name.projected-call-lifts.log" 2>&1; then
			echo "  projected CLR call arguments have no orphaned delegate lifts"
		else
			echo "  PROJECTED CALL LIFT FAIL"; tail -25 "$ROOT/build/nunit-$name.projected-call-lifts.log"; rc=1
		fi
		if python3 "$ROOT/tests/assert-protected-family-cir.py" fields "$dir/obj/$CONFIGURATION/net10.0/cir" \
			>"$ROOT/build/nunit-$name.protected-field-cir.log" 2>&1; then
			echo "  direct protected fields retain their exact selected storage rather than interface properties"
		else
			echo "  PROTECTED FIELD CIR FAIL"
			tail -25 "$ROOT/build/nunit-$name.protected-field-cir.log"; rc=1
		fi
		interop_dll="$dir/bin/$CONFIGURATION/net10.0/InteropConsumer.Tests.dll"
		interop_klib="$dir/obj/$CONFIGURATION/net10.0/klib/InteropProducer.klib"
		if ! {
			dotnet "$METADATA_INSPECTOR_DLL" --klib-interface-nrt \
				"$dir/obj/$CONFIGURATION/net10.0/klib/InteropProducerNrt.klib" &&
			dotnet "$METADATA_INSPECTOR_DLL" --native-final-reimplementation "$interop_dll"
		} >"$ROOT/build/nunit-$name.interface-nrt.log" 2>&1; then
			echo "  INTERFACE NULLABILITY FAIL"
			tail -25 "$ROOT/build/nunit-$name.interface-nrt.log"; rc=1
		fi
		if dotnet "$METADATA_INSPECTOR_DLL" --native-constructor-kinds "$interop_klib" \
			>"$ROOT/build/nunit-$name.constructor-kinds.log" 2>&1; then
			echo "  native ordinary constructors are secondary; annotation constructor model retained"
		else
			echo "  NATIVE CONSTRUCTOR KIND FAIL"; tail -25 "$ROOT/build/nunit-$name.constructor-kinds.log"; rc=1
		fi
		if python3 "$ROOT/tests/interop/assert-native-overload-identity.py" \
			"$dir/obj/$CONFIGURATION/net10.0/bir/NativeOverloadIdentityTests.bir.json" \
			"$dir/obj/$CONFIGURATION/net10.0/cir/NativeOverloadIdentityTests.cir.json" \
			>"$ROOT/build/nunit-$name.native-overload-identity.log" 2>&1; then
			echo "  native overload declarations survive owner substitution without reselection"
		else
			echo "  NATIVE OVERLOAD IDENTITY FAIL — see build/nunit-$name.native-overload-identity.log"
			tail -25 "$ROOT/build/nunit-$name.native-overload-identity.log"; rc=1
		fi
		if ! dotnet "$METADATA_INSPECTOR_DLL" --klib-completed-native-accessors "$interop_klib"; then
			echo "  COMPLETED NATIVE ACCESSOR KLIB FAIL"; rc=1
		fi
		if dotnet "$METADATA_INSPECTOR_DLL" --klib-explicit-field-slots "$interop_klib" \
			>"$ROOT/build/nunit-$name.explicit-field-slots.log" 2>&1; then
			echo "  visible fields retain their types and visibility beside hidden interface slots"
		else
			echo "  EXPLICIT FIELD SLOT KLIB FAIL — see build/nunit-$name.explicit-field-slots.log"
			tail -25 "$ROOT/build/nunit-$name.explicit-field-slots.log"; rc=1
		fi
		if dotnet "$METADATA_INSPECTOR_DLL" --external-awaiters "$interop_klib" \
			>"$ROOT/build/nunit-$name.external-awaiters.log" 2>&1; then
			echo "  external awaiter result frames and ConfigureAwait capability preserved"
		else
			echo "  EXTERNAL AWAITER KLIB FAIL — see build/nunit-$name.external-awaiters.log"
			tail -25 "$ROOT/build/nunit-$name.external-awaiters.log"; rc=1
		fi
		flags_bir="$dir/obj/$CONFIGURATION/net10.0/bir/ClrFlagsEnumTests.bir.json"
		flags_cir="$dir/obj/$CONFIGURATION/net10.0/cir/ClrFlagsEnumTests.cir.json"
		if dotnet "$METADATA_INSPECTOR_DLL" --imported-enum-literals \
			"$dir/bin/$CONFIGURATION/net10.0/InteropProducer.dll" "$interop_klib" \
			"$dir/obj/$CONFIGURATION/net10.0/bir/ImportedEnumLiteralTests.bir.json" \
			"$dir/obj/$CONFIGURATION/net10.0/cir/ImportedEnumLiteralTests.cir.json" \
			"$interop_dll" \
			>"$ROOT/build/nunit-$name.imported-enum-literals.log" 2>&1; then
			echo "  imported enum entries retain exact native declaration identities and physical bits"
		else
			echo "  IMPORTED ENUM LITERAL METADATA FAIL — see build/nunit-$name.imported-enum-literals.log"
			tail -25 "$ROOT/build/nunit-$name.imported-enum-literals.log"; rc=1
		fi
		if dotnet "$METADATA_INSPECTOR_DLL" \
			--klib-flags-enum "$interop_klib" FlagsInterop.AccessFlags "$flags_bir" "$flags_cir" \
			>"$ROOT/build/nunit-$name.flags-enum.log" 2>&1; then
			echo "  CLR [Flags] exact KLIB signatures and BIR-to-CIR carrier consumption OK"
		else
			echo "  CLR FLAGS ENUM METADATA FAIL — see build/nunit-$name.flags-enum.log"
			tail -25 "$ROOT/build/nunit-$name.flags-enum.log"; rc=1
		fi
		if dotnet "$METADATA_INSPECTOR_DLL" \
			--klib-csharp-extension-shape "$interop_klib" C1Net C1Net.Ext tripled \
			>"$ROOT/build/nunit-$name.extension-shape.log" 2>&1; then
			echo "  C# extension projects as one namespace extension plus one ordinary CLR static"
		else
			echo "  C# EXTENSION KLIB SHAPE FAIL — see build/nunit-$name.extension-shape.log"
			tail -25 "$ROOT/build/nunit-$name.extension-shape.log"; rc=1
		fi
		if dotnet "$METADATA_INSPECTOR_DLL" \
			--klib-class-properties "$interop_klib" "ExplicitMethodInterop.ExplicitOperations" "Name" \
			>"$ROOT/build/nunit-$name.explicit-property.log" 2>&1; then
			echo "  explicit-interface CLR Property/MethodImpl projects once under its simple Kotlin name"
		else
			echo "  EXPLICIT PROPERTY KLIB FAIL — see build/nunit-$name.explicit-property.log"
			tail -25 "$ROOT/build/nunit-$name.explicit-property.log"; rc=1
		fi
		if dotnet "$METADATA_INSPECTOR_DLL" \
			--volatile-consumer "$interop_dll" "MemberShapeTests" \
			"volatileInstanceGet" "volatileInstanceSet" "volatileStaticGet" "volatileStaticSet" \
			>"$ROOT/build/nunit-$name.volatile.log" 2>&1; then
			echo "  referenced CLR volatile field access IL OK"
		else
			echo "  VOLATILE FIELD IL FAIL — see build/nunit-$name.volatile.log"
			tail -25 "$ROOT/build/nunit-$name.volatile.log"; rc=1
		fi
		csharp14_producer="$ROOT/tests/special/csharp14-static-extensions/producer/bin/$CONFIGURATION/net10.0/StaticExtensionProducer.dll"
		# The project reference already built the native producer. The standalone
		# C# oracle owns native metadata/runtime checks and its C# consumer build.
		if dotnet run --project "$ROOT/tests/special/csharp14-static-extensions/inspector/StaticExtensionInspector.csproj" \
				-- --dotkt "$csharp14_producer" "$interop_dll" \
			>"$ROOT/build/nunit-$name.csharp14.log" 2>&1; then
			echo "  C# 14 static extension KLIB projection + implementation call targets OK"
		else
			echo "  C# 14 STATIC EXTENSION METADATA FAIL — see build/nunit-$name.csharp14.log"
			tail -25 "$ROOT/build/nunit-$name.csharp14.log" 2>/dev/null || true
			rc=1
		fi
		if bash "$ROOT/tests/special/csharp14-static-extensions/run-malformed.sh" \
			>"$ROOT/build/nunit-$name.csharp14-negative.log" 2>&1; then
			echo "  malformed C# 14 static extension graphs rejected by dll2klib + bir2cir OK"
		else
			echo "  C# 14 STATIC EXTENSION NEGATIVE FAIL — see build/nunit-$name.csharp14-negative.log"
			tail -25 "$ROOT/build/nunit-$name.csharp14-negative.log"; rc=1
		fi
	fi
	if [[ "$proj" == "tests/basic" ]]; then
		basic_dll="$dir/bin/$CONFIGURATION/net10.0/DotKt.Tests.Basic.dll"
		if dotnet "$METADATA_INSPECTOR_DLL" \
    --volatile-consumer "$basic_dll" 'GenericVolatileBox`2' \
			"get_value" "set_value" \
			>"$ROOT/build/nunit-$name.volatile-generic.log" 2>&1; then
			echo "  local generic volatile field access IL OK"
		else
			echo "  GENERIC VOLATILE FIELD IL FAIL — see build/nunit-$name.volatile-generic.log"
			tail -25 "$ROOT/build/nunit-$name.volatile-generic.log"; rc=1
		fi
	fi
	# The emitted assembly is named after the .ktproj (e.g. DotKt.Tests.Basic.ktproj -> DotKt.Tests.Basic.dll).
	if [[ "$proj" == "tests/roundtrip/consumer" ]]; then
		python3 "$ROOT/tests/assert-protected-family-cir.py" producer "$ROOT/tests/roundtrip/producer/obj/$CONFIGURATION/net10.0/cir" || rc=1
		python3 "$ROOT/tests/assert-protected-family-cir.py" consumer "$dir/obj/$CONFIGURATION/net10.0/cir" || rc=1
		python3 "$ROOT/tests/assert-protected-family-cir.py" storage "$dir/obj/$CONFIGURATION/net10.0/cir" || rc=1
		event_klib="$dir/obj/$CONFIGURATION/net10.0/klib/RoundtripProducer.klib"
		event_package=roundtrip.eventpropertyslot
		dotnet "$METADATA_INSPECTOR_DLL" --klib-inherited-event "$event_klib" "$event_package.InheritedPublisher" Changed \
			"$ROOT/tests/roundtrip/producer/bin/$CONFIGURATION/net10.0/RoundtripProducer.dll" "$event_package.NativeBase"'`1' || rc=1
		dotnet "$METADATA_INSPECTOR_DLL" --klib-inherited-event "$event_klib" "$event_package.InheritedNativePublisher" Changed \
			"$ROOT/tests/roundtrip/property-slot-producer/bin/$CONFIGURATION/net10.0/RoundtripPropertySlot.dll" 'EventPropertySlotInterop.NativePublisher`1' || rc=1
		dotnet "$METADATA_INSPECTOR_DLL" --klib-class-properties "$event_klib" "$event_package.InterfaceOnlyPublisher" '' || rc=1
		dotnet "$METADATA_INSPECTOR_DLL" --klib-class-properties "$event_klib" "$event_package.InheritedAbstractPublisher" '' || rc=1
	elif [[ "$proj" == "tests/interop/consumer" ]]; then
		python3 "$ROOT/tests/assert-protected-family-cir.py" native "$dir/obj/$CONFIGURATION/net10.0/cir" || rc=1
	fi
	proj_file="$(find "$dir" -maxdepth 1 \( -name '*.ktproj' -o -name '*.csproj' \) | head -1)"
	proj_base="$(basename "$proj_file")"
	asm="${proj_base%.*}.dll"
	# `dotnet build` above uses Debug. Restrict discovery to that configuration: a stale Release artifact from a
	# developer's focused build must never make ILVerify inspect yesterday's DLL while tests execute today's Debug DLL.
	emitted="$(find "$dir/bin/$CONFIGURATION" -name "$asm" 2>/dev/null | head -1)"
	# Verify the same runtime whose bodies the suite actually executes, not only an unused build-tree copy.
	runtime_copy="$(dirname "$emitted")/DotKt.Stdlib.dll"
	if [[ ! -f "$runtime_copy" ]] || ! cmp -s "$STDLIB_RT_DLL" "$runtime_copy"; then
		echo "  RUNTIME PROVENANCE FAIL — $runtime_copy differs from the verified stdlib"; rc=1; continue
	fi
	if [[ "$proj" == "tests/roundtrip/bidirectional/consumer" ]]; then
		dotnet "$METADATA_INSPECTOR_DLL" --klib-class-supertypes \
			"$dir/../kotlin-producer/obj/$CONFIGURATION/net10.0/klib/BidirectionalProducer.klib" \
			BidirectionalInterop.VisibleChild nestedlist.VisibleRoot || rc=1
		aot="$ROOT/build/nunit-fixed-slot-aot"
		if ! dotnet publish "$dir/../aot-fixed-slot/FixedSlot.csproj" -c Release --use-current-runtime \
			-p:VerifiedInput="$(dirname "$emitted")" -o "$aot" -v:q || ! "$aot/FixedSlot"; then
			echo "  AOT FAIL — fixed-slot dispatch"; rc=1
		fi
	fi
	[[ "$proj_file" == *.ktproj && -f "$emitted" ]] && EMITTED+=("$emitted")
	# Also collect any declared EXTRA_EMIT assembly (e.g. a ProjectReference'd producer dll copied into bin).
	if [[ -v EXTRA_EMIT[$proj] ]]; then
		for extra_name in ${EXTRA_EMIT[$proj]}; do
			extra_emitted="$(find "$dir/bin/$CONFIGURATION" -name "$extra_name" 2>/dev/null | head -1)"
			[[ -f "$extra_emitted" ]] && EMITTED+=("$extra_emitted")
		done
	fi

	# Run the tests. HONOR dotnet test's EXIT STATUS as the behavioral verdict, then reconcile the TRX discovery
	# count with EXPECTED_DISCOVERED. A count change is not inherently wrong, but it must be reviewed and recorded
	# rather than silently expanding or shrinking the suite.
	trxdir="$dir/TestResults"; rm -rf "$trxdir"
	if dotnet test "$dir" -c "$CONFIGURATION" --no-build --logger "trx;LogFileName=results.trx" \
		--logger "console;verbosity=minimal" -v q --nologo \
		>"$ROOT/build/nunit-$name.test.log" 2>&1; then test_ok=1; else test_ok=0; fi
	trx="$(find "$trxdir" -name '*.trx' 2>/dev/null | head -1)"
	if [[ ! -f "$trx" ]]; then
		echo "  DISCOVERY FAIL — no TRX produced (0 tests / host crash); see build/nunit-$name.test.log"; rc=1; continue
	fi
	total="$(grep -oE 'total="[0-9]+"' "$trx" | grep -oE '[0-9]+' | head -1)"; total="${total:-0}"
	expected_total="${EXPECTED_DISCOVERED[$proj]}"
	if (( test_ok == 1 && total == expected_total )); then
		echo "  discovered=$total  OK — dotnet test green"
	elif (( test_ok == 1 )); then
		echo "  DISCOVERY COUNT CHANGED — expected=$expected_total observed=$total; review the additions/removals and update EXPECTED_DISCOVERED"; rc=1
	else
		echo "  discovered=$total  TEST FAIL — dotnet test returned non-zero; see build/nunit-$name.test.log"; rc=1
		tail -60 "$ROOT/build/nunit-$name.test.log"
	fi
done

# ilverify once per emitted suite assembly (design §5 order; baseline in tests/run-ilverify.sh).
if [[ "$shard" != all ]]; then
	# Strict stdlib verification and the complete suite baseline audit
	# runs once after both parts are available, without rebuilding the test DLLs.
	if (( rc == 0 && ${#EMITTED[@]} > 0 )); then
		printf '%s\n' "${EMITTED[@]}" > "$ROOT/build/nunit-ilverify.list"
	else
		rc=1
	fi
elif (( ${#EMITTED[@]} )); then
	echo "=========================================================="
	echo "ilverify (once per emitted suite assembly)"
	# Dependencies need their own whole-assembly checks; -r only supplies resolution.
	bash "$ROOT/tests/run-ilverify.sh" --strict "$STDLIB_REF_DLL" "$STDLIB_RT_DLL" || rc=1
	# --audit-baseline: this is the COMPLETE emitted set, so a baseline key that masked nothing is a dead entry.
	bash "$ROOT/tests/run-ilverify.sh" --audit-baseline "${EMITTED[@]}" || rc=1
fi

echo "=========================================================="
if (( rc == 0 )); then nunit_publish_corpus "$ROOT" || rc=1; fi
(( rc == 0 )) && echo "run-nunit-tests: GREEN" || echo "run-nunit-tests: RED"
exit $rc
