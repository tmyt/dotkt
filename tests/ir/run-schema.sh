#!/usr/bin/env bash
# run-schema.sh — the #37 BIR/CIR freeze ENFORCER test corpus.
#
# Runs the structural validator (scripts/verify-schema.py, normative schema docs/bir-cir.schema.json,
# spec docs/bir-cir-spec.md §5/§7) plus the #397 property-identity boundary validator over the
# FRESHLY-emitted BIR + CIR and reddens on any drift:
#   - a document type slot that is a bare string instead of a {t:...} node (types-are-nodes, §1);
#   - an unknown/typo'd/retired node kind {k} or type tag {t} (§2.5/§2.6);
#   - a malformed Type node, or an unknown mods key / vis value.
#   - inferred/reconstructed property identity, incomplete accessor associations, or BIR identity leaking into CIR.
#   - a newSuspendLambda whose physical receiver-first params diverge from canonical funcType.recv + funcType.params.
#   - a §2.7 call-evaluation-plan `bindRef` that resolves to no enclosing plan binding (the nesting rule).
#
# It also runs the SELF-TESTS in tests/ir/selftest/ first — synthetic documents the validator must refuse (and
# must accept), for the checks whose whole point is a shape the emitted corpus never contains. See that
# directory's README.
#
# COVERAGE = the whole pipeline surface:
#   - the CLR stdlib  build/clr-stdlib/{bir,cir}   (fresh after `make stdlib`) — 250 files, the bulk corpus;
#   - the successful NUnit cohort's recorded BIR/CIR, including transitive producers. Output paths come from
#     the actual MSBuild emit targets, not every obj configuration or unrelated developer outputs.
#
# FRESHNESS: run AFTER verify-nunit; its manifest is invalidated before setup and published only after success.
# `make stdlib` refreshes the reference stdlib corpus. Explicit path/glob arguments select a focused corpus
# instead; the caller owns its freshness. Neither mode promises compatibility with old compiler artifacts.
set -u
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
cd "$ROOT" || exit 1
PY="${PYTHON:-python3}"

"$PY" scripts/generate-ir-model.py --check || exit 1
"$PY" tests/ir/test-bir-graph-model.py || exit 1
"$PY" tests/ir/test-typealias-schema.py || exit 1
"$PY" tests/ir/test-generic-receiver-schema.py || exit 1
"$PY" tests/ir/test-external-member-schema.py || exit 1
"$PY" tests/ir/test-valueblock-schema.py || exit 1
./gradlew -q :kotc:test --tests kotc.bir.TypeNodeTest --tests kotc.bir.SourceMetadataTest \
    --tests kotc.bir.TypeParameterDeclarationTest --tests kotc.pipeline.BirFileConfigurationTest || exit 1
"$PY" tests/ir/check-type-model-coverage.py || exit 1
"$PY" tests/ir/check-source-metadata-coverage.py || exit 1

if [ $# -gt 0 ]; then
  globs=("$@")
  cir_codec_args=()
else
  if ! corpus="$("$PY" tests/ir/corpus.py both)"; then exit 2; fi
  mapfile -t globs <<< "$corpus"
  if ! cir_corpus="$("$PY" tests/ir/corpus.py cir --literal)"; then exit 2; fi
  cir_codec_manifest="$ROOT/build/cir-messagepack-corpus.list"
  printf '%s\n' "$cir_corpus" > "$cir_codec_manifest"
  cir_codec_args=("$cir_codec_manifest")
fi

# Accepted direct-lowering fixtures are authored BIR too. Include them in the #397 boundary lane so a fixture cannot
# carry a forbidden physical Property link merely because it bypasses kotc's emitted obj directories. Deliberate
# reject-* malformed inputs remain owned by run-lowering.sh and are not candidates for this positive contract.
property_globs=("${globs[@]}")
for file in tests/ir/lowering/*.bir.json; do
  [[ "$(basename "$file")" == reject-* ]] || property_globs+=("$file")
done
for file in tests/ir/lowering/*.bir-part.json; do
  property_globs+=("$file")
done

# The shared BIR/CIR codec (toolchain/bir-common: TypeNode, MemberRefNode) has no project and no test host of
# its own — it is <Compile Link/>-shared into each tool. `bir2cir --selftest` runs its round-trip and
# completeness assertions inside the EXACT compiled copy that reads and writes documents, so the contract and
# the reader that must honour it are checked together rather than one being assumed from the other.
echo "== verify-schema: shared BIR/CIR codec self-test (toolchain/bir-common) =="
BIR2CIR_DLL="build/bir2cir-bin/bir2cir.dll"
DLL2KLIB_DIR="build/dll2klib-bin"
if [ ! -f "$BIR2CIR_DLL" ]; then
  echo "  SELFTEST FAIL  $BIR2CIR_DLL is missing — build the toolchain first (make bir2cir)"
  echo "SCHEMA GATE: RED (shared codec self-test)"; exit 1
fi
if [ ! -f "$DLL2KLIB_DIR/dll2klib.dll" ]; then
  echo "  SELFTEST FAIL  $DLL2KLIB_DIR/dll2klib.dll is missing — build the toolchain first (make dll2klib)"
  echo "SCHEMA GATE: RED (shared source metadata codec)"; exit 1
fi
if ! dotnet "$BIR2CIR_DLL" --selftest; then
  echo "SCHEMA GATE: RED (shared codec self-test)"; exit 1
fi
probe_refs="$(source scripts/lib.sh; need_dotnet_reference_sets; refset_join "$FRAMEWORK_COMPILE_REFS" "$STDLIB_REF_DLL" "$STDLIB_RT_DLL")" || exit 1
if ! dotnet run --project tests/ir/type-codec/Probe.csproj --no-launch-profile \
    -p:DotKtBir2CirPath="$ROOT/$BIR2CIR_DLL" -p:DotKtDll2KlibDirectory="$ROOT/$DLL2KLIB_DIR" -- \
    "$ROOT/toolchain/kotc/build/test-results/test/TEST-kotc.bir.TypeNodeTest.xml" \
    "$ROOT/toolchain/kotc/build/test-results/test/TEST-kotc.bir.SourceMetadataTest.xml" \
    "$ROOT/toolchain/kotc/build/test-results/test/TEST-kotc.bir.TypeParameterDeclarationTest.xml" "$probe_refs" \
    "${cir_codec_args[@]}"; then
  echo "SCHEMA GATE: RED (cross-language type/source metadata codecs)"; exit 1
fi

bir_graph_args=()
if [ $# -eq 0 ]; then
  if ! bir_corpus="$("$PY" tests/ir/corpus.py bir --literal)"; then exit 2; fi
  bir_graph_manifest="$ROOT/build/bir-owning-graph-corpus.list"
  printf '%s\n' "$bir_corpus" > "$bir_graph_manifest"
  bir_graph_args=("$bir_graph_manifest" "$cir_codec_manifest")
fi
if ! dotnet run --project tests/ir/bir-graph/Probe.csproj --no-launch-profile \
    -p:DotKtBir2CirPath="$ROOT/$BIR2CIR_DLL" -- \
    "$ROOT/toolchain/kotc/build/test-results/test/TEST-kotc.bir.TypeNodeTest.xml" "${bir_graph_args[@]}"; then
  echo "SCHEMA GATE: RED (owning BIR graph)"; exit 1
fi

# SELF-TEST next: the validator checks whatever is on disk, so one that silently stopped checking would look
# exactly like a clean corpus. Each `reject-*` is a shape the compiler must never emit and the validator must
# refuse, with the message its `.expected` file names; each `accept-*` is the legitimate shape next door, so a
# validator that refused everything fails here too. Two fixture sets, because the phase decides which document
# a shape is illegal in: tests/ir/selftest/*.bir.json (the §2.7 NESTING RULE, and the CIR-only vocabulary that
# must not appear in kotc BIR) and tests/ir/selftest-schema/*.cir.json (the resolved #370 memberRef, whose
# well-formed shape only exists in CIR). The sanity gate owns tests/ir/selftest/*.cir.json — a different
# validator — which is why the schema lane's CIR fixtures live in their own directory.
echo "== verify-schema: self-test (the checks with no natural negative in the corpus) =="
self_rc=0

# One fixture lane. Both halves are REQUIRED: an accept-only set would stay green with the checks deleted, a
# reject-only set with the validator stuck rejecting.
run_selftest_lane() {
  local dir="$1" ext="$2" n_reject=0 n_accept=0 f exp want out frc
  for f in "$dir"/reject-*"$ext"; do
    [ -e "$f" ] || continue
    n_reject=$((n_reject + 1))
    exp="${f%"$ext"}.expected"
    # An absent/empty expectation would make `grep -F ""` match anything, degrading the assertion to "exited
    # non-zero" — which a JSON parse failure satisfies too.
    want="$(cat "$exp" 2>/dev/null)"
    if [ -z "$want" ]; then
      echo "  SELFTEST FAIL  $(basename "$f"): $(basename "$exp") is missing or empty (an empty expectation matches anything)"
      self_rc=1; continue
    fi
    out="$("$PY" scripts/verify-schema.py "$f" 2>&1)"; frc=$?
    if [ $frc -eq 0 ]; then
      echo "  SELFTEST FAIL  $(basename "$f"): the validator ACCEPTED a document it must refuse"; self_rc=1
    elif ! printf '%s' "$out" | grep -qF -- "$want"; then
      echo "  SELFTEST FAIL  $(basename "$f"): refused, but the message does not contain: $want"; self_rc=1
    else
      echo "  SELFTEST ok    $(basename "$f") (refused as documented)"
    fi
  done
  for f in "$dir"/accept-*"$ext"; do
    [ -e "$f" ] || continue
    n_accept=$((n_accept + 1))
    if "$PY" scripts/verify-schema.py "$f" >/dev/null 2>&1; then
      echo "  SELFTEST ok    $(basename "$f") (accepted)"
    else
      echo "  SELFTEST FAIL  $(basename "$f"): the validator REFUSED a well-formed document"; self_rc=1
      "$PY" scripts/verify-schema.py "$f" 2>&1 | sed 's/^/                 /'
    fi
  done
  if [ $n_reject -eq 0 ] || [ $n_accept -eq 0 ]; then
    echo "  SELFTEST FAIL  found $n_reject reject / $n_accept accept fixture(s) in $dir/*$ext — the lane needs at least one of EACH or it asserts nothing"
    self_rc=1
  fi
}
run_selftest_lane tests/ir/selftest .bir.json
run_selftest_lane tests/ir/selftest-schema .cir.json
if [ $self_rc -ne 0 ]; then echo "SCHEMA GATE: RED (self-test)"; exit 1; fi

echo "== verify-schema: validating freshly-emitted BIR/CIR against the frozen schema contract =="
"$PY" scripts/verify-schema.py "${globs[@]}"
rc=$?
if [ $rc -eq 0 ]; then
  echo "== verify-schema: enforcing the one-way property-accessor identity boundary =="
  "$PY" scripts/verify-property-accessor-identity.py "${property_globs[@]}"
  rc=$?
fi
if [ $rc -eq 0 ]; then echo "SCHEMA GATE: GREEN"; else echo "SCHEMA GATE: RED (rc=$rc)"; fi
exit $rc
