# DotKt binary compatibility: the 0.10.0 decision

[Design tracker and substitution examples: #3088](https://github.com/tmyt/dotkt/issues/3088)

**Proposed release contract. Not a claim about 0.9.x or an implementation report.**
The first baseline is the **stable** 0.10.0 distribution. The last coordinated
rebuild is the transition to it. An SDK upgrade after that must not, by itself,
force a rebuild of the user's dependency graph.

**Decision: retain the pipeline, do not freeze the 0.9.45 wire image.** A
working 0.9.44 → 0.9.45 upgrade is useful evidence for that particular graph.
It does not test replacing one dependency, or changing a private implementation
without recompiling a caller. Four boundaries must change before the promise:

1. An image-local identity lasts until that image is replaced. Publish an
   exact relocatable reference across that boundary, not a foreign row ID.
2. A callable contract outlives the current body. Determine it before lowering
   an implementation, including the meaning and order of its hidden operands.
3. A library outlives the SDK that wrote it. Specify what is published, keep
   old readers at the import boundary, and distribute a replaceable runtime.
4. A CLR API is for ordinary callers **and implementers**, not just for another
   DotKt compiler. A stable but unusable signature is a freeze veto. A .NET
   caller must not choose a carrier, manufacture evidence, implement a compiler
   protocol or manipulate a state machine.

## The promise

Consider a shipped Kotlin or CLR program C, a Kotlin library B and its dependency
A. The arrows below mean "uses". In each case keep a supported target, the
same applicable build options and a coherent dependency graph. A replacement
preserves the library's identity and published contract. It need not preserve
its file, MVID, row order, private implementation or build machine.

| Operation | What stays frozen | What must work |
|---|---|---|
| Run old code | C and B, already compiled | Substitute a compatible newer runtime stdlib, or a compatible new A, **without recompiling** C or B. Link, load, dispatch, call and interpret shared values correctly. |
| Import old code | B's original distributed DLL, or its own reference + implementation pair | A newer SDK projects it as Kotlin, binds the intended declarations, can subclass it, use defaults and inline code, and run against its implementation. No old SDK, producer cache or source. |
| Rebuild a producer | Old Kotlin and C# clients, derived types and interface implementers | Recompile the same supported library with a newer SDK. With the same public inputs and assembly identity, old clients must still work. Private implementation and compatible additive edits must not invalidate existing contracts. |
| Mix generations | Old B built against A1; only A2 available | New C uses old B against compatible A2, even when B embeds references into A1, or C consumes a reference image different from B's input. Old C must also run against the replacement graph. |
| Move up a target family | Old lower-target managed library | A supported higher-target app can consume it when the SDK/NuGet selects that asset. No recompilation of the library or change of Kotlin meaning merely because a different stdlib asset won. |

This is **backward**, not forward. A new reader supports all stable profiles
since the baseline, not just the previous release. A new library can require a
new runtime. A future SDK release number, including 1.0, does not reset the
baseline. A new profile adds a reader, not an excuse to remove an old one.
A genuinely incompatible product line would need an explicit new identity,
migration and release decision. No automatic escape on minor/major bumps.
Previews exercise the last stable baseline; preview outputs are not baselines.

The contract covers supported managed binaries and their use as inputs to a
fresh supported publish (including trimming/AOT where supported). It is not an
in-place patching promise for a linked, trimmed, single-file or native executable,
or for an ongoing debug session. It does not restore source removed by an author,
make arbitrary package versions compatible, or guarantee that recompiling *client
source* after an overload addition or a Kotlin language change makes the same
choice. A correct existing binary must not silently call a different slot.
Old inlined instructions, embedded constants and caller-materialized defaults can
retain old results. A call to a live method runs the replacement implementation
with the original arguments. Distinguish linkage, Kotlin source compatibility and
behavioral changes in release notes.

**Ownership.** DotKt owns stability under compiler changes, its stdlib contracts,
and readable output. A library author owns their own API evolution, assembly
identity, dependency and target support. Provide the same compatibility check for
them. A change that would reassign an existing slot is not a compatible addition:
preserve the entry, supply an explicitly selected bridge, or reject the candidate
as an incompatible replacement. Do not let a baseline comparison silently bless it.
Private implementation details are excluded only if they cannot be observed by
a separately compiled supported client. Friend-only internals require coordinated
builds unless published, referenced by supported exported code, or explicitly
part of an opted-in friend contract. Undefined programs remain out of scope.

## What is public, and what is not

The boundary is **what crosses independent compilations**, not the word
`public`, a directory, or the file extension. Start with exported Kotlin
declarations, visible CLR contracts (including protected slots and explicit
implementations), stdlib runtime entry points used by emitted code, and
`@PublishedApi`. Follow signature, constraint, layout, dispatch, reflection
protocol and *published executable* dependencies to a fixed point. Include
everything the other compilation must encode, provide, interpret or override.
Do not traverse every call in a normal private method body.

| Boundary | Stable | Free to evolve together |
|---|---|---|
| CLR | Assembly/type identity, reachable physical rows and their calling, storage, dispatch and layout contracts | Row numbers, IL bytes, purely private methods, anonymous implementation classes not referenced externally |
| Kotlin import | Linked FIR semantics, interpretation of ABI deltas and the executable publication contract | Projected KLIB cache, compilation IDs, private backend representation, temporary link fixups |
| Runtime protocols | Value/boxing and equality rules, dispatch interfaces, runtime registration records, helper semantics and retention | Body algorithms, local temporaries, cache strategy |
| SDK | Published library dependency policy; selected runtime's surface | Exact toolset, private stdlib/KLIB/link pair, transient BIR/CIR, workers, task protocols, PDB/EnC session data |

A compiler service API, plugin API, IDE contract and MSBuild public properties
need their own change policy. They do not become user DLL ABI by being packaged
with the SDK. Conversely, a build-transitive plugin requirement can prevent
restoring or compiling against an otherwise valid DLL and is a distribution
concern. A freeze must narrow the current internal-ABI policy in AGENTS.md,
README and the owning specs together. It does **not** authorize inference from
0.9-era artifacts or defensive handling of fabricated compiler graphs.

## Precedents and division of work

- [Kotlin compatibility](https://kotlinlang.org/docs/api-guidelines-backward-compatibility.html)
  distinguishes source, binary and behavioral compatibility. Follow the split
  between cross-module and local symbols in [IdSignature](https://github.com/JetBrains/kotlin/blob/v2.5.0/compiler/ir/ir.tree/src/org/jetbrains/kotlin/ir/util/IdSignature.kt).
  The identity of an exported entry cannot depend on a function-local counter.
  Do not serialize a renderer or assume upstream internal IDs are permanent.
- Roslyn binds the destination assembly set before translating references:
  [RetargetingModuleSymbol.SetReferences](https://github.com/dotnet/roslyn/blob/main/src/Compilers/CSharp/Portable/Symbols/Retargeting/RetargetingModuleSymbol.cs#L188-L246)
  and [RetargetingSymbolTranslator](https://github.com/dotnet/roslyn/blob/main/src/Compilers/CSharp/Portable/Symbols/Retargeting/RetargetingSymbolTranslator.cs#L964-L1043).
  Adopt that lifetime and separation. Do not copy candidate matching into
  lowering: two Kotlin declarations can erase to the same apparent CLR shape.
  Bind a previously encoded exact reference, never re-run source selection.
- Use [.NET package validation](https://learn.microsoft.com/en-us/dotnet/fundamentals/apicompat/package-validation/overview)
  for managed surface and family checks. It cannot see the meaning of two
  adjacent `Int32` arguments, inline selections or Kotlin type projections.

`kotc` supplies semantic declarations, binders, roles and selected symbols.
`bir2cir` plans the public physical contract once, maps uses, publishes any
required additional facts and validates the final physical surface against the
plan. `ilemit` encodes that plan and patches designated row locations; it makes
no ABI choice. `dll2klib` projects the selected image. Shared readers bind the
same records for both projection and lowering. MSBuild chooses the target
graph; the compiler host's installed runtime does not choose a target ABI.

## 1. Select in one build, link across builds

Keep the FIR-to-CLR links **inside the image**. Do not restore a global
KotlinDeclarationIdentity attribute, an ID on every parameter, or a second
Kotlin declaration for a CLR projection. The current [operand writer](../toolchain/bir-common/DeclarationIdentityMetadata.cs)
can persist foreign MVIDs; a row belongs to an image, not a library version.
Use this closed reference vocabulary at publication:

| Reference | Written by the producer | Bound by the consumer |
|---|---|---|
| Local declaration in a published body | Body-local binder or label ordinal within its scope | Fresh splice identity, including captures and return targets |
| Same image | Typed local token fixup and explicit projection role when needed | That image's row; each reference and implementation image patches its own sites |
| External physical definition | A scoped TypeRef/MemberRef contract to the **selected defining** type/member, in the publishing image, with role only where required | Exact CLI reference in the selected assembly universe, then the linked Kotlin declaration/role if needed |
| Semantic selection without a usable CLI definition | Explicit module scope, kind and stable export key on the exceptional link | Exact published link only; no fabricating a CLR row |
| Private stdlib selection | Portable stdlib contract key, never the private DLL's physical row | Consumer's private KLIB and reference image, then that build's `.links` to the matching runtime row or defined compile-only operation |

For an external reference, reuse a suitable existing metadata reference or have
`bir2cir` request a typed reference and `ilemit` fix up its token, even when only
a published body needs it. Do not let the linker require an implementation-only
assembly just to materialize an unrelated declaration. The address is the open
definition in its actual declaring scope; carry use-site substitutions,
constructed owner and method arguments separately. A closed MemberRef must
never collapse two open overloads after substitution. Keep fields and methods
distinct. A property/event operation uses its exact accessor and MethodSemantics;
an identity not expressible by these rows uses the explicit semantic link.
A global alias or package name is not an assembly scope.

Build the source-reference → selected-assembly relation once per target snapshot
using the actual resolved references and explicit forwarding edges. Respect CLR
assembly identity (including culture/public key and version resolution), nested
scope, type forwards and separate target families. Reject distinct unresolved
owners; do not take the first DLL with a matching simple name. An ECMA address
is the full specified binary key (kind, scoped declaring type, metadata name,
calling convention, arity, exact return, parameters, modifiers, binder positions
and recursively scoped types). Index exact definitions, then perform **one
unique lookup**. This is resolution of an explicit linker operand, not inferring
the target from a Kotlin name, argument types or similar signatures. No walking
bases to find a substitute. Cache the result as MVID + row in that snapshot
only. Missing keys identify the referring image, declaration, dependency and
role. Never fall back to the old token at the same number.

For generated names, stdlib and irreducible semantic-only keys specify a versioned
canonical grammar, independent of the current [BIR-derived ID](../toolchain/kotc/src/main/kotlin/kotc/backend/BirEmitter.kt).
Use a scoped declaration path and kind, binder counts and positions, receiver
kinds, ordered semantic argument and result types (including nullability,
projections, function kind, context and byref roles), and any actual overload
discriminator. Distinguish owner `!i` and method `!!i`. A synthetic key derives
from its owning exported key + defined role + semantic slot, never traversal
order. Encode tagged length-delimited components, ordinal strings and explicit
numeric tags, not enum ordinals, JSON, source paths, parameter spellings or
SDK versions. A hash is an encoding, not a collision policy: detect conflicting
definitions before release. Freeze bytes with independent golden vectors.
Keep bounds, source parameter names, variance and other compatibility facts
in the contract comparison even where not discriminators. No serialized
per-declaration hash where a local token or explicit CLI reference suffices.

Apply this rule to **all** persisted operands: bodies and lifts, default and
constructor payloads, inherited lineage, native member/field/event keys, type
scopes, modifiers and callable reference protocols. Audit generated string
fields as well as `DefinitionOperands.WriteSelected`. A saved type must not
lose the scope when projected through Kotlin ClassId. An input issue is not
fixed by making the final emitter search harder.

## 2. Freeze the publication format, not the compiler

1. Keep the existing trusted origin check separate from version selection.
   The value `DotKt.Compiler=metadata-v1` is also consumed by
   [runtime reflection](../libraries/stdlib/clr/DotKt/Runtime/CompilerServices/EnumRuntime.kt);
   treat it as the immutable provenance literal. Add a single assembly-level
   ABI descriptor (use standard AssemblyMetadata, not a per-symbol carrier).
   Proposed `DotKt.Abi=1` selects a complete, specified profile. V1 fixes the
   common runtime protocol, metadata envelope and row/operand schemas, Kotlin
   metadata dialect and published executable dialect. Record the actual
   upstream metadata version once if not already in the selected header.
   Package version, target and compiler build number are not reader selectors.
   Both ordinary images advertise the same profile. Runtime-only and private
   stdlib modes retain their different documented payload sets.
2. Read provenance and profile **before** either reader decodes any payload.
   Unmarked assemblies follow ordinary CLR import. Marked unsupported profiles
   must not silently lose Kotlin semantics via CLR projection. A missing profile
   on a pre-baseline artifact creates no support obligation or fallback.
   For supported releases use one shared profile reader, map once to the
   current internal model, then discard the wire representation. Keep the
   writer on the oldest lossless profile. A new required meaning needs a new
   profile plus a retained reader and fixtures for prior stable profiles.
   Old SDKs need not read future profiles.
3. The [private resource](design-kotlin-metadata-attributes.md) keeps FIR's
   declaration graph and its explicit links. ECMA rows remain authoritative
   for CLR facts. `KotlinDotKtAbi` stores only irreducible lowering decisions.
   Specify field tags, absence semantics, enum codes, slot order, compression
   framing and link roles. Preserve runtime attributes as typed CLR contracts.
   Do not copy FIR types or reconstruct links by reverse lowering. Decode the
   producer's KLIB dialect before emitting a current frontend KLIB; relabeling
   producer bytes with the current Kotlin version is not conversion.
4. Separate `KotlinBody` from the generated internal graph codec. Seed V1
   from the reachable publication subset; generate an explicit closed wire
   schema and adapters, not a second full compiler or an archived old SDK.
   Specify the exact admission phase, operand order and evaluation, captures,
   generic binders, control targets, non-local returns, reified operations,
   default arguments, transitive lifts and call targets. Exclude caches,
   process handles, PDB positions, transient allocator IDs and backend scratch
   state. Recognize that constructor adapters and defaults also use this
   carrier. Encode once from the selected publication snapshot **before**
   destructive per-file lowering. Decode to a fresh graph entering
   [materialization](bir2cir-phase-contracts.md) exactly once. Do not infer
   a body from IL or replace a required splice by a call. A change to internal
   `bir-cir.schema.json` must neither edit V1 nor change published semantics.
5. Keep exact `.links` MVID checks. Keys for aliases/intrinsics and callable
   equality must survive rebuilding and reordering the stdlib. Keep compile-only
   selections in the private index even where the runtime has no row.
   Never use a producer's private KLIB, link file or SDK cache as the solution.

## 3. Make the published shape independent of the implementation

Use a single **per-compilation** publication plan in `bir2cir`, not a new
serialized master table. For each selected root and role, carry its owner,
exposure, slot(s), name allocation, ABI parameter roles, physical types and
constraints, adapters and retention obligations. Reuse the existing declaration,
frame and allocation machinery. Solve obligations from declarations, published
super edges and imported contracts first. Seal them before demand-driven
specialization. Validate the final rows against that plan, including metadata
and body references. Reference and implementation generation share the plan,
not row numbers.

### One declaration, two consumers

The .NET projection and the Kotlin cross-module entry are roles of **one
selected declaration**. They are both binary contracts when reachable. An
implementation detail of the latter is not an argument of the former. Use
one row when they coincide. Otherwise:

1. Before erasure, capture the declared receiver, visibility, binders, value
   and result types, nullability, constraints and chosen inherited slots.
   Do not expose a promoted `@PublishedApi internal` member as source API.
2. In `bir2cir`, project the .NET surface recursively, including types reached
   through properties, delegates, events, bases, arrays and tasks. Preserve
   fixed imported CLR slots. Allocate the public name (including `@ClrName`)
   and the C# overload key first: no overload by return type, nullable
   annotation, generic constraints or modopts alone. Give a distinct compiler
   entry a separate generated identity, not an extra competing overload.
3. Emit adapters against selected definitions and explicit substitutions.
   Neither look up a method by name nor reconstruct meaning by undoing a
   mangling rule. Give reference and implementation images the same contracts.
   One FIR declaration links to its Kotlin entry; the CLR surface must not
   become another Kotlin overload. Retain explicit role links only where
   needed. Keep `ilemit` mechanical.
4. Compiler-only cross-image rows may require CLR public access. Keep them
   out of ordinary member lookup and completion; hiding a required argument
   in IntelliSense is **not** an adapter. A private helper used solely by a
   wrapper needs no public row. Neither C# source nor its emitted references
   should need compiler-only definitions to express the operation.

Roslyn's [explicit implementation forwarder](https://github.com/dotnet/roslyn/blob/main/src/Compilers/CSharp/Portable/Symbols/Synthesized/SynthesizedExplicitImplementationForwardingMethod.cs)
pairs a contract with a selected implementation. Its [state-machine rewriter](https://github.com/dotnet/roslyn/blob/main/src/Compilers/CSharp/Portable/Lowering/StateMachineRewriter/StateMachineRewriter.cs)
keeps the callable entry distinct from execution machinery. DotKt additionally
needs the Kotlin entry when CLR arguments cannot convey Kotlin semantics.

#### Projection inventory and acceptance criteria

Audit both producer images and external source uses. Include any declaration
reachable from a supported signature, not just top-level functions. The middle
column describes obligations, **not** the current wire image.

| Contract | Ordinary CLR use | Compiler-only detail |
|---|---|---|
| Owner and constructor | `new InvariantBox<string>(s)`, typed value and typed return of the same instance; enclosing binders once | Storage, nullable, non-null and element companions, projected constructors, existential views |
| Method | Inference and `echo<string>(s)` with source constraints, named arguments and true CLR byrefs | Evidence, erased operands, separate proofs and storage parameters |
| Defaults and metadata | CLR constants where representable, otherwise the full argument list or an unambiguous forwarding overload | Selected evaluators, masks, inline bodies, metadata carriers |
| Virtual, abstract, interface | A derived or implementing C# type supplies one typed slot. Calls from either language reach it; `base` calls the selected base body | MethodImpl rows, exact/projected bridges, continuation and dispatch helpers |
| Ordinary function value | Typed delegate; e.g. `(String?) -> Unit` is `Action<string?>`; a nullable callback is itself nullable | Boxed Func/KFunc or nominal function object, erasure, Unit object, invoke bridges |
| Suspend function value | `suspend () -> Int` is `Func<Task<int>>`, not an already running task; named suspend entries retain their established Task contract | Cold invoke, continuation, sentinel, state machine and captured frame |
| Properties, fields, events | Consistent accessor signatures, one event and a working subscribe/unsubscribe pair | Backing fields, event handles, adapter and registration machinery |
| Reified operation | Caller supplies only the public type arguments and ordinary arguments | Complete per-binder evidence, including the descriptor needed by a future body |

**Ordinary construction is not a star projection.** A closed, writable
`Box<string>` must not require knowledge of a second storage parameter. Use
one nominal CLR type at that boundary. A second unrelated TypeDef or a
derived convenience type is not sufficient: an instance returned from Kotlin
must still satisfy the public type, and reads, writes, locks and identity
must see that instance. Put alternate storage behind the public type or an
explicit existential view where the declared type really is projected.
Do not promise a writable `Box<object>` in place of `Box<*>`. A read-only
capability interface or an explicit capture operation is appropriate for a
genuine existential. No copy-in/copy-out for byrefs or mutable aliases.

For example, a final `class Box<T>(val value: T)` has one ordinary type
parameter and one object identity. Lower the private value storage and the
Kotlin construction input together, **before** frame demand. They must accept
every value that the Kotlin slot can hold. Use the selected field and accessor
links, not the property spelling or an inspection of the initializer. The
public CLR `.ctor(T)` and the Kotlin construction entry must run one common
initializer exactly once. When they require different parameter shapes,
keep the Kotlin path distinct even after substituting `T = object`. A
factory alone does not implement constructor references or delegation.
Keep exact field, address, layout and override obligations explicit.

An erased Kotlin constructor must not create a usable C# overload taking
arbitrary objects. In particular, `new Box<string>(someObject)` must be a
compile-time error when the only source parameter is `T`. Do not rely on
`EditorBrowsable`, parameter names or overload preference at `T = object`.
A required custom modifier can exclude a compiler entry without a new
value parameter. Such a modifier is part of the binary signature: preserve
it on the selected MethodDef and **every** MemberRef, including the
generic owner's sibling constructor call, across DLLs and in the reference
assembly. Resolving an unmodified signature then casting is not equivalent.
Test that the CLR client selects the typed constructor and runs the same
initializer once, including when both closed parameters reflect as object.

The surface includes signatures **using** that class. For example, with
`fun make(s: String) = Box(s)` and `fun pass(b: Box<String>) = b`, a C#
client must be able to assign `make("text")` directly to `Box<string>`,
pass it back to `pass`, and observe reference equality with the result.
The compiler's existential carrier is not a faithful .NET return type here.
Keep the Kotlin ABI if it also supports erased cast values; the adapter
performs the checked conversion only at the typed publication boundary.
If a nominal construction does not exist for the requested CLR view,
do not silently replace the object by a copy.

The CLR PropertyDef selects a typed getter; the Kotlin declaration and its
existential view can select a different getter on the **same** object. Test
the distinction with an erased-bound array retained as `Array<E>` inside
a non-reified function. At `E = String` the actual allocation can still be
`object[]`. Construction and reading through `Box<*>` must preserve that
array by identity. Only a consumer that really requires `string[]` performs
the corresponding publication check. A generated wrapper returning a copy
or a cast on entry into the Kotlin constructor breaks this case.

**Ordinary methods on a generic owner.** The typed CLR entry keeps class
and method binders distinct. In `Box<T>.second<U>(T, U): U` the receiver
already binds `!0`; only `!!0` is supplied by the method call. The source
binder origins prove that both still have those meanings in the emitted
frame. Do not merge them by ordinal. Test with different CLR types for
the two binders, inferred arguments and a separately compiled C# caller.
The Kotlin declaration may also implement an existential interface slot.
That generated relationship must continue pointing at the Kotlin body;
it neither makes a final Kotlin method overridable nor authorizes a cast
when a Kotlin caller reads an erased array through the interface.

**One override obligation.** Start at the selected base/interface, not the
implementing method's current body. For a faithfully projected virtual slot
the typed CLR slot is the external customization point. An adapter for
Kotlin must have a concrete implementation (including an interface default
where appropriate) reaching that slot, never a second abstract obligation.
An exact base call must target the selected base implementation without
re-entering the adapter. Never let an inherited specialized body bypass a CLR
override. Where split proofs are needed even for pure Kotlin dispatch, prove
this property for mixed-language grandchildren before declaring the shape
supported. A wrapper for callers alone does not solve inheritance.

For example, the customization point for `fun <T> echo(value: T): T`
is `T echo<T>(T value)`. Distinguish three operations on that one source
declaration. They may share an entry only when their obligations coincide:

* A CLR call or override uses the typed virtual slot. A C# implementer owes
  exactly that slot, including when the source declaration is abstract.
* A Kotlin virtual call retains its argument and storage proofs until the
  effective implementation is selected. If that implementation is Kotlin,
  pass both proofs and the original value. If it is a CLR override, publish
  the value to its typed parameter there, not on entry to Kotlin dispatch.
  A CLR class inheriting a Kotlin body is **not** itself a publication.
* An exact base call selects the given body, not another virtual dispatch
  on the same receiver. The CLR base entry supplies CLR proofs; an exact
  Kotlin super call preserves the incoming Kotlin proofs.

These are explicit declaration edges, including across reference images.
Neither the receiver's assembly nor spelling or signature comparisons
identify the override. Test an interface, an abstract base, an open Kotlin
body, an inheriting C# class and a C# override that calls base. Require one
execution per selected body and unchanged identity. In particular, pass
a physical `object[]` through an erased `T` instantiated as `Array<String>`.
The Kotlin path must not cast it to `string[]`; an actual `string[]` CLR
parameter must not receive it. Do not retry dispatch after a failed cast or
an exception from user code.

Preserve the physical relationships, not a recipe for their names. A
published Kotlin virtual declaration links to its typed CLR slot and, when
a separate exact body is required, to that body. Carry each explicit
implementation edge onto the corresponding slot. Even identical CLR names
and signatures on two interfaces do not make those declarations the same.
If producing a typed entry displaces an implicit implementation, bind the
selected slot explicitly; this also applies to existential interfaces.

An implementation belongs to its selected slot family, even if the owner
substitution makes a bound disappear. For example, `<R : T>` closed over
`T = Any` does not become a new, unrelated generic customization point.
If the family requires independent material proofs, choose its public
contract at the family boundary; projecting just one override cannot
satisfy that obligation. This also applies when the ancestor is imported.
The declaring module must make the same choice as the consuming module:
a class bound plus an interface facet can require a split proof frame even
when no enclosing type parameter occurs. Its material implementation and
its exact call entry form **one** family, not two independent abstract
slots. Keeping the existing proof ABI intact is necessary but not enough
to freeze it: require a C# implementation that supplies only source
arguments whenever the constraint is expressible on the CLR.

Kotlin abstractness is a property of the selected declaration. A concrete
Kotlin forwarder to an abstract CLR method does not discharge a Kotlin
abstract obligation. Recover that obligation when importing an intermediate
abstract class even if FIR omits the inherited declaration. Use the same
modality facts for admission and for the declaration actually published.

A covariant implementation may have a generated forwarding MethodDef
between the selected declaration and its source body. Carry the typed
edge on that implementation as well, whether it fills a class or interface
slot. A subclass may reimplement an interface without overriding the
corresponding class member. Dispatch through these two declarations must
then reach different bodies. A type merging two inherited abstract
declarations must not acquire an extra abstract Kotlin-only method.

A public caller and an override need different proofs. A restricted
nonvirtual entry may require `IComparable<T>` from its CLR caller. A virtual
entry invoked from an unconstrained Kotlin MethodDef cannot: it must admit
**every** legal Kotlin invocation, not just arguments observed in one client.
Do not strengthen the Kotlin contract, silently skip the override, or emit an
invalid generic call. A one-way projection does not establish a usable
two-way override contract and cannot satisfy the freeze gate for that family.

Check the **substituted type argument**, not the union of constraints in
the physical frame. For example, `Make<A>() where A : Base, ILeft, IRight`
can accept a closed subclass that implements both interfaces. For a
Kotlin call with a star-projected subclass, a frame containing `Base` and
a separate existential interface extending `ILeft` and `IRight` does not
provide such an A. Neither row satisfies all three constraints. This call
has no value from which to obtain a type, and even where a value exists
its runtime subtype need not be the caller's selected type argument.
Never substitute the value's dynamic type. A single ordinary bound on an
otherwise scalar method does not have this problem. For a split family
either carry one statically valid witness on **every** path, or design a
separate public contract expressing just the operations the implementation
can actually perform. Requiring C# authors to supply a storage or facet
argument is not that contract.

**Delegates.** Project a concrete non-null Unit result to void; generic or
nullable Unit is a result. Preserve outer delegate and nested nullability.
Adapt at the boundary, retaining the Kotlin object through Kotlin paths,
not by changing the canonical function-value ABI. Preserve delegate removal,
exception behavior and a single evaluation. A suspend delegate starts a fresh
cold operation per invocation via the existing Task bridge; reverse adapters
await the selected CLR operation. Never expose a continuation, invent a
cancellation token or swallow synchronous completion.

For example, `(suspend (String?) -> String?)?` is
`Func<string?, Task<string?>>?`. The outer callback and the result may
be null; the intervening task never is. A non-null Unit result maps to
`Task`, not `Task<Unit>`. These are contracts on the selected **physical**
slots: a Kotlin nominal classifier alone does not establish that an
ordinary CLR delegate can carry its values. In particular, a nullable
value type must stay nullable in the adapter's Invoke signature, and
a specialized array requires a representation conversion, not a cast.
Never re-lower selected CLR delegate arguments using a different set of
local value types. Retain the selected executable signature for the entire
projection. The spelling of a nested type in a metadata record is not
its identity in the lowering graph.

The call boundary determines which conversion can happen. A declaration
`fun get(): suspend () -> Int` has a direct callback result. A declaration
`suspend fun get(): suspend () -> Int` completes once to *produce* the
callback. Its outer task is not an operation to invoke. Projecting both
layers would require a `Task<Func<Task<int>>>` result and a conversion
of the completed value, including propagation of failure and cancellation.
Until that conversion exists, preserve the outer task and document the
nested slot as unprojected. Do not present the direct-slot projection
as support for the nested case.

Representability is checked before constructing adapters. In particular,
a CLR byref-like value cannot become a captured field, even if a Kotlin
program merely passes the original function value through. Do not let
a convenience entry invalidate a valid Kotlin program. For each generated
await, the selected GetResult signature determines whether a value is
returned. `Unit?` has two observable values; a void return has none.

**C# reified convention.** Supply no evidence argument at the public
entry. Its adapter must supply the full capabilities of the corresponding
Kotlin entry even for a constant body. Construct the CLR view from the
actual type arguments, not a sample value. CLR primitives with a unique
Kotlin mapping use it. Reference arguments are unmarked (non-null), including
nested positions; C# nullable reference annotations cannot distinguish two
instantiations. A real `Nullable<V>` has classifier V and admits null.
This does not mean that `Nullable<V>` can replace a boxed nullable argument
inside an invariant construction. Use exact foreign constructions for
runtime membership, and declared parameters in order for their reflected
arguments. Do not infer collection mutability, declaration-site projections,
function syntax or hidden DotKt parameter roles. Preserve linked classifiers
and only the arguments with an explicit correspondence. A full Kotlin
descriptor passed by Kotlin must never take this path. Native CLR classifiers
must compare and hash alike across both entry points, even when the consuming
Kotlin module imported the same CLR type under a different spelling. Derive
their display from the selected declaration. Never use that display as an
identifier or coalesce source classifiers that share a CLR storage type.

Use the strongest truthful CLR bound. For example, `T : Any` means C#
`notnull` (nullable analysis, not `class`), and the CLR-enum projection of
`E : Enum<E>` admits `struct, Enum`; class-based rich enums still have their
Kotlin path. A bound erased to a union such as `Number` is not the set of
all CLR objects. Where the selected classifier supplies a complete test on
the actual type argument, enforce that test at the CLR entry before invoking
user code. A runtime rejection must be documented. A component test for an
open definition alone does not prove type arguments of a constructed bound.

A constraint is a reason to use a different projection, **not** to ask C#
to choose an invisible type argument. For each family first prove that the
conversion holds for all legal substitutions, including value types and null,
without rebinding by name, dynamic code generation or lossy writes. Where
the source semantics genuinely have no CLR counterpart, document the exact
lost capability and provide a typed restricted view where possible. Missing
implementation is not such a limitation.

### Defaults and helper inputs

The current [evaluator](../toolchain/bir2cir/Metadata/DefaultEvaluatorPublishing.cs)
collects first reads. That order is not a callable interface. Give every
eligible externally callable non-inline default an evaluator slot on its
**declaring** callable, keyed by owner, callable and logical parameter index.
Emit it even when a new expression can be folded or the parameter is unused;
an optimized current call must not make an old callable disappear. For V1
choose the evaluator for ordinary exported defaults. Kotlin annotation
constants, direct CLR optional constants and inline substitutions keep their
own language rules. Never turn a required inline lambda into a heap callback.

An instance receiver is `this` once; encode any enclosing constructor receiver,
context and extension slots in the canonical declaration order, then preceding
value parameters in logical order, then required hidden evidence in plan order.
Do not pass an uninitialized constructor receiver. Keep dispatch/static mode,
inner frame, byref modes and inherited default owner explicit. Bind evaluator
reads by **position**, not first occurrence. Where a slot cannot be legally
passed, its convention must be specified or excluded by existing language rules;
do not invent boxing. Keep the caller's single-evaluation plan (explicit
arguments in source order, then defaults in declaration order). Earlier defaults
are evaluated values. Parameter addition, removal or reordering is an API change;
a new optional parameter alone cannot preserve an old CLR entry. Keep explicit
prior entries, including their default slots, for compatible evolution.

### Generics, representations and dispatch

- Freeze a **public frame** computed from binder kinds and bounds, enclosing
  prefix, exposed parameter/result/storage types, public base/interface
  applications, selected inherited contracts and their transitive requirements.
  Solve cycles to a fixed point on declaration edges, not calls made by bodies.
  Use the same rule for static, nonvirtual, virtual, constructor and owner frames.
  Freeze the physical order and meaning of nullable, storage, element and
  non-null companions as well as count. Unaffected generic declarations stay
  thin. An imported entry's actual published frame wins.
- [Body demand](../toolchain/bir2cir/Lowering/Generics/NullableRepresentationDemand.Typed.cs)
  currently expands even a TypeDef via private code. Reuse fixed-slot
  implementation lowering for additional *derivable* local representations.
  Isolate private storage behind a private representation when legal. Never
  extend a public frame from a call graph or a private field, deduce an exact
  type from a sample value, or replace an invariant address with an object.
- A lexical receiver and all occurrences of its binder are one unit when
  moving a body. Move the receiver, caller-provided representations and
  constraints together. In particular a constructor expecting `Queue<!!0>`
  cannot accept `Queue<!0>` just because both slots were closed with the
  same argument at run time. Use the same lifted binder at both ends, not
  a cast. Keep referenced declarations in their own frames.
- Choose the physical slot of a private field **before** computing public
  frame demand. The same selected FieldDef links initializer, property
  implementation and accesses. A field stored as `System.Array` need not
  add a nullable owner argument just to store the array. Its allocation
  and element operations still require the correct component. An opaque
  slot for a native invariant construction may hold the actual closed
  instance, never a differently constructed substitute. Preserve the
  constructor's original store, ordering, and init-only rules. Do not use
  this policy for address-taken storage or externally observable layout.
  An exposed accessor still contributes its own signature.
- An inline declaration has **two consumers**. Ordinary calls and callable
  references use the stable MethodDef contract. A selected inline expansion
  consumes its executable payload, with the parameter bindings, original
  lambda operations and representation frame of that body. Allow the latter
  frame to change together with its payload. Select it by the same declaration
  link, not by comparing signatures. A call to a private specialization is
  not a substitute for the inline body: it prevents non-local returns and
  embeds an implementation detail in the client. Test a cross-DLL inline
  lambda with a non-local return and inspect the resulting dependencies.
  Then run the old client after changing only the producer's inline body.
- A new private implementation cannot rediscover the non-null classifier
  of an erased nullable argument. In particular, constructing an array of
  `T & Any` at Kotlin `T = Int?` requires the same component as
  `arrayOf(42)`; both arms of an object-or-ordinary choice may already
  be `object`. Carry the selected qualified argument into the expansion
  before erasure. For separately callable reified operations prove that
  the declaration-time evidence actually supports the same operation.
  A descriptor usable in a predicate is not by itself a CLR type argument.
- Evidence that a callee cannot derive must cross the boundary **before it
  first needs it**. For public semantic reified parameters reserve the complete
  evidence capability per reified binder in source order at the Kotlin entry,
  not just the subset read by today's body. Preserve the information in the
  [current witness tuple](design-kotlin-metadata-attributes.md#inline-bodies-semantic-reified-and-the-nullable-witness-abi)
  (flags, classifier, optional predicate, reflected type), including the
  ability to recover the full supported type from the fourth slot even when
  the original body never used `typeOf`. Reserving an empty slot alone would
  not achieve this. Pass it through generated entries and lifts.
  For an ABI-exposed owner whose declared projection/bounds require independent
  storage or constraint witnesses, reserve the declaration-derived companion
  set at construction; do not require an erased operand to recreate it later.
  Fixed CLR overrides cannot grow hidden parameters. Preserve the exact CLR
  slot and adapt once behind it. A type descriptor is not a CLR generic
  argument or a writable address.
- **Freeze veto:** demonstrate a thin `Box<T>` changing only a private field
  or body to use nested `T?`, arrays and dependent bounds, including a
  statically closed call with no value from which to recover T. Exercise star
  and value instantiations and AOT-relevant paths. Where the existing fixed-slot
  lowering cannot express this, require a concrete counterexample and revise
  the *declaration rule for that family before V1*. Do not ship a heuristic,
  a runtime reflection escape, blanket seven companions on every T, or an
  unsupported new Kotlin case. A body change to a type with exposed physical
  layout is a different case: preserve the layout itself.
- Freeze [entry-specific constraints](design-projected-generic-constraints.md),
  `!i` vs `!!i`, carrier and factory relations, exact and projected bridge
  pairs, callable owner applications and override points. Use the same
  constructed declaration for slot, arguments, physical bounds and MethodImpl.
  Old derived assemblies and implementers get no new abstract obligations.
  This includes generated existential interfaces. A public carrier must
  not acquire an abstract getter just because a private property was added,
  or rename a slot because an unrelated method moved before it. Carry
  private access needed inside the producer on a private path; where
  separately compiled Kotlin code needs a bridge (including published
  inline bodies), give it a stable identity on the selected declaration.
  Compare carrier rows as well as the ordinary TypeDef when perturbing a
  private sibling. Do not expose new carrier obligations to C# implementers.
  Preserve virtual/final/newslot, base calls, DIM targets and interface maps.
  A forwarding stub is valid only if it preserves the old dispatch point,
  accessibility, storage, exception and evaluation behavior.

Treat visibility of the *selected operation* separately from the need for an
erased receiver. A generated getter for a published field may be physically
private. Conversely, a private getter called only on the exact lexical
receiver is not an exported operation. Do not classify either by its CLR name,
its physical visibility alone, or the presence of its own synthetic bridge.

| Selected use | Required path |
|---|---|
| Exact nominal receiver, including a proven alias of `this` | Keep the selected field, accessor or method. No extra carrier obligation. |
| Producer-only access through `other: Peer<*>` | Use the selected operation on the actual instance. Reuse an explicit MethodImpl on a producer-only interface only when **every** possible receiver is proven to have it. Do not extend the public carrier with that interface. |
| Consumer-visible inline/default dependency | Preserve the producer link or publish a stable accessible relay **before** freezing the payload. A scan of remaining implementation bodies is insufficient. |

Record demand by selected declaration and operation (get, set, address,
invocation or bound reference). Never cast `other` to the caller's `Peer<T>`;
the two type arguments can differ. Require an independent receiver proof for
interface defaults, native implementations and alternate generated owners.
Keep old external implementations in the replacement tests. Do not freeze
this boundary while such a receiver can reach an unimplemented slot.

### Allocation and runtime protocols

Reserve authored CLR names, base/interface requirements and explicit
`@ClrName` / supported JVM-name projections before generated members. The public
surface wins over private additions. Return types alone cannot disambiguate
C# calls. Reserve an existing virtual customization point before admitting
an optional nonvirtual view. Never settle ties by declaration order.
Use stable per-declaration role naming for
generated entries; no module ordinals, paths, mutable implementation hashes or
BIR JSON. Give intrinsic lossy signatures a deterministic discriminator derived
from the semantic distinction at first publication rather than waiting for a
collision. In particular, the [collision-group allocator](../toolchain/bir2cir/Binding/Identity/DeclarationSignatureIdentity/DeclarationSignatureIdentity.Plan.Source.cs)
must not retrofit modifiers to an old family. Inherit exact existing modifiers
on overrides. For indistinguishable or constrained CLR slots, require explicit
distinct linkage or retain an explicit forwarding entry; a stable library check
must reject displacement. Do not globally mangle ordinary lossless methods.
Treat physical facade/namespace moves (including moving a declaration to a
different file facade) as changes requiring preserved old owners/forwarders.
File order, absolute paths and unrelated private siblings cannot be inputs.

Eliminate references from consumer IL to numbered capture cells and access
relays. Make self-contained splice-local helpers consumer-owned; when lexical
access, identity or storage requires a producer entry, publish a stable
declaration/role contract. A helper allowed to escape into already emitted
consumers remains callable even after the current inline body stops using it.
Use an explicitly retained producer shim or fail the library compatibility
check. Do not freeze every private lift to achieve this.

Review these *families*, not an allowlist of individual Kotlin class names:

| Family | Preserve and test across generations |
|---|---|
| Managed surface | CLI kind, visibility, bases, variance, constraints, constructors, field type/storage, value layout, literals, ref/out/read-only modes, calling conventions, modreq/modopt and marker types, marshaling, accessors, events, property and interface associations |
| Kotlin values | Nullable boxing and null sentinel meanings, Unit/Nothing, value-class box/unbox and array representations, enum kind/ordinal/box holder, array aliasing and export checks, string/CharSequence and collection views |
| Calls | Function kind and arity, callable equality and hash agreement within a process, receiver identity, delegate/SAM adapters and unsubscribe, default evaluators, extension and operator entries |
| Coroutines | Cold entry, continuation position after evidence, immediate result vs suspension sentinel, result/failure protocol, base resume/creation slots, public Task bridge; not private spill layout |
| Runtime support | Witness tuple and flag meanings, compiler-invoked stdlib helpers, classifier and companion registrations, enum reflection, generated attribute constructors and retention. Preserve trimming roots when published code depends on them. |

No requirement that two builds have identical MVIDs or that hash values be
constant across processes. Do require agreement between two generations
operating on the same instance. The runtime's use of a generated name or
positional record is itself a dependency until replaced by an explicit link.

## 4. Version the right things

| Version | V1 rule |
|---|---|
| Runtime assembly | Fix DotKt.Stdlib's AssemblyVersion at `0.10.0.0` for the compatible line, across assets. Preserve name, culture and signing identity. Give the stdlib its own property in [version generation](../scripts/build-stdlib-version.py), not a global change to all tools or user DLL versions. FileVersion, informational version and NuGet version continue to advance. |
| Compiler distribution | One exact SDK, MPP/base pair, private build-only Toolchain, private stdlib, frontend KLIB and matching reference/runtime links per inner build. Preserve the selected reference assembly universe, not host-runtime guesses. |
| Runtime dependency in a packed ordinary library | Minimum stable runtime used to build it, e.g. `DotKt.Stdlib >= 0.10.0` (bare NuGet version), **not** `[0.10.0]`. No private SDK packages. A consumer SDK supplies its coherent version at least that new. A C# host without DotKt resolves one compatible runtime by normal NuGet rules. |
| Import format | ABI profile, not package number. Read all stable profiles, maintain their meanings. |
| Kotlin compiler plugins | Separate build inputs matched to their actual compiler/plugin protocol. A build-only dependency is private. Where consumer-side code generation is necessary, choose a compatible plugin for the *consuming* frontend; an old library must not force the old toolchain. |

Use the [.NET assembly version guidance](https://learn.microsoft.com/en-us/dotnet/standard/library-guidance/versioning)
for stable identity; it does not solve a NuGet downgrade or a missing helper.
At restore use an exact private Toolchain. For Stdlib separate build selection
from published dependency constraints: keep the normal minimum, check the actual
resolved build asset against the selected SDK tuple before use. Compare
evaluated MPP and base SDK versions too. Keep explicit no-stdlib mode separate.
Reject a mixed tuple with actionable version/target information, not a late
missing row. Run checks per target even for multi-target projects and direct
references, including compile and runtime winners that differ. No synthesis of
link files at install time. A raw DLL reference has no NuGet floor: require the
caller to supply the compatible graph, and diagnose unsatisfied explicit
references; do not promise a new SDK can run on an arbitrarily old runtime.

Check the **compile** closure as well as the runtime graph. An external operand
needed only to splice an exported body still requires a consumer-visible
compile asset. Check the packed graph per target, including asset exclusions
and private dependencies. Expose the dependency, or publish a producer-owned
bridge when the operation may stay in the producer. Do not leak dependencies
used solely by ordinary private implementation bodies. Test this by restoring
only the middle package B, never helping C out with a manual reference to A.

### Evolution rules

| Proposed change after V1 | Required action |
|---|---|
| New optimization, local IR node or cached value | No wire change. Convert at publication or keep local. Test unchanged old readers' inputs with the new compiler. |
| New helper or opt-in entry | Keep all old slots and protocols. Raise the producer package's runtime floor where needed; add a frozen client for the new entry. |
| New meaning for an existing flag, witness or calling convention | Never reinterpret old callers. Retain the old protocol; add an explicitly distinct entry or a lossless adapter. A reader version alone cannot fix executing old IL. |
| New KLIB or executable encoding | Add an explicit profile only if necessary. Keep a reader for every shipped stable profile. Test preserved bytes before updating the frontend. |
| Changed closed generic type, public struct layout or virtual slot | No metadata-only repair. Preserve the original binary type and slot or offer a new surface beside it. Reject an incompatible replacement. |
| Removing an old target | Independent target-support decision. Check the minimum surviving asset against compatible consumers from the retired family. |

Coordinate the transition with DotKtX. Remove exact published stdlib pins and
their exact-version checks; inspect actual packed nuspecs, including transitive
projects. Audit exact sibling dependencies separately: keep lockstep where the
package set genuinely requires it, not to encode the SDK version. Verify old
Compose and Serialization inputs with consumer-side plugins, and Coroutines
with a build-private AtomicFU compiler. Do not force a plugin release for a
runtime-only change. Roll the stable SDK first, then rebuild the libraries once
in dependency order. Never substitute a private image for the runtime.

## 5. Decisions for the existing milestone

### [#518](https://github.com/tmyt/dotkt/issues/518) — high arity

Keep the [0–22 delegate families](design-function-value-representation.md).
For ordinary arity ≥23 with boxable inputs and result choose **one** public, non-generic
`DotKt.Runtime.CompilerServices.IFunctionN` in the stdlib, with
`int Arity { get; }` and `object? Invoke(object?[] arguments)`.
Follow Kotlin's [FunctionN](https://github.com/JetBrains/kotlin/blob/v2.5.0/libraries/stdlib/jvm/runtime/kotlin/jvm/functions/FunctionN.kt)
rather than defining one delegate per arity or a shared naked array delegate
that loses arity. Kotlin notional function type information comes from FIR.
Context and extension receivers count in the existing semantic vector, not the
bound dispatch instance or continuation. Use an exact-length zero-based array,
evaluate once left to right, box at the boundary, return Kotlin Unit for
non-null Unit, and reject incorrect arity before user code. No Span/byref
boxing or array pooling with externally observable reuse. Nominal CLR delegates
stay nominal. Preserve exact typed paths where they exist, including typed
CLR callback signatures. A byref-like argument or result cannot use this
array protocol. Do not advertise new support for such wide Kotlin function
types until an exact typed ABI exists. Reject an unrepresentable conversion
before emission; never erase a managed reference into the vector. This is
not a new category of undefined behavior. No promise of allocation-free C#
invocation.

Generated ordinary lambdas and references implement this contract; retain
the existing equality and identity semantics. An object with multiple applicable
wide call slots needs a projection **per selected arity/slot** retaining its
underlying Kotlin identity, not arbitrary interface selection. Test `is`,
casts, callable equality, variance, erased overloads and `Any` round trips.
The variadic protocol is a compiler contract. A .NET caller needs a typed
delegate, including a generated delegate beyond the platform delegate arity;
if a signature cannot be adapted faithfully it has no such projection.
The existing [view factory](../libraries/stdlib/clr/DotKt/Runtime/CompilerServices/NominalFunction.kt)
returns a delegate. Do not add a required slot to narrow-only implementers.
Give nominal wide sources a separate optional view factory returning
`IFunctionN` for the selected wide arity. Use a cached view per source and
selection, not a fresh adapter per invocation. Pass the semantic arity at
conversion sites, including generic storage; the physical interface type
alone no longer determines it. Integrate wide values and their arrays with
[root tests](../libraries/stdlib/clr/DotKt/Runtime/CompilerServices/FunctionRootRuntime.kt),
reflection records and equality. Test a nominal object with two wide arities
and one narrow arity. A delegate-only fast path is insufficient.

For suspend arity ≥23 standardize the **existing** N protocol in
[ContinuationImpl](../libraries/stdlib/clr/kotlin/coroutines/clr/internal/ContinuationImpl.kt)
and [cold lowering](../toolchain/bir2cir/Lowering/Coroutines/SuspendColdLowering/SuspendColdLowering.Calls.Source.cs).
Keep the suspend value's object storage, explicit arity and state-machine
contract. Use `startSuspendUninterceptedOrReturnN(value, args, completion)`
and `create(args, completion)` with a separate continuation and the synchronous
result/suspension sentinel. No second Task ABI or continuation in the array.
A common **argument convention**, not a conflation of ordinary and suspend
invocation. Check actual arity validation and restricted and ordinary cold
implementations. Prove 22/23 and a larger case (e.g. 40) across assemblies,
including a real suspension. Include runtime type tests, callable references
and reflective shape, not just calls.

### [#1851](https://github.com/tmyt/dotkt/issues/1851) — native view

No new published carrier is justified by the tested case. Capture the
producer's exact binder **in the caller**, before opaque projection. Outline
the lexical region into a generic helper; pass only the inputs through capture
dispatch. Construct and use the ref struct inside the closed region, check a
replacement against that same binder before the write and preserve the address.
Do this for materialized inline bodies too; do not depend on a second
whole-module scan. No boxing or widening of the view, copy-back proxy or new
escape guarantee. An independent `View<*>` has no such evidence.
This is a design decision, not a claim that automatic outlining ships.

### [#3085](https://github.com/tmyt/dotkt/issues/3085) — member indexers

Use the selected operator fact. Keep existing Kotlin get/set methods, override
slots and explicit names. Reuse existing selected CLR indexer slots; otherwise
add a compatible indexed Property/MethodSemantics and one consistent
DefaultMember name. Where a separate accessor is necessary, emit a thin
forwarder dispatching through the selected original slot. Never create a second
independent Kotlin override point. Pair by receiver, index types, modifiers
and value/result contract, not spelling. Allow getter-only. Do not let a
projection steal names or change an old accessor when a setter appears.
Test old callers, derived overrides and actual C# bracket use.

### [#3086](https://github.com/tmyt/dotkt/issues/3086) and [#3087](https://github.com/tmyt/dotkt/issues/3087) — attributes

Import-only. Publish full names and eligible aliases in the shared KLIB.
One suffix removal, same scope, real declarations first. Omit an invalid or
ambiguous shorthand, including nested aliases that cannot retain the owner.
Resolve collisions against the selected reference set independent of order;
a per-DLL cache must not make a winner. The full identity remains available.
Do not rely on a custom CLI-only FIR resolver.

Only merge constructors forming one semantically compatible prefix chain.
Map supplied parameter **positions before substitution** to the chosen
constructor, keeping named assignments separate. Absence is not an empty
string, false, zero or null. Reject holes and ambiguous bare applications.
For mixed families keep independently addressable full constructor forms
derived from the original owner and ordered scoped CLR parameter types/modes,
including a zero-parameter form. Use unambiguous escaped components, not
row numbers; provide readable label/type aliases only where unique. Reserve
real declarations and avoid silent rebinding when overloads are added.
Only a changed external API can invalidate a convenience alias. Verify K2
and LSP declaration parity and the actual emitted attribute constructor and
argument blob. No new DotKt runtime type or ABI record for the projection.

### [#3084](https://github.com/tmyt/dotkt/issues/3084) — Hot Reload

Different lifetime. Match the same declaration and unchanged closure structure
through an expression body vs single explicit return. Require a subsequent
edit in the same process. Keep rejection of ambiguous edits. Do not turn
debug-session correspondence or private PDB data into a stable library key.

## 6. The release oracle

**Source gate before substitution.** Compile ordinary C# against the reference
image without reflection, dynamic, compiler-specific arguments or generated
helpers. Exercise construction, returned-object identity, inferred and explicit
type arguments, subclassing, interface implementation, method groups, callbacks
and real suspension. Use an ordinary Kotlin consumer against the same producer
and call *into* the C# implementations. Check there is only one Kotlin overload
per source declaration. Tests inspecting a carrier or helper are protocol tests;
they cannot stand in for these clients. A fixture spelling the expected hidden
parameter list in normal C# is evidence of a gap, not a public API baseline.
Keep the same C# and Kotlin clients, derived type and implementer for the
replacement run. Validate return types, identity and dispatch, not just loads.

For a static extension, compile the receiver-qualified C# call. The description
in the extension group and the executable method in the container have distinct
MethodDefs; IL verification of either one cannot establish the C# pairing.
Both must use the selected publication signature, even when the implementation
gains compiler-only arguments. Include a replacement that starts inspecting a
previously unused argument. The Kotlin client must retain its original type
evidence; the unchanged C# client must supply only CLR type arguments.

A passing same-SDK rebuild is not a compatibility result. Maintain **two
independent baselines**: immutable output from the first stable writer of
each supported publication profile, and a cumulative ledger of additions
through the last stable release. Retain clients for new protocol roles as
they appear. Before 0.10.0, test the candidate writer against itself with
independent builds and controlled substitutions. A preview is a rehearsal,
not the authoritative V1 producer. Capture the actual stable writer's fixtures
once; never build the "old" side with the SDK under test.

The release process publishes a small versioned compatibility artifact with
the release: original Kotlin and CLR clients (including a derived class),
library packages with reference and implementation images, a middle library
containing exported code, expected outputs, tool/target/options manifest,
producer source revision and content hashes. Use released package inputs;
retain copies by immutable digest and cache downloads outside source trees.
The SDK does not consume this artifact. CI must work without yesterday's JVM,
compiler installation or overwritten developer cache. A missing baseline
fails the release check, not the library import path.

**Static check.** Run the standard managed API baseline and compatible-asset
checks for the shipped runtime and representative packed libraries. Extend with
a small DotKt contract comparison over decoded artifacts: reachable roles →
scoped physical keys, binder and evidence order, dispatch edges, Kotlin contract
deltas, runtime codes and required export links. Compare resolved contracts, not
raw resources, tokens or method bodies. Resolve each side's own ref/impl
relationship. Check higher-family assets against the lower-family clients they
can replace. Include the private stdlib's *portable obligations*, not its
private implementation. A change of role with identical parameter types is a
failure. Keep a human-readable diff. No build-time lookup into old snapshots
to choose a target. No automatic baseline refresh, wildcard suppression or
regeneration of old clients to make CI green.

**Executable check.** Share one small graph across cells. Produce the "old"
side once. Run each substitution in a fresh process with an explicit actual
reference/runtime graph. Verify loaded versions or hashes, not just stdout.

| Inputs | Distinct failure this catches |
|---|---|
| Frozen Kotlin and C# clients + frozen B + candidate stdlib | Missing helpers, boxing, reflection, suspension and runtime protocol drift |
| Same clients + rebuilt B + candidate stdlib | Changed CLR entry or hidden slot semantics; execute direct, virtual, interface, base and delegate calls, including old overrides |
| Candidate compiler + frozen B through its ref and implementation images separately | Lost FIR links, annotation/argument facts, projected type, generic frame, or inline/default reader |
| Old inline B → A1, new C → B + A2 only | Foreign physical IDs leaking into persistent data; change A's body, reorder rows and introduce same-spelled decoys. Verify *which* target ran. Repeat for a field, inherited slot and a non-local return. |
| Actual old NuGet package → newer SDK app and ordinary CLR app | Transitive exact pins, wrong compile/runtime winners, leaked Toolchain/plugin; inspect resolved assets and nuspec |
| Lower family producer → own and higher runtime family | Link/constraint differences hidden by building everything for one target |

Use two equal-typed sentinel arguments to a non-commutative default. Reverse
the private helper's inputs and implementation together, drop an input and
then replace the implementation by a constant. Check old and fresh clients,
evaluation order and effects. Also perturb body-only generic demand, rename
generic binders, add earlier captures, permute unrelated files, and add a
physically colliding overload. Test broken controls at the contract checker
(e.g. a legitimate replacement that removes a used entry), not fabricated
corrupt BIR. Use strict ILVerify on reference and runtime fixtures and load
all affected types; execute actual edges, since a type load or ILVerify alone
cannot detect a wrong result. Include one supported trimmed/AOT consumer
where deployment changes retention. A failure belongs at the boundary that
lost the fact, not in an emitter fallback.

Extend [packaged stdlib-family](../tests/packaged-sdk/stdlib-families/run.sh)
and [reference assembly](../tests/packaged-sdk/reference-assembly/run.sh)
coverage, sharing inputs with roundtrip and interop. Run the compact
comparison and frozen graph in normal CI using the existing pack. On release
candidates and frontend/target-family changes, additionally consume previous
real DotKtX packages (one graph covering Coroutines, Compose and Serialization).
Run against candidate assets before publishing replacements. No repeated
full downstream rebuilds, feed polling or permanent tests per bug report.

**Go/no-go.** The first stable release needs an agreed policy, a closed
published vocabulary with a producer and readers for every retained field,
passing independent replacement probes, reproducible baselines and a gated
distribution transition. Later releases must pass all older-profile reads and
cumulative compatibility checks. An incompatible change requires preserving
the old entry/reader, an additive opt-in surface, or a separate explicit
breaking decision. Shipping a regression and replacing the baseline is not a
decision. A future Kotlin bump must demonstrate old FIR and executable imports
*before* adopting the frontend.
