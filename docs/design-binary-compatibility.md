# DotKt binary compatibility: the 0.10.0 decision

[Design tracker and substitution examples: #3088](https://github.com/tmyt/dotkt/issues/3088)

**Release criterion. The first baseline is 0.10.0 stable.** Nothing
produced before it, including 0.9.x and 0.10.0 previews, has any binary
compatibility guarantee. Rebuild the whole graph at that transition. Do not
retain a signature, reader, runtime protocol, fallback or diagnostic to
accommodate those artifacts, even where they happen to work today.

Within the [Kotlin import window](#kotlin-import-window), an SDK upgrade
alone must not require a rebuild of the user's dependency graph. An old
compiled client and an old DLL used as compiler input have different
obligations. Four boundaries define the contract:

1. An image-local identity lasts until that image is replaced. Publish an
   exact relocatable reference across that boundary, not a foreign row ID.
2. A callable contract outlives the current body. Determine it before lowering
   an implementation, including the meaning and order of its hidden operands.
3. A library outlives the SDK that wrote it. Bound the lifetime of Kotlin
   readers at the import boundary and distribute a replaceable runtime.
4. A CLR API is for ordinary callers **and implementers**, not just for another
   DotKt compiler. A stable but unusable signature is a freeze veto. A .NET
   caller must not choose a carrier, manufacture evidence, implement a compiler
   protocol or manipulate a state machine.

## The promise

Consider a shipped Kotlin or CLR program C, a Kotlin library B and its dependency
A. The arrows below mean "uses". In each case keep a supported target, the
same applicable build options and a coherent dependency graph. A replacement
preserves the library's identity and published contract. It need not preserve
its file, MVID, incidental row order, private implementation or build machine.

| Operation | What stays frozen | What must work |
|---|---|---|
| Run old code | C and B, already compiled | Substitute a compatible newer runtime stdlib, or a compatible new A, **without recompiling** C or B. Link, load, dispatch, call and interpret shared values correctly. |
| Import old code | B's original distributed DLL, or its own reference + implementation pair | Within the Kotlin import window, bind the intended declarations, subclass, use defaults and inline code, and run against the implementation. Outside it, only ordinary CLR import is promised for retired profiles. No old SDK, producer cache or source. |
| Rebuild a producer | Old Kotlin and C# clients, derived types and interface implementers | Recompile the same supported library with a newer SDK. With the same public inputs and assembly identity, old clients must still work. Private implementation and compatible additive edits must not invalidate existing contracts. |
| Mix generations | Old B built against A1; only A2 available | New C uses old B against compatible A2, even when B embeds references into A1, or C consumes a reference image different from B's input. Old C must also run against the replacement graph. |
| Move up a target family | Old lower-target managed library | A supported higher-target app can consume it when the SDK/NuGet selects that asset. No recompilation of the library or change of Kotlin meaning merely because a different stdlib asset won. |

This is **backward**, not forward. A new library can require a new SDK or
runtime. Package version changes alone do not reset the contract. Previews
exercise the stable baseline but never establish one.

### Kotlin import window

Count published **ABI profiles** (`DotKt.Abi`), not SDK, Kotlin, package or
assembly versions. V1 starts at stable 0.10.0. There are no earlier stable
profiles at that release. For a consuming SDK with current profile N:

| Stable input | Import decision for both compiler readers |
|---|---|
| N | Full Kotlin import, no ABI warning. |
| N−1 | Warn and retain full Kotlin import, including K1 and K2 below. |
| N−2 and earlier | Warn and use ordinary CLR import only. No Kotlin metadata reader is required. |

Decide once per assembly, before decoding Kotlin payloads. A retired profile
needs only recognition of the envelope, not a chain of translators. Use the
same ordinary CLR surface as for a non-DotKt assembly. Do not recover Kotlin
declarations from names, signatures or method bodies. An unknown future
profile or a decoding error in a supported profile is not a retired profile.

The window governs **new compilations**. A Kotlin source call requiring
an inline body or omitted argument may need an updated dependency after
retirement. Already emitted IL does not re-import that metadata. Retiring
the reader does not authorize breaking CLR links or runtime protocols used
by compiled clients, nor does CLR import guarantee a compatible runtime.

### Scope and limits

**Migration evidence, not a gate.** Compare representative 0.9.45 programs
with the candidate to estimate disruption. Distinguish running an unchanged
client, importing an existing library and rebuilding from source. Investigate
unexpected differences; fix defects in the candidate contract, not differences
solely because 0.9.45 behaved differently. Do not add legacy readers or pin
0.9.45 output in the compatibility suite.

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

Start with a separately shipped consumer, **not a list of Kotlin features or
a dump of today's producer**. For each supported target ask what that consumer
can name, instantiate, implement, override, pass by address, embed or interpret.
The following contract is normative for the audit. The lowering choices,
issue decisions and example probes below are proposals for meeting it, not
additional reasons to preserve a particular representation.

1. Start from the CLR surface including effective nested visibility, protected
   access, inherited members and implemented slots. Include public compiler
   entries even if hidden from completion. Add supported non-public access,
   documented reflection/interop and distribution entry points. An example
   client can witness a dependency but cannot bound this set.
2. Close over the dependencies of these operations in **both** directions:
   what a client consumes and what an old derived type or implementer supplies.
   Follow types, bounds, storage, dispatch and interpreted metadata. A private
   field contributing to native layout matters; a private method implementing
   an interface need not keep its own name for the slot to work.
3. Add the Kotlin publication and runtime roots below. Follow their dependency
   edges back into the same CLR graph until no new obligations appear. Include
   references that can escape through exported code even if today's producer
   never executes them. Do not close over the private call graph or arbitrary
   reflection on implementation details.

Before V1, remove accidental exposure, move it behind a supported boundary or
explicitly adopt the obligation. After publication an old physical reference
must still bind, even when a newer compiler no longer emits it. An attribute
such as `CompilerGenerated`, an unusual name or absence of observed uses is
not an exemption. A replacement may keep the old entry and change everything
behind it **only** when that preserves its identity, dispatch and semantics.

### CLR and .NET contracts

[ECMA-335](https://ecma-international.org/wp-content/uploads/ECMA-335_6th_edition_june_2012.pdf)
defines the CTS, metadata and instructions, **not** a library evolution policy.
Use Parts I.8–9, II.6–23 and the consuming operations in III together with
[.NET runtime additions](https://github.com/dotnet/runtime/blob/main/docs/design/specs/Ecma-335-Augments.md)
for the supported targets. Apply the [.NET change rules](https://learn.microsoft.com/en-us/dotnet/core/compatibility/library-change-rules)
and distinguish [binary, source and behavioral effects](https://learn.microsoft.com/en-us/dotnet/standard/library-guidance/breaking-changes).
Each freedom below is subject to the other rows. An API addition is not proof
of compatibility.

| External operation | Preserve | May change |
|---|---|---|
| C1 Resolve an assembly and type (II.6–8) | Binding under the supported load policy, assembly identity, exported and forwarded types, nested scope, metadata name, kind, generic arity, accessibility. Resolve both compile and runtime graphs. | MVID, token values, image paths, packaging internals; implementation location behind a working type forwarder. |
| C2 Construct, inherit, assign or constrain (I.8.7–8.10, II.9–12) | Legal constructed types and methods, enclosing vs method binders and positions, variance, effective constraints and substitutions, base/interface assignability, construction and derivation rights, including byref-like restrictions. | Constraint spelling/order when equivalent; private specializations. A relaxation still needs an override and implementer check. |
| C3 Call, take a function pointer or reference storage (II.14–16, II.23) | Existing scoped method/constructor and field references, static/instance and calling conventions, exact recursive signature including return, custom modifiers, generic instantiations, array shape, pointers and byrefs. Preserve writable vs readonly access, addressability and aliasing. | IL, locals, inlining strategy, private adapters. A property cannot stand in for an old field; adding an optional parameter cannot replace a method. |
| C4 Dispatch or implement (II.10.3, II.12.2 and target runtime rules) | Selected slot and receiver, direct/base vs virtual calls, interface map including explicit, default and static contracts, override/finality and accessibility rights. No new abstract obligations or ambiguous targets for supported implementations. A class's star projection is callable, not independently implementable. | Private bridge names, sharing, row IDs and method bodies if each old operation reaches the intended implementation. Do not sort away order that affects dispatch. |
| C5 Exchange data or cross a native boundary (I.8.2–8.3, II.10.7, II.16, II.23.4) | Observable value and interop layout including private contributions, size/packing/offsets where promised, enum underlying type and values, managed-reference and byref safety, native calling and marshaling contract, shared storage and initialization guarantees. | Auto-layout implementation details with no such exposure, internal native stubs, initialization code within the same contract. |
| C6 Import a .NET API or use documented reflection (II.17–18, II.21–23) | Property/indexer/event associations and accessor contracts, delegate shape, attribute type/constructor and named targets, consumed metadata semantics. Track parameter names, optional values, nullability, ref modes and compiler annotations as API facts, not all as CLR linkage. | Attribute encoding/order where not interpreted, unconsumed annotations. An old literal or omitted argument already copied into a caller is not rewritten by a replacement. |
| C7 Locate a published resource or activate an entry (II.6, II.22, II.25) | Supported resource identities, lookup and content protocol, entry/activation conventions and required retention on supported publish paths. | Resource offsets, RVA, private resources, discovery implementation and linker annotations if equivalent. |

**Coverage check, not a byte comparison.** Account for each family of CLI
tables (numbers below are subsections of II.22, not token tags). C1 covers
assembly/module, file, exported and nested identity (2–7, 14, 19, 30–32,
37–39); C2–4 cover types, binders, interfaces, members and uses (15, 20–21,
23, 25–29, 33, 36–39); C5 covers placement, initialization and interop
(8, 15–18, 22); C6 covers constants, attributes, security, events, parameters
and properties (9–13, 28, 33–35); C7 includes manifest resources (24).
Classify the *use*, including II.23 signatures, flags and embedded references,
not the whole table. A local signature is private; a function pointer in a
public signature is not. Reserved/unused tables, debug information and heap
offsets have no independent obligation. Include instructions, literal values
and runtime-interpreted attributes even where there is no ordinary MemberRef.

### Additional Kotlin contracts

K1–2 apply to full Kotlin import within the window. R1–3 cover compiled
participants independently of the compiler's import mode.
Add a fact only by naming an independent reader or participant and the lost
operation if it changes. Reuse C1–7 for physical references. This is an
audit vocabulary, **not** another metadata format.

| Independent consumer | Preserve beyond the CLR contract | May change |
|---|---|---|
| K1 New compiler importing an old library | Meaning of published FIR declarations, even without a CLR row; scoped classifiers, binders, visibility, annotations, semantic types, defaults, obligations, selected links and irreducible ABI roles. Preserve both allowed and disallowed uses under the same language rules. | Frontend representation, projection cache, local IDs and table indices. A new writer may change encoding if old inputs remain readable. |
| K2 New compiler materializing old executable metadata | Interpretation of exported operations, evaluation and control flow, capture and substitution rules, access rights and transitive selected references. Retain all targets that already materialized client code can require. | Internal BIR/CIR and codecs, splice strategy and consumer-local lifts. New expressions may have different bodies; old copied code need not change. |
| R1 Old and new code exchanging a value | Meaning of shared values, representations at the boundary, identity and equality/hash agreement, null/sentinel distinctions, aliasing, mutability and lifetime. | Producer-only storage, allocation, caches, class names and conversions that preserve the contract. |
| R2 Old and new code calling or implementing a protocol | Argument roles including hidden evidence, receiver and binder positions, operation selection, order, completion/failure, callbacks, registration/removal and old helper operands. Both generations must accept each other's supported outputs on the shared protocol. | Private calling conventions, implementation helpers, state machine and spill layout. A new operation may require a new runtime; old clients need no new inputs. |
| R3 Runtime discovering or interpreting published data | Meaning of reflection keys, markers, registrations and retained targets used by generated code. Preserve the target of an indirect operation even when the producer is no longer using it. | Lookup implementation, local cache keys and records never interpreted outside the component. |

Do not confuse **reading old data** with **writing identical new data**.
Versioned readers can translate K1/K2; they cannot repair a call or a literal
already in a shipped client. Changes to R1–3 require interoperation on the old
path or a distinct protocol with a bridge. A rule that governs only the matched
SDK tuple (private stdlib and links, workers, BIR/CIR, PDB/EnC sessions)
is not a cross-generation promise.

A compiler service API, plugin API, IDE contract and MSBuild public properties
need their own change policy. They do not become user DLL ABI by being packaged
with the SDK. Conversely, a build-transitive plugin requirement can prevent
restoring or compiling against an otherwise valid DLL and is a distribution
concern. The published contract applies to operations crossing an SDK or
runtime upgrade, not every representation used to implement them. It does
**not** authorize inference from 0.9-era artifacts or defensive handling of
fabricated compiler graphs.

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
Kotlin declaration for a CLR projection. A row belongs to an image, not a
library version. The [operand writer](../toolchain/bir-common/DeclarationIdentityMetadata.cs)
and [publication plan](../toolchain/bir2cir/Metadata/PublishedDefinitions.cs)
use the publishing image's MemberRefs for selected external methods,
constructors and fields in executable payloads, inherited lineage and
inherited event selections. The [lowering importer](../toolchain/bir2cir/Metadata/PublishedMemberResolver.cs)
binds executable and lineage operands to rows in its selected graph.
For an inherited event, [DLL projection](../toolchain/dll2klib/Program.cs)
uses the adder reference to select the event and its paired remover in
the referenced base declaration.
Use this closed reference vocabulary at publication:

| Reference | Written by the producer | Bound by the consumer |
|---|---|---|
| Local declaration in a published body | Body-local binder or label ordinal within its scope | Fresh splice identity, including captures and return targets |
| Same image | Typed local token fixup and explicit projection role when needed | That image's row; each reference and implementation image patches its own sites |
| External physical definition | A scoped TypeRef/MemberRef contract to the **selected defining** type/member, in the publishing image, with role only where required | Exact CLI reference in the selected assembly universe, then the linked Kotlin declaration/role if needed |
| Semantic selection without a usable CLI definition | Explicit module scope, kind and stable export key on the exceptional link | Exact published link only; no fabricating a CLR row |
| Private stdlib selection | Portable stdlib contract key, never the private DLL's physical row | Consumer's SDK binds the key to the same operation, including a compile-only binding when there is no shipped row |

The stdlib contract is the meaning of the exported key, not the resolver's
data structures. Today's [paired images and `.links`](architecture.md#standard-library-artifacts)
are private to one SDK. A future SDK may resolve the key without either
private image or mapping file. It must read previously published bodies
within the Kotlin import window and preserve already compiled references to
the shipped CLR surface independently of that window. The
[frozen middle](../tests/packaged-sdk/abi-baseline/fixture/middle/Middle.kt)
exercises both a CLR target in another user library and, in a default
argument, a compile-only stdlib constructor with no runtime stdlib MethodDef.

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
owners; do not take the first DLL with a matching simple name. For a selected
DotKt definition use its full binary key (kind, scoped declaring type, metadata name,
calling convention, arity, exact return, parameters, modifiers, binder positions
and recursively scoped types). Index exact definitions, then perform **one
unique lookup**. This is resolution of an explicit linker operand, not inferring
the target from a Kotlin name, argument types or similar signatures. No walking
bases to find a substitute. Cache the result as MVID + row in that snapshot
only. Missing keys identify the referring image, declaration, dependency and
role. Never fall back to the old token at the same number.

That is a rule for publishing and importing **DotKt selections**, not a new
CLR resolver. To check existing client IL, respect the runtime's actual
resolution rules, including references through derived types. A new member
can intercept such a reference even if the old base declaration still exists.

For generated names, stdlib and irreducible semantic-only keys specify a versioned
canonical grammar, independent of BIR serialization. For source callables see
[the positional V1 grammar](../toolchain/kotc/src/main/kotlin/kotc/backend/SourceCallableKey.kt).
Use a scoped declaration path and kind, binder counts and positions, receiver
kinds, ordinary versus vararg parameters, ordered semantic argument and result types (including nullability,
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

Apply this rule to **all cross-image** operands: bodies and lifts, defaults,
constructor operations, inherited lineage, native member/field/event keys, type
scopes, modifiers and callable reference protocols. Audit generated string
fields as well as `DefinitionOperands.WriteSelected`. A saved type must not
lose the scope when projected through Kotlin ClassId. An input issue is not
fixed by making the final emitter search harder.

## 2. Freeze the publication format, not the compiler

1. Keep the existing trusted origin check separate from version selection.
   The value `DotKt.Compiler=metadata-v1` is also consumed by
   [runtime reflection](../libraries/stdlib/clr/DotKt/Runtime/CompilerServices/EnumRuntime.kt);
   preserve recognition of this marker on V1 assemblies. It identifies the
   producer, not the payload version. A separate, single assembly-level
   `AssemblyMetadata` entry, `DotKt.Abi=1`, selects the profile. V1 fixes the
   common runtime protocol, metadata envelope and row/operand schemas, Kotlin
   metadata dialect and published executable dialect. Record the actual
   upstream metadata version once if not already in the selected header.
   Package version, target and compiler build number are not reader selectors.
   Choose the schema once for the assembly. Attribute identity and target
   select the payload role within that profile; neither individual attributes
   nor inline bodies carry a second version. The leading byte in each binary
   payload selects compression only (0 = none, 1 = raw DEFLATE).
   Both ordinary images advertise the same profile. Runtime-only and private
   stdlib modes retain their different documented payload sets.
2. Read provenance and profile **before** either reader decodes any payload.
   Unmarked assemblies follow ordinary CLR import. Apply the
   [Kotlin import window](#kotlin-import-window) to stable DotKt inputs.
   For full import use one shared profile decision, map once to the current
   internal model, then discard the wire representation. Write the current
   profile; advance it only for a required meaning the existing profile
   cannot express. Old SDKs need not read future profiles.
3. The [private resource](design-kotlin-metadata-attributes.md) keeps FIR's
   declaration graph and its explicit links. ECMA rows remain authoritative
   for CLR facts. `KotlinDotKtAbi` stores only irreducible lowering decisions.
   Specify field tags, absence semantics, enum codes, slot order, compression
   framing and link roles. Preserve runtime attributes as typed CLR contracts.
   Do not copy FIR types or reconstruct links by reverse lowering. Decode the
   producer's KLIB dialect before emitting a current frontend KLIB; relabeling
   producer bytes with the current Kotlin version is not conversion. The
   MessagePack declaration envelope is `[module, supplementalOperands]`.
   Its inner module array is `[metadataVersion, header, fragment, ...]`:
   one producer `MetadataVersion.toString()` value as a MessagePack string,
   then the upstream protobuf header and each fragment as binary values. The
   protobuf header itself has no version field. V1 admits the canonical
   `2.2.0` through `2.5.0` dialects emitted under the compiler's supported
   stable language settings, before parsing those protobuf values. It emits
   the selected producer value as the projected KLIB's `metadata_version`;
   experimental dialects are not part of V1. In every supported source
   mode the producer writes annotations to the core protobuf fields,
   where DLL projection also adds CLR binding annotations. Mixing the
   legacy extension fields with the core fields would hide the former
   from Kotlin readers. Native projections have no
   producer FIR dialect and use the current projection version. Preserve
   semantic-only declarations and dependencies such as access restrictions
   from non-public annotations. A supported plugin extension indexing producer
   tables needs those tables or a translation of its indices, not a blind
   byte copy into freshly numbered tables.
4. [KotlinBody V1](kotlin-body-v1.json) is the published wire contract,
   not a snapshot refreshed by the internal IR generator. Generate its
   [adapters](../scripts/kotlin_body_v1.py) alongside the internal codec.
   See the [publication boundary](bir-cir-spec.md#carrier-envelopes).
   Specify the exact admission phase, operand order and evaluation, captures,
   generic binders, control targets, non-local returns, reified operations,
   default arguments, transitive lifts and call targets. Exclude caches,
   process handles, PDB positions, transient allocator IDs and backend scratch
   state. Include exported default payloads. The
   [alias constructor adapter](../toolchain/bir2cir/Lowering/Generics/AliasConstructorDelegationExpansion.cs)
   uses the same carrier only in the private stdlib metadata build: preserve
   the selected operation and any escaped dependencies, not its private
   encoding. Encode once from the selected publication snapshot **before**
   destructive per-file lowering. Decode to a fresh graph entering
   [materialization](bir2cir-phase-contracts.md) exactly once. Do not infer
   a body from IL or replace a required splice by a call. A change to internal
   `bir-cir.schema.json` must neither edit V1 nor change published semantics.
5. Keep exact `.links` MVID checks. Keys for aliases/intrinsics and callable
   equality must survive rebuilding and reordering the stdlib. Keep compile-only
   selections in the private index even where the runtime has no row.
   The [V1 member key](architecture.md#standard-library-artifacts) must not depend on
   a compiler graph serializer. A lifted or generated role that escapes needs
   a stable owner and role, not the producer's source coordinates.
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
   and the C# overload key first: return type, nullable annotations, generic
   constraints and custom modifiers are not C# overload keys. Give a distinct
   compiler entry a separate generated identity, not an extra competing overload.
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

In particular, `Array<T>` and `Array<Array<T>>` over an unqualified
method binder are distinct invariant input shapes. Publish the same
`T[]` and `T[][]` slots to a caller and to an implementer. The compiler
entry may have a distinct storage argument; it must not erase the CLR
overload distinction. A Kotlin call can pass its storage through
unmodified, including through a local function. At the selected typed
CLR override, the parameter's vector depth and the actual CLR vector
supply the component when the ordinary binder does not fit exactly.
Neither overload choice nor Kotlin's own frame depends on the runtime
array. Reference covariance must not turn a string component into
`object` when opening a star. In particular,
an `int[]` is not an `object[]`, and replacing it by a copy would lose
writes. A projected formal or a qualified leaf such as `T & Any` does
not establish the same invariant relationship.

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

For a `T & Any` value parameter, reject null at entry without rewriting the
caller's closed CLR argument. Thus `qualified<int?>(42)` returning
`arrayOf(value)` produces an `int?[]`, whereas
`qualified<int>(42)` produces an `int[]`. Kotlin's own expansion at
`T = Int?` selects the non-null element `Int`. CLR aliases can still store
null. A Kotlin read through the definitely-not-null element view must
reject that value, even if it was written after the entry returned.
The rule belongs to the read, not to the vector or its physical component.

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

The [evaluator planner](../toolchain/bir2cir/Metadata/DefaultEvaluatorPublishing.cs)
allocates inputs from the declaration before visiting the expression. Every
eligible externally callable non-inline default has an evaluator slot on its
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

- Derive a **public frame** from binder kinds and bounds, enclosing
  prefix, exposed parameter/result/storage types, public base/interface
  applications, selected inherited contracts and their transitive requirements.
  Solve cycles to a fixed point on declaration edges, not calls made by bodies.
  Use the same rule for static, nonvirtual, virtual, constructor and owner frames.
  Preserve order, meaning and count for operands required by published
  callers and implementers, not every companion the compiler creates.
  Unaffected generic declarations stay
  thin. An imported entry's actual published frame wins.
- [Body demand](../toolchain/bir2cir/Lowering/Generics/NullableRepresentationDemand.Typed.cs)
  must not expand a published TypeDef or MethodDef. Use fixed-slot lowering
  for additional *derivable* local representations.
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
- A definitely-not-null use of a **non-reified** binder restricts the value.
  It does not introduce a new reification capability. Preserve a component
  required by the public declaration, and keep an exact component supplied
  by an inline expansion. For an implementation-only use, derive the local
  representation from the declaration's available arguments. In particular,
  when a Kotlin caller's nullable value type has already erased to object,
  a list local to that body may have object storage. Do not infer a component
  from a value or promise a more specific CLR construction behind an
  `Any` result. A C# caller's explicit closed type, including `int?`, is
  still the supplied type; a `T & Any` input rejects null.
- Evidence that a callee cannot derive must cross the boundary **before it
  first needs it**. For public semantic reified parameters reserve the complete
  evidence capability per reified binder in source order at the Kotlin entry,
  not just the subset read by today's body. Require classification, type tests
  and recovery of the full supported reflected type even when the original
  body never used `typeOf`. The [current tuple](design-kotlin-metadata-attributes.md#inline-bodies-semantic-reified-and-the-nullable-witness-abi)
  is one encoding, not the requirement. Once published, an old callable's
  actual operand contract must still work. Preserve the evidence through
  generated entries and lifts without imposing that layout on private calls.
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
  Old subclasses and implementations of user-declared interfaces get no new
  abstract obligations, including through their projected slots. The public
  interface representing a **class** as `C<*>` is a call contract: preserve
  its identity, existing entries, dispatch and use by old derived classes.
  Implementing that generated interface independently of the class is not
  a supported extension point. A new concrete class method may therefore
  add a projected slot supplied by the class. This does not extend to the
  projection of a user-declared interface. A public carrier must
  not acquire an abstract getter just because a private property was added,
  or rename a slot because an unrelated method moved before it. Carry
  private access needed inside the producer on a private path; where
  separately compiled Kotlin code needs a bridge (including published
  inline bodies), give it a stable identity on the selected declaration.
  Compare carrier obligations as well as the ordinary type when perturbing a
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
An overload discriminator identifies its open declaration, including the scope
and position of generic binders. It need not instantiate another generic type:
the selected owner and method carry their own arguments and constraints.
An override inherits the selected slot's modifiers. Where a nearer declaration
already overrides the same physical class slot, do not separately implement
the ancestor. Independent interface and new virtual slots remain distinct.
Treat physical facade/namespace moves (including moving a declaration to a
different file facade) as changes requiring preserved old owners/forwarders.
File order, absolute paths and unrelated private siblings cannot be inputs.

Two *authored* Kotlin overloads can have the same C# key. Keep the binary
entry of each existing declaration even when new C# source would be
ambiguous. Allocate a discriminator on the open declaration for a lost
type argument list or a classifier erased to object. Include object itself:
leaving it unmodified would give it precedence over other erased inputs.
For a generic method with an argument carrying a method variable, put one
discriminator for the entire bound vector (even an empty one) on the first
such argument. Distinguish indirect constraints without letting the number
of bounds choose an overload.

An override inherits the selected class slot, even if it is unmodified.
Implementing an interface must not replace the class's own binary entry:
map the selected interface slot separately when the signatures differ.
Neither discriminator asks the caller for an extra argument. On nonvirtual
scalar projections, distinct CLR constraints can filter applicability: a
caller satisfying only one bound can still call that ordinary generic
method. Do not use modifier counts to break a tie between applicable views.
If a call matches both, or two erased inputs expose the same CLR value
type, use distinct `@ClrName`s on methods to offer both operations by name.
For constructors use named factories when both must be source-callable.
The ability to recompile an unchanged call after adding an ambiguous
overload is not a binary compatibility guarantee.

Eliminate references from consumer IL to numbered capture cells and access
relays. Make self-contained splice-local helpers consumer-owned; when lexical
access, identity or storage requires a producer entry, publish a stable
declaration/role contract. A helper allowed to escape into already emitted
consumers remains callable even after the current inline body stops using it.
Use an explicitly retained producer shim or fail the library compatibility
check. Do not freeze every private lift to achieve this.

Use the contract classes above to find **dependencies with unchanged API
signatures**. Examples, not an allowlist:

- C3/R3: a [generated accessor](../toolchain/bir2cir/Binding/Interop/UnsafeAccessorLowering/UnsafeAccessorLowering.Source.Builders.cs)
  can encode the target through [UnsafeAccessor](https://learn.microsoft.com/en-us/dotnet/api/system.runtime.compilerservices.unsafeaccessorattribute)
  without a MemberRef to it. If an old client can carry this operation, preserve
  that exact target (including addressing mode) or choose a stable producer
  relay **before** publication. The client-local stub name is not the target.
- R1/R3: a [declared type parameter](../toolchain/bir2cir/Lowering/Generics/ReflectedKotlinType.cs)
  can embed a declaration key. [Equality](../libraries/stdlib/clr/kotlin/reflect/KTypeClr.kt)
  must agree for the same exported binder in the same loaded graph, including
  old splices, and distinguish different declarations. A new token map cannot
  rewrite an old string literal. No cross-process hash guarantee or permanent
  identity for arbitrary local binders follows.
- R2: [array classifier shapes](../toolchain/bir2cir/Lowering/Values/ValueRepresentationSourcePolicy.cs)
  are operands interpreted by the [runtime](../libraries/stdlib/clr/DotKt/Runtime/CompilerServices/NumberRuntime.kt).
  If shipped, old position and tag meanings must work even though the parameter
  remains a string. This does not prescribe a string encoding for V1 or freeze
  how the compiler computes the shape.

## 4. Version the right things

| Version | V1 rule |
|---|---|
| Runtime assembly | Fix DotKt.Stdlib's AssemblyVersion at `0.10.0.0` for the compatible line, across assets. Preserve name, culture and signing identity. Give the stdlib its own property in [version generation](../scripts/build-stdlib-version.py), not a global change to all tools or user DLL versions. FileVersion, informational version and NuGet version continue to advance. |
| Compiler distribution | One exact SDK, MPP/base pair, private build-only Toolchain, private stdlib, frontend KLIB and matching reference/runtime links per inner build. Preserve the selected reference assembly universe, not host-runtime guesses. |
| Runtime dependency in a packed ordinary library | Minimum stable runtime used to build it, e.g. `DotKt.Stdlib >= 0.10.0` (bare NuGet version), **not** `[0.10.0]`. No private SDK packages. A consumer SDK supplies its coherent version at least that new. A C# host without DotKt resolves one compatible runtime by normal NuGet rules. |
| Import format | Use the [Kotlin import window](#kotlin-import-window), not the package number. |
| Kotlin compiler plugins | Separate build inputs matched to their actual compiler/plugin protocol. A build-only dependency is private. Where consumer-side code generation is necessary, choose a compatible plugin for the *consuming* frontend; an old library must not force the old toolchain. |

Use the [.NET assembly version guidance](https://learn.microsoft.com/en-us/dotnet/standard/library-guidance/versioning)
for stable identity; it does not solve a NuGet downgrade or a missing helper.
The SDK pins its private Toolchain at restore. For Stdlib, the published
dependency is a minimum. The SDK checks the separately evaluated MPP and
base versions and [checks the selected assets](../toolchain/msbuild/ValidateSdkAssets.cs)
against the loaded Toolchain version and the module identities in the shipped
link file. Explicit no-stdlib mode skips the stdlib pair check only.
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
| New KLIB or executable encoding | Advance the profile only if necessary. Retain the previous reader and retire older ones. Test preserved inputs in their promised import mode before updating the frontend. |
| Changed closed generic type, externally relied-on layout or virtual slot | No metadata-only repair. Preserve the original binary type, layout and slot or offer a new surface beside it. Reject an incompatible replacement. |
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

### Derive checks from the contract

Use the same rules for stdlib and compiler-produced libraries. Build the
inventory independently from **both ends**: exported definitions and
publication records, then operations a consumer emits or a runtime reader
interprets. Reconcile these with the publication plan; comparing the plan
to itself would miss an unplanned dependency. Include the old inventory:
the last user of an entry may have been emitted years ago.

For each boundary record the producer, independent consumer, operation and
target scope, contract class above, invariant, allowed variation and check.
Retain the reason path (e.g. exported body → client accessor → field), not
just a row count. Account for every exposed definition, persisted operand
kind and runtime interpretation, including those without an exported CLR
definition. A previously unclassified edge requires a disposition before
freeze: preserve, isolate, or show why it cannot cross the boundary.
This is release evidence, not metadata injected into user assemblies or a
new defensive validation path for compiler-internal inputs.

| Comparison | Rule and evidence |
|---|---|
| One distribution, reference → implementation | Every advertised operation must have its promised runtime or compile-only realization. Compare common declarations in both directions for equivalent import and dispatch roles. Allow private/runtime-only additions and different local links. |
| Package → selected assets (C1, C7, section 4) | Check compile, runtime and publication-only dependencies at each supported target and substitution edge. The compatible winner must satisfy the old operations; a new private SDK tuple need not match the old one. |
| Old caller → replacement (C1–7) | Resolve each old operation in the candidate graph. Require at least the old binding, access, construction and storage rights. Recurse through the full signature, constraints and layout. Compare associations, not raw tokens. |
| Replacement → old implementer (C2–4) | Requirements on old external types must not grow. Check old overrides and implementations against the new base, then exercise dispatch from **both** old and new callers. Preserving all old rows while adding an abstract obligation fails. |
| New reader → frozen inputs (K1–2) | For full Kotlin import, normalize each image in its own scope, compare selected declarations and role links, check both allowed and denied access, and materialize through a replaced dependency. For retired profiles verify the warning and ordinary CLR import instead. |
| Old ↔ new participants on a shared protocol (R1–3) | Pass values, callbacks and evidence across generations **in one process** on the candidate runtime, including return paths. Assert target, aliasing, order, outcomes and retained dependencies. Do not require a new library to run on an old runtime. |
| Same public inputs, different implementation | Perturb private demand, local naming/order and body strategies. Require the same external operations and no additional obligations. A checker that rejects a purely private rewrite is also wrong. |

For each comparison, separate linkage/implementation failures, import or
source API changes, and documented behavior changes. A parameter rename
can break a named call on recompilation without breaking existing IL;
swapping two same-typed evidence roles can break IL behavior without any
signature difference. Report the affected consumer and operation. Do not
infer compatibility solely from a successful bind or fail solely on a byte
diff. If equivalence cannot be decided statically, require targeted evidence
or leave that contract unresolved.

### Where to look for a V1 obligation

Start with the external operation, not with the implementation that
currently supplies it. For each row below, follow the output back from
the **independent reader** as well as forward from the producer. The
[packaged graph](../tests/packaged-sdk/abi-baseline/README.md) checks
replacements. Its comparisons have different directions:

| Producer → independent reader | Evidence and limits |
|---|---|
| C1–4: exported definitions → CLR references, overrides and interface implementations | ApiCompat checks the packages; [published roles](../tests/roundtrip/metadata-inspector/PublishedRoles.cs) checks rights on retained entries. The old C# implementer, the new Kotlin driver and exact base calls exercise dispatch. A runtime-only addition is not a missing reference obligation. |
| C5–7: layout, associations and resources → storage, metadata and loader operations | Compare [effective layout](../tests/packaged-sdk/abi-baseline/layout/README.md), not row order. Check accessor usage through both languages, explicit storage through the frozen client and [resource activation](../tests/packaged-sdk/embedded-resource/run.sh) through MSBuild. A copied constant in old IL is not read back from the replacement. |
| K1: [FIR links and ABI facts](design-kotlin-metadata-attributes.md) → DLL projection and lowering | Within one writer, both images must agree on the source links, including nonpublic targets. Across writers, replay the original source against both images. An upper bound or hidden overload can affect the choice without changing any CLR signature. |
| K2: [body and default operands](bir-cir-spec.md#carrier-envelopes) → the importing compiler | The [V1 adapter](../scripts/kotlin_body_v1.py) checks the vocabulary. Follow [selected definitions](../toolchain/bir2cir/Metadata/PublishedDefinitions.cs) through the owning image for local rows and through its MemberRefs for foreign definitions. Keep the old middle library while replacing its dependency. Lexical IDs stay within the splice. |
| K2/C3: compiler stdlib selections → a different SDK | [Portable roots](../tests/roundtrip/metadata-inspector/StdlibPortableRoots.cs) carry the operation and its origin forward. Check it against the candidate's routes, including copied defaults and helpers; do not retain the old private stdlib or links. |
| R1–2: emitted calls, values and evidence → another participant | The clients share mutable storage, execute callbacks in order, suspend across both DLLs and distinguish receiver from method arguments. Typed CLR calls and imported Kotlin bodies exercise different paths. Shared representations matter; private continuation classes do not. |
| R3: runtime attributes and embedded keys → reflection and linking | Follow the [runtime carriers](design-kotlin-metadata-attributes.md) separately from compiler metadata. Compare reflected binders across splices and exercise [an old discovery call after replacement](../tests/packaged-sdk/linked-aot/run.sh). A trimmed target can matter even if no current MethodDef calls it. |

The table indexes the owning contracts; it is not another list of allowed
wire fields. A new operation needs its own producer-to-reader trace and
evidence wherever it crosses an existing boundary. Neither a successful
fixture build nor a complete list of CLR definitions suffices by itself.

### Evidence for those checks

**Source gate before substitution.** Compile ordinary C# against the reference
image without reflection, dynamic, compiler-specific arguments or generated
helpers. Exercise construction, returned-object identity, inferred and explicit
type arguments, subclassing, interface implementation, method groups, callbacks
and real suspension. Use an ordinary Kotlin consumer against the same producer
and call *into* the C# implementations. Check there is only one Kotlin overload
per source declaration. Tests inspecting a carrier or helper are protocol tests;
they cannot stand in for these clients. A fixture spelling the expected hidden
parameter list in normal C# is evidence of a gap, not a public API baseline.
Apply this recursively to the types in each operation, including writable
storage and nested results. For example, a [carrier test](../tests/roundtrip/bidirectional/consumer/OrdinaryParameterSlotAbiTests.cs)
can establish property/parameter consistency without proving an ordinary C#
consumer can read a closed property as its declared type.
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
once. From the next release onward, never rebuild the baseline side with
the SDK under test.

The release process publishes a small versioned compatibility artifact with
the release: original Kotlin and CLR clients (including a derived class),
library packages with reference and implementation images, a middle library
containing exported code, expected outputs, tool/target/options manifest,
producer source revision and content hashes. Use released package inputs;
retain copies by immutable digest and cache downloads outside source trees.
The SDK does not consume this artifact. CI must work without yesterday's JVM,
compiler installation or overwritten developer cache. For the first release,
verify that its own baseline is complete and usable. Thereafter a missing
required stable baseline fails the release check, not the library import path.

**Writer and pin lifecycle.** The packaged SDK compiler shard runs
[the graph](../tests/packaged-sdk/abi-baseline/README.md) from the current
pack, with [reviewed stable pins](../tests/packaged-sdk/abi-baselines.json).
Release captures the actual tagged writer's output before publication. Only
DotKt stable releases starting at 0.10.0 attach `DotKt-abi-<version>.zip`;
the zip and the nupkgs are separate release assets. No NuGet indexing wait
or previous toolchain is involved. The zip's `manifest.json` records
the full writer version, source revision, .NET SDK, targets, configuration,
package digests and graph file digests.

After publication, record the version (without build metadata) and zip
SHA-256 printed by the release job as a JSON key/value in a reviewed pin
change. The initial map is empty until 0.10.0. Keep 0.10.0 permanently
as evidence for compiled clients, not as a mandate to retain its Kotlin reader.
When a profile retires, replace its K1–2 replay with a warning and CLR
surface check. Keep running the frozen clients against compatible replacements.
Advance the cumulative pin only after verification, retaining the first
writer of each new profile and any otherwise uncovered client obligations.
Verify checks the downloaded archive against its pin before use. In CI, both
Verify and release require the first stable writer and the most recent
preceding stable tag after V1. A major or
minor number change does not authorize deleting previous obligations.

**Static check.** Use [.NET package validation](https://learn.microsoft.com/en-us/dotnet/fundamentals/apicompat/package-validation/overview)
for the managed API baseline and compatible assets of the shipped runtime and
representative packed libraries. Use directional comparison across versions;
do not apply [strict API equality](https://learn.microsoft.com/en-us/dotnet/fundamentals/apicompat/overview)
to prevent compatible additions. Extend with
a small DotKt contract comparison over decoded artifacts: reachable roles →
scoped physical keys, binder and evidence order, dispatch edges, Kotlin contract
deltas, runtime codes and required export links. Compare resolved contracts, not
raw resources, tokens or method bodies. Resolve each side's own ref/impl
relationship. Check higher-family assets against the lower-family clients they
can replace. Include the private stdlib's *portable obligations*, not its
private implementation. For each current and retained stdlib use, check
[the selected operation](../tests/roundtrip/metadata-inspector/StdlibPortableRoots.cs),
not just the existence of its key. A callable identity suffices for equality,
but access and invocation require a shipped target or an explicit compiler
route. Only the obligation crosses versions; the means of satisfying it
belongs to the candidate SDK. A change of role with identical parameter
types is a failure. Keep a human-readable diff. No build-time lookup into old snapshots
to choose a target. No automatic baseline refresh, wildcard suppression or
regeneration of old clients to make CI green.

**Executable check.** Share one small graph across cells. Produce the "old"
side once. Run each substitution in a fresh process with an explicit actual
reference/runtime graph. Verify loaded versions or hashes, not just stdout.

| Inputs | Distinct failure this catches |
|---|---|
| Frozen Kotlin and C# clients + frozen B + candidate stdlib | Missing helpers, boxing, reflection, suspension and runtime protocol drift |
| Same clients + rebuilt B + candidate stdlib | Changed CLR entry or hidden slot semantics; execute direct, virtual, interface, base and delegate calls, including old overrides |
| New driver + frozen implementer + rebuilt B + candidate stdlib | New abstract obligations, changed interface dispatch, failure to exchange values with the old implementation |
| Candidate compiler + frozen B through its ref and implementation images separately | Lost FIR links, annotation/argument facts, projected type, generic frame, or inline/default reader |
| Old inline B → A1, new C → B + A2 only | Foreign physical IDs leaking into persistent data; change A's body, reorder rows and introduce same-spelled decoys. Verify *which* target ran. Repeat for a field, inherited slot and a non-local return. |
| Actual old NuGet package → newer SDK app and ordinary CLR app | Transitive exact pins, wrong compile/runtime winners, leaked Toolchain/plugin; inspect resolved assets and nuspec |
| Lower family producer → own and higher runtime family | Link/constraint differences hidden by building everything for one target |

Use paired controls per **failure mode**, not per feature: a permissible
implementation change must pass and a violated obligation must fail for the
expected reason. Share the same graph. For example, use two equal-typed
sentinel arguments to a non-commutative default. Reverse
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
candidates and frontend/target-family changes, additionally consume a
[real DotKtX graph](../tests/packaged-sdk/abi-baseline/README.md#real-library-graph)
covering Coroutines, Compose and Serialization. For the first
baseline build that graph with the candidate. Only substitute previously
shipped packages built against a supported stable ABI. Run against candidate
assets before publishing replacements. No repeated
full downstream rebuilds, feed polling or permanent tests per bug report.

**Go/no-go.** The first stable release needs a reconciled inventory with no
unclassified dependencies or unverified obligations, an agreed policy, a closed
published vocabulary with a producer and readers for every retained field,
passing independent replacement probes, reproducible baselines and a gated
distribution transition. Later releases must check each profile according to
the [Kotlin import window](#kotlin-import-window) and pass cumulative CLR and
runtime compatibility checks. An incompatible change requires preserving
the old entry/reader, an additive opt-in surface, or a separate explicit
breaking decision. Shipping a regression and replacing the baseline is not a
decision. A future Kotlin bump must demonstrate FIR and executable imports
for fully supported profiles *before* adopting the frontend.
