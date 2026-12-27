# Kotlin Multiplatform in a DotKt project

DotKt compiles a common source set and its CLR platform source set together.
An `expect` is resolved against its `actual` in that compilation. The result
is one fully actualized implementation DLL per target framework, not a
common artifact for consumers to actualize again. Multiple .NET target
frameworks still use the same Kotlin platform: CLR.

## Source sets and SDK composition

[`DotKt.Sdk.Mpp`](../packaging/DotKt.Sdk.Mpp/Sdk/Sdk.props) imports
`DotKt.Sdk` and defaults `DotKtMultiplatform` to `true`. Projects using the
base SDK can set that property explicitly. When enabled and no
`DotKtCommon` items are specified, the
[shared targets](../packaging/DotKt.Toolchain/buildShared/DotKt.Toolchain.targets)
classify `common/**/*.kt` as common. Explicit `DotKtCommon` items replace
that convention. Other Kotlin source files are platform sources; they can
contain CLR actuals and ordinary declarations.

When the common set is nonempty, MSBuild adds `-Xmulti-platform`,
`-Xexpect-actual-classes`, and `-Xcommon-sources` to the compiler invocation.
The source files are still positional inputs; `-Xcommon-sources` marks
which of them are common. With no common items the SDK does not add these
flags. For project setup and the two SDK version pins, see
[Getting started](user/getting-started.md#multiplatform-expectactual).

## Frontend sessions

The [app frontend](../toolchain/kotc/src/main/kotlin/kotc/pipeline/ClrAppFrontendPipelinePhase.kt)
sets the session-construction flag `metadataCompilationMode = !hasCommonSources`.
With common sources, the platform module refines the common module, so FIR
matches the declarations across that boundary. Without common sources the
frontend uses a single source session. This flag controls the source-module
split, not the output format: both paths actualize in FIR-to-IR and emit BIR
for the ordinary CLR backend.

The project SDK supports this flat split, not an `-Xfragments` graph of
intermediate common modules. A missing required CLR actual is a frontend
error.

## Publishing and consuming a library

MPP uses the same DLL contract as any DotKt library. The implementation
contains the actualized declarations and a private `DotKt.KotlinMetadata`
resource with FIR KLIB fragments and direct links to selected CLR
definitions. ECMA-335 metadata supplies the physical signatures and
relationships; dedicated attributes carry residual ABI facts and executable
Kotlin payloads, not a second copy of the source surface. If
`ProduceReferenceAssembly` is enabled, the optional reference DLL retains
that declaration information and its own row links without executable CLR
method bodies.

For a downstream build, MSBuild selects the compile DLL and `dll2klib`
projects that DLL to a metadata-only reference KLIB which `kotc` loads
through its ordinary classpath. This KLIB is a consumer-side build input, not
a separate expect-only artifact published by the producer. The program
runs against the implementation DLL. See
[the metadata contract](design-kotlin-metadata-attributes.md) and
[reference projection](design-dll2klib.md).

The stdlib is different. Its source-built frontend KLIB supplies the Kotlin
declarations; `DotKt.Private.Stdlib.dll` supplies backend bindings, and
`DotKt.Stdlib.dll` supplies the matched executable definitions. Neither
stdlib DLL is projected to a frontend KLIB. These are
[stdlib-specific artifacts](architecture.md#standard-library-artifacts),
not outputs of user MPP projects.
