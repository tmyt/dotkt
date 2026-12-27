# Stdlib bindings from Kotlin built-in symbols

The [stdlib build](design-stdlib-compilation.md) binds selected Kotlin built-ins
without changing the upstream common sources.

## Decision

Use Kotlin's existing mechanism for each kind of declaration:

1. Where common code declares an `expect`, supply the CLR `actual` (including
   an `actual typealias` where supported and semantically equivalent). Leave
   ordinary CLR-specific declarations and their annotations alone.
2. Where upstream **already implements** a standard declaration, keep it.
   Follow Kotlin's shared backend pattern: acquire the standard symbol once
   and let the target backend implement its physical representation.
3. Otherwise use ordinary Kotlin code. Being in a library is not a reason to
   add a built-in. Do not turn this into a general mechanism to override
   arbitrary declarations.

The declarations below fall under (2). Neither adding `expect` to upstream
nor aliasing away a source type in FIR would preserve the original Kotlin API.
For instance, `Sequence<T>` must remain distinct from `Iterable<T>` even when
both use the same physical interface.

The Kotlin compiler selects the standard symbols. BIR conveys their Kotlin
roles to bir2cir. Only bir2cir decides what they mean on the CLR.

## Precedents, not a new KMP language feature

- [KMP actual type aliases](https://kotlinlang.org/docs/multiplatform/multiplatform-expect-actual.html)
  implement expected declarations, for example [JVM ArrayList](https://github.com/JetBrains/kotlin/blob/v2.5.0/libraries/stdlib/jvm/src/kotlin/collections/TypeAliases.kt#L57).
  [Sequence](https://github.com/JetBrains/kotlin/blob/v2.5.0/libraries/stdlib/src/kotlin/collections/Sequence.kt#L21),
  [UInt](https://github.com/JetBrains/kotlin/blob/v2.5.0/libraries/stdlib/unsigned/src/kotlin/UInt.kt#L16)
  and [uintArrayOf](https://github.com/JetBrains/kotlin/blob/v2.5.0/libraries/stdlib/unsigned/src/kotlin/UIntArray.kt#L81)
  are not expected declarations.
- Kotlin 2.5.0's [common BackendSymbols](https://github.com/JetBrains/kotlin/blob/v2.5.0/compiler/ir/backend.common/src/org/jetbrains/kotlin/backend/common/ir/BackendSymbols.kt#L46)
  retains a symbol for Sequence. [IrBuiltInsOverSymbolFinder](https://github.com/JetBrains/kotlin/blob/v2.5.0/compiler/ir/ir.tree/src/org/jetbrains/kotlin/ir/IrBuiltInsOverSymbolFinder.kt#L157)
  relates unsigned classes, arrays and their elements. [Native vararg lowering](https://github.com/JetBrains/kotlin/blob/v2.5.0/kotlin-native/backend.native/compiler/ir/backend.native/src/org/jetbrains/kotlin/backend/konan/lower/VarargLowering.kt#L320)
  builds target-specific handlers keyed by array symbol. [JvmSymbols](https://github.com/JetBrains/kotlin/blob/v2.5.0/compiler/ir/backend.jvm/src/org/jetbrains/kotlin/backend/jvm/JvmSymbols.kt#L955)
  uses class symbols for array accessors.
- Adopt that division of responsibility, **not** the JVM's [name and shape test](https://github.com/JetBrains/kotlin/blob/v2.5.0/compiler/ir/backend.jvm/lower/src/org/jetbrains/kotlin/backend/jvm/lower/VarargLowering.kt#L104)
  at a use site. DotKt must preserve the chosen declaration across BIR, CLR
  metadata and separate compilations. The transport below is DotKt-specific.

## Select once, on stdlib declarations only

During stdlib BIR production `StdlibBuiltInRoles` selects symbols once, following
`BirEmitter`'s existing use of `irBuiltIns.arrays` and built-in operator symbols.
Use the actualized module and the existing compiler-stdlib source context.
Never initialize this set to classify application calls or to serialize the
frontend KLIB. Do not instantiate a JVM backend in kotc.

| Source declaration | Initial Kotlin selection | Transient role | Decision in bir2cir |
|---|---|---|---|
| Sequence | `StandardClassIds.Sequence` via the IR symbol finder | Sequence | Alias to core `System.Collections.Generic.IEnumerable`; use the selected owner's parameter 0. |
| Unsigned scalar | `IrBuiltIns.ubyteClass`, `ushortClass`, `uintClass`, `ulongClass` | UByte, UShort, UInt or ULong | Alias to core `System.Byte`, `System.UInt16`, `System.UInt32` or `System.UInt64` respectively. |
| Unsigned array class | `IrBuiltIns.unsignedTypesToUnsignedArrays` for the selected element symbol | Unsigned array of that element | Keep the Kotlin value class and record its native array storage view with the selected constructor and backing getter. |
| Unsigned array factory | One source function symbol per unsigned array, as below | Array vararg factory | The existing vararg allocation recipe; no per-width function handling. |

[ArrayFqNames.UNSIGNED_TYPE_TO_ARRAY](https://github.com/JetBrains/kotlin/blob/v2.5.0/compiler/frontend.common/src/org/jetbrains/kotlin/resolve/ArrayFqNames.kt#L29)
provides **names**, not function symbols. For each built-in unsigned element
and its corresponding array, use the upstream name and built-ins package to
form the initial `CallableId`. Use [SymbolFinder](https://github.com/JetBrains/kotlin/blob/v2.5.0/compiler/ir/ir.tree/src/org/jetbrains/kotlin/ir/SymbolFinder.kt#L159)
in the stdlib compilation, restricting the initial selection to the actualized
source module. Require a unique top-level, receiverless, non-generic function
with a single vararg of that exact element and the exact non-null array result.
Compare Kotlin types and owner symbols, not rendered signatures. Bind the
returned `IrSimpleFunctionSymbol` itself. No lookup of an already selected
call. Neither a matching signature elsewhere nor another overload gets the role.

Missing, ambiguous or non-local standard symbols are failures of the SDK build,
not opportunities to scan dependencies or infer an implementation. Follow
the explicit expect/actual map where present and require the resulting symbol
to belong to a declaration in this compilation's source files.
Never match a second time by spelling. Hold no symbols across compilations.

## Cross the process boundary without a second identity system

1. On the original BIR declaration only, encode an optional, closed Kotlin
   built-in role. Use disjoint classifier and function roles in the schema;
   absence means ordinary declaration. Select by symbol equality at declaration
   emission. No CLR name, annotation payload, lookup key, copied signature,
   parameter list or extra persistent ID. Roles describe a declaration; they
   are not substitutes for its identity. No tags on uses or synthetic copies.
2. At stdlib input in `Pipeline.LoadBirFiles`, consume these roles **once**
   before any alias, representation or factory reader. For both metadata and
   runtime modes, [normalize the roles](../toolchain/bir2cir/Metadata/ReferenceMetadataIndex/ReferenceMetadataIndex.StdlibBindings.cs)
   to `ClrTypeAlias` for Sequence and unsigned scalars, `ClrArrayFactory` for the
   factories, or an [unsigned array view](../toolchain/bir2cir/Metadata/ReferenceMetadataIndex/ReferenceMetadataIndex.UnsignedArrayViews.cs)
   for an array class. Drop the transient roles here. Do not
   add role branches to every consumer or manufacture an unbound attribute.
3. Bootstrap order matters: `CaptureCompilerRuntimeDeclarations` records local
   types and constructors **before** indexing aliases. The compiler-runtime
   constructor mechanism selects the primary constructors of the two marker
   declarations in this build's stdlib. Materialize typed attributes with those identities and
   effective arguments (including the core provider default). Run the alias
   scan only after normalization. Preserve the early facts needed by
   `ValueRepresentationSourcePolicy`, `SourceModuleIndex`, generic lowering and
   `CollectLocalFactories`. No read of a previous SDK to build the private DLL.
4. From there use the unchanged binding path. Resolve a native alias in its
   declared provider in the **target** compile references; preserve the
   existing ECMA primitive encoding. For arrays use the selected declaration's
   vararg, return type, representation frame and arguments. Never infer Kotlin
   identity from signed storage. `ilemit` emits the selected CIR only.

## Artifacts

- The unified and standalone stdlib builds use the same producer. No extra
  Kotlin source set, selector file, compiler invocation or option. The
  private DLL publishes the effective bindings on the actual TypeDef and
  MethodDef. The local factory key remains its declaration ID; imported
  calls follow their selected reference rows via `DeclarationIdentityBinding`
  and `TryFactorySubst`.
- The source-built frontend KLIB retains Kotlin declarations and variance.
  `bindStdlibRows` joins callable links using the private image's temporary
  `.definitions`. `KotlinStdlibCallable` signifies membership only. No extra
  `KotlinDotKtAbi` fields. The runtime image implements the physical decisions;
  erased aliases need no surrogate TypeDefs. `.links` matches actual private
  and runtime rows. Neither link format is a binding catalog.
- Client DLLs retain their normal FIR/CLR links and ABI deltas. No use-site
  builtin classification or body inspection by `dll2klib` is needed. The KLIB,
  runtime DLL and reference assembly share the same binding decisions without
  duplicating the records in every artifact.
- Keep conservative SDK build stamps and reference-universe invalidation;
  never reuse physical rows on semantic equality alone. Keep the private image,
  row-linked KLIB, runtime and link map coherent for each target.

## Verification

- `make verify-stdlib-upstream` checks the complete `common/`, `src/` and
  `unsigned/` trees against Kotlin 2.5.0, including file membership. Platform
  actuals and binding inputs live outside these mirrors.
- `tests/stdlib-source-array` builds a same-package vararg overload alongside
  the real stdlib and executes it from CLR. The regular interop and roundtrip
  suites cover all widths, native storage, ref/out, lazy Sequence views and
  overloads of physically shared interfaces across DLLs.
- When changing selection, compare the selected owner, declaration ID,
  generic frame and effective binding arguments before and after lowering.
  Exercise the unified and standalone builds and both BIR encodings. Verify
  the generated IL and the packaged SDK without relying on old artifacts.
