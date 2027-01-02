# DLL-to-KLIB projection

`dll2klib` projects the selected CLR compile assemblies to metadata-only
KLIBs, one per projected DLL. Kotlin name and overload resolution sees their
whole declaration surface, independently of source imports. The same
`kotc` classpath also contains the separately built frontend stdlib KLIB.

## Pipeline

```text
MSBuild compile references -> dll2klib -> reference KLIBs --+
Kotlin source and frontend stdlib KLIB --------------------+-> kotc -> BIR
```

MSBuild owns reference selection and conflict resolution. The compiler uses the
selected compile images to make metadata decisions; runtime assets do not add
metadata availability. See [architecture](architecture.md) for the downstream
BIR, CIR and CIL pipeline.

### Ownership of meaning

| Component | Owns | Must not own |
| --- | --- | --- |
| `dll2klib` | Reading CLR declarations and linked Kotlin source metadata, and projecting their Kotlin-facing surface | call binding, CLR call shape, code generation |
| `kotc` | Kotlin parsing, type checking, overload resolution, and Kotlin IR-to-BIR projection | CLR member resolution or physical ABI decisions |
| `bir2cir` | binding BIR declarations to CLR metadata and choosing their concrete CLR representation | frontend declaration discovery |
| `ilemit` | one-to-one CIR-to-CIL emission | overload resolution, Kotlin semantic reconstruction, or standard-library ABI inference |

The reference KLIB is a frontend declaration surface. It is not a second CLR
binding database. CLR-specific facts are carried only when Kotlin metadata has
no equivalent and a later layer cannot recover the fact unambiguously.

## Inputs and outputs

The SDK uses MSBuild's `@(ReferencePathWithRefAssemblies)` after
`FindReferenceAssembliesForReferences`. KLIB projection and CLR binding must
agree on the selected compile PE: the reference image and its implementation
can encode a type through different forwarding assemblies. No tool
reconstructs reference selection by probing neighboring files.

For each projected input, the default output path is:

```text
<reference-directory>/<AssemblyName>.dll
    ->
    $(IntermediateOutputPath)klib/<AssemblyName>.klib
```

The output is project-local. A shared cache is deliberately not used because
the projection depends on the complete resolved reference universe as well as
the individual DLL.

An input is a managed PE with valid ECMA-335 metadata. Reference assemblies
preserve signatures, constraints, nullability, and Kotlin metadata even when
they omit implementations. Projection does not recover declarations from IL.
When validating a C# extension-member graph, it checks that the attributed
signature-only methods have the required throwing stub; the body is not how
those declarations are identified.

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
  The root package uses `default/linkdata/root_package`.
- KLIB extension fields 171 through 174 provide package and class discovery
  metadata.
- No IR implementation payload is emitted.
- No JSON resource is embedded or consumed by `kotc`.

[`KlibMetadata.proto`](../toolchain/dll2klib/KlibMetadata.proto) is a
wire-compatible subset of the pinned upstream schemas. The Kotlin extension
fields use the same wire numbers as ordinary fields in the C# schema.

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

The manifest's `unique_name` is derived from the selected assembly's name
and MVID. A synthesized module header uses the corresponding Kotlin special
name (`module_name=<...>`); projection of a linked Kotlin declaration graph
retains its FIR header. Projection is deterministic for the same input and
projection catalog.

### Dependencies

Generated manifests and headers do not contain assembly dependencies.
MSBuild already supplies the complete resolved KLIB set on the frontend
classpath, so duplicating that graph would create a second and potentially
inconsistent resolution authority.

A declaration may refer to a classifier from another generated KLIB. The
standard KLIB loader resolves that classifier from the complete classpath.

## Projection rules

### Declaration surface

`dll2klib` projects the public or protected CLR surface:

- top-level and nested classes, interfaces, structs, enums, and delegates;
- constructors, instance methods, and static methods;
- properties, indexers, events, and fields;
- generic type and method parameters and their constraints;
- base classes and implemented interfaces;
- CLR operators and C# extension methods; and
- enum entries and literal constants.

Explicit `MethodImpl` relationships can supply implementations of visible
interface slots without exposing the private body as a callable. Projection
failure for a public top-level or nested type is fatal.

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

### Short CLR attribute names

For a public, non-generic, top-level CLR annotation projected by
`dll2klib`, the same KLIB can contain a Kotlin `typealias` that removes one
terminal `Attribute` from the final projected name. For example, given a
projected `Sample.LabelAttribute`, either `import Sample.Label` or
`import Sample.LabelAttribute` works, and both annotation spellings use the
same type and constructor. The alias introduces no CLR type or constructor.
The ordinary Kotlin rules for imports, qualification, backticks around
keywords, and shadowing apply to both spellings.

Aliases stay in the declaration's package. Nested, non-public, generic, and
Kotlin-authored annotation declarations do not get generated aliases. An
empty short name, an all-underscore name, or a name that does not have
Kotlin identifier characters is omitted. All projected classifiers
(including authored type aliases) in the selected DLL batch reserve their
names before any generated alias is added. A short name is omitted if it is
reserved or if more than one declaration claims it. The alias is also omitted
if its **full** target name is not unique in the batch: stock K2 cannot use
DotKt's assembly authority to distinguish those declarations. The result
does not depend on CLR metadata order or the order of compile references.
The rule does not inspect a consumer's Kotlin source or independently
supplied KLIBs.

The alias is optional; a changed reference set can add or remove it. The
full declarations and their existing name-resolution rules are unchanged.
Cached KLIBs refresh the alias metadata when batch membership changes the
decision, even for assemblies that need no other reprojection.

### CLR annotation constructors

A CLR attribute keeps its actual constructors for ordinary Kotlin calls
and class literals. In annotation position K2 uses a primary constructor,
so `dll2klib` publishes a single callable annotation view when the
supported public instance constructors form one compatible prefix chain.
Shared fixed slots must have the same projected names, types,
omittability and physical parameter shapes. Actual optional values
belong to the selected CLR constructor, not the shared view. Each longer
signature must require at least one extra slot; variadic families do not
combine. The longest view exposes trailing omittable parameters without
inventing default values. For example, a parameterless and a string constructor
accept `@Path` and `@Path("")` respectively. Explicitly supplying an
empty string is different from omitting it. The CLR marshalling pseudo
attribute `MarshalAs` retains its enum constructor as the bare view.

A mixed family gets no bare annotation primary. Every supported
constructor on an overloaded attribute has an exact annotation-only
spelling, including constructors also addressable through a combined
view. The canonical spelling encodes the owning CLR declaration and its
full scoped signature (including assembly simple names to distinguish
homonyms), not row tokens, module IDs or assembly versions. Moving an
API to a different assembly can change its canonical spelling.
ASCII letters and digits are literal; other code units use
`_XXXX_` escaping. In case of a real namesake the projector inserts
underscores before the terminal `Attribute`, without changing the
real declaration. The same rule applies in a nested attribute's
enclosing classifier. Label-based spellings such as
`ExampleNameAttribute` and fallback type-based spellings such as
`DefaultValueInt32Attribute` are optional aliases. If a type spelling
is itself an ambiguous label, the next spelling is `ByType_` followed by
the type suffix (e.g. `StructLayoutByType_LayoutKind`); only unambiguous
names are offered. Generic views require the exact classifier with
its type arguments, not a zero-argument alias. Missing, identical
or conflicting labels cannot choose an overload. Newly ambiguous
shorthands disappear instead of redirecting to a different constructor.
Ordinary package attribute abbreviations apply to the generated
top-level spellings as well. Parameter renames can change label-based
imports and named calls; canonical spellings do not depend on them.

Writable CLR members remain separate, named-only operands on every
view. Kotlin class literals still feed CLR `System.Type` operands in
annotation applications. Selecting another view does not make a
non-repeatable CLR attribute repeatable at the same Kotlin use-site;
`AttributeUsage.AllowMultiple` permits repeated applications across views.
K2 resolves the projected declarations using
the standard KLIB reader. DotKt checks the supplied fixed slots
against the constructor plan in the selected KLIB declaration before
filling any actual constructor defaults, then passes that exact
constructor identity through BIR. Standard tooling without this
checker can accept a hole such as specifying only the last of two
optional view parameters. The views do not define CLR types or new
CLR metadata carriers. Exported Kotlin type aliases retain the scoped
view classifier rather than rebinding to the underlying TypeDef.
Applications of different views of the same non-repeatable CLR attribute
at one use site count as repetitions.

### Types and nullability

Primitive, class, array, generic, by-reference, function, extension-function,
context-function, and suspend-function types are projected into Kotlin
metadata types.

C# nullable metadata is applied over the complete type tree:

- `NullableAttribute` and `NullableContextAttribute` determine declared
  reference-type nullability;
- `MaybeNull` and `NotNull` contribute return flow information; and
- for a linked Kotlin declaration, the FIR source type is authoritative; CLR
  attributes still describe the native view where it differs.

An oblivious CLR reference type is encoded as a standard flexible Kotlin type.
For example, `System.String` becomes `String..String?`:

- the lower bound is the non-null classifier;
- `flexible_upper_bound` contains the nullable form of the same type; and
- `flexible_type_capabilities_id` is `dotkt.clr.PlatformType`.

The CLR FIR KLIB loader reconstructs this as a flexible type, giving
the frontend normal platform-type behavior and presenting it as `String!` to
frontend clients such as completion.

### Kotlin vocabulary from DotKt assemblies

The projector recognizes an ordinary DotKt producer by
`AssemblyMetadata("DotKt.Compiler", "metadata-v1")`. Its private embedded
`DotKt.KotlinMetadata` resource stores the source declaration graph. The FIR
KLIB header and fragments retain
Kotlin names, visibility, modifiers, extensions and context parameters,
source types (including collection and value-class identity), and other
language facts. Direct links identify the selected TypeDef, MethodDef or
FieldDef; for example, the linked MethodDef supplies a top-level declaration's
physical file facade. Projection translates the selected rows into scoped
KLIB bindings, rather than matching CLR names or reconstructing source types.

ECMA-335 supplies physical signatures, constraints and native relationships
such as event and accessor associations. ABI records such as `KotlinDotKtAbi`
describe residual facts (for example, a generated entry's role or a slot
whose physical representation differs from the linked source type). They
are not another copy of the Kotlin API. A declaration explicitly linked
as a native surface is projected from the selected CLR definition.
See [the metadata contract](design-kotlin-metadata-attributes.md) and
[`FirDeclarations.cs`](../toolchain/dll2klib/FirDeclarations.cs).

DotKt's graph retains authored annotations with binary or runtime retention,
even when there is no corresponding CLR row. See
[Kotlin annotation import](dotkt-semantics.md#5-annotation-annotation-admits-kotlin-implementations-and-native-clr-attributes).
For native CLR projection, annotation classes can be projected, but arbitrary
CLR `CustomAttribute` applications are not imported as KLIB annotations.
Kotlin DSL annotations and their original arguments remain in the source
metadata. A non-public marker and its owners retain their Kotlin visibility:
the frontend can use the marker to check implicit receivers without making it
accessible in source. Kotlin also applies markers inherited from a superclass.

### Static members and companions

CLR static members are emitted directly in the containing class with the
standard Kotlin `IS_STATIC_FUNCTION` or `IS_STATIC_PROPERTY` flag. They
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

C# 15 extension indexers publish namespace-level Kotlin `operator fun get`
and `operator fun set` extensions for their visible accessors. The grouping
type's default indexed Property row and its accessor associations tie the
declaration to the same receiver-marker graph. At import, the projector pairs
each accessor with the static implementation by its CLR name and signature, including the prepended
receiver and any extension-block type parameters. The Kotlin callable carries
that implementation's physical owner, name and method key; it never calls the
grouping accessor. This works on reference assemblies without accessor bodies
and does not assign operator meaning to ordinary `get_Item` methods.

A real Kotlin companion is a different shape: it is a nested
`Class.Kind.COMPANION_OBJECT`, is named by the containing class's
`companion_object_name`, and its members have a companion-instance dispatch
receiver. `dll2klib` does not synthesize a companion to represent CLR statics.

The embedded CLR compiler enables `CompanionBlocks` and `CompanionExtensions` as a platform
capability so the standard KLIB loader accepts static class members. Every CLR
analysis host, including an IDE/LSP integration, must install the same target
language-version settings; enabling it only in a command-line wrapper would make
editor analysis disagree with compilation. When the
frontend produces a fake-override accessor for a static property, the BIR
emitter resolves it to the underlying declaration and uses the IR declaration
shape—not the number of call arguments—to preserve static ownership.

A Kotlin `companion { }` member is emitted as a static member of its own
CLR type; its linked declaration preserves its Kotlin surface. A companion
extension (`companion fun C.foo()` or `companion val C.foo`) associates a
classifier without a receiver value parameter. `bir2cir` emits the C# static
extension-member graph, with callable methods on the top-level container and
nested signature and receiver-marker declarations. A generic wrapper
publishes the receiver block's type parameters and calls the receiverless
Kotlin core. Field-backed properties use accessor methods over storage on the
source file facade, preserving a single initializer order across extension
containers. For Kotlin import, the FIR declaration and its selected row links
own the source identity. The C# graph is not a second source of that identity.

An ordinary C# static extension member is imported into that same Kotlin
shape from its metadata graph. `dll2klib` starts from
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

The compiler-owned stdlib's wide `KAction`/`KFunc` families retain their
internal function-family role: `Invoke` is exposed structurally as
`FunctionN`. Projection resolves the actual delegate definition and its
assembly identity from the reference universe, even though the stdlib DLLs
produce no reference KLIB. FIR metadata preserves authored Kotlin function
types whose physical slots use erased carriers.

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

See [function-value carriers by arity](dotkt-semantics.md#8e-bis-ordinary-kotlin-function-values-use-identity-preserving-carriers).

### Default arguments

The reference KLIB marks a parameter with standard
`DECLARES_DEFAULT_VALUE` metadata so Kotlin overload resolution permits its
omission. It does not copy the default expression into BIR.

After the frontend has selected a declaration, `bir2cir` reads the
authoritative default for each omitted parameter of the selected MethodDef:

1. the expression in the parameter's indexed `KotlinBody` payload, if present;
2. otherwise, its representable CLR metadata default.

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

The two-path form does not perform standalone projection: a single DLL does
not establish the reference universe needed to resolve forwarded types, name
collisions, delegate signatures or companion associations. A marked stdlib
input is ignored with a warning and a successful exit; see below.

The [batch coordinator](../toolchain/dll2klib/Program.cs) builds shared
catalogs from immutable snapshots of the selected metadata and linked
declaration resources. It closes the input PEs during discovery and releases
the snapshots before converting stale inputs. Referenced definitions needed
by conversion are opened lazily and shared by path.

`--jobs N` sets one in-process worker budget for stale assemblies and their
independent namespace fragments. An assembly can borrow up to three spare
package workers without waiting. Output and failure ordering are deterministic.
`--jobs 1` is serial;
`--jobs 0` uses the stale-reference count. The default is the processor count.

All conversions stage their KLIBs before any final output is replaced.
Publication records an incomplete marker before replacing files and commits
the dependency state last. A rerun after interrupted publication treats the
cache as cold.

## Standard-library handling

The CLR reference and runtime forms of the DotKt standard library are stamped:

```text
AssemblyMetadata("DotKt.LibraryKind", "stdlib")
```

The source-built frontend KLIB is authoritative for Kotlin declarations.
The SDK excludes the known stdlib filenames from projection outputs but
passes any selected stdlib DLLs as catalog inputs in the response file.
Batch mode excludes marked stdlib assemblies from KLIB production without
removing them from metadata resolution: their exact TypeDefs still matter,
for example when decoding a referenced delegate. The private and runtime DLLs
are not interchangeable; see [the stdlib artifacts](architecture.md#standard-library-artifacts).

When projecting an annotation class, dll2klib restores its Kotlin `@Target`
from the actual stdlib attribute constructor and enum literals. An explicit
empty target list remains empty; an absent attribute leaves Kotlin's defaults
in effect. CLR `AttributeUsage` is not a substitute for Kotlin target metadata.
An applied stdlib `@RequiresOptIn` likewise projects its message and declared
`Level` enum entry, so consumers can use the imported annotation as an opt-in marker.
CLR projection also imports a `@RestrictsSuspension` application when its
attribute resolves to the actual stdlib definition.

## MSBuild integration

The [shared SDK targets](../packaging/DotKt.Toolchain/buildShared/DotKt.Toolchain.targets)
write the complete selected catalog into the response file before MSBuild
narrows the incremental projection target to stale outputs. The response
file changes when the reference set changes, not on a no-op build. Tool and
shared IR assembly changes are also inputs; a generator-path receipt detects
switches to another tool even if its timestamp is older.

`DotKtResolveFrontendClasspath` returns the stdlib frontend KLIB followed
by the projected references in resolution order, with absolute paths and
inner-target metadata. The compiler uses the same ordered entries, joined
with the platform's path separator (`:` on Unix, `;` on Windows). The SDK
can spell a path relative to the project directory when that avoids a
delimiter. See [the editor classpath contract](user/editor-integration.md).

## Incrementality

An output KLIB is stale when any of the following is true:

- it does not exist;
- its input DLL is newer;
- the projection tool or its shared IR assembly is newer;
- its input MVID or direct dependency set changed;
- a current or former transitive dependency is a changed root, or a current
  dependency is newer; or
- a whole-universe arity collision changed for a name that the input defines or references.

The project-local projection state records each resolved path's MVID, arity
definitions and uses, and direct dependencies from TypeRefs, trusted source
interface views and selected await providers. A forwarded TypeRef records
both the routing facade and the resolved definition. Comparing the current and
last successful graphs lets removal or retargeting invalidate former
consumers, without rebuilding unrelated projections.

The state also records the finalized top-level classifier names and eligible
attribute alias targets of each projected KLIB. An input retained only for
resolution, such as the marked stdlib, does not reserve names in this
inventory. When the selected alias set changes, the coordinator replaces the
alias package parts even if the base projection remains current.

KLIB manifests intentionally contain no dependency fingerprint. Incremental
ownership remains with the project-local coordinator and MSBuild rather than
being duplicated into frontend metadata.

## Failure policy

`dll2klib` fails the build when:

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
`dll2klib` therefore follows the ABI and metadata schema of the pinned
frontend. The manifest's ABI, metadata and compiler versions are separate
fields. See the [frontend update procedure](kotlin-frontend-bump-playbook.md)
for validating them, the protobuf wire format, and a fresh KLIB round trip.

The generated KLIB is a build intermediate. Regenerate it with the consuming
SDK from the original DLL, not from the producer's source or KLIB cache.
The DLL's **embedded** Kotlin metadata is part of its
[published profile](design-binary-compatibility.md#2-freeze-the-publication-format-not-the-compiler).
A frontend update must still import both the current and previous stable
profiles as Kotlin, even if the frontend now requires a different KLIB
dialect. For retired profiles, the [Kotlin import window](design-binary-compatibility.md#kotlin-import-window)
requires a warning and ordinary CLR projection without reading Kotlin payloads.

Native signature projection has the following boundaries:

- unmanaged pointers project as the compiler-only `kotlin.clr.ClrPointer<T>` vocabulary;
  function pointers use `kotlin.clr.ClrFunctionPointer<C, F>`, with convention `C` and
  callable signature `F`. They never become `Any?`, `IntPtr`, or a delegate. The
  `kotlin.clr.signature` types retain custom modifiers, non-vector array ranks and
  explicit value positions (`Value<Unit>` is the Unit class, not void).
  `kotc` carries these Kotlin types; `bir2cir` alone selects the native signature;
- generic/vararg/instance function pointers, bounded arrays within native callable
  signatures, and modifier orders the supported persisted encoder cannot retain
  fail diagnostically rather than changing type identity.

## Verification

Use `make dll2klib-e2e` for the focused reference DLL → KLIB → compiler →
execution check. It exercises deterministic packed KLIB output, exact binding
and the freshly emitted BIR/CIR. The roundtrip and packaged-SDK suites also
exercise the MSBuild reference path. See the [workflow](agent-workflow.md)
for the canonical gate.
