#!/usr/bin/env bash
# End-to-end regression test for projecting a CLR reference assembly directly to a
# standard Kotlin 2.5.0 KLIB, with no dll2klib JSON and no kotc declaration
# generation extension: CLR ref.dll -> .klib -> kotc -> BIR -> bir2cir -> ilemit.
ROOT="$(cd "$(dirname "$0")/../../.." && pwd)"
SCRIPT_NAME=dll2klib-e2e
source "$ROOT/scripts/lib.sh"

usage() { cat <<EOF
usage: $SCRIPT_NAME
Runs the CLR-reference-to-standard-KLIB regression test. -h for this help.
EOF
}
while (( $# )); do
	case "$1" in
		-h|--help) usage; exit 0 ;;
		*) usage_error "unknown argument '$1'" ;;
	esac
done

OUT="$ROOT/build/dll2klib-e2e"
rm -rf "$OUT"
mkdir -p "$OUT/tools" "$OUT/klib" "$OUT/klib-second" "$OUT/bir" "$OUT/cir" "$OUT/il" \
	"$OUT/forwarder-inputs" "$OUT/forwarder-klib"
case "${OS:-}" in
	Windows_NT) KLIB_CP_SEP=';' ;;
	*) KLIB_CP_SEP=':' ;;
esac

need_kotc
# The frontend KLIB embeds definition identities from the private reference.
# Refresh its backend inputs before selecting either stdlib image or the KLIB.
build_tool bir2cir
build_tool ilemit
need_fe_klib
need_stdlib_rt
need_dotnet_reference_sets

dotnet build "$ROOT/toolchain/dll2klib/dll2klib.csproj" -c Release -o "$OUT/tools" -v:q --nologo
dotnet run --project "$ROOT/tests/special/dll2klib-e2e/signature-identity/Probe.csproj" -c Release \
	-- "$OUT/tools/dll2klib.dll" "$OUT/conversion-shapes"
dotnet build "$ROOT/tests/roundtrip/metadata-inspector/CompanionMetadataInspector.csproj" \
	-c Release -o "$OUT/tools/metadata-inspector" -v:q --nologo
dotnet build "$ROOT/tests/special/dll2klib-e2e/enumeration-namesakes/external/ExternalProtocols.csproj" \
	-c Release -o "$OUT/enumeration-namesakes" -v:q --nologo
printf '%s\n' "$OUT/enumeration-namesakes/EnumerationNamesakes.dll" "$OUT/enumeration-namesakes/ExternalProtocols.dll" \
	"$DOTNET_REFPACK_DIR/System.Runtime.dll" \
	> "$OUT/enumeration-namesakes/references.rsp"
dotnet "$OUT/tools/dll2klib.dll" --out "$OUT/enumeration-namesakes/klib" @"$OUT/enumeration-namesakes/references.rsp"
namesake_klib="$OUT/enumeration-namesakes/klib/EnumerationNamesakes.klib"
external_klib="$OUT/enumeration-namesakes/klib/ExternalProtocols.klib"
metadata_inspector="$OUT/tools/metadata-inspector/CompanionMetadataInspector.dll"
dotnet "$metadata_inspector" --klib-class-functions "$namesake_klib" System.Collections.Generic.IEnumerable Read
dotnet "$metadata_inspector" --klib-class-functions "$namesake_klib" Probe.FakeEnumeratorSource GetEnumerator
dotnet "$metadata_inspector" --klib-class-functions "$namesake_klib" Probe.StructuralSource GetEnumerator,iterator
dotnet "$metadata_inspector" --klib-class-functions "$namesake_klib" Probe.NonBooleanSource GetEnumerator
dotnet "$metadata_inspector" --klib-class-functions "$namesake_klib" Probe.ClosedSource iterator
dotnet "$metadata_inspector" --klib-class-functions "$external_klib" Probe.ForeignEnumerable Read
dotnet "$metadata_inspector" --klib-class-functions "$external_klib" Probe.ForeignLegacyEnumerable ReadLegacy
dotnet "$metadata_inspector" --klib-class-functions "$external_klib" Probe.ForeignEnumeratorSource GetEnumerator
dotnet "$metadata_inspector" --klib-class-functions "$external_klib" Probe.CoreEnumerable GetEnumerator,GetEnumerator,iterator
dotnet build "$ROOT/tests/special/dll2klib-e2e/pointer-inspector/PointerInspector.csproj" \
	-c Release -o "$OUT/tools/pointer-inspector" -v:q --nologo
dotnet build "$ROOT/tests/special/dll2klib-e2e/reference/Probe.csproj" -c Release -v:q --nologo
dotnet build "$ROOT/tests/special/dll2klib-e2e/structural-enumeration/StructuralEnumeration.csproj" \
	-c Release -o "$OUT/structural-enumeration" -v:q --nologo
dotnet build "$ROOT/tests/special/dll2klib-e2e/transitive-reference/TransitiveReferenceGenerator.csproj" \
	-c Release -o "$OUT/tools/transitive-reference" -v:q --nologo
dotnet build "$ROOT/tests/special/csharp14-static-extensions/malformed/StaticExtensionMalformedGenerator.csproj" \
	-c Release -o "$OUT/tools/malformed-generator" -v:q --nologo
dotnet build "$ROOT/tests/special/dll2klib-e2e/forwarder/consumer/ForwarderConsumer.csproj" \
	-c Release -v:q --nologo
dotnet build "$ROOT/tests/special/dll2klib-e2e/forwarder/facade-v2/ForwarderFacadeV2.csproj" \
	-c Release -v:q --nologo

PROBE_REF="$ROOT/tests/special/dll2klib-e2e/reference/obj/Release/net10.0/ref/Probe.dll"
PROBE_IMPL="$ROOT/tests/special/dll2klib-e2e/reference/bin/Release/net10.0/Probe.dll"
STRUCTURAL_REF="$OUT/structural-enumeration/StructuralEnumeration.dll"
CONTRACTS_REF="$ROOT/tests/special/dll2klib-e2e/reference/obj/Release/net10.0/ref/Probe.Contracts.dll"
CONTRACTS_IMPL="$ROOT/tests/special/dll2klib-e2e/reference/bin/Release/net10.0/Probe.Contracts.dll"
PROBE_KLIB="$OUT/klib/Probe.klib"
CONTRACTS_KLIB="$OUT/klib/Probe.Contracts.klib"
TRANSITIVE_REF="$OUT/TransitiveSlotProbe.dll"
PROPERTY_SLOTS="$OUT/NativePropertySlots.dll"
MALFORMED_REF="$OUT/CSharp14Malformed.dll"
FORWARDER_CONSUMER="$OUT/forwarder-inputs/ForwarderConsumer.dll"
FORWARDER_FACADE="$OUT/forwarder-inputs/ForwarderProbe.dll"
FORWARDER_TARGET="$OUT/forwarder-inputs/ForwarderTarget.dll"

# Cache tests keep a small, fixed framework universe, including the actual
# core declarations used by the fixture signatures.
fixture_references() {
	printf '%s\n' "$DOTNET_REFPACK_DIR/System.Runtime.dll" "$@"
}

dotnet "$OUT/tools/transitive-reference/TransitiveReferenceGenerator.dll" "$TRANSITIVE_REF" "$PROPERTY_SLOTS" "$DOTNET_REFPACK_DIR"
dotnet "$OUT/tools/malformed-generator/StaticExtensionMalformedGenerator.dll" "$MALFORMED_REF" missing-marker
fixture_references "$TRANSITIVE_REF" > "$OUT/transitive-references.rsp"
dotnet "$OUT/tools/dll2klib.dll" --out "$OUT/transitive-klib" --jobs 0 @"$OUT/transitive-references.rsp"
"$KOTC" -P plugin:dotkt:bir-format=json "$ROOT/tests/special/dll2klib-e2e/transitive-interface-consumer.kt" \
	-no-stdlib \
	-classpath "$FE_KLIB$KLIB_CP_SEP$OUT/transitive-klib/TransitiveSlotProbe.klib" \
	-d "$OUT/transitive-bir"

if "$KOTC" "$ROOT/tests/special/dll2klib-e2e/invalid-mixed-event.kt" -no-stdlib \
	-classpath "$FE_KLIB$KLIB_CP_SEP$OUT/transitive-klib/TransitiveSlotProbe.klib" \
	-d "$OUT/missing-event-bir" > "$OUT/missing-event.log" 2>&1; then
	die "native abstract event accessors did not require a Kotlin implementation"
fi
for missing in MissingAdd MissingRemove MissingBoth; do
	grep -q "class '$missing' is not abstract and does not implement abstract member" "$OUT/missing-event.log" \
		|| die "missing abstract event obligation for $missing"
done

# A standalone two-path projection lacks the complete resolved catalog. It cannot identify external delegate or
# Kotlin companion TypeRefs and must fail rather than silently project their physical CLR carriers as ordinary nominal
# classes.
direct_out="$OUT/direct-Probe.klib"
if direct_error="$(dotnet "$OUT/tools/dll2klib.dll" "$PROBE_REF" "$direct_out" 2>&1)"; then
	die "standalone direct projection unexpectedly succeeded without the resolved reference set"
fi
grep -q "direct projection requires the complete resolved reference set" <<<"$direct_error" \
	|| die "standalone direct projection rejection did not explain the required batch reference set"
[[ ! -e "$direct_out" ]] || die "rejected standalone direct projection still wrote a KLIB"

# Both stdlib CLR twins carry a semantic library-kind marker. A human asking for a direct projection gets an
# actionable warning and no duplicate KLIB; the response-file/MSBuild reference-set path ignores the same inputs
# silently because the authoritative frontend stdlib KLIB is already on kotc's classpath.
for stdlib in "$STDLIB_REF_DLL" "$STDLIB_RT_DLL"; do
	stdlib_out="$OUT/$(basename "${stdlib%.dll}").klib"
	stdlib_warning="$(dotnet "$OUT/tools/dll2klib.dll" "$stdlib" "$stdlib_out" 2>&1)"
	grep -q "warning: ignored Kotlin standard library assembly" <<<"$stdlib_warning" \
		|| die "$(basename "$stdlib") lacks DotKt.LibraryKind=stdlib or direct dll2klib did not warn"
	[[ ! -e "$stdlib_out" ]] \
		|| die "direct dll2klib projected marked stdlib $(basename "$stdlib")"
done
printf '%s\n%s\n' "$STDLIB_REF_DLL" "$STDLIB_RT_DLL" > "$OUT/stdlib-references.rsp"
stdlib_batch_stderr="$OUT/stdlib-batch.err"
stdlib_batch="$(dotnet "$OUT/tools/dll2klib.dll" --out "$OUT/stdlib-klib" @"$OUT/stdlib-references.rsp" 2>"$stdlib_batch_stderr")"
[[ ! -s "$stdlib_batch_stderr" ]] \
	|| die "response-file dll2klib warned while silently ignoring marked stdlib inputs"
grep -q '0 KLIB(s) up to date' <<<"$stdlib_batch" \
	|| die "response-file dll2klib did not remove marked stdlib inputs from the projection set"
[[ -z "$(find "$OUT/stdlib-klib" -maxdepth 1 -name '*.klib' -print -quit)" ]] \
	|| die "response-file dll2klib projected a marked stdlib assembly"

fixture_references "$PROBE_REF" "$CONTRACTS_REF" "$TRANSITIVE_REF" > "$OUT/references.rsp"
# Leave workers available for namespaces of the same assembly, not just for independent DLLs.
dotnet "$OUT/tools/dll2klib.dll" --out "$OUT/klib" --jobs 8 @"$OUT/references.rsp"
dotnet "$OUT/tools/dll2klib.dll" --out "$OUT/klib-second" --jobs 1 @"$OUT/references.rsp"
cmp -s "$PROBE_KLIB" "$OUT/klib-second/Probe.klib" \
	|| die "same Probe MVID did not produce a deterministic KLIB"
cmp -s "$CONTRACTS_KLIB" "$OUT/klib-second/Probe.Contracts.klib" \
	|| die "same contracts MVID did not produce a deterministic KLIB"
cmp -s "$OUT/klib/TransitiveSlotProbe.klib" "$OUT/klib-second/TransitiveSlotProbe.klib" \
	|| die "same unrelated MVID did not produce a deterministic KLIB"
cache_hit="$(dotnet "$OUT/tools/dll2klib.dll" --out "$OUT/klib" --jobs 0 @"$OUT/references.rsp")"
grep -q '4 KLIB(s) up to date' <<<"$cache_hit" \
	|| die "unchanged reference set did not hit the per-assembly KLIB cache"

# The consumer was compiled against v1, where Carrier lived in ForwarderProbe. The active v2 facade forwards that
# TypeRef to ForwarderTarget. Its projection therefore depends on both the forwarding assembly (which owns the TypeRef
# identity) and the final definition assembly (which owns the resolved shape).
cp "$ROOT/tests/special/dll2klib-e2e/forwarder/consumer/bin/Release/net10.0/ForwarderConsumer.dll" \
	"$FORWARDER_CONSUMER"
cp "$ROOT/tests/special/dll2klib-e2e/forwarder/facade-v2/bin/Release/net10.0/ForwarderProbe.dll" \
	"$FORWARDER_FACADE"
cp "$ROOT/tests/special/dll2klib-e2e/forwarder/target/bin/Release/net10.0/ForwarderTarget.dll" \
	"$FORWARDER_TARGET"
fixture_references "$FORWARDER_CONSUMER" "$FORWARDER_FACADE" "$FORWARDER_TARGET" \
	> "$OUT/forwarder-references.rsp"
dotnet "$OUT/tools/dll2klib.dll" --out "$OUT/forwarder-klib" --jobs 0 @"$OUT/forwarder-references.rsp"
forwarder_cache_hit="$(dotnet "$OUT/tools/dll2klib.dll" --out "$OUT/forwarder-klib" --jobs 0 \
	@"$OUT/forwarder-references.rsp")"
grep -q '4 KLIB(s) up to date' <<<"$forwarder_cache_hit" \
	|| die "unchanged type-forwarder universe did not hit the cache"
sleep 1
touch "$FORWARDER_FACADE"
forwarder_rebuild="$(dotnet "$OUT/tools/dll2klib.dll" --out "$OUT/forwarder-klib" --jobs 0 \
	@"$OUT/forwarder-references.rsp")"
grep -q 'converting 2/4 reference(s)' <<<"$forwarder_rebuild" \
	|| die "forwarder change did not rebuild exactly the facade and its consumer"

# A failed batch must not publish successful siblings from its temporary projection universe. Removing Probe contracts
# the arity universe and makes Contracts stale, while the independent malformed assembly fails during scanning. Both the
# last successful Contracts KLIB and graph state must remain byte-identical, and retrying the original universe must hit
# the cache rather than accepting a partially published generation.
cp "$CONTRACTS_KLIB" "$OUT/contracts-before-failed-batch.klib"
cp "$OUT/klib/.dll2klib-projection-catalog.json" "$OUT/state-before-failed-batch.json"
fixture_references "$CONTRACTS_REF" "$TRANSITIVE_REF" "$MALFORMED_REF" > "$OUT/references.rsp"
if failed_batch="$(dotnet "$OUT/tools/dll2klib.dll" --out "$OUT/klib" --jobs 0 @"$OUT/references.rsp" 2>&1)"; then
	die "mixed successful/malformed batch unexpectedly succeeded"
fi
grep -Eqi 'receiver marker.*resolve' <<<"$failed_batch" \
	|| die "mixed batch rejected the malformed input for an unexpected reason"
cmp -s "$CONTRACTS_KLIB" "$OUT/contracts-before-failed-batch.klib" \
	|| die "failed batch published a successful sibling KLIB from its rejected projection universe"
cmp -s "$OUT/klib/.dll2klib-projection-catalog.json" "$OUT/state-before-failed-batch.json" \
	|| die "failed batch published its rejected projection state"
[[ ! -e "$OUT/klib/.dll2klib-incomplete" ]] \
	|| die "ordinary conversion failure left an incomplete-publication marker"
[[ -z "$(find "$OUT/klib" -maxdepth 1 -type d -name '.dll2klib-stage-*' -print -quit)" ]] \
	|| die "failed batch left its staging directory"
fixture_references "$PROBE_REF" "$CONTRACTS_REF" "$TRANSITIVE_REF" > "$OUT/references.rsp"
failed_batch_restore="$(dotnet "$OUT/tools/dll2klib.dll" --out "$OUT/klib" --jobs 0 @"$OUT/references.rsp")"
grep -q '4 KLIB(s) up to date' <<<"$failed_batch_restore" \
	|| die "restoring the last successful universe after a failed batch did not hit its intact cache"
printf '%s\n' interrupted-publication > "$OUT/klib/.dll2klib-incomplete"
marker_recovery="$(dotnet "$OUT/tools/dll2klib.dll" --out "$OUT/klib" --jobs 0 @"$OUT/references.rsp")"
grep -q 'converting 4/4 reference(s)' <<<"$marker_recovery" \
	|| die "incomplete publication marker did not force repair of every projected KLIB"
[[ ! -e "$OUT/klib/.dll2klib-incomplete" ]] \
	|| die "successful full repair did not clear the incomplete-publication marker"

# Removing an unrelated input changes the persisted projection state but must not invalidate the surviving KLIBs.
fixture_references "$PROBE_REF" "$CONTRACTS_REF" > "$OUT/references.rsp"
unrelated_remove="$(dotnet "$OUT/tools/dll2klib.dll" --out "$OUT/klib" --jobs 0 @"$OUT/references.rsp")"
grep -q '3 KLIB(s) up to date' <<<"$unrelated_remove" \
	|| die "removing an unrelated reference rebuilt surviving KLIBs"
fixture_references "$PROBE_REF" "$CONTRACTS_REF" "$TRANSITIVE_REF" > "$OUT/references.rsp"
unrelated_restore="$(dotnet "$OUT/tools/dll2klib.dll" --out "$OUT/klib" --jobs 0 @"$OUT/references.rsp")"
grep -q 'converting 1/4 reference(s)' <<<"$unrelated_restore" \
	|| die "restoring an unrelated reference rebuilt more than that reference"

# Removing Probe removes the non-generic half of the CrossAssemblyArity/CrossAssemblyArity<T> naming collision.
# Only Contracts owns the surviving affected classifier; restoring Probe must rebuild those two naming roots, not the
# independent transitive-slot fixture.
fixture_references "$CONTRACTS_REF" "$TRANSITIVE_REF" > "$OUT/references.rsp"
arity_remove="$(dotnet "$OUT/tools/dll2klib.dll" --out "$OUT/klib" --jobs 0 @"$OUT/references.rsp")"
grep -q 'converting 1/3 reference(s)' <<<"$arity_remove" \
	|| die "arity-universe contraction did not rebuild exactly the affected surviving KLIB"
fixture_references "$PROBE_REF" "$CONTRACTS_REF" "$TRANSITIVE_REF" > "$OUT/references.rsp"
arity_restore="$(dotnet "$OUT/tools/dll2klib.dll" --out "$OUT/klib" --jobs 0 @"$OUT/references.rsp")"
grep -q 'converting 2/4 reference(s)' <<<"$arity_restore" \
	|| die "arity-universe expansion did not rebuild exactly the affected KLIBs"

sleep 1
touch "$CONTRACTS_REF"
dependency_rebuild="$(dotnet "$OUT/tools/dll2klib.dll" --out "$OUT/klib" --jobs 0 @"$OUT/references.rsp")"
grep -q 'converting 2/4 reference(s)' <<<"$dependency_rebuild" \
	|| die "external delegate change did not rebuild exactly the dependency and its consuming Probe KLIB"
# Removing a required input must fail before publishing the new projection state. Restoring the complete universe then
# reuses the last successful cache rather than treating the rejected graph as authoritative.
fixture_references "$PROBE_REF" "$TRANSITIVE_REF" > "$OUT/references.rsp"
if catalog_remove="$(dotnet "$OUT/tools/dll2klib.dll" --out "$OUT/klib" --jobs 0 @"$OUT/references.rsp" 2>&1)"; then
	die "dll2klib accepted Probe without its referenced Probe.Contracts assembly"
fi
# Either of these real supertype edges can be discovered first.
grep -Eq "public-type catalog cannot resolve 'Probe\.Contracts\.(IExternalDefaultSlot|IIndependentFace)' from assembly 'Probe\.Contracts'" <<<"$catalog_remove" \
	|| die "incomplete reference-catalog rejection did not identify the unresolved public supertype"
fixture_references "$PROBE_REF" "$CONTRACTS_REF" "$TRANSITIVE_REF" > "$OUT/references.rsp"
catalog_restore="$(dotnet "$OUT/tools/dll2klib.dll" --out "$OUT/klib" --jobs 0 @"$OUT/references.rsp")"
grep -q '4 KLIB(s) up to date' <<<"$catalog_restore" \
	|| die "rejected incomplete reference catalog corrupted the complete KLIB cache"
for entry in default/manifest default/linkdata/module default/linkdata/root_package/0_.knm default/linkdata/package_Probe/0_Probe.knm; do
	unzip -Z1 "$PROBE_KLIB" | grep -qx "$entry" || die "generated KLIB is missing $entry"
done
# dll2klib must author the exact manifest version contract produced by the pinned frontend. In particular, a Kotlin
# patch release can advance compiler_version while retaining the minor line's ABI and metadata versions.
for key in abi_version compiler_version ir_signature_versions metadata_version; do
	frontend_value="$(unzip -p "$FE_KLIB" default/manifest | sed -n "s/^$key=//p")"
	projected_value="$(unzip -p "$PROBE_KLIB" default/manifest | sed -n "s/^$key=//p")"
	[[ -n "$frontend_value" && "$projected_value" == "$frontend_value" ]] \
		|| die "dll2klib manifest $key '$projected_value' != frontend KLIB '$frontend_value'"
done
dotnet "$OUT/tools/metadata-inspector/CompanionMetadataInspector.dll" \
	--klib-csharp-extension-shape "$PROBE_KLIB" Probe Probe.WidgetExtensions Bump
dotnet "$OUT/tools/metadata-inspector/CompanionMetadataInspector.dll" \
	--klib-csharp-extension-shape "$PROBE_KLIB" "" GlobalWidgetExtensions GlobalBump
dotnet "$OUT/tools/metadata-inspector/CompanionMetadataInspector.dll" \
	--klib-class-supertypes "$PROBE_KLIB" Probe.VisibilityProbe \
	Probe.Contracts.IVisibleGeneric,Probe.IVisibleControl
dotnet "$OUT/tools/metadata-inspector/CompanionMetadataInspector.dll" \
	--klib-class-supertypes "$PROBE_KLIB" Probe.DefaultCarrier1 Probe.IPublicDefaultSlot
dotnet "$OUT/tools/metadata-inspector/CompanionMetadataInspector.dll" \
	--klib-class-supertypes "$PROBE_KLIB" Probe.DefaultCarrier2 Probe.IPublicDefaultSlot
dotnet "$OUT/tools/metadata-inspector/CompanionMetadataInspector.dll" \
	--klib-class-supertypes "$PROBE_KLIB" Probe.ConstructedDefaultCarrier Probe.IPublicDefaultSlot
dotnet "$OUT/tools/metadata-inspector/CompanionMetadataInspector.dll" \
	--klib-class-supertypes "$PROBE_KLIB" Probe.GenericDefaultCarrier Probe.IPublicGenericDefaultSlot
dotnet "$OUT/tools/metadata-inspector/CompanionMetadataInspector.dll" \
	--klib-class-supertypes "$PROBE_KLIB" Probe.ExternalDefaultCarrier Probe.Contracts.IExternalDefaultSlot
dotnet "$OUT/tools/metadata-inspector/CompanionMetadataInspector.dll" \
	--klib-class-function-nullability "$PROBE_KLIB" Probe.NullabilityDefaultCarrier Normalize true true
dotnet "$OUT/tools/metadata-inspector/CompanionMetadataInspector.dll" \
	--klib-class-properties "$PROBE_KLIB" Probe.DefaultEventCarrier Changed
dotnet "$OUT/tools/metadata-inspector/CompanionMetadataInspector.dll" \
	--klib-class-functions "$PROBE_KLIB" Probe.DefaultEventCarrier ""
dotnet "$OUT/tools/metadata-inspector/CompanionMetadataInspector.dll" \
	--klib-class-properties "$PROBE_KLIB" Probe.ExplicitEventCarrier Changed
dotnet "$OUT/tools/metadata-inspector/CompanionMetadataInspector.dll" \
	--klib-class-properties "$PROBE_KLIB" Probe.ExternalExplicitEventCarrier Changed
dotnet "$OUT/tools/metadata-inspector/CompanionMetadataInspector.dll" \
	--klib-class-properties "$PROBE_KLIB" Probe.PublicAndExplicitEventCarrier Changed
dotnet "$OUT/tools/metadata-inspector/CompanionMetadataInspector.dll" \
	--klib-class-properties "$PROBE_KLIB" Probe.InheritedPublicAndExplicitEventCarrier Changed
dotnet "$OUT/tools/metadata-inspector/CompanionMetadataInspector.dll" \
	--klib-class-function-nullability "$PROBE_KLIB" Probe.ExplicitShapeCarrier Normalize true true
dotnet "$OUT/tools/metadata-inspector/CompanionMetadataInspector.dll" \
	--klib-class-properties "$PROBE_KLIB" Probe.ExplicitShapeCarrier Text
dotnet "$OUT/tools/metadata-inspector/CompanionMetadataInspector.dll" \
	--klib-class-functions "$PROBE_KLIB" Probe.ExplicitShapeCarrier Normalize,get
dotnet "$OUT/tools/metadata-inspector/CompanionMetadataInspector.dll" \
	--klib-class-functions "$PROBE_KLIB" Probe.StaticAndExplicitMethodCarrier Read,Read
dotnet "$OUT/tools/metadata-inspector/CompanionMetadataInspector.dll" \
	--klib-class-functions "$PROBE_KLIB" Probe.DefaultIndexerCarrier get,get
dotnet "$OUT/tools/metadata-inspector/CompanionMetadataInspector.dll" \
	--klib-class-functions "$PROBE_KLIB" Probe.ExplicitIndexerCarrier get,get
dotnet "$OUT/tools/metadata-inspector/CompanionMetadataInspector.dll" \
	--klib-class-supertypes "$PROBE_KLIB" Probe.ProtectedInterfaceOwner.Impl Probe.ProtectedInterfaceOwner.IState

# The manifest uses an ordinary unique_name, while KlibMetadataProtoBuf.Header.module_name is a Kotlin Name and must
# therefore use the special `<...>` spelling. A plain header name happens to deserialize as protobuf but is rejected
# by standard loader paths that construct module data from it.
manifest_unique_name="$(unzip -p "$PROBE_KLIB" default/manifest | sed -n 's/^unique_name=//p')"
module_header_name="$(python3 - "$PROBE_KLIB" <<'PY'
import sys
import zipfile

with zipfile.ZipFile(sys.argv[1]) as klib:
    data = klib.read("default/linkdata/module")
if not data or data[0] != 0x0A:  # field 1, wire type 2: module_name
    raise SystemExit("KLIB header does not begin with module_name")
offset = 1
size = shift = 0
while True:
    byte = data[offset]
    offset += 1
    size |= (byte & 0x7F) << shift
    if byte < 0x80:
        break
    shift += 7
print(data[offset:offset + size].decode("utf-8"))
PY
)"
[[ -n "$manifest_unique_name" && "$module_header_name" == "<$manifest_unique_name>" ]] \
	|| die "KLIB header module_name '$module_header_name' is not the special form of manifest unique_name '$manifest_unique_name'"

# Consumption requires the resolved framework universe too: imported Func/Action
# are nominal SAM declarations, not structural function types supplied by stdlib.
# Keep the small projection sets above for their targeted incremental-cache checks.
printf '%s\n' "${FRAMEWORK_COMPILE_REF_PATHS[@]}" "$PROBE_REF" "$CONTRACTS_REF" "$TRANSITIVE_REF" "$PROPERTY_SLOTS" \
	"$STRUCTURAL_REF" \
	> "$OUT/consumer-references.rsp"
dotnet "$OUT/tools/dll2klib.dll" --out "$OUT/consumer-klib" --jobs 0 @"$OUT/consumer-references.rsp"
consumer_classpath="$FE_KLIB"
for consumer_klib in "$OUT/consumer-klib"/*.klib; do
	consumer_classpath+="$KLIB_CP_SEP$consumer_klib"
done
source "$ROOT/tests/special/dll2klib-e2e/scoped-constructors/run.sh"
verify_scoped_constructors "$OUT/scoped-constructors" "$consumer_classpath" "$OUT/tools/dll2klib.dll"
source "$ROOT/tests/special/dll2klib-e2e/scoped-owner-identity/run.sh"
verify_scoped_owner_identity "$OUT/scoped-owner-identity" "$consumer_classpath" "$OUT/tools/dll2klib.dll"
source "$ROOT/tests/special/dll2klib-e2e/scoped-framework-roles/run.sh"
verify_scoped_framework_roles "$OUT/scoped-framework-roles" "$consumer_classpath" "$OUT/tools/dll2klib.dll"
source "$ROOT/tests/special/dll2klib-e2e/scoped-indexer-overrides.sh"
verify_scoped_indexer_overrides
source "$ROOT/tests/special/dll2klib-e2e/scoped-return-carrier/run.sh"
verify_scoped_return_carrier "$OUT/scoped-return-carrier" "$consumer_classpath" "$OUT/tools/dll2klib.dll" "$metadata_inspector"

"$KOTC" -P plugin:dotkt:bir-format=json "$ROOT/tests/special/dll2klib-e2e/invalid-structural-iterator.kt" \
	"$ROOT/tests/special/dll2klib-e2e/invalid-open-structural-iterator.kt" \
	"$ROOT/tests/special/dll2klib-e2e/invalid-abstract-super-iterator.kt" -no-stdlib \
	-classpath "$consumer_classpath" -d "$OUT/bir"

# KLIB upper bounds own Kotlin-nominal rows. CLR class/struct/new() flags and the implicit ValueType/Enum rows have
# no faithful Kotlin nominal encoding, so kotc accepts these source shapes and bir2cir must reject the invalid physical
# TypeSpecs against the authoritative reference metadata instead of leaving a TypeLoadException for runtime.
expect_constraint_failure() {
	local name="$1" owner="$2" requirement="$3"
	local bir="$OUT/constraint-$name-bir" cir="$OUT/constraint-$name-cir" log="$OUT/constraint-$name.log"
	mkdir -p "$bir" "$cir"
	"$KOTC" -P plugin:dotkt:bir-format=json "$ROOT/tests/special/dll2klib-e2e/invalid-$name-constraint.kt" \
		-no-stdlib \
		-classpath "$consumer_classpath" -d "$bir"
	if dotnet "$BIR2CIR_DLL" "$cir" --compile-refs "$compile_refs" "$bir"/*.bir.json >"$log" 2>&1; then
		die "invalid $name generic constraint unexpectedly reached CIR"
	fi
	grep -q "CLR generic constraint violation" "$log" \
		|| die "invalid $name generic constraint lacked the physical-constraint diagnostic"
	grep -q "$owner" "$log" \
		|| die "invalid $name generic constraint diagnostic did not name $owner"
	grep -q "$requirement" "$log" \
		|| die "invalid $name generic constraint diagnostic did not state $requirement"
}

compile_refs="$(refset_join "$FRAMEWORK_COMPILE_REFS" "$STDLIB_REF_DLL" "$STDLIB_RT_DLL" "$PROBE_REF" "$CONTRACTS_REF" "$STRUCTURAL_REF")"

expect_structural_failure() {
	local invalid="$1" diagnostic="$2" structural_invalid="$OUT/$1.log"
	if dotnet "$BIR2CIR_DLL" "$OUT/$invalid-cir" --compile-refs "$compile_refs" \
		"$OUT/bir/$invalid.bir.json" >"$structural_invalid" 2>&1; then
		die "$invalid unexpectedly reached CIR"
	fi
	grep -Fq "$diagnostic" "$structural_invalid" \
		|| die "$invalid lacked its representation diagnostic"
}
expect_structural_failure invalid-structural-iterator 'yields a value that cannot be boxed by a Kotlin Iterator'
expect_structural_failure invalid-open-structural-iterator 'yields a value that cannot be boxed by a Kotlin Iterator'
expect_structural_failure invalid-abstract-super-iterator 'has no concrete selected CLR factory'

pointer_fixture_bir="$OUT/invalid-pointer-bir"
mkdir -p "$pointer_fixture_bir"
"$KOTC" -P plugin:dotkt:bir-format=json "$ROOT"/tests/special/dll2klib-e2e/invalid-pointer-*.kt -no-stdlib \
	-classpath "$consumer_classpath" -d "$pointer_fixture_bir"
expect_pointer_shape_failure() {
	local name="$1" expected="$2"
	local cir="$OUT/invalid-pointer-$name-cir"
	local log="$OUT/invalid-pointer-$name.log"
	mkdir -p "$cir"
	if dotnet "$BIR2CIR_DLL" "$cir" --compile-refs "$compile_refs" "$pointer_fixture_bir/invalid-pointer-$name.bir.json" >"$log" 2>&1; then
		die "invalid pointer $name shape unexpectedly reached CIR"
	fi
	grep -q "$expected" "$log" \
		|| die "invalid pointer $name shape lacked its representation diagnostic"
}

expect_pointer_shape_failure generic "cannot occupy a CLR generic argument"
expect_pointer_shape_failure star "has no exact CLR pointee signature"
expect_pointer_shape_failure function "cannot occupy a CLR generic argument"
expect_pointer_shape_failure safe-cast "native data-pointer value requires its exact signature"
expect_pointer_shape_failure safe-value "native data-pointer value requires its exact signature"
expect_pointer_shape_failure runtime-class "native data-pointer value requires its exact signature"

expect_constraint_failure class ReferenceConstraintBox "reference type"
expect_constraint_failure struct StructConstraintBox "value type"
expect_constraint_failure enum EnumConstraintBox "enum type"
expect_constraint_failure new FreshConstraintBox "parameterless constructor"
expect_constraint_failure new-alias FreshConstraintBox "parameterless constructor"
expect_constraint_failure nested-class ReferenceConstraintBox "reference type"
expect_constraint_failure member-class MemberConstraintApi.Reference "reference type"
expect_constraint_failure member-struct MemberConstraintApi.Struct "value type"
expect_constraint_failure member-enum MemberConstraintApi.Enum "enum type"
expect_constraint_failure member-new MemberConstraintApi.Fresh "parameterless constructor"
expect_constraint_failure member-open-class MemberConstraintApi.Reference "reference type"
expect_constraint_failure member-extension-struct WidgetExtensions.ConstrainedValue "value type"
expect_constraint_failure member-unmanaged MemberConstraintApi.Unmanaged "value type"
expect_constraint_failure member-static-delegate MemberConstraintApi.Struct "value type"
expect_constraint_failure member-bound-delegate MemberConstraintHost.Struct "value type"
expect_constraint_failure member-inherited-class IMemberConstraintSlot.Reference "reference type"
expect_constraint_failure member-constrained-class IMemberConstraintSlot.Reference "reference type"

# The mixed struct + nominal row proves the common projection policy removes only the physical ValueType root.
# The ordinary interface bound must remain visible to kotc and reject Int before bir2cir is involved.
nominal_log="$OUT/constraint-member-nominal.log"
if "$KOTC" "$ROOT/tests/special/dll2klib-e2e/invalid-member-nominal-constraint.kt" \
	-no-stdlib \
	-classpath "$consumer_classpath" \
	-d "$OUT/constraint-member-nominal-bir" >"$nominal_log" 2>&1; then
	die "dll2klib dropped the nominal IConstraintMarker method bound"
fi
grep -q "IConstraintMarker" "$nominal_log" \
	|| die "nominal method-constraint rejection did not name IConstraintMarker"

# A CLR explicit implementation satisfies an interface slot but is not an ordinary class API. Method/property/
# indexer/event collisions therefore remain reachable only through the exact interface, while a derived Kotlin class
# may re-list one interface and supply a new implementation without changing the mappings it merely inherits.
# Check a reader without DotKt extensions as well as kotc. The metadata CLI can read even fake
# overrides, so the class-surface checks above also verify the declaration kind for IDE readers.
metadata_compiler=(java -cp "$KOTC_INSTALL_DIR/lib/*" org.jetbrains.kotlin.cli.metadata.KotlinMetadataCompiler
	-Xmetadata-klib -classpath "$consumer_classpath")
"${metadata_compiler[@]}" "$ROOT/tests/special/dll2klib-e2e/explicit-slot-inheritance.kt" \
	-d "$OUT/explicit-slot-inheritance.klib"
explicit_direct="$ROOT/tests/special/dll2klib-e2e/explicit-slot-direct-call.kt"
metadata_direct_log="$OUT/explicit-slot-metadata-direct.log"
if "${metadata_compiler[@]}" "$explicit_direct" -d "$OUT/explicit-slot-direct.klib" >"$metadata_direct_log" 2>&1; then
	die "stock Kotlin metadata frontend exposed explicit interface slots"
fi
explicit_direct_log="$OUT/explicit-slot-direct.log"
if "$KOTC" "$explicit_direct" \
	-no-stdlib \
	-classpath "$consumer_classpath" \
	-d "$OUT/explicit-slot-direct-bir" >"$explicit_direct_log" 2>&1; then
	die "explicit interface slots unexpectedly became ordinary class APIs"
fi
for log in "$metadata_direct_log" "$explicit_direct_log"; do
	for member in Pick Number Updated; do
		grep -qi "unresolved reference.*$member" "$log" \
			|| die "explicit $member class API was not rejected as expected in $log"
	done
done
indexer_message='candidate .*\.get(.*is inapplicable because of a receiver type mismatch'
grep -q "explicit-slot-direct-call\.kt:12:27: error: $indexer_message" "$metadata_direct_log" \
	|| die "stock Kotlin exposed an explicit indexer as a class API"
grep -q "explicit-slot-direct-call\.kt(12,27): error UNRESOLVED_REFERENCE_WRONG_RECEIVER: $indexer_message" "$explicit_direct_log" \
	|| die "kotc did not reject the explicit indexer at the expected location"

# CLR statics are direct KLIB declarations. A plain CLR owner must not acquire a companion classifier/value merely
# because it has static members; otherwise source can silently depend on projection scaffolding that does not exist in
# CLR metadata. Keep this as a negative frontend probe alongside the positive Widget.Global / Widget.Twice uses above.
widget_log="$OUT/invalid-widget.log"
if "$KOTC" "$ROOT/tests/special/dll2klib-e2e/no-synthetic-companion.kt" \
	"$ROOT/tests/special/dll2klib-e2e/invalid-write-only.kt" \
	-no-stdlib \
	-classpath "$consumer_classpath" -d "$OUT/invalid-widget-bir" \
	>"$widget_log" 2>&1; then
	die "invalid Widget accesses unexpectedly compiled"
fi
grep -q "unresolved reference.*Companion" "$widget_log" \
	|| die "Widget.Companion was rejected for an unexpected reason"
for line in 5 6 7; do
	grep -q "invalid-write-only\.kt($line,.*error .*cannot read write-only CLR property 'WriteOnly'" "$widget_log" \
		|| die "missing write-only property diagnostic on line $line"
done

reabstract_log="$OUT/reabstract-interface.log"
if "$KOTC" "$ROOT/tests/special/dll2klib-e2e/reabstract-interface-consumer.kt" \
	-no-stdlib \
	-classpath "$consumer_classpath" \
	-d "$OUT/reabstract-interface-bir" >"$reabstract_log" 2>&1; then
	die "reabstracted interface slots unexpectedly appeared concrete"
fi
for member in MissingReabstractMethod MissingReabstractProperty MissingReabstractEvent; do
	grep -q "class '$member'.*does not implement abstract member" "$reabstract_log" \
		|| die "$member was rejected for an unexpected reason"
done

mkdir -p "$OUT/default-bir" "$OUT/default-cir" "$OUT/default-il" \
	"$OUT/explicit-slot-bir" "$OUT/explicit-slot-cir" "$OUT/explicit-slot-il"
"$KOTC" -P plugin:dotkt:bir-format=json "$ROOT/tests/special/dll2klib-e2e/default-interface-consumer.kt" \
	-no-stdlib \
	-classpath "$consumer_classpath" -d "$OUT/default-bir"
dotnet "$BIR2CIR_DLL" "$OUT/default-cir" --cir-format=json --compile-refs "$compile_refs" \
	"$OUT/default-bir/default-interface-consumer.bir.json"
dotnet "$ILEMIT_DLL" "$OUT/default-il" DefaultInterfaceConsumer \
	--compile-refs "$(refset_join "$FRAMEWORK_COMPILE_REFS" "$STDLIB_RT_DLL" "$PROBE_REF" "$CONTRACTS_REF")" \
	--runtime-refs "$(refset_join "$STDLIB_RT_DLL" "$PROBE_IMPL" "$CONTRACTS_IMPL")" \
	--target-framework-moniker "$DOTKT_TARGET_FRAMEWORK_MONIKER" \
	"$OUT/default-cir/"*.cir.json
write_runtimeconfig "$OUT/default-il" DefaultInterfaceConsumer
cp "$STDLIB_RT_DLL" "$PROBE_IMPL" "$CONTRACTS_IMPL" "$OUT/default-il/"
default_actual="$(dotnet "$OUT/default-il/DefaultInterfaceConsumer.dll")"
[[ "$default_actual" == "236" ]] \
	|| die "hidden/default/reabstracted interface program returned '$default_actual', expected '236'"
"$KOTC" -P plugin:dotkt:bir-format=json "$ROOT/tests/special/dll2klib-e2e/explicit-slot-probe.kt" \
	-no-stdlib \
	-classpath "$consumer_classpath" -d "$OUT/explicit-slot-bir"
dotnet "$BIR2CIR_DLL" "$OUT/explicit-slot-cir" --cir-format=json --compile-refs "$(refset_join "$compile_refs" "$PROPERTY_SLOTS")" \
	"$OUT/explicit-slot-bir/explicit-slot-probe.bir.json"
# Rename only the CLR Event rows. The overlapping label selects the wrong add slot
# under name lookup; the CLR-only label must not project a third Kotlin property.
explicit_slot_cir="$OUT/explicit-slot-cir/explicit-slot-probe.cir.json"
jq -e '
    def source: .name == "explicitslotprobe.EventPropertySlotSource";
    if ([.types[] | select(source) | .clrEvents[].name] | sort) == ["First", "Second"] then
        (.types[] | select(source) | .clrEvents[].name) |= (if . == "First" then "Second" else "ClrOnlySecond" end)
    else error("event property fixture must have two concrete Event rows") end' \
	"$explicit_slot_cir" > "$OUT/swapped-event-rows.cir.json"
mv -- "$OUT/swapped-event-rows.cir.json" "$explicit_slot_cir"
dotnet "$ILEMIT_DLL" "$OUT/explicit-slot-il" ExplicitSlotProbe \
	--compile-refs "$(refset_join "$FRAMEWORK_COMPILE_REFS" "$STDLIB_RT_DLL" "$PROBE_REF" "$CONTRACTS_REF" "$PROPERTY_SLOTS" "$STRUCTURAL_REF")" \
	--runtime-refs "$(refset_join "$STDLIB_RT_DLL" "$PROBE_IMPL" "$CONTRACTS_IMPL" "$PROPERTY_SLOTS" "$STRUCTURAL_REF")" \
	--target-framework-moniker "$DOTKT_TARGET_FRAMEWORK_MONIKER" \
	--reference-assembly "$OUT/explicit-slot-ref/ExplicitSlotProbe.dll" \
	"$OUT/explicit-slot-cir/"*.cir.json
for view in explicit-slot-il explicit-slot-ref; do
	assembly="$OUT/$view/ExplicitSlotProbe.dll"
	{ cat "$OUT/consumer-references.rsp"; printf '%s\n' "$STDLIB_REF_DLL" "$STDLIB_RT_DLL" "$assembly"; } > "$OUT/$view.rsp"
	dotnet "$OUT/tools/dll2klib.dll" --out "$OUT/consumer-klib" --jobs 8 @"$OUT/$view.rsp"
	dotnet "$OUT/tools/metadata-inspector/CompanionMetadataInspector.dll" --modified-annotation-constructor \
		"$assembly" "$OUT/consumer-klib/ExplicitSlotProbe.klib"
	dotnet "$metadata_inspector" --klib-event-properties "$assembly" "$OUT/consumer-klib/ExplicitSlotProbe.klib" \
		explicitslotprobe.EventPropertySlotSource First,Second
done
write_runtimeconfig "$OUT/explicit-slot-il" ExplicitSlotProbe
jq -e 'any(.types[]; . as $owner | (.name | endswith(".DerivedProperty")) and any(.properties[]?;
    .getSlot as $slot | .name == "Value" and $slot != null and any($owner.methods[]?; .localMethodDefinitionSlot == $slot and .name == "Value")))' \
    "$OUT/explicit-slot-cir/explicit-slot-probe.cir.json" >/dev/null || die "override lost its selected native accessor name"
cp "$STDLIB_RT_DLL" "$PROBE_IMPL" "$CONTRACTS_IMPL" "$PROPERTY_SLOTS" "$STRUCTURAL_REF" "$OUT/explicit-slot-il/"
explicit_slot_actual="$(dotnet "$OUT/explicit-slot-il/ExplicitSlotProbe.dll")"
[[ "$explicit_slot_actual" == "463" ]] \
	|| die "explicit interface slot program returned '$explicit_slot_actual', expected '463'"
bash "$ROOT/tests/run-ilverify.sh" "$OUT/explicit-slot-il/ExplicitSlotProbe.dll"

# Only the packed KLIB exposes the inline declaration to the consumer.
explicit_ref="$OUT/explicit-slot-ref/ExplicitSlotProbe.dll"
explicit_impl="$OUT/explicit-slot-il/ExplicitSlotProbe.dll"
"$KOTC" -P plugin:dotkt:bir-format=json "$ROOT/tests/special/dll2klib-e2e/consumer.kt" "$ROOT/tests/special/dll2klib-e2e/ClosedKotlinSlots.kt" \
	-no-stdlib -classpath "$consumer_classpath$KLIB_CP_SEP$OUT/consumer-klib/ExplicitSlotProbe.klib" -d "$OUT/bir"
jq -e 'any(.. | objects; .k? == "callInline" and .callee? == "explicitslotprobe.firstStructuralValue")' \
	"$OUT/bir/consumer.bir.json" >/dev/null || die "structural iterator was not imported through the inline path"
jq -e 'any(.. | objects; .k? == "callEval" and .expr.method? == "InheritedDefault"
    and .expr.target.declarationId? != null and ((.expr.args | map(.id)) as $args
    | any(.bindings[]; (.id as $id | $args | index($id)) != null and .expr.k == "defaultArg"
        and .expr.nativeMethodKey != null and .expr.ownerType.name == "Probe.OptionalDefaultBase"
        and .expr.ownerType.assembly == "Probe")))' \
    "$OUT/bir/consumer.bir.json" >/dev/null || die "the Kotlin override did not keep the selected CLR default declaration"
grep -q '"name":"kotlin.clr.ClrPointer"' "$OUT/bir/consumer.bir.json" \
	|| die "frontend did not preserve the projected ClrPointer<T> vocabulary in BIR"

# Return modifiers can distinguish two conversions with identical Kotlin
# source/target types. Both explicit names must bind the actual selected return.
"$KOTC" -P plugin:dotkt:bir-format=json "$ROOT/tests/special/dll2klib-e2e/conversion-shapes.kt" -no-stdlib \
	-classpath "$FE_KLIB$KLIB_CP_SEP$OUT/conversion-shapes/ConversionShapes.klib" -d "$OUT/conversion-bir"
dotnet "$BIR2CIR_DLL" "$OUT/conversion-cir" --cir-format=json \
	--compile-refs "$(refset_join "$FRAMEWORK_COMPILE_REFS" "$STDLIB_REF_DLL" "$STDLIB_RT_DLL" "$OUT/conversion-shapes/ConversionShapes.dll")" \
	"$OUT/conversion-bir/conversion-shapes.bir.json"
dotnet "$ILEMIT_DLL" "$OUT/conversion-il" ConversionShapesConsumer \
	--compile-refs "$(refset_join "$FRAMEWORK_COMPILE_REFS" "$STDLIB_RT_DLL" "$OUT/conversion-shapes/ConversionShapes.dll")" \
	--runtime-refs "$(refset_join "$STDLIB_RT_DLL" "$OUT/conversion-shapes/ConversionShapes.dll")" \
	--target-framework-moniker "$DOTKT_TARGET_FRAMEWORK_MONIKER" "$OUT/conversion-cir/"*.cir.json
write_runtimeconfig "$OUT/conversion-il" ConversionShapesConsumer
cp "$STDLIB_RT_DLL" "$OUT/conversion-shapes/ConversionShapes.dll" "$OUT/conversion-il/"
[[ "$(dotnet "$OUT/conversion-il/ConversionShapesConsumer.dll")" == "CONVERSION_TARGET_SHAPES_OK" ]] \
	|| die "return-only conversion selection changed"
bash "$ROOT/tests/run-ilverify.sh" "$OUT/conversion-il/ConversionShapesConsumer.dll" "$OUT/conversion-il/ConversionShapes.dll"

dotnet "$BIR2CIR_DLL" "$OUT/cir" --cir-format=json --compile-refs "$(refset_join "$compile_refs" "$explicit_ref" "$PROPERTY_SLOTS")" \
	"$OUT/bir/consumer.bir.json" "$OUT/bir/ClosedKotlinSlots.bir.json"
jq -e '
    any(.types[]; (.name | endswith(".ProjectedEventOverride")) and (
        .base.args as $base | [.methods[].clrBaseImpls[]?.memberRef]
        | (map(.name) | sort) == ["add_Changed", "remove_Changed"]
          and all(.[]; .assembly == "Probe" and .declaringType.args == $base)))
    and any(.types[]; (.name | endswith(".InheritedCovariantOverride")) and (
        [.methods[].clrBaseImpls[]?.memberRef | [.assembly, .declaringType.name, .name]] | unique
        | . == [["Probe", "Probe.CovariantReturnBase", "Make"]]))' \
    "$OUT/cir/consumer.cir.json" >/dev/null || die "base overrides lost the selected MethodDef or used a different owner application"
jq -e 'all(.. | objects; (.method? // .name?) != "firstStructuralValue")' "$OUT/cir/consumer.cir.json" >/dev/null \
	|| die "the consumer retained a call to the producer instead of splicing its structural iterator"
jq -e 'any(.. | objects | select(.name? == "invokeOrFallback" and has("body"));
    ([.body | .. | objects | select(.k? == "delegateInvoke")] | length) == 1 and
    any(.body | .. | objects; .k? == "clrInstance" and .memberRef.assembly? == "Probe"
        and .memberRef.declaringType.name? == "kotlin.FunctionMeter`1" and .memberRef.name? == "invoke"))' \
    "$OUT/cir/consumer.cir.json" >/dev/null || die "property narrowing or native invoke lost the selected target"
jq -e 'any(.. | objects | select(.name? == "checkProgressionIdentity" and has("body"));
    ([.. | objects | select(.k? == "for" and .step? == -1)] | length) == 1 and
    ([.. | objects | select(.method? == "downTo" and .memberRef.assembly? == "ExplicitSlotProbe")] | length) == 1)' \
    "$OUT/cir/consumer.cir.json" >/dev/null || die "the progression counter lost its selected stdlib/foreign boundary"
jq -e 'any(.. | objects | select(.name? == "checkRangeMembershipIdentity" and has("body"));
    ([.. | objects | select(.method? == "until") | .memberRef.assembly] == ["ExplicitSlotProbe"]) and
    ([.. | objects | select(.method? == "contains")] | length) == 1 and
    any(.. | objects; .k? == "binOp" and .op? == "<"))' \
    "$OUT/cir/consumer.cir.json" >/dev/null || die "range membership replaced the foreign factory or lost the stdlib expansion"
jq -e 'any(.. | objects; .t? == "ptr")' "$OUT/cir/consumer.cir.json" >/dev/null \
	|| die "bir2cir did not lower ClrPointer<T> to an exact unmanaged-pointer CIR type"
dotnet "$ILEMIT_DLL" "$OUT/il" Consumer \
	--compile-refs "$(refset_join "$FRAMEWORK_COMPILE_REFS" "$STDLIB_RT_DLL" "$PROBE_REF" "$CONTRACTS_REF" "$STRUCTURAL_REF" "$explicit_ref" "$PROPERTY_SLOTS")" \
	--runtime-refs "$(refset_join "$STDLIB_RT_DLL" "$PROBE_IMPL" "$CONTRACTS_IMPL" "$STRUCTURAL_REF" "$explicit_impl" "$PROPERTY_SLOTS")" \
	--target-framework-moniker "$DOTKT_TARGET_FRAMEWORK_MONIKER" \
	"$OUT/cir/"*.cir.json
write_runtimeconfig "$OUT/il" Consumer
cp "$STDLIB_RT_DLL" "$PROBE_IMPL" "$CONTRACTS_IMPL" "$STRUCTURAL_REF" "$explicit_impl" "$PROPERTY_SLOTS" "$OUT/il/"

actual="$(dotnet "$OUT/il/Consumer.dll")"
[[ "$actual" == "524" ]] || die "generated program returned '$actual', expected '524'"
dotnet "$OUT/tools/pointer-inspector/PointerInspector.dll" "$OUT/il/Consumer.dll"
# The focused pointer call intentionally places `int32*` on this method's evaluation stack. The CLR executes it,
# while ILVerify correctly classifies that unsafe method as UnmanagedPointer rather than verifiable managed IL.
# Keep the exception invocation-local so the canonical whole-suite unverifiable baseline is not widened.
bash "$ROOT/tests/run-ilverify.sh" \
	'--allow-unmanaged-pointer=consumer.ConsumerKt::consumePointers()' \
	'--allow-unmanaged-pointer=consumer.PointerOverride::Echo(void*)' \
	"$OUT/il/Consumer.dll"
jq -e 'any(.. | objects; .k? == "clrInstance")' "$OUT/cir/consumer.cir.json" >/dev/null \
	|| die "bir2cir did not bind the KLIB declaration to a CLR instance member"
jq -e '[.. | objects | select(.k? == "clrStatic")]
        | length > 0 and all(.[]; .memberRef.callingConvention == "static" and (has("type") or has("method") | not))' \
	"$OUT/cir/consumer.cir.json" >/dev/null \
	|| die "bir2cir did not publish CLR static calls with a single selected member reference"
if grep -q '"_resolvedMethodTypeParams"' "$OUT/cir/consumer.cir.json"; then
	die "bir2cir leaked its resolved-method constraint carrier into CIR"
fi

# An explicit implementation can be callable through its interface even when the independent KLIB slot is wrong.
# Inspect that declaration's logical types directly, rather than testing only Kotlin call resolution.
closed_slots="$OUT/ClosedKotlinSlots.dll"
dotnet "$OUT/tools/transitive-reference/TransitiveReferenceGenerator.dll" --closed-kotlin-slots \
	"$OUT/il/Consumer.dll" "$STDLIB_RT_DLL" "$DOTNET_REFPACK_DIR" "$closed_slots"
mapfile -t closed_slot_refs < "$OUT/consumer-references.rsp"
printf '%s\n' "${closed_slot_refs[@]}" "$STDLIB_RT_DLL" "$OUT/il/Consumer.dll" "$closed_slots" \
	> "$OUT/closed-slot-references.rsp"
dotnet "$OUT/tools/dll2klib.dll" --out "$OUT/consumer-klib" --jobs 8 @"$OUT/closed-slot-references.rsp"
dotnet "$OUT/tools/metadata-inspector/CompanionMetadataInspector.dll" \
	--closed-kotlin-slots "$OUT/consumer-klib/ClosedKotlinSlots.klib"

bash "$ROOT/tests/special/dll2klib-e2e/verify-ir.sh" "$OUT"

bash "$ROOT/tests/special/native-enum-order/run.sh"
bash "$ROOT/tests/special/dll2klib-e2e/wrapper/run.sh"

info "PASS  CLR ref.dll -> standard KLIB (types, nested types, members incl. inherited instance/static properties, generic constraints, public-only interface supertypes, generics, NRT, local/cross-assembly delegates, indexers, events, extensions, operators, byref, unmanaged pointers) -> kotc -> bir2cir -> ilemit -> run (524)"
