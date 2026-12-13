# DLL-to-KLIB dll2klib

## Status

This document defines the production design of the DotKt CLR reference-assembly
projection pipeline.

`dll2klib` converts each MSBuild-resolved CLR reference assembly into one
metadata-only Kotlin library. The generated KLIBs are ordinary Kotlin 2.4.21
KLIBs and are supplied to the standard `kotc` KLIB loader.

The design has four primary goals:

1. make every public CLR declaration available to Kotlin name and overload
   resolution, regardless of which declarations appear in source imports;
2. preserve Kotlin vocabulary already recorded in DotKt-produced CLR
   assemblies;
3. keep CLR physical representation decisions in `bir2cir`; and
4. make dll2klib parallel and incrementally cacheable per project.

## Pipeline

```text
                    MSBuild-resolved compile references
                                  |
                                  v
                    dll2klib batch coordinator
                    bounded in-process conversion
                       |       |       |
                       v       v       v
                    one metadata-only KLIB per reference assembly
                                  |
frontend stdlib KLIB ------------+----------------------+
                                                         |
                                                         v
                                                   kotc frontend
                                                         |
                                                        BIR
                                                         |
                          resolved compile references --> bir2cir
                                                         |
                                                        CIR
                                                         |
                          resolved runtime references --> ilemit
                                                         |
                                                   CLR assembly
```

MSBuild is the authority for reference selection, conflict resolution, and the
compile/runtime reference split. No DotKt tool reconstructs the dependency
graph by probing adjacent files.

### Ownership of meaning

| Component | Owns | Must not own |
| --- | --- | --- |
| `dll2klib` | ECMA-335 metadata reading and projection of declarations into Kotlin vocabulary | call binding, CLR call shape, code generation |
| `kotc` | Kotlin parsing, type checking, overload resolution, and Kotlin IR-to-BIR projection | CLR member resolution or physical ABI decisions |
| `bir2cir` | binding BIR declarations to CLR metadata and choosing their concrete CLR representation | frontend declaration discovery |
| `ilemit` | one-to-one CIR-to-CIL emission | overload resolution, Kotlin semantic reconstruction, or standard-library ABI inference |

The reference KLIB is a frontend declaration surface. It is not a second CLR
binding database. CLR-specific facts are carried only when Kotlin metadata has
no equivalent and a later layer cannot recover the fact unambiguously.

## Inputs and outputs

The production input set is `@(ReferencePathWithRefAssemblies)`, resolved by
MSBuild. If that item set is unavailable, the SDK uses `@(ReferencePath)`.
The same compile references feed KLIB projection and CLR binding: a reference
and its implementation can encode a type through different forwarding assemblies.
Runtime assets remain separate.

For every input:

```text
<reference-directory>/<AssemblyName>.dll
    ->
    $(IntermediateOutputPath)klib/<AssemblyName>.klib
```

The output is project-local. A shared cache is deliberately not used because
the projection depends on the complete resolved reference universe as well as
the individual DLL.

An input is expected to be a managed PE containing valid ECMA-335 metadata.
Method bodies are neither read nor required. Reference assemblies must retain
declaration signatures, generic constraints, custom attributes used by DotKt,
and nullable metadata.

## KLIB representation

Each output is a packed ZIP-format KLIB with the following minimum layout:

```text
default/manifest
default/linkdata/module
default/linkdata/package_<fq-name>/0_<short-name>.knm
```

- `default/manifest` is a properties file containing the Kotlin ABI, compiler,
  metadata, IR signature, and unique-name fields.
- `default/linkdata/module` is a serialized
  `KlibMetadataProtoBuf.Header`.
- Each `.knm` file is a serialized `ProtoBuf.PackageFragment`.
- KLIB extension fields 171 through 174 provide package and class discovery
  metadata.
- No IR implementation payload is emitted.
- No JSON resource is embedded or consumed by `kotc`.

The C# protobuf definitions are wire-compatible subsets of the Kotlin 2.4.0
schemas in:

- `upstream/core/metadata/src/metadata.proto`
- `upstream/compiler/util-klib/src/KlibMetadataProtoBuf.proto`

KLIB extension fields are represented as ordinary C# protobuf fields with the
same wire numbers. Kotlin's registered extension parser reads this protobuf
layout; String values additionally honor the manifest-selected codec below.

The `dotkt_clr_projection=true` manifest property selects the DotKt declaration
scope extension. Package fragments record their declaring assembly and map
scoped qualified-name indexes to assembly names. The same Kotlin spelling from
two declaring assemblies has separate indexes; the names themselves do not
change. Signature projection records the scope from the selected CLR declaration
or from the producer's Kotlin metadata, including types nested in signatures.
The frontend preserves that selection when deserializing the reference. A lookup
of a source spelling is separate: an inaccessible dependency declaration must
not hide a visible one. Internal disambiguation IDs used inside FIR are never
part of a BIR name or a public Kotlin signature.

If a projected string table contains an unpaired UTF-16 surrogate, the manifest
declares `dotkt_string_table_codec=utf16le-base64-indexed`. For this codec, each
fragment reserves its final string-table row for a comma-separated list of
encoded row indexes (empty when that fragment needs none). Only those selected
rows carry raw little-endian UTF-16 code units as Base64. Existing source indexes,
identifier strings and ordinary values do not move or change; the final index
row is not a source string.

`kotc` restores these selected rows and removes the index row before constructing
the standard Kotlin `NameResolver` and declaration/annotation deserializers.
Every KLIB reader, including compile-time-constant loading, uses
`clrKlibNameResolver` rather than constructing a resolver directly from the wire
table. Strings are never classified by their spelling. Standard upstream KLIBs
without this codec remain ordinary inputs; stock readers alone cannot restore
the selected internal codec.

The module identity is derived from the CLR assembly identity and MVID. The manifest records that identity as the
ordinary `unique_name`; the protobuf header records the corresponding Kotlin special name (`module_name=<...>`), as
required by the standard Kotlin metadata loader.
Projection of the same input and projection catalog is deterministic; the E2E
test verifies byte-identical output.

### Dependencies

Generated manifests and headers do not contain assembly dependencies.
MSBuild already supplies the complete resolved KLIB set on the frontend
classpath, so duplicating that graph would create a second and potentially
inconsistent resolution authority.

A declaration may refer to a classifier from another generated KLIB. The
standard KLIB loader resolves that classifier from the complete classpath.

## Projection rules

### Declaration surface

`dll2klib` projects the following public or protected CLR surface:

- top-level and nested classes, interfaces, structs, enums, and delegates;
- constructors, instance methods, and static methods;
- properties, indexers, events, and fields;
- generic type and method parameters and their constraints;
- base classes and implemented interfaces;
- explicit interface implementations represented by `MethodImpl`;
- CLR operators and C# extension methods; and
- enum entries and literal constants.

Projection failure for a public top-level or nested type is fatal. A conversion
must not publish a partially projected KLIB.

### Names and packages

CLR namespaces become Kotlin packages. Nested CLR types become nested Kotlin
class declarations.

CLR permits classifiers such as `Task` and `Task<T>` to share a source name;
Kotlin metadata does not. The batch coordinator computes generic-arity name
collisions from the complete reference set and gives every conversion the same
stable naming catalog. A classifier is renamed only where the collision
requires it.

Different input assemblies that map to the same output KLIB filename are a
hard error.

### Types and nullability

Primitive, class, array, generic, by-reference, function, extension-function,
context-function, and suspend-function types are projected into Kotlin
metadata types.

C# nullable metadata is applied over the complete type tree:

- `NullableAttribute` and `NullableContextAttribute` determine declared
  reference-type nullability;
- `MaybeNull` and `NotNull` contribute return flow information; and
- an exact DotKt Kotlin type carrier takes precedence when present.

An oblivious CLR reference type is encoded as a standard flexible Kotlin type.
For example, `System.String` becomes `String..String?`:

- the lower bound is the non-null classifier;
- `flexible_upper_bound` contains the nullable form of the same type; and
- `flexible_type_capabilities_id` is `dotkt.clr.PlatformType`.

The Kotlin 2.4.21 FIR KLIB loader reconstructs this as a flexible type, giving
the frontend normal platform-type behavior and presenting it as `String!` to
frontend clients such as completion.

### Kotlin vocabulary from DotKt assemblies

DotKt-produced assemblies already contain Kotlin facts as ECMA-335 custom
attributes. `dll2klib` reads those attributes with
`System.Reflection.Metadata` and maps them to standard KLIB declarations,
types, and flags.

The projection includes:

- file facades and top-level declarations;
- member and top-level extension declarations;
- operator, infix, suspend, inline, and default-parameter flags;
- object, sealed, fun-interface, and value-class flags;
- value-class underlying-property name and type;
- exact Kotlin type and nullable-generic carriers;
- Kotlin collection identity;
- context parameters; and
- extension, context, and suspend function types.

Arbitrary applications of arbitrary CLR `CustomAttribute`s are not reproduced
as KLIB annotations. Annotation classes may themselves be projected, but
general attribute-application round-tripping is outside this interop contract.
Kotlin DSL scopes are source metadata, not ordinary CLR attributes: dll2klib
restores the direct DSL annotations (including their original arguments) on
importable classes and annotation classes. A non-public marker and its owners are
included only with their original Kotlin visibility, so lookup for receiver checking
does not make the marker accessible in source. The marker's retention remains in
the header for subsequent compilations. Kotlin then applies its normal
implicit receiver rules, including markers inherited from a superclass.

### Static members and companions

CLR static members are emitted directly in the containing class with the
standard Kotlin 2.4.0 `IS_STATIC_FUNCTION` or `IS_STATIC_PROPERTY` flag. They
have no dispatch receiver.

A conventional C# `[Extension]` MethodDef has two source meanings, but they are
not projected as two Kotlin extensions. Its declaring-class view remains an
ordinary static function whose leading receiver is a value parameter. A single
top-level extension view is emitted in the CLR namespace package, with that
leading parameter promoted to `receiver_type` and `ClrExternal` naming the
physical static owner. `dll2klib` does not create a second package named after
the static container: that would give the same CLR method both a class callable
and a package callable under one qualified name, duplicating completion and
overload surfaces. Thus Kotlin can use either `Extensions.method(value, ...)`
or the namespace-imported `value.method(...)`, while each form has one metadata
declaration.

A real Kotlin companion is a different shape: it is a nested
`Class.Kind.COMPANION_OBJECT`, is named by the containing class's
`companion_object_name`, and its members have a companion-instance dispatch
receiver. `dll2klib` does not synthesize a companion to represent CLR statics.

The embedded CLR compiler enables `CompanionBlocksAndExtensions` as a platform
capability so the standard KLIB loader accepts static class members. Every CLR
analysis host, including an IDE/LSP integration, must install the same target
language-version settings; enabling it only in a command-line wrapper would make
editor analysis disagree with compilation. When the
frontend produces a fake-override accessor for a static property, the BIR
emitter resolves it to the underlying declaration and uses the IR declaration
shape—not the number of call arguments—to preserve static ownership.

A Kotlin 2.4 source `companion { }` member is the same shape from the other
direction: it is emitted as a static member of its own CLR type, so it needs no
carrier and is read back by the ordinary static-member path above.

A Kotlin 2.4 companion extension — `companion fun C.foo()` or `companion val C.foo` — has no receiver
parameter at all: the frontend drops it. `bir2cir` emits the released C# 14 static extension-member graph: source-named
executable methods on a receiver-partitioned top-level container plus nested
signature, property, and receiver-marker declarations. Calls target the executable methods.
Field-backed `val`/`var` declarations become ordinary `get_`/`set_` implementation methods over private
storage on the source file facade; keeping all storage there preserves its single type-initializer order across
receiver-partitioned C# extension containers.
same-module Kotlin code is rewritten through those methods too, so the Property row has one executable meaning.
`dll2klib` restores the source name and standard Kotlin shape from that attributed
graph — the static-declaration flag plus a receiver type, which is exactly what
`isStatic && receiverParameter != null` means. No generated-name inference is
involved. For a generic associated classifier, the standard source-named executable method carries the receiver
block's CLR method parameters for C# inference and forwards to an unspeakable receiverless Kotlin core. A trusted
`KotlinMemberMetadata` core edge records only that wrapper-to-core relationship; the standard graph remains the sole
source of the receiver, source name, and declaration kind. `dll2klib` projects the core and erases the wrapper-only
receiver block so the Kotlin classifier remains bare. Suspend functions and context-parameter properties remain on
the residual companion-extension member facts during the staged migration.

An ordinary C# 14 static extension member is imported into that same standard
Kotlin shape from its released metadata graph. `dll2klib` starts from
`ExtensionAttribute` plus the `ExtensionMarkerAttribute` string edges, validates
the nested grouping/receiver-marker declarations, and pairs every signature-only
declaration with exactly one source-named executable method on the top-level
container. The executable method owns the projected signature and CLR binding;
the nested declaration only supplies the associated receiver and source member
shape. Group/marker spellings and throwing bodies are validation details after
the attributed graph is established, never discovery heuristics. Malformed or
ambiguous graphs fail rather than falling back to ordinary members.

### Properties and fields

CLR properties use normal Kotlin property/accessor metadata. DotKt custom
accessors are represented by the standard accessor `IS_NOT_DEFAULT` flag.

A plain CLR `FieldDef` must remain distinguishable from a property because the
eventual CIL operation is `ldfld`/`stfld`, not an accessor call. Standard KLIB
has no declaration kind for a raw CLR field, so its projected Kotlin property
carries the binary-retained `kotlin.clr.ClrField` annotation.

`kotc` translates that marker into the existing BIR field-access form.
`bir2cir` resolves the actual `FieldDef`, and `ilemit` emits the CIR operation
without reinterpreting the marker.

Literal fields use the standard Kotlin `IS_CONST`, `HAS_CONSTANT`, and
`compile_time_value` metadata where representable.

### Physical CLR owners

Kotlin metadata cannot express the physical CLR owner of every declaration,
most notably a top-level declaration stored in a DotKt file-facade class.
Declarations that require this identity carry:

```kotlin
@kotlin.clr.ClrExternal(
    owner = "<projected Kotlin owner>",
    physicalOwner = "<exact CLR TypeDef name>",
)
```

`owner` is the Kotlin-facing classifier identity, including any deterministic
arity-clash rename used by the projected KLIB. `physicalOwner`
retains the metadata nesting separator and every segment's own generic arity
(for example, ``Namespace.Outer`1+Leaf`1``). The latter is required because a
flattened Kotlin argument vector cannot distinguish that legal CLR declaration
from ``Namespace.Outer+Leaf`2``. Both arguments are required current-format
facts; older compiler artifacts are not inferred or accepted through a fallback.

The standard KLIB loader restores this as an ordinary IR annotation. `kotc`
consumes it while emitting BIR:

- class and instance-member references receive `ownerType`; and
- top-level, static, and inline references receive `owner`.

An additional native comparison view can select a different exact declaration from its visible source name.
For that compiler-produced view, optional `memberOwner` and `memberName` arguments identify the selected
constructed interface declaration. `memberOwner` uses canonical TypeNode JSON in the view's native declaring
class frame; it is not a serialized declaration ID or an overload-selection hint. `kotc` forwards this target
unchanged and carries the selected Kotlin declaration's constructed owner frame, including fake overrides on
Kotlin subclasses. At the BIR boundary `bir2cir` decodes the immutable typed owner once, substitutes that explicit
frame and emits an exact MemberRef-bearing call (ordinary virtual dispatch for reference receivers, constrained
dispatch for value receivers). `ilemit` does not rediscover the comparison contract.

An explicitly named static operator on a generic CLR type also carries a selected target.
Its Kotlin function takes the native method's type parameters first, followed by the
declaring type's parameters, so Kotlin can infer both from the operands without a
parameterized static qualifier. The target owner uses those trailing method variables.
`bir2cir` restores the closed owner and passes only genuine method arguments to the CLR call.

Conversion operators use the same selected static-owner frame and an exact
`methodKey` whose open signature includes the native return type. Their usual Kotlin
declarations add a trailing invariant `ClrConversionTarget<ReturnType>` parameter,
so normal frontend overload resolution selects a full constructed target.
`ClrExternal.conversionTarget` forwards this source-shape fact without asking
kotc to select a CLR conversion. bir2cir preserves both argument evaluations,
removes only the marker's physical parameter, and passes the selected native key
to the ordinary native binder at its existing clock. The resulting complete
MemberRef retains the operator name/kind and return-only identity. ilemit never
selects a conversion from a source or expected target type.

Distinct operators whose Kotlin parameter shapes collapse, or conflict with an
unrelated member of the same name, receive owner-scoped type-spelled names instead
of ambiguous convenience overloads. Non-colliding conversions are not duplicated.
The same exact names, with only the native source parameter, represent targets
which cannot instantiate the ordinary selector: pointer/byref/function-pointer
signatures, actual scoped byref-like return declarations, and native target
parameters admitting byref-like arguments. These are facts from the selected
native declaration, not projected-name guesses or new generic constraints.

The annotation is not propagated beyond BIR. `kotc` requires both facts to
recognize the current-format external declaration and transports
`physicalOwner` in the existing owner/type fields; `bir2cir` uses that exact
identity with the MSBuild-resolved reference assemblies while its semantic
indexes remain keyed in Kotlin vocabulary.

### Delegates

The compiler-owned stdlib's wide `KAction`/`KFunc` families retain their internal
function-family role: their `Invoke` signatures are exposed structurally as
`FunctionN`. Kotlin declaration metadata preserves the authored function types
when their physical value slots use erased carriers.

Every other CLR delegate, including `System.Action` and `System.Func`, is exposed
as a nominal Kotlin `fun interface` whose
single abstract `operator fun invoke` mirrors the delegate's `Invoke` method.
Signatures continue to name that interface rather than collapsing it to a
same-shaped function type. This preserves the delegate identity needed by CLR
overloads and virtual slots while retaining Kotlin SAM construction and call
syntax. Recursive delegate signatures remain finite because their edges name
the nominal interface instead of recursively expanding `Invoke` shapes.

Using a BCL delegate as a compiler-selected carrier for an ordinary Kotlin
function does not make imported CLR delegate declarations structural. For
example, an imported `Func<int, int>` slot is `System.Func2<Int, Int>`, not
`(Int) -> Int`. Lambdas and stored Kotlin functions cross this boundary through
SAM conversion; overrides name the nominal delegate type.

When overloads accept different delegate interfaces, an explicit SAM constructor
selects the intended overload, for example `Task.Run(Action { work() })`.
A delegate instance is not itself a Kotlin function value: use its bound
`::invoke` reference when adapting it to another delegate type, for example
`ThreadStart(action::invoke)`. The bound receiver is evaluated once.

The batch coordinator builds a compact delegate catalog from the complete
reference set. A conversion consults the defining assembly metadata only when a
referenced delegate requires it. Cross-assembly delegate definitions therefore
influence incremental staleness without becoming KLIB manifest dependencies.

High-arity delegate ABI beyond the upstream Kotlin function-arity limit is not
defined by this design. It is tracked separately in issue #220.

### Default arguments

The reference KLIB marks a parameter with standard
`DECLARES_DEFAULT_VALUE` metadata so Kotlin overload resolution permits its
omission. It does not copy the default expression into BIR.

After the frontend has selected a declaration, `bir2cir` reads the
authoritative default from the referenced DLL:

1. a DotKt `KotlinDefault` carrier, if present; otherwise
2. an ECMA-335 constant default.

This preserves Kotlin's call semantics while keeping declaration selection in
the frontend and CLR metadata binding in `bir2cir`. `ilemit` never invents or
trails omitted arguments.

### Synthesized Kotlin surface

Public CLR interface edges are kept independently of their short names. The
projection can omit a redundant non-generic compatibility face of the core
collection protocol when it also exposes the corresponding generic face.
Both faces must resolve to the actual core-library type definitions. CLR
interface slots and explicit implementations are still read from the full
metadata graph.

Some CLR protocols have direct Kotlin language equivalents and are projected
as additional metadata-only declarations:

- a conforming `GetEnumerator` pattern produces `operator fun iterator()`.
  Kotlin subclasses inherit this view from CLR classes implementing non-generic
  `System.Collections.IEnumerable`, including explicit implementations. The
  generic and non-generic interfaces retain their own enumeration slots.
  Relisting the non-generic interface does not widen a typed iterator inherited
  from a referenced CLR base. If a raw-only implementer exposes a public
  `GetEnumerator(): IEnumerator<T>` and separately implements the raw slot,
  iteration through the class uses the typed pattern; iteration through
  `System.Collections.IEnumerable` uses the raw slot;
- a conforming `GetAwaiter` pattern produces a suspend `await()` declaration;
  the declaration carries `kotlin.clr.ClrAwaitBridge(protocol)`, the exact
  scoped keys of the GetAwaiter, awaiter and (for the capture-control overload)
  `ConfigureAwait(bool)` members selected here, which `bir2cir` binds without
  searching; an ambiguous member publishes no declaration; and
- CLR exception classes rooted at `System.Exception` receive the logical
  Kotlin supertype `kotlin.Throwable`, allowing them in Kotlin `catch` clauses.

These are general signature-based rules. They do not depend on a particular
library or function implementation.

## CLI and process model

`dll2klib` accepts the complete resolved reference universe in batch mode:

```text
dll2klib --out <directory> [--jobs <N>] @<references.rsp>
```

A two-path standalone invocation is rejected because one DLL cannot resolve either the `Invoke` shape of delegates
or the trusted semantic identity of companion carriers defined in referenced assemblies.

Batch mode:

1. reads and normalizes the response-file inputs;
2. copies each input's metadata block once, closes its PE image, and computes the naming, delegate, inner, companion,
   public-type, forwarder, and direct-dependency facts from those shared immutable snapshots;
3. rejects output-name collisions;
4. compares the current and last successful per-input MVID/direct-TypeRef graphs; a forwarded TypeRef retains edges to
   both its routing facade and resolved definition, and definitions and users of any changed whole-universe arity key
   become additional invalidation roots;
5. selects only changed roots and their current or former reverse dependents;
6. converts those assemblies and their independent namespace fragments concurrently in process, bounded by `--jobs`; and
7. stages every KLIB and publishes the batch state only after every conversion succeeds.

Discovery temporarily retains one copied metadata block and the precomputed TypeRef facts for every input, but no PE
image or file handle. Those snapshots are disposed after the catalogs and dependency state have been materialized and
before stale assemblies are converted in parallel. Conversion therefore does not retain the complete resolved PE
universe in memory; public-type definitions needed by an actual stale conversion are reopened lazily and shared by
path.

`--jobs N` shares a worker budget across assemblies and their namespace fragments.
Larger assemblies start first. A conversion owns one worker and may borrow up to three
currently spare workers for its remaining packages, without waiting for a child token.
Single-package assemblies therefore retain assembly-level concurrency; the total remains
within the budget. Each package retains its own name table and signature decoder, and
output and failure ordering remain deterministic.
`--jobs 1` is serial; `--jobs 0` uses the number of stale inputs as its budget.
The normal MSBuild default is the processor count.

Each KLIB is first written beneath a unique batch staging directory. No final KLIB is replaced until every conversion
succeeds. Publication writes an incomplete marker before moving staged files; if publication is interrupted, the next
run treats the cache as cold and repairs every output before trusting the new graph state.

## Standard-library handling

The CLR reference and runtime forms of the DotKt standard library are stamped:

```text
AssemblyMetadata("DotKt.LibraryKind", "stdlib")
```

The authoritative frontend surface is the standard-library KLIB, so these CLR
assemblies must not also be projected as reference KLIBs.

When projecting an annotation class, dll2klib restores its Kotlin `@Target`
from the actual stdlib attribute constructor and enum literals. An explicit
empty target list remains empty; an absent attribute leaves Kotlin's defaults
in effect. CLR `AttributeUsage` is not a substitute for Kotlin target metadata.
An applied stdlib `@RequiresOptIn` likewise projects its message and declared
`Level` enum entry, so consumers can use the imported annotation as an opt-in marker.

- Direct CLI mode reports a warning and ignores a marked stdlib assembly.
- Batch/response-file mode silently removes marked stdlib assemblies because
  they are expected members of an MSBuild-resolved reference set.
- The shipping MSBuild target also filters the known
  `DotKt.Private.Stdlib` and `DotKt.Stdlib` filenames before invoking the tool.

## MSBuild integration

The shipping target sequence is:

```text
ResolveReferences
  -> DotKtResolveReferenceSets
  -> DotKtWriteReferenceKlibRsp
  -> DotKtGenerateReferenceKlibs
  -> KotlinCompile
```

`DotKtResolveReferenceSets` captures the complete compile, runtime, and
reference-KLIB input universes. `DotKtWriteReferenceKlibRsp` uses
`WriteOnlyWhenDifferent` so adding or removing a reference changes a stable
input file without causing timestamp churn on no-op builds.

`DotKtGenerateReferenceKlibs` is an MSBuild incremental target:

```xml
<Target Name="DotKtGenerateReferenceKlibs"
        DependsOnTargets="DotKtWriteReferenceKlibRsp"
        Inputs="@(_DotKtKlibReference);$(DotKtDll2Klib);$(DotKtReferenceKlibResponseFile)"
        Outputs="@(_DotKtKlibReference->'%(KlibPath)')">
  <Exec Command="dotnet &quot;$(DotKtDll2Klib)&quot;
                 --out &quot;$(DotKtReferenceKlibPath)&quot;
                 --jobs &quot;$(DotKtDll2KlibJobs)&quot;
                 @&quot;$(DotKtReferenceKlibResponseFile)&quot;" />
</Target>
```

The batch coordinator repeats the per-output staleness check, allowing a
partially incremental target invocation to regenerate only changed
assemblies.

`KotlinCompile` places the frontend stdlib KLIB and every projected reference
KLIB on the normal `kotc -classpath`. The classpath uses
`System.IO.Path.PathSeparator`, so it is `:` on Unix-like systems and `;` on
Windows.

## Incrementality

An output KLIB is stale when any of the following is true:

- it does not exist;
- its input DLL is newer;
- the `dll2klib` executable is newer;
- its input MVID or direct TypeRef dependencies changed;
- a current or former transitive dependency is a changed root or is newer; or
- a whole-universe arity collision changed for a name that the input defines or references.

The project-local projection state records each resolved path's MVID, arity definitions and uses, and direct TypeRef
edges. Both the current and last successful graphs participate in invalidation, so removing or retargeting an edge
still rebuilds its former consumers. A forwarded TypeRef has an edge to its routing facade and its resolved definition.
Unrelated changes do not invalidate the complete KLIB set.

KLIB manifests intentionally contain no dependency fingerprint. Incremental
ownership remains with the project-local coordinator and MSBuild rather than
being duplicated into frontend metadata.

## Failure policy

Dll2klib fails the build when:

- an input is not a valid managed metadata image;
- a public top-level or nested declaration cannot be projected;
- two assemblies map to the same output filename;
- an assembly conversion fails; or
- the output KLIB cannot be written atomically.

The tool must not catch a declaration-level error, print a warning, and
continue with an incomplete frontend universe. Selective omission would make
compile success depend on imports or source traversal order, which this design
exists to eliminate.

## Compatibility and current limits

The KLIB metadata wire format is a Kotlin compiler-internal format.
`dll2klib` is therefore pinned to the Kotlin 2.4.0 ABI/metadata schema and the
Kotlin 2.4.21 compiler version. Kotlin patch releases need not advance all
three manifest versions together, so the generated manifest must match the
frontend-produced KLIB exactly.
A compiler upgrade must validate:

- protobuf field and extension numbers;
- the manifest version fields against a freshly generated frontend KLIB; and
- newly generated KLIBs with the newly pinned frontend.

KLIBs generated by an earlier DotKt compiler are unsupported internal artifacts;
an upgrade neither validates nor preserves their compatibility.

Current deliberate limits are:

- unmanaged pointers project as the compiler-only `kotlin.clr.ClrPointer<T>` vocabulary;
  function pointers use `kotlin.clr.ClrFunctionPointer<C, F>`, with convention `C` and
  callable signature `F`. They never become `Any?`, `IntPtr`, or a delegate. The
  `kotlin.clr.signature` types retain custom modifiers, non-vector array ranks and
  explicit value positions (`Value<Unit>` is the Unit class, not void). kotc
  carries these Kotlin types; bir2cir alone selects the native signature;
- generic/vararg/instance function pointers, bounded arrays within native callable
  signatures, and modifier orders the supported persisted encoder cannot retain
  fail diagnostically rather than changing type identity;
- Kotlin function arities 17..22 use the stdlib's canonical
  `DotKt.Runtime.CompilerServices.KFunc`/`KAction`. The stdlib produces no projected KLIB, but remains in the
  resolved delegate catalog so references are restored from the actual TypeDef/`Invoke` shape and assembly identity.
  Kotlin function arities of 23 and above have no CLR delegate and are
  refused before this stage (dotkt-semantics §8e-bis);
- arbitrary CLR custom-attribute applications are not round-tripped; and
- explicit Kotlin companion-object reconstruction is not part of CLR static
  projection.

These limits must be addressed by general representation rules, not
library-specific exceptions.

## Verification

The permanent end-to-end regression is:

```bash
make dll2klib-e2e
```

This target also runs once through `make verify-integration`, including the CI
integration shard and the canonical `make verify` gate. It does not need a
separate invocation after a successful canonical gate.
The E2E gate validates its freshly emitted BIR/CIR and property-accessor identity
before reporting success; the earlier corpus-schema shard does not consume stale
E2E output from a previous run.

It verifies:

1. generation of CLR reference assemblies;
2. deterministic, byte-identical KLIB output;
3. the standard packed KLIB layout;
4. frontend resolution exclusively from reference KLIB metadata;
5. types, nested types, constructors, properties, fields, events, indexers,
   generics, nullability, delegates, extensions, operators, and by-reference
   calls;
6. binding through `bir2cir`;
7. CIL emission through `ilemit`; and
8. execution of the resulting CLR assembly.

The interop consumer suite covers nominal delegate SAM construction, invocation,
callable-reference conversion, events, and exact virtual-slot identity. The
round-trip and packaged-SDK suites are also authoritative because they exercise
the same MSBuild reference-set path used by production projects.
