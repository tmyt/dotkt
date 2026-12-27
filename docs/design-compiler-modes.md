# Compiler build modes

This document defines the modes that change compiler output. Layer ownership is
defined in [architecture.md](architecture.md).

## Reference projection

`dll2klib` projects each selected CLR reference assembly to a metadata-only
KLIB for the ordinary `kotc` classpath. It does not copy CLR method bodies.
For DotKt libraries it uses the embedded Kotlin declarations and exact links
described below. Neither stdlib DLL is projected: the stdlib has its own
source-built frontend KLIB.

## Frontend

`kotc` always projects Kotlin semantics to the same BIR vocabulary. It has three
frontend build paths:

| Invocation | Frontend inputs | Output |
| --- | --- | --- |
| application or library | source, stdlib frontend KLIB, reference KLIBs | BIR |
| stdlib implementation | common and CLR stdlib source | BIR |
| `DOTKT_BUILD_KLIB=1` | common and CLR stdlib source, frontend-only declarations, selected private definition rows | stdlib frontend KLIB |

The last path is an artifact-production path, not a CLR representation mode.
`kotc` does not choose CLR owners, member names, call shapes, primitive
representations, or standard-library bindings.

## BIR to CIR

`bir2cir` owns the three physical build modes:

| Property | metadata (`--build-stdlib=metadata`) | runtime (`--build-stdlib=runtime`) | application/library (default) |
| --- | --- | --- | --- |
| Artifact | `DotKt.Private.Stdlib.dll` | `DotKt.Stdlib.dll` | user assembly |
| CLR method bodies | throwing stubs for concrete methods | implementation | implementation; optional reference image has stubs |
| Kotlin-to-CLR substitution | preserves the nominal stdlib binding surface | enabled for the implementation | enabled for references to stdlib declarations |
| Kotlin declarations for the frontend | separate stdlib frontend KLIB | same separate KLIB | linked FIR metadata in the DLL |
| Other metadata | binding annotations, ABI facts and executable Kotlin payloads needed by consumers | selected representation and runtime metadata; no general source round-trip surface | required ABI facts and executable Kotlin payloads |

All three modes consume the same BIR shape. Mode-specific physical decisions
are made only in `bir2cir`; `ilemit` receives already-resolved CIR.

### Binding metadata

`@ClrTypeAlias`, `@ClrIntrinsic`, and related annotations are declaration facts
in `DotKt.Private.Stdlib.dll`. `bir2cir` consumes them while resolving Kotlin
identities to CLR types and members, then follows the matching `.links` map
to the shipped definitions where there is a runtime row. These annotations are
not runtime dispatch mechanisms and must not reach `ilemit` as unresolved
binding instructions.

Runtime filtering is selective: `DotKt.Stdlib.dll` omits the compile-time
binding surface and ordinary Kotlin parameter/result source records, but
retains the selected associations to Kotlin classifiers, enum metadata,
runtime reflection carriers and retained annotations. The frontend KLIB and
the two DLLs with their link map are distinct parts of one compatible
[stdlib family](user/targeting.md#framework-apis-and-the-kotlin-standard-library).
See [the artifact split](architecture.md#standard-library-artifacts).

#### Development wrapper references

`scripts/dotkt.sh --no-stdlib` disables automatic backend stdlib DLL references;
it is a manual-reference mode, not another representation mode or a promise of
dependency-free compilation. The frontend still uses the stdlib frontend KLIB.
Even `fun answer(): Int = 42` needs binding metadata to map `kotlin.Int` to
`System.Int32`; the frontend KLIB alone does not supply that backend mapping.
This compile-time requirement does not imply a runtime stdlib assembly reference
in the resulting primitive-only DLL.

For the default .NET 10 stdlib family, after `make toolchain stdlib` the same
authoritative bindings can be supplied explicitly from the repository root.
Use both twins and leave the `.links` file beside the private DLL:

```sh
bash scripts/dotkt.sh --no-stdlib \
  --ref build/clr-stdlib/dll/DotKt.Private.Stdlib.dll \
  --ref build/clr-stdlib-rt/dll/DotKt.Stdlib.dll \
  -o Bare -d build/bare-example path/to/Bare.kt
```

Use the default automatic references for ordinary programs. Manual references
must provide the binding metadata and implementation declarations the program
needs; the compiler does not invent replacements from Kotlin names. Suspend
lowering requires continuation ABI facts only when it uses them, not merely
because a non-suspending module enters the pipeline.

### Round-trip metadata

An ordinary Kotlin DLL embeds the FIR KLIB header and fragments in a private
`DotKt.KotlinMetadata` resource, with direct links to selected definition rows.
ECMA-335 metadata supplies the physical signatures, constraints and native
relationships. ABI records such as `KotlinDotKtAbi` carry only facts not
expressed by those sources; `KotlinBody` carries required executable Kotlin
payloads, such as inline bodies and defaults. See
[the metadata contract](design-kotlin-metadata-attributes.md).

An ordinary reference assembly uses the same resolved declaration graph as its
implementation. It omits executable CLR bodies while preserving signatures,
constraints, nullability, Kotlin metadata and the exact links within that image.
It is not the stdlib's separate binding surface.

### By-reference parameters

Normal CLR `ref`/`out` interop is represented in the reference KLIB as
`ClrRef<T>` and called with `byref(value)`. A parameter's `@ClrRefArgument` is a
separate stdlib-binding escape hatch used when an intrinsic Kotlin signature
cannot expose `ClrRef<T>` directly. `bir2cir` consumes both forms and selects
the CLR managed-pointer representation.

A user-defined non-suspend Kotlin function may likewise declare a `ClrRef<T>`
parameter. kotc carries it as the BIR managed-reference vocabulary and lowers
`.value` to explicit managed-reference load/store nodes; bir2cir resolves the
referent representation, and ilemit emits the resulting `T&` signature and
operations one-to-one. Managed-reference storage and capture remain invalid.

## CIL emission

`ilemit` has no semantic build mode. It emits the CIR it receives one-to-one,
including already-constructed attributes and resolved member references. It
does not redo overload resolution, infer standard-library ABI, or reconstruct
Kotlin semantics.
