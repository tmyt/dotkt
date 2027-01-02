# Updating the Kotlin frontend

For the next update, use the versions in
[`toolchain/kotc/build.gradle.kts`](../toolchain/kotc/build.gradle.kts) as the
baseline. A full update pairs the Kotlin frontend with the standard-library
sources from the matching upstream release.

## Compare and update the pins

1. Compare the current and target upstream source tags. Confirm that the
   target `kotlin-compiler-embeddable` JAR exists and includes the metadata CLI
   classes under `org/jetbrains/kotlin/cli/metadata`. Check the APIs used by
   the [CLR frontend pipeline](../toolchain/kotc/src/main/kotlin/kotc/pipeline/ClrCliPipeline.kt),
   particularly FIR session setup, reference KLIB loading, and FIR-to-IR
   conversion. Note behavior changes as well as signature changes.
2. Update the Kotlin Gradle plugin and compiler artifact together. Keep
   [`DotKt.Versions.props`](../packaging/DotKt.Versions.props) and the
   [Toolchain public default](../packaging/DotKt.Toolchain/buildShared/DotKt.Toolchain.public.props)
   aligned; [`pack-nuget.sh`](../scripts/pack-nuget.sh) checks their agreement.
   Compare the [`dll2klib` manifest writer](../toolchain/dll2klib/Program.cs)
   and its [protobuf subset](../toolchain/dll2klib/KlibMetadata.proto) with
   upstream KLIBs and schemas. Update format pins from the upstream format,
   not by assuming every version field follows the compiler version.

## Refresh the source mirror

Copy `common/`, `src/`, and `unsigned/` from the target tag's
`libraries/stdlib` verbatim, including deletions. From that **upstream**
directory, generate the contents of
`tests/stdlib-common-upstream/upstream-v<version>.sha256`:

```sh
find common src unsigned -type f -print0 | LC_ALL=C sort -z | xargs -0 sha256sum
```

Update `EXPECTED_VERSION` and the recorded tag and commit in the
[mirror check](../tests/stdlib-common-upstream/run.sh), and the snapshot path
in the [gate-selection fixture](../tests/gate-selection/run.sh).
Compare the separately restored CLR files with their upstream originals
before refreshing `restored-v<version>.sha256` (whose paths are relative
to the repository root). Review separately tracked upstream-derived portions
such as the unsigned arithmetic and
[Unicode casing tables](../tests/stdlib-common-upstream/README.md).
Match new `expect` declarations by signature and supply any needed CLR
actuals under `clr/`, not in the mirrored trees. Run
`make verify-stdlib-upstream` to check file membership and bytes.

## Verify the rebuilt toolchain

- **Metadata and KLIBs:** Keep the
  [metadata writer](../toolchain/kotc/src/main/kotlin/kotc/pipeline/ClrMetadataKlibPipeline.kt)
  aligned with upstream's FIR serializer and expect/actual handling.
  Rebuild the stdlib KLIB, then compile and run a consumer of constants
  such as `Int.MIN_VALUE` and `Double.POSITIVE_INFINITY` against it. Check
  the actual constant values, not just whether compilation succeeds.
  Exercise [CLR reference-to-KLIB projection](../tests/special/dll2klib-e2e/run.sh)
  with the new frontend as well.
- **Resolution and declaration identity:** Test default imports, platform
  nullability in overrides, and value-class flags across DLLs. Check that
  overloads, fake overrides, and their accessors still select the intended
  declarations, including after DLL-to-KLIB re-import. Verify that projected
  CLR members and [compiler vocabulary](../libraries/stdlib/clr/kotlin/clr/CompilerIntrinsics.kt)
  are visible without a compiler plugin. For a regression, use a focused
  producer/consumer case and compare selected declaration links in BIR
  before and after the update.
- **Final gate:** Run the focused checks with fresh artifacts, then follow
  the [repository workflow](agent-workflow.md) for the full gate, including
  runtime, schema, ILVerify, and packaged-SDK coverage. Run the
  [real DotKtX graph gate](../tests/packaged-sdk/abi-baseline/README.md#real-library-graph)
  against the candidate pack. Update tests that
  use source the new upstream frontend legitimately rejects; do not weaken
  checks or add compiler exceptions to preserve invalid examples.
