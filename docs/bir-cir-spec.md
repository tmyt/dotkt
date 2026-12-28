# BIR/CIR specification

> NORMATIVE. This is the single source of truth for the BIR/CIR serialization format. Every layer
> (kotc emit / bir2cir consume+produce / ilemit consume / dll2klib carrier decoding / [KotlinBody] splice)
> implements to THIS. Earlier freeze proposals and producer/consumer audits are preserved in Git history.
> This is a same-toolchain internal ABI, not a compatibility promise across compiler versions.
> Keep it uniform, self-describing and codec-agnostic. **Types are nodes, not compound string tokens.**

## 0. Envelope & versioning

### In-memory phase graph

The generated C# lowering graph combines the schema's source and physical node
profiles. Its closed `k` dispatch states each node's executable roles. Fields are
typed and preserve absence, explicit null, and values while individual passes
establish their phase-owned facts; it is not a replacement for the kotc output
profile or the final CIR invariants. `sourceProperties` and `loweringProperties`
on model annotations specify intermediate facts omitted from final physical or
source-only profiles. `loweringSourceFields` marks deliberate source-vocabulary
retention where a final declaration field changes meaning. Generation rejects
unaccounted declaration type conflicts, untyped consumed node fields, and new
unaccounted alias-profile omissions. The current file/annotation input profiles
deliberately exclude physical assembly attributes and resolved attribute identity;
those are produced after the input frontier. No arbitrary field bag is part of the IR.

Input construction, suspend declaration inventory, source-default freezing,
source fact capture, and source-known inherited suspend forwarders own this
graph. The source declaration index is captured before these physical-only
forwarders are added. The remaining value-representation index retains the
original declarations' live occurrences and exact membership, not a frozen
signature snapshot or newly generated forwarding methods.
The owning module remains typed through local event-slot binding, collection
identity and pointer validation, source array/nested-type fact capture, inner
application projection, native event raises, and erased element/witness capture.
It then admits late physical native storage separately from original source
origins, closes bound-owned receivers, and normalizes repeated variance before
FBound captures its declaration and proof snapshots.
Override parameter shapes are captured before inner projection and associated
with the exact continuing method occurrences at the single projection below.
Remaining DOM-based passes currently receive a direct one-way
projection, including a numeric-token leaf adapter. This is an incremental
migration seam, not completion of #1414; it must disappear as owning passes move
to the typed graph. No enclosing graph is serialized and reparsed at that seam.

Final physical declaration synthesis (wide delegates and compiler metadata
attribute classes) constructs typed CIR directly. After exact member binding and
foreign-slot validation, source roots enter an owning typed graph once and remain
typed through physical value/storage coercion, function-signature completion,
ordered-operand normalization, final declaration validation, protected-region
transfers, canonical-type elision, metadata admission, variance resolution and
schema-generated CIR projection. Earlier DOM consumers of the physical result
oracle and native-local allocator remain at their own migration boundary; they
share the same scalar type policy rather than wrapping the typed suffix in DOM.
No final graph returns to DOM. When emitting a reference image, ilemit stubs
whole method bodies. It does not reinterpret executable CIR literals or
discard declaration signatures and opaque metadata.
The remaining intermediate DOM projection is still an unfinished migration boundary.

### BIR files

`kotc` emits `.bir.msgpack` by default. `-P plugin:dotkt:bir-format=json` selects
`.bir.json` for inspection. The standard Kotlin
argument parser handles this option in both direct invocations and `@argfiles`.
SDK projects use `DotKtBirFormat` (`msgpack` by default). Changing this frontend
output choice recompiles Kotlin and replaces the preceding BIR file cohort.

The selected top-level Kotlin `main` declaration carries `entryPoint: true`,
independently of its CLR name. For a suspend entry point, bir2cir places the
CIR marker on the synchronous startup method. The PE entry wrapper calls the
marked method; it does not look up a method named `main`.

Binary files start with the exact ASCII bytes `DOTKT\0BIR\0MSGPACK+DEFLATE\0`,
then the uncompressed payload length (four bytes, big-endian) and one raw
RFC 1951 DEFLATE stream containing one MessagePack map. Both Debug and Release
use fast compression (JVM `BEST_SPEED`, .NET `Fastest`). The in-memory BIR
encoder instead writes `DOTKT\0BIR\0MSGPACK\0` followed directly by the map.
The CLI selects JSON by suffix and distinguishes the two MessagePack frames
by header. A framing or decode failure does not retry another format.
Trailing values are invalid. Both writers use the
maintained logical schema and construct the same owning typed BIR, without a
JSON-text bridge. Existing explicitly frozen metadata text remains a text leaf;
opaque embedded payload bytes are transported without decoding or rewriting them.

Semantic literals retain signed/unsigned integer values and tagged IEEE bit
patterns, and use the shared UTF-16-preserving string codec. Optional fields keep
absent, explicit null, and value distinct. File transport does not select a CLR
representation or alter declaration identities and generic frames. Executable
attribute carriers retain their own explicitly declared codec independently of
the enclosing file format.

#### Hosting bir2cir

Reference the matching toolchain's `bir2cir.dll` and `DotKt.Ir.dll`.
`Bir2Cir.Lower` returns CIR model types defined in `DotKt.Ir.dll`.
Replace each former
`(Name, Content)` tuple with a `BirBuffer` specifying the actual bytes.
Inputs can mix formats in one application module; neither the name nor the
`release` argument selects a decoder.

| `BirFormat` | Buffer contents | CLI input |
| --- | --- | --- |
| `Json` | UTF-8 BIR JSON | `.bir.json` or `.json` |
| `JsonDeflate` | Raw DEFLATE of UTF-8 BIR JSON, no header or length | `.bir.json.deflate` |
| `MessagePack` | Uncompressed framed map as above | `.bir.msgpack` |
| `MessagePackDeflate` | Default kotc file bytes as-is, including header and length | `.bir.msgpack` |

```csharp
// kotcFile and inspectionJson are ReadOnlyMemory<byte> from two different inputs.
// compileReferences contains the same assembly paths as CLI --compile-refs.
var files = Bir2Cir.Lower([
    new BirBuffer("orders", kotcFile, BirFormat.MessagePackDeflate),
    new BirBuffer("tax", inspectionJson, BirFormat.Json)
], compileReferences, release: true);
foreach (var (name, model) in files)
    Consume(name, model); // typed DotKt.Cir.CirFileDeclaration, including synthetic files
```

Keep buffers stable until the call returns. Each call owns its decoded graph;
results are independent of subsequent calls. Calls are serialized, not reentrant.
Use distinct basenames for output keys: recognized input suffixes are stripped
and `.cir.json` is appended as a logical label, not a request to serialize CIR.
`Bir2Cir.Lower` itself writes no CIR files. The CLI writes CIR files, and the SDK
can export them explicitly. SDK JSON exports are uncompressed; see
[CIR files](#cir-files) below for export options.

For repeated application compilations with a fixed reference set, a host can
own a disposable reference snapshot:

```csharp
using var session = Bir2Cir.CreateSession(new BirLoweringOptions { CompileReferences = compileReferences });
var first = session.Lower(firstModule);
var next = session.Lower(nextModule);
```

Keep the reference files and their sidecars stable for the session lifetime.
Recreate the session when references, target runtime or options change. Each
call lowers exactly the supplied module, including after a failed call. No
previous inputs are merged. Each call has its own source declarations, binding
state and mutable result. Editing a returned CIR model cannot change later
results. Session calls share the same serialization and non-reentrancy rules
as one-shot lowering.

#### Hosting ilemit

Reference `ilemit.dll` and `DotKt.Ir.dll` from the same toolchain as
`bir2cir.dll`. Pass the entire result from `Bir2Cir.Lower`, including its
synthetic files, to the same emitter used by the CLI:

```csharp
// compileReferences is the exact target reference set required by ilemit.
// loweringReferences may also contain the compiler's compile-time stdlib twin.
var cir = Bir2Cir.Lower(buffers, loweringReferences, release: true);
IlEmit.Emit(cir, new IlEmitOptions
{
    OutputDirectory = outputDirectory,
    AssemblyName = "Orders",
    CompileReferences = compileReferences,
    Library = true,
    Deterministic = true,
    ReferenceAssemblyPath = Path.Combine(outputDirectory, "ref", "Orders.dll"),
    PortablePdbPath = Path.Combine(outputDirectory, "Orders.pdb"),
});
```

The implementation path is `<OutputDirectory>/<AssemblyName>.dll`. The
reference DLL and PDB are optional, must have distinct output paths, and
use the same reference declarations and symbol generation as the CLI.
The host process must run .NET 10.0.12 or later, regardless of the emitted
assembly's target framework. This is the same runtime requirement as the CLI.
The CLI's target framework/platform, runtime reference set, RID and RID
graph, and JIT metadata options have direct equivalents on `IlEmitOptions`.
An optional `AssemblyOptionsPath` takes the SDK's existing manifest (including
assembly version and metadata, managed and native resources, output kind and
determinism). With a manifest, its output kind and determinism take
precedence over `Library` and `Deterministic`; without one, those flags
default to false. Hosted emission does not create a runtime configuration
or deploy application dependencies.

The emitter borrows the inputs; keep the list, CIR graphs, and referenced
files stable until the synchronous call returns. It does not mutate them or
retain them between calls. A file class shared by several inputs is
coalesced at its first occurrence, with declarations appended in input
order. Empty file classes (including synthetic containers) stay independent.
Input names are diagnostic labels, not output paths or grouping keys. Calls to `Emit`
may run concurrently if each call has distinct output files and does not
write to another call's input files. Each call owns its metadata universe.

Failures throw exceptions (body emission adds the declaration and source or
logical input name to the message). `Diagnostic` optionally receives
progress, information and warnings as the call runs, plus trace messages if `Trace` is
enabled. The hosted emitter does not write to the console. Each output
file is replaced atomically, but a later failure may leave earlier
outputs in place. Hosts that need all-or-nothing publication should emit
into a staging directory and publish only after success.

### CIR files

`bir2cir --cir-format=json` emits `.cir.json` for inspection.
The default (`--cir-format=msgpack`) emits `.cir.msgpack`, read directly by `ilemit` into the
same typed declarations and executable records. Files start with the ASCII bytes
`DOTKT\0CIR\0MSGPACK+DEFLATE\0` and use the same length and raw DEFLATE framing
as BIR. The in-memory encoder writes `DOTKT\0CIR\0MSGPACK\0` followed directly by
one MessagePack value with the schema's logical string keys and discriminators.
The frame identifies artifact kind and
codec, not an internal ABI compatibility version. Trailing payloads are invalid.
The file suffix selects the reader; binary failure never retries JSON.
The SDK passes typed CIR from lowering directly to emission in one MSBuild
task. It does not write or read CIR files by default. Set
`DotKtCirFormat=json` or `DotKtCirFormat=msgpack` explicitly to export the same
models used by the emitter. The default export directory is `cir` under the
inner build's intermediate directory (configuration, target framework and
runtime identifier where applicable). If overriding it with
`DotKtIntermediateCirPath`, choose a separate path for each project and inner
build. The SDK tracks its exported files: changing format, disabling export,
and cleaning remove files from the previous export, not unrelated files.
Export refuses to overwrite a file it does not own. Changing export options
reruns the backend without recompiling unchanged Kotlin.

Optional fields preserve absent, explicit null (only where allowed), and value.
Opaque byte payloads use MessagePack binary, integral/floating-bit values retain
their declared widths, and text uses the shared UTF-16-preserving string codec.
Neither codec reconstructs semantics or changes the physical CIR contract.

### File facade ownership

BIR `fileClass` identifies the source file facade group. When the nominal
facade name coincides with a Kotlin classifier, kotc uses the distinct
`<file-facade>:<nominal-name>` owner in the root and its uses. Before capturing
module scopes, bir2cir assigns that facade group an unused CLR name and
rewrites its exact owner references, including uses in saved defaults. CLR
owner slots in CIR contain the physical name. Executable carriers and projected properties
retain the producing assembly when they refer to its facade across DLLs.

### Kotlin declarations, annotations and aliases

The private embedded `DotKt.KotlinMetadata` resource carries the serialized FIR KLIB header and
package fragments, including aliases in files with no executable declarations. The second
element of the envelope is the list of supplemental callable MethodDef operands.
This is a DotKt MessagePack envelope, not a standalone KLIB. `bir2cir` supplies a
CIR `linkedResources` entry with its bytes, definition keys and byte offsets.
`ilemit` patches the little-endian CLI tokens independently for each output image
before applying the Release compression policy below. A single leading byte
identifies plain bytes (0) or raw DEFLATE (1). The name is reserved. Reference
assemblies retain this resource but not user resources. There is no separate
callable, alias or source-annotation attribute.

KLIB declaration sites distinguish properties, accessors, parameters and enum entries.
The source signature and its annotations belong to FIR even when a plugin rewrites the
physical method. The declaration operand links to that selected MethodDef, not to a
name or an overload description. `dll2klib` supplies the source view and qualifies the
operand with this image's module identity for the consuming build. Hidden plugin
parameters are not source indexer arguments. If getter and setter cannot share a CLI
Property signature, the producer keeps their MethodDefs and their explicit association.
The consumer's IR plugin supplies its ABI arguments; readers do not recover them
from names. Physical CLR annotations remain on their native declaration sites.

KLIB TypeAlias rows retain the frontend's classifier identities, variance, nullability,
type parameters, underlying and expanded types, and annotations. Kotlin function types
in these rows are not CLR delegates. Non-public visibility is not promoted and imported
aliases are not re-exported.

There is no runtime alias TypeDef, dummy class, or type-forwarding/legacy recovery path. The stdlib marker
continues to exclude its DLLs from projection because its dedicated frontend KLIB owns `kotlin.*`.

### Carrier envelopes
- `KotlinStdlibCallableAttribute()` identifies Kotlin callable entries (including constructors)
  only in the reference stdlib. The ordinary module's FIR links and supplemental entry operands,
  the separate stdlib twin map and the ABI differences below do not serve as this marker.
- `KotlinDotKtAbiAttribute(string codec, byte[] content)` records the TypeDef's residual ABI decisions
  as an integer-key MessagePack map. Key `0` is the optional role (1 unlinked authored, 2 stdlib reference implementation,
  3 materialized file facade); key `1` is the optional flags mask (Object 2, Value 8,
  ConstructedDispatch 32, IndependentFrame 64); key `2` is the source visibility delta in Kotlin vocabulary;
  key `3` is the captured outer type parameter prefix for `inner` (zero and absence are distinct).
  Key `7` links a static host to its actual generic owner TypeDef. It supplies a logical spelling
  only if it is not supplied by the owner's FIR row. Widened visibility belongs to the nested
  declaration itself. The runtime stdlib retains only authored ownership and needed
  representation, enum and singleton endpoints from this record. dll2klib retains
  an internal classifier in the dependency KLIB with Kotlin internal visibility: IR plugins can
  inspect its declaration, while ordinary non-friend Kotlin source cannot access it.
  An authored nested classifier with CLR `NestedAssembly` access needs no carrier for `internal`.
  Top-level `NotPublic` cannot distinguish Kotlin `internal` from `private`.
  Ordinary CLR declarations retain their ECMA-335 accessibility projection.
  In a hierarchy delta, `firParents` maps the base (0) and interface positions (1 onwards)
  to zero-based supertype positions on the linked FIR class. Only the other type expressions
  are stored literally. `interfaceRows` pairs the resulting interface corrections, including
  those supplied by `firParents`, with zero-based direct InterfaceImpl ordinals of this TypeDef.
  Several corrections may replace one row. A source-only edge uses -1. Apply the correspondence
  before any interface filtering or ancestor expansion, never to a reflected transitive list.
  Value storage records the selected field and optional getter, not
  another copy of the linked underlying property name.
- The same attribute on a MethodDef or FieldDef uses a member schema. Keys `0`–`4` describe flags,
  source visibility, origin, bounds and suspend result. Key `20` holds optional callable deltas.
  FIR links and supplemental MethodDef operands identify ordinary declarations by token, not by attribute presence.
  Flags 1 and 2 distinguish explicit physical parameter roles from a non-positional
  signature: a changed receiver/context position need not change the generic frame.
  Flag 4 selects a suspend entry when not already supplied by FIR. Flags 16 and 32
  preserve open/abstract exposure on a forwarding entry, and 64 marks an inherited
  public declaration that must not be projected as an additional Kotlin member.
  Flag 128 uses the name of the exact generated-entry target, not its signature or frame.
  Flag 256 places the companion receiver on the selected extension host, not in the logical argument list.
  bir2cir captures non-public
  source visibility before representation changes, separately makes `@PublishedApi internal` declarations
  CLR-public, and preserves the corresponding source access on replacement entry points.
  A linked FIR declaration already gives the visibility (including a property exposed as a field)
  and modality. Only remaining differences need a delta. Flag 8 records that lowering omitted
  the linked companion receiver; its type and callable name and kind stay in FIR. The
  carrier and the declaration's signature, generic constraints and inline metadata survive reference-body stripping.
  An override inherits a selected slot's public CLR accessibility through its exact frontend declaration identity,
  not by repeating the base declaration's annotation. The full override closure makes this independent of source
  order; a newly introduced setter over a `val` has no inherited setter declaration and is not widened with its getter.
  In key 2, the implementation target and the spelling operand are independent.
  An implementation-only edge does not name the bridge as a source declaration.
  A bound row replaces the entire bound list, including when it clears it. Compare with
  the linked FIR row first; without one, the selected GenericParam supplies its direct
  constraints. Matching variable indices alone cannot identify a binder.
  The logical suspend result may refer to
  the same MethodDef's original return fact only when its occurrence and binder are preserved; it is distinct
  from both the Task return and a slot whose value is itself a suspend function.
- **STATUS (#37 m6): LANDED.** The carrier attributes stamp `(string version, byte[] content)`. `version` is a
  codec identifier: `dotkt-abi/1` for CLR binding deltas,
  and `bir-msgpack/1` for executable BIR. Each uses MessagePack. In an embedded graph, type snapshots, bounds and
  frames are MessagePack maps or arrays, not strings containing JSON. Kotlin string literals keep
  their original contents even when they look like JSON. This does not change the inter-stage BIR
  file codec. Scalar CLR markers and external attributes are not BIR.
  For class-backed enums, erased name and ordinal reads dispatch through compiler-generated
  interface methods to the selected fields. Only static `values` and `valueOf` use the exact
  method names in `KotlinEnumRuntimeApi`. Neither path loads a compiler codec.
- `dotkt-abi+deflate/1` and `bir-msgpack+deflate/1` each carry one complete raw RFC 1951 DEFLATE stream of the same MessagePack bytes,
  without a zlib/gzip wrapper, dictionary or shared assembly table. It is an explicitly registered codec;
  readers require stream completion, no trailing compressed data and no trailing decoded MessagePack value.
  Compression quality is an encoder policy, not a logical schema or codec version. Compressed JSON codecs
  are comparison baselines only and are not registered production formats.
- At final attribute projection, `bir2cir` selects compression for the **produced library's** Release
  configuration (`--configuration Release`, forwarded from MSBuild). Default/non-Release builds retain
  uncompressed MessagePack and skip compression attempts. Release skips payloads below 128 bytes and
  uses DEFLATE Optimal only when it saves at least 32 bytes and 10%, including the extra codec-ID bytes.
  The actual selected codec ID and bytes are emitted together. Captured bodies and nested opaque bytes
  remain unchanged; `ilemit` does not interpret or decompress them. Inter-stage BIR/CIR files are unaffected.
  Reader dispatch depends solely on the declared codec, so Debug consumers can use Release dependencies.
- The selection experiment on the `b7a405a5` stdlib's 2,404 actual inline/default attributes measured
  12,226,502 bytes for JSON and 9,040,041 for MessagePack. With the same independent per-attribute
  compression, JSON+DEFLATE/JSON+Brotli Optimal measured 2,313,365/2,342,955 bytes, and
  MessagePack+DEFLATE/MessagePack+Brotli Optimal 2,326,265/2,354,402 bytes. MessagePack DEFLATE
  Optimal encoded that corpus in about 72 ms; Brotli SmallestSize reached 2,077,454 bytes in about
  7,206 ms. The chosen threshold retained the useful savings while skipping 438 compression attempts.
  Size-only DLL rewrites measured a 50.68% reference-DLL reduction but a 2.67% Toolchain nupkg increase
  relative to the equally rewritten uncompressed control: outer ZIP compression can exploit repetition
  between uncompressed attributes. This policy favors DLL/expanded size rather than download size.
  With the selected fallback policy, the strict runtime reader decoded the same corpus in about 26 ms
  with about 22 MiB of managed allocation for transport buffers/output, excluding BIR parsing and the
  already-materialized input corpus. These are reference measurements, not performance guarantees.
- Readers dispatch on the declared codec. Source file formats and diagnostic JSON views are independent
  of embedded transport; no reader guesses an attribute's format from its content.
- MessagePack scalar strings use UTF-8 unless the logical UTF-16 value contains a lone surrogate. Such strings
  use extension type `1`, whose payload is the complete sequence of little-endian 16-bit code units. Map keys
  retain their logical names; integer signedness/width and raw floating-point bits remain schema-owned facts.
  Dispatch uses the declared codec, never content sniffing or a fallback from one codec to another.
- `KotlinBodyAttribute` carries executable bodies, including inline functions and constructor adapters.
  `KotlinDotKtAbiAttribute` carries non-native slot facts on the corresponding Param
  (including sequence zero), or inside its FieldDef binding. A Property uses its selected
  getter result or setter value via MethodSemantics, not a duplicate slot. The integer-keyed slot record
  stores the declaration parameter role (0), a local TypeNode pool (1), references for the exact source type (2),
  pre-erasure suspend function type (3), and nullable-generic erasure (4), plus residual context arity (5),
  bottom return (6) and function receiver (7) when they are not structural. Distinct roles can point to the same
  node, but their presence means different things. A type reference is a non-negative pool index,
  `-1` for the selected CLI slot itself (same field or same method and sequence), or
  `[inFir, position]`: position 0 is the result and 1..n are parameters in the selected FIR
  declaration's entry view or, if `inFir` is false, its lowered callable signature. A receiver
  explicitly placed off the argument list has no position in the entry view. Never search both.
  Native signatures and NRT annotations are independent.
  A constructor adapter lets a consuming
  `bir2cir` lower an adapter such as `(cause)` to the exact physical `(message,cause)` constructor without recovering
  semantics from a name or choosing a same-arity CLR member. The payload carries
  `{parameters,signature,statements,arguments,terminalSignature}` in BIR vocabulary. `statements` is the ordered
  evaluation prefix authored by constructor delegation; a consumer substitutes its materialized source arguments
  and executes that prefix before evaluating the terminal physical constructor argument vector.
  Constructor adapters use the owning `birConstructorAdapterPayload` profile, generated JSON/MessagePack codecs,
  and independent materializations. Their complete attribute applications are attached when the source snapshot
  is captured; executable bytes are opaque to subsequent representation passes. Producer source positions are
  hidden only in the outgoing snapshot, including defaults nested inside it.
  `bir2cir` encodes carriers at their owning capture/metadata boundary and `ilemit` emits the supplied
  attribute applications. The `bir2cir` cross-module splice and `dll2klib` decoders use the same codec.
- In opaque inline and default executable payloads, a type with `producerRelative: true`
  names an exact TypeDef in the assembly carrying the attribute. The producer binds that metadata name
  from its own type placements; the reference reader replaces the relative scope with the attribute's
  defining assembly before the body is spliced. Types declared by the copied body itself remain local to
  that body, and lexical type variables are not assembly references. Embedded default expressions use the
  same binding. Inline payloads can carry executable `parameterStorage` and `dispatchType` separately
  from `params`, which retain the source signature used for declaration selection.
- In published Kotlin signatures and hierarchy metadata, `producerRelative: true` instead
  scopes a semantic classifier to the assembly carrying the attribute. Its Kotlin arguments and
  classifier path stay semantic; the metadata reader supplies the producer's authority when exposing
  the type to lowering or projecting it into a KLIB. A consumer's local namesake cannot claim it.
  The canonical stdlib's unscoped scalar and array vocabulary remains unscoped, as it is in BIR.
  A projected method plan's facet bounds are physical constraints: there an application module marks
  every TypeDef it emits, synthesized star-projection carriers included, with the same flag.
- A decoded `[KotlinBody]` content is the current payload object
  `{v:1,fqn,owner,fileClass,recv,static,typeParams,params,ret,body,lifted}`. The numeric `v` identifies the inline
  payload contract independently of the carrier's `codec/schema-version` identifier (`bir-msgpack/1`). `body` is the raw BIR body.
  `lifted` is the transitive closure of executable-body lifts (`payloadLift:true`) reached by selected,
  producer-local delegate or static call edges from `body`. Every entry carries its declaration ID,
  `generated:true`, `static:true`, `params`, `ret`, and `body`. A separately owned compiler-generated
  assembly method is not an executable-body lift, regardless of visibility or spelling.
  At a cross-module splice, bir2cir re-hoists the complete `lifted` set into the consuming file class under
  fresh names and rewrites the delegate edges before normal lowering. Same-module splices use the original
  declarations. Carried edges keep their selected ID, method name and owner in step when relocated.
  Readers consume the current `v:1` shape directly; compiler artifacts with another shape are outside
  the supported input set, with no compatibility translation or dedicated rebuild guidance.

## 1. Type — the universal type representation (FULL structured, no exceptions)

A `Type` is ALWAYS a JSON object with a `t` discriminator. **There is no bare-string type.** Readers
`dispatch(t)`; they never split/scan a string. `T` below denotes a nested `Type`.

| `t` | fields | Kotlin meaning | replaces (old string token) |
|-----|--------|----------------|-----------------------------|
| `fqn` | `name:string`, `args?:[T…]`, `classifier?:{packageName,ownerPath,name}` | a named type, optionally carrying the Kotlin source classifier path | plain FQN, `clr:`, `clrg:Name[..]`, `@Name`/`@Name[..]`, primitive shorthand (`int`/`string`/`void`/`object`/…) |
| `tv` | `scope:"type"\|"method"`, `i:int`, optional BIR `definitelyNotNull:true` | a type variable — `scope` is the CLR generic-param SPACE, `i` the owner-local positional index | `gp:X` (name-keyed, space-blind) |
| `star` | — | a Kotlin `*` projection; preserved in BIR so bir2cir can choose a provenance-backed CLR existential representation | no CIR form |
| `projection` | `variance:"in"\|"out"`, `of:T` | a Kotlin use-site `in T` / `out T` projection; preserved in BIR so bir2cir can choose a CLR-safe representation | no CIR form |
| `fn` | `suspend:bool`, `ret:T`, `params:[T…]`, `recv?:T` | a Kotlin function type; `suspend` is a flag, `recv` = extension receiver. Physical delegate slots in CIR name a CLR declaration instead. | `func:ret:args`, `sfunc:ret:args` |
| `nullable` | `of:T` | `T?` (NRT-annotated nullable, `NullableAttribute`=2) | `nullable:X` |
| `oblivious` | `of:T` | `T!` — an NRT-*oblivious* flexible type `(T..T?)` (`NullableAttribute`=0); the CLR term, not the Kotlin-consumer "platform" name | the META `!` platform suffix |
| `array` | `elem:T`, `rank?:1..32`, `sizes?:[int…]`, `lowerBounds?:[int…]` | `Array<T>`; an absent `rank` is the SZ vector `T[]`. A **CIR-only** stated rank names the general ECMA ARRAY: ≥2 is `T[,…]`, and 1 is the non-vector `T[*]`, a distinct type from `T[]`. Exact CLR signatures may carry both ArrayShape vectors; these are not value-flow facts. | `array:X` |
| `byRef` | `of:T` | a CLR by-ref `ref T` | `byRef:X` |
| `ptr` | `of:T` | **CIR-only**: a CLR unmanaged pointer `T*`; BIR uses the semantic `kotlin.clr.ClrPointer<T>` vocabulary | no old physical form |
| `fnPtr` | `cc:byte`, `genericArity:int`, `requiredParams:int`, `ret:T`, `params:[T…]` | **CIR-only**: exact ECMA function-pointer header and callable signature; nested modifiers remain attached to their signature positions | — |
| `mod` | `req:bool`, `m:T`, `of:T` | **CIR-only**: an ECMA custom modifier (II.7.1.1) at its signature position — `req` selects modreq from modopt | no Kotlin form |

Notes:
- **Kotlin classifier identity.** The BIR `fqn.classifier` is the exact Kotlin package name, ordered enclosing
  class names (empty for a top-level class), and simple class name from the frontend's ClassId. Kotlin type carriers preserve it even when CLR
  representation changes or erases the type. It is not a physical type or member signature and does not change
  the lowering lookup key `fqn.name`. dll2klib uses the classifier's stated package/class boundary directly.
- **The three CIR-only ECMA signature carriers** (`ptr`, `mod`, `array.rank`) allow CIR to spell physical shapes
  that kotc does not own. A §2.2.2 `memberRef` must describe any signature the *target metadata* can declare;
  `ptr` additionally represents ordinary values whose BIR type is the semantic `kotlin.clr.ClrPointer<T>` carrier.
  `mod` also appears in CIR MethodDef parameter/return signatures and their exact local call, MethodImpl,
  property-accessor and event-accessor linkage descriptors. It is not a local-variable storage annotation.
  kotc MUST omit all three physical nodes, and the validator refuses them in BIR. Dropping them is not neutral:
  `T*` degrades to the FQN string `"System.Int32*"`, an identity naming no type; `T[,]` and `T[*]` collapse
  onto `T[]`;
  explicit array sizes and lower bounds distinguish physical declaration signatures even when the array values
  have the same rank and element type, including an empty lower-bound vector versus explicit zeros;
  and `void V(in DateTime)` becomes indistinguishable from `void V(DateTime)`, since `modreq(InAttribute)` on
  a by-ref parameter is the only thing separating them. Each is a way for two distinct members to look like
  one, which is exactly what a resolved reference must never allow.
- **No CLR-resolution marker in kotc output.** kotc emits `{t:"fqn",name:"kotlin.Int"}` — the *identity*
  only. bir2cir DERIVES the CLR form (primitive opcode, generic construction, referenced-type resolution).
  `clr:`/`clrg:`/`@`/shorthand are DELETED; the resolution decision lives below the kotc boundary.
- **`tv` is scope-tagged + positional**, killing the `gp:`-name remap (`CanonSig`/`FindReflectedMethodBySigLoose`
  deleted). `scope:"method"` → the method's own generic params (CLR `!!i`, `GenericMethodParameter`);
  `scope:"type"` → the enclosing TYPE's generic params (CLR `!i`, `GenericTypeParameter`), where `i` is
  FLATTENED over the nesting chain (a nested generic type repeats its enclosing types' params — kotc computes
  the flattened type-index, as it already does). The two spaces are DISTINCT on the CLR; a single flat index
  conflating type+method is a Reflection.Emit bug (Codex-confirmed), so `scope` is MANDATORY. bir2cir/ilemit
  map `scope`+`i` straight to `!i` / `!!i`.
  In BIR `definitelyNotNull:true` qualifies a use of that variable (`T & Any`), not the declaration
  or its bound. A substitution retains the qualification on another variable, or removes the
  replacement type's outer nullability without changing its nested type arguments. The qualification
  is distinct from an unqualified use and from the `nullable` and `oblivious` annotations. It does
  not change the CLR parameter identity.
- In the compiler stdlib build only, a Kotlin built-in declaration may carry
  `stdlibType` (`sequence` on an interface; `ubyte`, `ushort`, `uint`, `ulong`,
  `ubyteArray`, `ushortArray`, `uintArray` or `ulongArray` on a class)
  or `stdlibFactory: "arrayOf"` on a function. The role belongs to the selected declaration,
  never to a use or an overload set. bir2cir consumes it to establish type aliases,
  unsigned array views and allocation bindings before lowering. Neither CIR nor a
  client KLIB needs the role.
- `fn` subsumes both plain and suspend function types; the H2 position metadata is just an `fn` with
  `suspend:true` in a param/return/field slot — no separate `sfunc:` token, no `BirTokenToMeta`.
  kotc BIR contains only that Kotlin function shape and MUST omit `clr`. During type lowering bir2cir
  records the `clr` delegate family on the lowered shape: `System.Action` for a void return and arity 0–16,
  `System.Func` for a value return and arity 0–16, otherwise
  `DotKt.Runtime.CompilerServices.KAction`/`KFunc`. Arity includes an extension receiver.
  A physical CIR slot carries the selected nominal CLR type, not an `fn`. Source metadata may still
  carry `fn` without describing an emitted signature. ilemit never chooses the delegate family.
  The stdlib builds also receive CIR-only `kind:"delegate"` type declarations for the selected wide family.
  Such a declaration carries its exact arity-qualified CLR metadata name, type parameters and variance, `params`,
  and `ret`; ilemit maps that physical declaration to the conventional `MulticastDelegate` `.ctor`/`Invoke`
  metadata without choosing any Kotlin ABI fact. kotc never emits this declaration kind.
  A CIR type-parameter descriptor may additionally carry
  `specialConstraints:["class"|"struct"|"new"|"allowsRefStruct"]` when
  bir2cir copies the exact CLR constraint flags of a referenced classifier onto a C# 14 static-extension grouping
  and its implementation wrapper. These are physical CLR facts; kotc does not author them, and ilemit stamps them
  one-to-one alongside the descriptor's structured `constraints`.
  kotc constructs each `callInstance` with a single applied target. A Kotlin
  declaration ID can carry a native key as a witness; a native selection
  without a Kotlin ID requires its own open key. Without either, the target
  must carry selected inherited edges, an await or iterator protocol, or an
  explicit universal object slot. A projected spelling alone is not a target.
  JSON and MessagePack (including embedded bodies) require a single `target`
  record. Its `kind` is `kotlin`, `native`, `inherited`, `await`, `iterator`
  or `objectSlot`. The applied `ownerType` and all selection facts belong to
  that record. The receiver, argument and dispatch facts remain on the call;
  `method` is not an alternative selector. Physical CIR has no source target.
  For an inherited Kotlin `super` call, `sig` describes the overload in the
  accessed view, whereas `memberOwnerTypeParams`, `memberMethodTypeParams`,
  `memberSignature` and `memberReturnType` describe the selected implementation
  in its own open frame. For `Middle<A, B> : Base<B>`, the same parameter can
  therefore be `type[1]` in the view and `type[0]` in the member descriptor.
  A `callStatic` likewise has one required `target` in both codecs. Its
  `kind` is `kotlin` (declaration ID, optional native witness), `native`
  (open native method key), or `await` (protocol and result; an associated
  Kotlin ID is not a second dispatch choice). Use either `ownerType` or
  `owner`; only explicit `owner:null` may carry a top-level `calleeOwner`.
  A projected member and an Any-slot marker describe the selected declaration;
  neither selects one. Argument vectors and result stamps stay on the call.
  A trusted stdlib top-level extension function or accessor declared on the
  built-in `Collection<*>` has `collectionReceiverView:true` on its BIR
  declaration. Each selected static call, inline call, and reference wrapper
  supplies its caller-frame `collectionReceiverView` type: the receiver's
  Kotlin `Collection<E>` application before conversion to the declared star
  receiver, or `Collection<*>` when the element view is unknown. The view is a
  source operation fact, not an extra Kotlin parameter, receiver conversion,
  or declaration selector. bir2cir consumes it for physical lowering.
  In an embedded body only, bir2cir may publish a `bound` target containing
  the exact external `memberRef` of a generated call instead of a source
  choice. A live local definition or slot is not a portable target.
  `bir2cir`-generated constrained calls keep the storage address type
  (`recvType`) separate from the applied declaration in `target.iface`.
  Their target is a Kotlin declaration ID, an open native method key, a
  live local definition, or an exact external instance method reference.
  Embedded bodies may carry the source selection or the reference but not a
  live definition or allocated local slot. CIR retains the physical link
  and exposes its applied owner. This does not introduce a kotc operation;
  see the [constrained dispatch design](design-constrained-call-selection.md).
  The BIR expression `functionInvoke` selects the Kotlin built-in function
  operator. Its `invokedType` is the applied Kotlin `fn` (including its suspend
  kind), `recv` is the function value, and `args` supplies one argument per
  input, including the extension receiver. It has no method selector.
  A nominal member named `invoke` retains its own selected declaration.
  BIR `irOperation` identifies a compiler operation by the Kotlin IR built-in
  symbol, not a static callable name. Its ordered `args` carry two operands
  for equality and comparison, one for data-class array content operations,
  and none for `noWhenBranchMatchedException`. When IR leaves a smart-cast
  operand at a wider declared type, kotc records the selected built-in's
  required primitive type with a BIR cast on that operand. The other operand
  need not reveal the comparison type. `irOperation` has no declaration selector;
  bir2cir lowers it before CIR. A same-named declaration is an ordinary call.
  BIR `primitiveOperation` carries a selected built-in Kotlin primitive
  operation (`op`, `ownerType`, parameter types `sig`, result `ret`) and its
  `recv` and `args`. Direct calls and callable references share this form.
  Selection does not depend on whether the frontend has a source body.
  Other stdlib declarations remain selected calls; only the exact
  declaration can authorize operator lowering. A missing call selector
  never denotes a primitive operator. bir2cir consumes the operation before CIR.
  A CIR delegate construction names the applied delegate type in `funcType` and
  selects exactly one constructor: `delegateCtorRef` for an external member or
  `localDelegateCtorIndex` for a definition on that local type. Invoke likewise
  selects either `invokeRef` or `localDelegateInvokeSlot` on the stated type.
  Missing references do not select a local member.
  BIR `newClosure` is lowered to a `newBoundDelegate` whose receiver allocates the
  exact local closure constructor. The function pointer names the synthesized
  method definition on the same applied type; ilemit does not resolve `invoke`
  by name.
  Static calls, instance calls, constrained calls and delegate bindings carry exactly one
  local `localMethodDefinitionSlot` or external `memberRef`. The receiver,
  constructed declaring type and method arguments are separate from that
  selection. Materialized local progression loops carry the exact getter
  slots (`firstSlot`, `lastSlot`, `stepSlot`) under one `accessOwner`.
  **A Kotlin function shape and a CLR delegate slot are distinct.** BIR can carry the structured `fn` in
  `funcType`. bir2cir lowers its shape and selects the exact CLR delegate declaration, including any
  extension receiver and physical type arguments. A suspend function in an ordinary value slot can erase
  to `object`; the sequence/iterator closure path still uses a delegate.
  In CIR the delegate slot uses a nominal `fqn`, with its declaring scope for an external TypeDef.
  This applies to compiler-selected carriers and user-selected nominal CLR delegates alike.
  A construction names its constructor; `delegateInvoke` and `newArrayInit` get their callable signature
  from the selected `invokeRef`, not from the type arguments of the delegate. A same-named delegate in
  another assembly cannot supply that reference or share its CLR encoding helper.
  A Kotlin fun-interface implementation carried by BIR `newSam` becomes an ordinary CIR `new`.
  It carries the selected local constructor ordinal, applied owner, and capture parameter types.
  For local and imported Kotlin fun interfaces a literal supplies the implementation body directly;
  a function value or callable reference is captured once and invoked by the implementation.
  A nullable conversion evaluates the operand once and passes null through without constructing
  an implementation or adapter. Only the non-null branch converts to the underlying interface.
  A non-literal SAM conversion to a native projection is a BIR `samConvert` expression with its frontend-selected interface
  in `type`, operand function type in `funcType`, and the operand in `e`. The conversion is independent of operand
  replacement during inline expansion, call evaluation and suspension lowering. bir2cir realizes it when the
  selected interface is physically a CLR delegate. Callable constructions may be retargeted; an existing function
  value is evaluated once and captured by an adapter with the exact nominal delegate signature. Its body forwards
  arguments and results across their physical representation boundary. `samConvert` never reaches CIR or ilemit.
- **Nullability is TRI-STATE, named with the CLR/Roslyn vocabulary** (`NullableAttribute` 1/2/0 =
  not-annotated / annotated / **oblivious**). A reference type is one of three states, each a COHERENT node
  naming its own CLR state (the representation must NOT collapse oblivious to nullable — that breaks overload
  resolution + null-safety on every un-annotated BCL member):
  - **not-null `T`** — the BARE type node (no wrapper). Default.
  - **nullable `T?`** — `{t:"nullable","of":T}` (NRT-annotated nullable).
  - **oblivious `T!`** — `{t:"oblivious","of":T}` — a flexible type `(T..T?)`; the frontend/`ConeFlexibleType`
    decides null-safety per use, exactly as Kotlin treats un-annotated Java. `oblivious` is the CLR/Roslyn term
    for `NullableAttribute`=0, NOT the Kotlin-consumer "platform" name — the node states the .NET metadata's
    actual annotation, not how a consumer treats it.
  This is ONE tri-state model shared by BIR and META: **kotc BIR emits not-null + nullable + oblivious** —
  `{t:"oblivious"}` IS produced for a platform/flexible type `T!` (`(T..T?)`), i.e. a reference-KLIB-projected
  `[MaybeNull]`/un-annotated .NET member (`ThreadLocal<Int>.Value`, #8). Fir2Ir attaches the
  `@kotlin.internal.ir.FlexibleNullability` marker onto the flexible IR type (kotc installs the
  `JvmIrSpecialAnnotationSymbolProvider` — see `ClrCliPipeline`), and `BirEmitterTypes.birType` reads it to emit
  `{t:"oblivious"}` instead of collapsing the flexible type to a plain `{t:"nullable"}`. **bir2cir lowers it to the
  BARE inner** (a value `Int!` → bare `int32`, default `0`; a reference `String!` → a bare NRT-oblivious ref) —
  NEVER a `Nullable<T>` wrapper; ilemit has no oblivious case, so the wrapper must not survive bir2cir. A genuine
  user `Int?` (no marker) stays `{t:"nullable"}` → `Nullable<Int32>`. `dll2klib` encodes all three states in
  standard KLIB type metadata (a .NET member with no `NullableAttribute` gets flexible lower/upper bounds).
  `oblivious` is a coherent sibling node (each state names itself), NOT a `nullable`-node refinement flag —
  additive per principle 3. **STATUS (#48): FOLDED — landed.** The old duplicate nullability encodings — the type
  wrapper AND the separate decl-level `"nullable":true` / `"retNullable":true` flags — have collapsed onto the Type
  node: **kotc BIR emits `{t:"nullable","of":T}` UNIFORMLY** for value AND reference AND type-variable `?` (the
  decl-level scalar flags are RETIRED — a type's nullability lives on its Type node, nowhere else). The value-vs-
  reference split is derived BELOW the kotc boundary, on the tri-state model where `{t:"nullable"}` means
  "NRT-annotated nullable" (`NullableAttribute`=2):
  - **bir2cir** (`DeclNullableFlags` → `ReferenceNullableStrip` → `BirTypeLowering`, in that order, all on the
    semantic tree): `DeclNullableFlags` walks each decl slot's Type node and emits the flattened `NullableAttribute`
    byte array (`nullableFlags` on a method/constructor param, field or property; `retNullableFlags` on a method
    return) — the NRT byte-walk now derives from the **type node**, not a flag. `ReferenceNullableStrip` then removes
    EVERY reference
    `{t:"nullable","of":<reference>}` in ANY position (decl slots, owner generic type-args, `argTypes`/`typeArgs`,
    expression `cast`/`type`), leaving a bare ref type (ilemit's `MapType` asserts a VALUE inner, so no reference
    `Nullable<>` may reach it); a VALUE `{t:"nullable","of":<value/struct/enum>}` is KEPT as the structural
    `System.Nullable<T>`. An **unconstrained `T?`** (`{t:"nullable","of":{t:"tv"}}`) erases to `object` in every
    value-holding position (return / field / local accumulator / safe-call & delegate-invoke temp / forEach loop-var
    over a `<T?>` source) — the one CLR rep that carries a real null for BOTH a value and a reference instantiation —
    EXCEPT a top-level generic **param** `T?`, which is kept as the bare `T` + its NRT byte so a reference KLIB round-trips
    the type-param identity (`orDefault<T>(x: T?)`, not a `T`-less `Any?`).
  - **ilemit** (`MapNullable`): a value `{t:"nullable"}` realizes `System.Nullable<T>` (via `TypeBuilder.GetConstructor`
    for an emitted-value-type inner — `EmitNullableCoerced`); a reference is the bare type; the scalar `nullable`/
    `retNullable` reads are retired. ilemit does NOT read `nullableFlags`/`retNullableFlags`: bir2cir's
    `RoundtripMetadata` folds them into the decl's `attrs`/`retAttrs` as a plain `NullableAttribute` entry, which
    ilemit stamps through its generic attribute path (dll2klib projects it into KLIB metadata). The value-vs-reference
    decision is `IsValueType` + generic-constraint driven, per the tri-state model — never a hardcoded FQN set.
- Examples:
  - `kotlin.Int` → `{"t":"fqn","name":"kotlin.Int"}`
  - `List<Int>` → `{"t":"fqn","name":"kotlin.collections.List","args":[{"t":"fqn","name":"kotlin.Int"}]}`
  - `(Int)->String` → `{"t":"fn","suspend":false,"ret":{"t":"fqn","name":"kotlin.String"},"params":[{"t":"fqn","name":"kotlin.Int"}]}`
  - `suspend Foo<T>.()->T?` → `{"t":"fn","suspend":true,"recv":{"t":"fqn","name":"Foo","args":[{"t":"tv","scope":"type","i":0}]},"ret":{"t":"nullable","of":{"t":"tv","scope":"type","i":0}},"params":[]}`

### Physical CIR attributes and parameter constants

CIR attribute applications carry `attr`, the constructor argument types and values, and exactly one
selected constructor: an external `memberRef` or a `localCtorIndex` in the emitted attribute TypeDef.
The local constructor declaration supplies the physical types for its encoded arguments;
the argument types never select another MethodDef. Each named argument
states `kind` (`field` or `property`), `name`, physical `type`, and `value`. Applications occur on
assemblies, file/type declarations, methods, constructors, return positions, parameters, fields,
properties, and enum entries; delegate declarations also carry parameter and return metadata.
bir2cir projects these declaration-owned sites explicitly, after the complete emitted declaration set
is known. Executable bodies and embedded source payloads are not metadata traversal edges.

For a Kotlin program, the CLR starts the public `Main(string[])` wrapper. The selected target's
`entryPointAttrs` are the resolved framework `STAThreadAttribute` or `MTAThreadAttribute`
applications to emit on that wrapper. Other method attributes remain on the target. For
`suspend main`, bir2cir carries the apartment declaration through the synchronous startup method;
it does not change where a coroutine resumes after suspension.

Values use the closed `a`-discriminated `cirAttributeArgument` union in the schema, not executable
`k` nodes: `null`, `bool`, `char`, signed/unsigned 8/16/32/64-bit integers, `f32`/`f64` integer IEEE
`bits`, `text`, `utf16` code `units`, opaque `bytes`, `type`, recursive `array`, and `enum` physical
constants. The explicit `unencodable` marker becomes null in the existing encoder: primitive values
encode as zero/false, reference-compatible values encode null, and applications are skipped only
where the parameter type rejects that value. It does not pass a Kotlin expression to ilemit or
change the existing encoder policy. A CIR parameter's optional `default` uses the
same physical constant vocabulary; BIR defaults remain Kotlin expressions. Inline/default carrier
contents are opaque bytes here, not recursively lowered executable children.

The schema generates `DotKt.Cir.AttributeApplication`, `NamedAttributeArgument` and the sealed
`AttributeArgument` hierarchy. `AttributeJson` reads/writes these at the JSON boundary. Metadata values
are ordinary typed children of CIR declaration records, not separately reparsed document fragments.
Field `constant` values use this same physical vocabulary, including an explicit `null` value.

### Physical CIR declarations

The schema's `cirFile`, `cirTypeDeclaration`, `cirMethod`, `cirConstructor`, `cirParameter`, `cirField`,
`cirProperty` and related definitions generate the concrete `DotKt.Cir` declaration records.
`DeclarationJson` reads/writes these directly. ilemit merges typed file containers and consumes typed
signatures, constraints, attributes, exact MethodImpl descriptors and accessor associations.
The physical method flags `static`, `override` and `virtual` are explicit; generic declarations are
records containing `name` and their optional variance/constraint facts. Optional fields retain
absence, explicit null and a value separately. Opaque `inlineBir` contents remain bytes, not trees.
Implementation and reference emission reuse the declarations without dropping signature metadata.

This is an incremental migration, not the completed typed-IR/binary-transport design. Earlier
bir2cir passes still own a DOM, but the final physical tail projects its owning typed graph
directly into CIR without a DOM reader or attribute-value wrapper. Generic parameter declarations
are records in both BIR and CIR, including unconstrained slots.
Executable bodies, constructor operands and field initializers use concrete generated `CirNode`
records with explicit statement/expression roles. ilemit consumes these records directly; executable
child traversal follows their generated child edges, not JSON key names. Constants use the closed
physical scalar subset of `AttributeArgument`, retaining widths, IEEE bit patterns and UTF-16 units.
The typed sanity entry passes declaration/scope and executable facts to the shared invariants
directly, without serializing them back into a DOM. No executable JSON adapter remains.

## 2. Node kinds — the `{"k":…}` expression/statement/decl vocabulary

`sourcePoint` is a non-executable statement marker in BIR and CIR. Its optional
`span: { f, l, c, el, ec }` records the Kotlin source document, one-based start
line and column, and one-based exclusive end. An absent span marks generated
instructions as hidden. Lowerings transport the marker with its statements,
including when splicing code from a different document. It has no stack, type,
or control-flow effects. When emitting Portable PDB symbols, ilemit maps it to
the current IL offset, using a no-op anchor if two distinct authored points
would otherwise share that offset. It never reconstructs source locations.

### For-loop ownership

A BIR `forIn` carries one iterator declaration, its selected `hasNext` and
`next` expressions, the element binding and one body. The iterator initializer
owns the source expression. `srcType` describes the original source, not the
declaring type of an inherited iterator. The cursor is in scope for the
protocol; the element is bound only after `next` and is in scope for the body.
bir2cir may consume the direct receiver for a proven range or native loop.
Otherwise it runs the selected protocol. There is no second executable copy
of the source or body for an alternative lowering. Structured loop labels
identify the selected IR loop even for unlabelled transfers. A splice freshens
the targets it owns and leaves transfers to the caller's loops intact.

### Literal values

BIR constants are constructed as typed semantic values before their JSON boundary.
Float/Double payloads use `{encoding:"f32",bits:Int32}` and
`{encoding:"f64",bits:Int64}` respectively; bits are signed IEEE bit patterns,
including signed zero, infinity and NaN payloads. The same value model receives
referenced CLR constants. bir2cir owns conversion into the physical CIR scalar;
ilemit does not parse source floating-point strings or choose the source width.

A `const` Char has an integer `value` in 0..65535, not a one-character JSON string.
String literal values use either a JSON string or the explicit payload
`{"encoding":"utf16","units":[55296,65,57343]}`. The latter carries ordered unsigned
16-bit code units without Unicode normalization or replacement. Producers use it
when the string contains an unpaired surrogate; ordinary Unicode, including valid
surrogate pairs, remains a JSON string. JSON `\uXXXX` escaping alone cannot preserve
unpaired surrogates through the document readers/writers.

The same literal-value vocabulary applies to CIR field `constant` values and to
constant arguments/defaults. Inline and default-expression carriers preserve the
structured literal payload. This object is literal data, not a `{k}` expression or
a Type. bir2cir transports it without inventing Unicode semantics, and ilemit
decodes its stated code units when emitting the exact physical literal. Older
compiler artifacts are not translated or recovered.

`lateinitIsInitialized` is a BIR-only lexical Kotlin initialization query. Its
`lateinitDeclarationId` names the exact frontend-selected property getter declaration;
the property's BIR storage carries the same identity. `ownerType` and `recv`, when
present, retain the constructed Kotlin owner and authored receiver expression.
`bir2cir` binds the physical initialization state independently of ordinary checked
reads and consumes both the query and its declaration identity before CIR. `ilemit`
receives only resolved ordinary CIR operations.
An opaque Kotlin default-expression carrier keeps this semantic query. When it is
materialized in another module, the exact getter identity selects the producer's
state edge in `KotlinDotKtAbi` to a private physical accessor; no storage
layout or getter body is reconstructed. The accessor declaration and edge survive
reference-body stripping.

Node kinds stay `{"k":…}`-tagged objects (already structured). The freeze CLEANS them (no representation
change). Canonical set = the live kinds from the audit, MINUS the dead/merged below. Every `type`/`ret`/
`elem`-valued field inside a node now holds a **`Type` node** (§1), never a string.

Deleted producer-zero vocabulary:
- The entire `clr.*` twin family: `clr.const`, `clr.bin`, `clr.un`, `clr.conv`, `clr.obj.eq`, `clr.newarr`,
  `clr.ldelem`, `clr.stelem`, `clr.ldlen`, `clr.str.concat`, `clr.obj.method`, `clr.default`,
  `clr.array.spread`, `clr.stackalloc`, `clr.stack.*`, `clr.constrained.compareTo`, `clr.nullable.*`,
  `clr.enum.*`, `clr.safeCast.value`, `clr.typeof`, `clr.getType`. (The live spelling is the non-`clr.` twin.)
- `sequenceNew` and `tupleNew`: producer-zero construction kinds. `sequenceNew` was retired in the coroutine
  sequence cutover (the real `SequenceBuilderIterator` landed); `tupleNew` is unused (`Pair`/`Triple` construct
  via `new`). Removed from the KINDS set (the rest of the construction family renamed thing-first→operation-first
  `<thing>New`→`new<Thing>` in the same change).

MERGED (same-shape variants → one canonical kind):
- `setField` / `setFieldExpr` / `staticFieldSet` field-write family → decide one canonical write node
  (a `field`/`staticField` target + a `value`; stmt-vs-expr is a position, not a kind). [finalize in impl]
- `objMethod` (one `ToString` site) → `callInstance`.

KEPT distinct (NOT synonyms — different semantics): `staticField`≠`clrStaticField`,
`callInstance`≠`clrInstance`, `field`≠`clrPropGet`, `field`/`setField` (this-asm field) ≠ property accessors.

Companion vocabulary (#275) also stays phase-owned. kotc emits `companionValue` as a BIR-only semantic singleton
access and records `kotlinCompanion:{owner,name,visibility}` on the semantic companion declaration. bir2cir alone
chooses a nested or hoisted non-generic CLR carrier and eliminates every `companionValue`. A classifier declared
inside the companion keeps its Kotlin source path and explicit BIR owner. It is emitted under the selected
carrier; dll2klib uses the carrier's Kotlin owner/name metadata to restore that source path.
A CLR-static callable reference is the distinct
`newClrStaticDelegate` node after external binding; ilemit consumes that already-resolved physical decision. The
temporary `companionCaptureOwner` is a local association key for lifted captures. An imported suspend companion
reference carries the selected scoped classifier in `externalCompanionOwner`. Both are consumed before CIR;
the schema gate enforces those phase boundaries:
`companionValue`, `kotlinCompanion`, and both capture-owner keys are forbidden in CIR; `newClrStaticDelegate` and
`capturedTypeParams` are forbidden in BIR. A CIR `newClrStaticDelegate` must already carry the resolved
`memberRef` of the method it binds.

Rich Kotlin enums are also phase-owned. kotc records `enumRich:true` on the root `types[]` class declaration beside
one exact `richEnum` map: `entries` maps each non-empty Kotlin entry name to its non-empty physical singleton field,
`name` and `ordinal` name the required fields, and `values` and `valueOf` identify the two generated methods by their
declaration IDs. The entry map may be empty. The allocated physical method names are read from those definitions.
bir2cir consumes the pair into TypeMetadata key 9 (source entry order and divergent field names) and the
`[KotlinEnumRuntimeApi]` member link; neither staging fact may survive into CIR or appear on any
non-declaration object.

Kotlin property accessors follow the same phase ownership (#397). In BIR, each accessor declaration carries the
source `propertyName`, an explicit `propertyAccessor` role (`get` or `set`), and a file-local `propertyAssociation`;
the Property declaration carries the same association plus its `kotlinAccessors` role list. The association is needed
because properties may be overloaded by context or extension receiver while sharing a source name and accessor role;
it is limited to linking one Property record to its own accessors and is not a general declaration identity. kotc does
not author CLR MethodDef names or Property getter/setter links.
Property calls continue to use the bare Kotlin property name plus the existing `prop:get|set` role. bir2cir is the
only layer that projects those facts to physical MethodDef/MethodRef names. CIR Property rows link to exact local
MethodDef slots (`getSlot` / `setSlot`). ilemit attaches those MethodDefs without a name or signature search, and
uses their declared index parameter signatures when emitting the Property row. An unconstrained accessor prefers
`get_name` / `set_name`. Override and interface slots
use their selected CLR declarations; explicit names reserve their physical signature. A colliding
freely named declaration can instead receive a distinct physical name. Spelling is one-way output: no pass may parse it to
recover Kotlin meaning. External CLR properties are read through Property/MethodSemantics metadata. The four BIR-only
identity fields (`propertyName`, `propertyAccessor`, `propertyAssociation`, `kotlinAccessors`) and `prop:get|set`
calls are forbidden in final CIR.

When an accessor explicitly implements an external CLR property, bir2cir records the exact external accessor as one
scalar member reference. An external base-class virtual carries the `requiresClrOverride:true` MethodImpl instruction
and its exact operand in the declaration's `clrOverrideRef`. Each external interface or base MethodImpl descriptor
carries its own `memberRef` on the implementing MethodDef. The reference names one open declaration and carries
its constructed declaring owner, including assembly scopes and generic argument positions. A class accessor can
itself be the MethodImpl body.
A default accessor declared on an interface requires the CLR explicit-interface shape instead: bir2cir emits a
private forwarding body with `clrInterfaceSlotBridge:true`, and ilemit maps that CIR instruction directly to a
`Private|Virtual|Final|NewSlot` MethodDef plus the stated MethodImpl. Neither path derives a slot from an accessor name.
For a local declaration descriptor, the exact `typeParams` disambiguate CLR slots that differ in their constraints.
An external descriptor already names the selected MethodDef; the emitter does not choose a slot again.

A declaration's `interfaces` array is likewise the COMPLETE physical interface set of the emitted TypeDef: ilemit
emits one InterfaceImpl row per entry, in the stated order, and adds no interface of its own to a declared type.
(The emitter still synthesizes one adapter TYPE with interfaces of its own — the reverse enumerator bridge — which
is a separate obligation to move into ordinary CIR declarations.) A face the CLR representation
of a Kotlin declaration owes but the source never named is bir2cir's to state. The standing case is the read-only
view of a mutable collection: Kotlin's `MutableList<E>` IS-A `List<E>`, but their lowered faces `IList<T>` and
`IReadOnlyList<T>` are unrelated CLR interfaces, so bir2cir adds the read-only sibling (`IList`→`IReadOnlyList`,
`ICollection`/`ISet`→`IReadOnlyCollection`) to every type that names the mutable one. The sibling obliges no
MethodImpl descriptor of its own: its members are the same names and signatures the mutable face already forced onto
the type, and the CLR binds an interface slot to a matching public virtual method implicitly, per interface. ilemit
does not enumerate that interface or manufacture a redundant MethodImpl.

The same physical-face rule applies to executable value flow. After member and constructor binding are final,
bir2cir writes an ordinary CIR `cast` at every edge where equal-element `IList`/`ICollection` and
`IReadOnlyList`/`IReadOnlyCollection` sibling faces meet. Edges include branch merges, lexical and field storage,
arguments (including constructor delegation), returns, and a resolved member's physical result versus its declared
caller-facing result. The resolved declaration, constructed owner frame, or lexical slot is the authority for each
target; ilemit emits the stated cast one-to-one and must not recognize collection families from transient stack types.

Fake-override resolution remains a frontend decision. kotc records a concrete selected declaration on an interface
fake override as `inheritedImplementation`, and records each default property accessor inherited by a class in
`inheritedDefaultAccessors` together with its class-frame Kotlin signature. These selected identities include the
target declaration's method `typeParams`, because equal name/arity/parameter/return shapes may still denote distinct
frontend declarations when their generic constraints differ. When the implementation has a Kotlin
`declarationId`, it names the selected declaration independently of how its argument types are
represented at the use site. Raw CLR methods without a Kotlin ID retain their exact signature lookup.
The ordinary-function twin is
`inheritedDefaultMethods`; it covers a DIM whose physical CLR name collides with an unrelated virtual class method. bir2cir consumes those facts when eliding
the non-declaration and, only if the CLR shape collides with an unrelated ordinary virtual method, allocating a class-level
MethodImpl bridge. It may resolve the stated Kotlin declaration to a CLR slot, but must not rediscover whether a
default exists or which declaration won by inspecting ancestor bodies, metadata abstractness, or physical names.
Class-inherited methods and property accessors likewise retain their class-frame signatures, override closures, and selected
`inheritedImplementation` in `inheritedClassMethods`. These entries carry the Kotlin `member` identity, not an
allocatable physical `name`, and contain no executable body, declaration attributes, or source positions. They are
not additional method declarations; only inherited methods whose override closure reaches an interface declaration
need this fact.
The implementation owner on these inherited facts retains its selected declaration assembly. The reached supertype
edge supplies its constructed generic arguments; its name alone cannot replace the selected owner.
Accessor entries additionally carry `propertyName`, `propertyAccessor`, and their shared `propertyAssociation`; the backend must consume that explicit
role rather than recover it from the accessor's physical method name.
Inherited parameter facts retain declaration roles such as extension receiver, context parameter and vararg.
The selected implementation's `sig` carries its declaration parameter vector in the callee's formal generic frame,
not the derived class's instantiated parameter frame. Suspend forwarding materialization requires this signature
and preserves it separately from the caller-owned argument and result types.
bir2cir resolves the stated source and allocates a forwarding bridge when the inherited implementation's physical
signature differs from a newly implemented interface slot. A generic result closed over `Unit` is value-returning,
whereas an ordinary Kotlin `Unit` method is void-returning; the bridge must materialize `Unit` after the void call
without changing the source method's signature or losing virtual dispatch.
Interface declarations likewise carry their frontend modality explicitly as `abstract`. An empty `body` is valid for
a concrete Unit-returning default implementation, so neither bir2cir nor ilemit may use statement count as modality.

There is one external-assembly representability boundary that more identity does not remove. A foreign CLR interface
may provide the selected default only through a `private final` explicit MethodImpl body. If a consuming Kotlin class
also declares an ordinary virtual method at the implemented property's physical accessor signature, preserving the
frontend-selected default would require a new class-level MethodImpl bridge; that bridge cannot call the foreign private body
(`MethodAccessException`), cannot non-virtually call the abstract base declaration (invalid IL), and cannot call it
virtually without redispatching to the colliding class method. Supporting that source shape therefore requires either a
public producer-side trampoline or a dedicated compilation refusal. bir2cir performs that refusal when a colliding
ordinary MethodDef requires a bridge but the frontend-selected external implementation has no public concrete call
target. It must not be "fixed" by selecting a different default from names or hierarchy. DotKt-produced interfaces do not have this limitation because their public source
accessor remains callable while the private exact bridge supplies only the declaration-side MethodImpl identity.

`@kotlin.clr.ClrName("physicalName")` names the CLR slot introduced by a function, getter, or setter;
`@kotlin.jvm.JvmName` is accepted as a compatibility alias. kotc carries the selected constant
string as BIR-only `explicitClrName`. Identical values coalesce; malformed arguments or different values on the same
declaration are errors. Open and abstract members, including interface slots, may introduce a name; an override
cannot annotate it again. Accessor annotation eligibility follows the property's override relationship.
bir2cir applies the name after CLR type lowering and consumes it before CIR. The selected class slot supplies the
derived slot's spelling; separately named interface slots keep their exact MethodImpl mappings.
Each BIR `overrides` edge to such a declaration carries its exact `declarationId`; synthesized cold and existential
slots retain derived physical-only identities which bir2cir normalizes back to that source ID before accepting an
implementation. Owner, source member, kind, and arity remain semantic routing facts, not a substitute for the exact
identity.
For an ordinary field-backed top-level property, an explicit accessor name makes that accessor a MethodDef-backed
surface even when its Kotlin body is default. A field-backed companion extension remains a bir2cir-owned physical
representation: kotc carries the getter/setter name and declaration identity as paired BIR field facts, and bir2cir
transfers them to the synthesized accessor MethodDefs. None of those hand-off facts survive in CIR.

The final MethodDef identity is declaring type, physical name, method generic arity, lowered parameter vector,
and lowered return type, including in-position ECMA custom modifiers. A modifier is part of the signature,
not the runtime type of the value occupying that slot. ilemit preserves CIR-declared modifiers in method,
constructor, property, and field metadata; its local declaration keys also retain them.
Return-distinct CLR methods are retained even though C# cannot select them by return
type alone. Nullability metadata, constraints, and declaration order do not distinguish a CLR overload. If two
independently authored declarations would occupy one such identity, bir2cir reserves fixed slots and explicit
names first and disambiguates freely named declarations by stable Kotlin declaration identity. Incompatible
fixed names are an error; declaration order does not decide which method a call reaches.
Generic-parameter scope and index remain part of the lowered parameter vector: `!0`, `!1`, and `!!0` are distinct
MethodDef signature elements even if a constructed owner later supplies equal concrete arguments for two slots.
Compiler-generated physical artifacts may use documented role-based unspeakable names and deterministic suffixes,
but collision suffixes do not contain the compiler product name and no consumer may reconstruct a missing fact from
an old `$dotkt$<hash>` spelling.

The FIR link selects the source declaration's MethodDef independently of its allocated CLR name.
When a slot also requires a source spelling, its origin references this MethodDef's physical name or
its linked callable name; only a distinct spelling is literal. A generated forwarding body has no
spelling operand. Its implementation edge, like that of a source-associated ordinary existential slot,
records `sourceDeclaration`, the selected declaration. The binding layer uses that exact association to select the
existential MethodDef even when the source method has a separately allocated CLR name, and uses the bridge's
MethodImpl rows when an inherited default must fill an ancestor slot despite an unrelated physical-name collision.
Neither consumer uses the presence of an implementation edge to supply a name.
This association survives body stripping; neither consumer derives it from an erased signature, capitalization,
a method-name table, or a body.

For declarations shared by the stdlib twins, including generated existential slots,
the SDK joins the temporary definition keys at build time. After selecting a reference
row, bir2cir uses the shipped link map to select its exact runtime TypeDef, MethodDef
or FieldDef. For a member, its shipped row supplies the declaring type, name, and open signature; the selected
use supplies the type arguments. Neither the reference name nor a compatible signature is a fallback.
A reference-only Kotlin classifier that has no shipped TypeDef supplies no physical proof. Its methods
do not contribute candidates to CLR slot selection unless the link map names
their relocated MethodDefs. An application binding against the reference stdlib must also supply the
runtime image when linking those declarations; producing a stdlib image is a separate build mode.
A physical-only ID does not introduce an additional Kotlin declaration.

A CLR Property signature has no method-generic parameter owner, so a method-generic extension accessor cannot be
attached to a valid Property row when its receiver or context mentions `!!T`. bir2cir omits that unrepresentable row.
Such an accessor carries its opaque association in the trusted `KotlinDotKtAbi` accessor delta.
Its source name and role come from the linked FIR accessor when available, otherwise from
the delta. `dll2klib` reconstructs it without inspecting the physical method
name or re-resolving an erased signature; representable properties otherwise use ordinary Property/MethodSemantics
metadata. A synthesized override bridge carries its own physical-property association plus an explicit
`sourceAssociation` back to the source accessor, and that source accessor carries its association as well. This
relation lets a downstream class consume the frontend-selected default through the bridge even when their CLR
signatures differ; no consumer compares those signatures or parses either opaque association. On an interface,
private MethodImpl bodies record this association on the method only. Distinct CLR slots may require separate
bodies with the same signature; they do not add getters or setters to the authored Property row.

A native event can also implement an ordinary Kotlin `ClrEvent<H>` property slot. Its getter returns the
materialized event handle, while add/remove/raise remain native event accessors. The BIR event backing carries
the source `propertyAssociation`; bir2cir preserves the getter-to-Event relation as an optional `event` name
in the accessor delta. `dll2klib` projects that explicitly associated pair as one event-marked Kotlin
property with its ordinary getter declaration identity, not two same-named declarations. Equal CLR names alone
do not establish this relation. Native events without an ordinary property obligation still emit no getter.
Event forwarders carry the same association. For a getter synthesized from an inherited event, kotc records
`inheritedEventGetter` with the selected native adder key or Kotlin event ID; a slot with no selected body
records an abstract getter. bir2cir consumes the source fact, retaining the selected adder in the accessor
metadata. On reimport, an ordinary getter that exposes an inherited class event keeps that event's declaring
Event row. A getter emitted solely to satisfy an interface slot remains a physical implementation and does not
create a Kotlin property on the class.

Control flow: the structured `for*` family and the CFG `label`/`brIf`/`goto` while-family coexist
(mid-migration, audit D8) — the freeze picks the CFG form as canonical for lowered output; the structured
`for*` may remain as a kotc-emit sugar that bir2cir lowers. [finalize in impl]

Every executable CIR `break`, `continue`, `goto`, and `brIf` states a mandatory Boolean `leave` fact.
Structured loops and their `break`/`continue` edges carry the same exact integer `loopId`; bir2cir consumes
Kotlin lexical loop labels into this identity, and ilemit binds only its physical continue/break anchors.
The fixed-step `for` uses an Int32 counter and exits if the next step would overflow that counter.
Its `continue` edge runs the same guarded increment as a body that completes normally.
`bir2cir` assigns each destination its exact try-body/catch/finally region path after all physical operand
normalization; an edge leaving that path uses `leave:true`, and one staying in the same region uses `false`.
`ilemit` consumes this fact mechanically, including expanding conditional leave into an inverted branch over
an unconditional leave. The field is CIR-only; Kotlin BIR does not choose CLR opcodes. A finally containing an
outward transfer is lowered by bir2cir into one ordinary cleanup site with a pending exception/continuation;
the cleanup may override that completion, or fall through and resume it. Exceptions retain their identity and
original stack through `ExceptionDispatchInfo`. Other finally handlers retain their native CLR form.

### 2.1 Declaration modifiers — structured `mods` (replaces string-concat fragments, audit D7)
Today a decl's modifiers are **order-dependent string-concatenated fragments** (`$inlineFlag$kmods`, the
meta `final,inline,ext,suspend,infix,operator` comma string) — a stringly-typed set that drifts on ordering
and forces substring/`Contains` checks. FREEZE: every declaration (method/property/class/param) carries a
single **`mods` object**, a set of `name:true` flags (absent = not set). Order-free, self-describing,
additive (a new modifier = a new key). No comma strings, no `Contains`/`StartsWith` on a modifier blob.
```jsonc
"mods": { "inline":true, "infix":true, "operator":true }        // a fun; omitted keys = false
```
- Method/fun flags: `inline`, `infix`, `operator`, `tailrec`, `external`, `ext` (extension), `override`,
  `abstract`, `open`, `suspend` (also drives the `fn`-type `suspend` flag §1 — keep consistent), `data`-generated.
- Class flags: `data`, `sealed`, `inner`, `abstract`, `open`, `enum`, `fun` (fun-interface), `annotation`, `value`,
  `object` (singleton identity retained across a referenced DLL boundary).
- Property flags: `const`, `lateinit`, `override`, `open`, `ext`.
- Param flags: `noinline`, `crossinline`, `vararg`.
- **Visibility is NOT a mod** (it is an enum, not a boolean): a separate
  `"vis": "public"|"private"|"protected"|"internal"|"protectedInternal"`. `protectedInternal` is CIR-only:
  bir2cir authors it when lifted code needs the CLR `FamORAssem` accessibility; kotc never emits it.
- **Modifier semantics that drive lowering stay first-class** where a consumer keys on them (e.g. `suspend`
  already gates cold-lowering) — `mods.suspend` is the single source; a redundant top-level `suspend` field is removed.
  `suspend` is also the one modifier that is **BIR-only**: bir2cir consumes it (the cold lowering, then the
  suspend flag in `KotlinDotKtAbi`) and drops it, so no CIR declaration carries it and ilemit has no
  coroutine vocabulary to interpret.
Reference KLIB declarations preserve the corresponding standard Kotlin modifier flags.

(The full per-kind field table is enforced by the schema and validators; this section
lists only the freeze DECISIONS. The validator (§4) enforces the canonical set.)

### 2.5 Node-kind FORMAT stabilization — canonical field names + per-kind schema + validator

`binOp` uses `op: "==="` for Kotlin identity comparison while bir2cir is still
selecting operand representations, including in captured inline BIR. This is
distinct from numeric `op: "=="`. After physical types are final, heterogeneous
identity operands receive explicit object conversions and the operator becomes
`==`. The semantic `===` operator must not survive into emitted CIR; ilemit does
not choose boxing or infer identity semantics from operand types. Homogeneous
comparisons retain the documented physical comparison contract (§5a-bis in
`dotkt-semantics.md`).

A `binOp` has no result slot; an arithmetic result has its left operand's type.
Lowering a `primitiveOperation` therefore states its declared `ret` immediately.
An Int, Long, Float or UInt receiver narrower than `ret` (`Int + Long`) is
converted to it. For a Byte, Short, Char, UByte or UShort receiver the operands
stay unconverted and a `conv` to `ret` wraps the whole `binOp`. The remaining
mixed numeric `binOp` operands receive explicit `conv` nodes in bir2cir once
their physical types are final; ilemit does not select or widen operand types.
Small integer storage types use the CLR Int32 evaluation-stack category. Shift
operands retain their value width and Int32 distance rather than a shared
arithmetic width.

Node kinds are `{k}`-tagged objects but their FIELD names drifted (each wave's agent named fields ad-hoc).
Audit-confirmed drift: the "a type" concept is spelled `type`/`retType`/`ret`/`elem`/`of`/`keyType`
(`retType`≡`ret` are the SAME return type; `type`≡`of` overlap); a value/sub-expr is `value`/`val`/`init`/
**`e`/`l`/`r`** (cryptic single letters = expression/left/right); a list is `args`/`params`/`elems`; a name is
`name`/`member`/`method`/`field`. (`recv` is the good case — one spelling.)

Unlike `Type` (§1), node kinds CANNOT be collapsed to one shared model — there are ~95 distinct shapes. So
node-format stability is achieved DECLARATIVELY, in three parts:
0. **Casing convention** — every `k` value AND every field name is **lowerCamelCase**, uniformly. Audit
   (89 kotc `k` values): no snake_case/UpperCamel/dotted (good), but flattened abbreviations HIDE case
   boundaries inconsistently — `isinst`/`isinstRef` spell "instance" as `inst` while `callInstance` uses
   `Instance`. **APPLIED policy (m5 batch-1, landed): de-abbreviate** — `isinst`→`isInst`, `isinstRef`→`isInstRef`,
   `bin`→`binOp`, `un`→`unaryOp`. No short-operator exception is used; every `k` value is spelled-out lowerCamel.
   Single-word kinds (`for`/`if`/`block`) are already one-word lowerCamel (fine). The validator's canonical
   `k` set is the casing enforcer: any spelling not in the frozen set reddens the gate.
1. **Canonical field names** — one name per concept. **APPLIED (m5 batches 2-4, landed):** pure synonyms
   collapsed — `retType`→`ret`, `val`→`value` (map-entry value); cryptic left/right renamed `l`/`r`→`lhs`/`rhs`
   (on `binOp`/`objEq`). **`e` is KEPT and DOCUMENTED** as the canonical single-sub-expression / operand field —
   it is shared uniformly by `unaryOp`, `conv`, `cast`, `isInst`, `isInstRef`, `cond`/`if` (as a child), and the
   `nullable*` nodes, so it is one documented name per concept, not a cryptic drift (the schema's per-kind shapes
   use `e` accordingly; `conv` carries its target type as `to`, the `nullable*` element as `elem`). Keep genuinely
   role-distinct fields distinct (a call's `args` ≠ a decl's `params` ≠ an array's `elems`; `ret`≠`elem`≠`keyType`
   when the roles differ). Every type-valued field holds a `Type` node (§1).
   - **Return-position type keys** (schema `physicalProjection.returnFields` — a return-slot type where `kotlin.Unit` lowers to `void`)
     = **`{ret, dynRet, suspendRet}`**, a consistent `<context>Ret` family: `ret` (plain return), `dynRet`
     (`@Clr` dynamic-dispatch return), `suspendRet` (a suspend fn/lambda's `T` of `Continuation<T>` — renamed from
     the odd-one-out `resultType` in m5). These are DISTINCT ROLES that can COEXIST on one node (a `callInstance`
     carries `ret`+`dynRet`; a `newSuspendLambda` carries `ret`+`suspendRet`) — grouped by shared position, NOT
     synonyms; the return-position parallel to `physicalProjection.valueFields`. Generated owning visitors carry
     those roles to the shared physical type core. Dead keys `selRet`/`returnType`
     (0 emit, never read) were deleted in m5.
2. **Per-kind schema** — the spec pins each `k`'s exact field set (name, required/optional, value shape),
   generated from the audit. This is the normative node shape.
3. **Schema validator (§4/§5)** — validates every node against its kind's schema: unknown `k`, unknown/missing
   field, or a wrong value shape reddens a gate. **This is the ENFORCER** — because there is no single shared
   node model, the validator is node-format's ONLY structural safety net (contrast `Type`, which is drift-proof
   by construction). Therefore the validator is NOT deferred to last; it lands early enough to guard the flip.

`enumOrdinal` names its enum in `type`. In BIR its operand `e` can still have the type `E?`, when the source has
established that it is not null. bir2cir converts the operand explicitly to `type` unless the enum is a rich one, whose
ordinal is a field read. In CIR the operand is therefore always a value of the enum.

`enumBits` is a CIR-only physical reinterpretation node with the exact shape
`{"k":"enumBits","type":<enum Type>,"underlying":<integral Type>,"e":<expression>}`. bir2cir authors it only
after resolving a typed Kotlin enum operation against the selected CLR reference universe. Its `e` is already an
explicitly converted value of `underlying`; ilemit emits that expression and treats the resulting stack value as
`type` without inspecting `FlagsAttribute`, enum fields, or operation names. The BIR-only
`flagsOperation` expression carries an `op` of `or`/`and`/`xor`/`inv`/`contains` from the exact frontend-selected
metadata declaration. It carries `ownerType`, `recv`, `args`, `argTypes` and `ret`, not a method selector.
Both direct calls and callable references use this operation; bir2cir must consume it before CIR.

### 2.2 `sig` — resolved declaration signature is a `Type[]`
A call node carries `sig` so its consumer links the already-resolved overload by name and declaration signature.
It is a **JSON array of `Type` nodes** (§1) — `"sig":[T, T, …]` (extension receiver first, then value params).
Generic params use positional `tv` (§1), including their distinct type/method scopes.

In BIR this descriptor remains in Kotlin vocabulary. For a call into a referenced assembly, bir2cir reads the
referenced declaration, applies the selected runtime actual/type-alias representation, and writes its physical
declaration shape to CIR. Compiler-generated alias helpers also remap the aliased class and member type variables
onto the helper method's flattened generic-parameter space. ilemit consumes a present CIR `sig` exactly: zero or
multiple structural matches are ABI errors, never a request to retry by name and arity.

### 2.2.2 `memberRef` — ONE resolved external-member identity (CIR-only, #370)
A reference to a member of ANOTHER assembly is a single scalar object, not a set of adjacent fields:

```jsonc
"memberRef": {
  "kind": "method|ctor|field|propertyAccessor|eventAccessor",
  "assembly": "System.Runtime",              // PHYSICAL defining-assembly simple name
  "declaringType": { "t": "fqn", "name": "System.Collections.Generic.List`1", "args": [T…] },   // metadata FullName VERBATIM
  "name": "Add",                             // exact metadata name (".ctor", "get_X", "add_X", …)
  "genericArity": 0,
  "callingConvention": "static|instance|varargStatic|varargInstance",   // absent for a field
  "parameterTypes": [T…],                    // OPEN declared params; absent for a field
  "returnType": T                            // OPEN declared return; the field TYPE when kind is `field`
}
```

The shape follows from one rule: **bir2cir resolves a Kotlin operation to exactly one declaration, and CIR
serializes that answer.** Split the answer across a parameter vector, an owner name and a few flags and the
consumer has to re-combine them — and re-combining candidates *is* member selection, which belongs upstream.
So a consumer performs an EXACT lookup (resolve `declaringType` in `assembly`, then take the one
`DeclaredOnly` member whose signature equals this one) and encodes it. Zero matches is a CIR/target mismatch
and MUST name the complete reference; more than one is a schema/identity defect. Neither is a cue to fall
back on name, arity, applicability, assignability, most-derived rules, host reflection or declaration order.

Field-by-field, each entry is there because its absence would force a search: without `assembly` the
consumer scans every loaded assembly for a name; without `returnType` it cannot separate an inherited slot
from a redeclaration that shadows it by return type alone; without `callingConvention` a static and an
instance member of the same shape are one candidate; without `genericArity` the arity has to be guessed from
a call site's type-argument count. `declaringType` names the DECLARER — a member the receiver merely
inherits is anchored on the type that declares it — spelled as the target's own metadata FullName (arity
backtick and `+` nesting verbatim, since that is the key the target universe is indexed by), and carries the
use-site instantiation in `args`, so no base walk or owner projection is needed downstream.
On the wire `declaringType` stays unscoped, because `assembly` beside it is its scope. In-memory
traversals inside bir2cir present it scoped by that `assembly`, and a type rewrite changes only its `args`,
so no pass reads the declaring head as an unscoped spelling.

In CIR, `clrStatic` and `clrGenericStatic` use a required `memberRef` as their only
target. Lowering-local owner and method spellings do not cross that boundary.
These operations have no receiver type; their generic arguments instantiate
the method the reference names, not another candidate.

The signature is the **OPEN declared** one (ECMA II.9.8: a MemberRef carries the uninstantiated signature).
Method instantiation rides on the node's own `typeArgs` and owner instantiation on `declaringType.args`; a
substituted vector would collapse distinct overloads (`M(!0)` and `M(!1)` become one). `assembly` is the
simple name only: a reference-pack assembly and its implementation legitimately differ in version/culture/PKT,
and it is the PHYSICAL identity — where a reference twin and its runtime twin differ in name, this already
names the runtime one. A vararg signature is a DIFFERENT member from its fixed-arity neighbour, so the
convention states it rather than the producer refusing to describe it; whether such a signature can be
emitted is a question for the emitter, asked where it can be answered.

**WHAT THE TARGET DECLARES IS SPELLED AS THE TARGET SPELLS IT.** The declaring head, every parameter, the
return and every custom modifier are read off the target declaration, so they carry its **verbatim metadata
FullName**: arity backtick and `+` nesting kept, delegates not rewritten as `fn`, `System.Nullable` not
collapsed to a nullability wrapper.

`declaringType.args` are the exception, and deliberately: they are not something the target declares, they
are the **use site's** instantiation of it — the caller's own type arguments, projected along the declaration
edge. Those are ordinary document type nodes in the document's vocabulary, resolved by a consumer exactly as
every other type slot is. Reading a type slot is not member selection; the rule this whole section exists to
protect is that nobody chooses a *member*, and choosing an instantiation the document already states is not
that. The document's ordinary spelling (§1) is the right vocabulary for talking
about a Kotlin program and the wrong one for an identity, because it merges types a reference must keep
apart — stripping at the first backtick turns a type nested in a generic outer into its outer alone, and
`Ns.Outer+Inner` and `Ns.Outer.Inner` become one string. The single exception is the void return, which names
a type that appears nowhere else in a signature and so makes no member ambiguous.

**ONE SPELLING PER SHAPE.** A consumer compares these references exactly, so two ways to write one physical
member would be two members to it. The rules, all validator-enforced:

- a non-generic declarer **omits** `args`; it never carries an empty list, and the length of `args` equals
  the arity the name itself states;
- `declaringType.args` is **flattened** over the enclosing-type chain, matching `tv{scope:"type"}` (§1) —
  `Outer\`1+Inner\`1` carries the outer argument first;
- a signature carries no `oblivious`, `star`, or `projection`: those are Kotlin type-system facts, and a physical CLR
  signature has neither. `nullable` appears only as the `System.Nullable\`1` value-type collapse;
- `.ctor` names a constructor and nothing else;
- `mod` is CIR-only declaration-signature vocabulary: it can appear in emitted declaration signatures,
  exact local linkage descriptors, and `memberRef`. It does not change a value's storage type.
  `array.rank` distinguishes exact general-array signatures and retained native
  array values, including ordinary CIR declaration, local and result slots.
  `ptr` is also CIR-only but may appear in ordinary declaration, local, operand,
  and result slots: bir2cir materializes the KLIB/BIR `kotlin.clr.ClrPointer<T>` vocabulary into that physical type,
  and ilemit emits it one-to-one.
  `fnPtr` likewise represents ordinary native values, but retains an entire
  callable signature rather than a pointee. Its BIR vocabulary is
  `kotlin.clr.ClrFunctionPointer<C,F>` with signature-only types from
  `kotlin.clr.signature`; bir2cir resolves the convention, modifiers and generic
  frame before writing CIR. The emitter consumes those physical facts directly.

Same-emission-unit members are NOT memberRefs: they have no assembly identity yet (their MethodDefs are being
built by this compilation) and stay on the internal linkage (`localCtorIndex`, `localMethodDefinitionSlot`, or
the emitted type's own signature table). The presence of a `memberRef` is therefore itself the external-vs-emitted
discriminator. A `memberRef` still names the declaring member when the use-site owner is a local derived type or
has the same metadata name. For a qualified owner without a `memberRef`, only ilemit has the output assembly
identity needed to distinguish an explicit reference to an emitted type from a foreign namesake.

A `methodDefinition` operand reads the open MethodDef selected by bir2cir as a MethodInfo. Its external
`memberRef` carries the declaring type's own identity vector; for an emitted declaration, the operand and
method share a module-local `localMethodDefinitionSlot`. That slot is independent of CIR file merge order and
metadata row numbers. ilemit emits the handle and the stated conversion. Runtime type arguments may close the
selected definition but do not participate in declaration selection.
A MethodImpl also carries exactly one selected declaration: the external
`memberRef` or the emitted method's `localMethodDefinitionSlot`. The owner
application closes that declaration only after it is selected. Equal closed
signatures do not make distinct open MethodDefs interchangeable.
Before writing MethodImpl rows, ilemit checks each base, interface and scalar
override against its selected virtual declaration, the implementing type's
inheritance path, and the body signature. A class override may narrow its
reference result. Within one TypeDef, the same open definition on the same
constructed owner can have only one body, even across the three input forms.
Repeated edges to that body produce one row; different applications stay distinct.
An external `clrGenericInstance` additionally carries `receiverMode:"address"|"value"` and
`dispatch:"call"|"callvirt"|"constrained"`, selected by bir2cir from that exact declaration and receiver type.
ilemit consumes these physical edges without deciding value-type address-taking or virtual/base dispatch.
A captured method input does not change the receiver's location: for a statically known CLR value receiver,
reflection closes a stateless adapter factory, then an ordinary generated interface call receives the original
managed address. The receiver location is evaluated before arguments and before the factory; the reference is
passed only for the call and is never boxed or stored in the adapter or on the heap. Native writes remain visible
during callbacks and on exceptions.
An rvalue receiver is first snapshotted into a value temporary, including a native ref-return consumed as an ordinary
value. Only an explicit location, such as a supported live-ref delegate read, retains its original managed storage.
For a declaration-identity-bound local call or delegate target, bir2cir carries `calleeRet`, the selected
MethodDef's lowered return type in its declaration generic frame. It is not the expression's substituted result
type. `calleeParams`, when present, likewise states the exact MethodDef parameter vector, including custom
modifiers, in the declaration generic frame. The signature describes the selected
method; the local operand links by `localMethodDefinitionSlot`, not by a
name or signature lookup.
Local event subscriptions call the EventDef's selected add/remove MethodDef
through the ordinary call path. `clrEventAdd`/`clrEventRemove` are foreign
event operations and carry an exact `memberRef` and selected dispatch.
They carry `handlerExact:true`: bir2cir has materialized the handler as the
accessor's nominal delegate and reuses that same object for add/remove.

A BIR event-member read retains `memberVisibility:"private"|"protected"|"internal"` when its source declaration
is restricted, including when an inline/default carrier moves the read to another assembly. Callback
materialization preserves that fact; bir2cir resolves restricted accessors to ordinary exact calls so
the existing lexical-access lowering can bridge illegal physical edges. The visibility fact never
reaches CIR. Its owner is the frontend-selected declaring type with the receiver's corresponding
supertype arguments, not merely the receiver's static class. Public event accesses do not require
this extra binding path.

For calls to imported CLR methods whose parameters project to Kotlin function types, the Kotlin
signature alone need not distinguish the native declarations: a delegate returning a Unit value
and one returning void may project to the same function type. dll2klib records the open CLR
method declaration key, and kotc passes it through as `nativeMethodKey` without changing the
Kotlin function signature. If an omitted argument belongs to a different native declaration,
the positional `defaultArg` carries the provider's `ownerType` and `nativeMethodKey`.
An inherited Kotlin default instead uses `ownerType` and `declarationId` on the same node.
Each omitted parameter can have a distinct provider; a direct default uses the call target. bir2cir reads
defaults from the provider, binds the selected call target, and adapts the argument to its
actual delegate parameter. Neither key reaches CIR.

For a referenced Kotlin call with a declaration ID, a native key on the same target is a
witness, not another selector. It must describe the selected MethodDef or its corresponding
physical stdlib entry. An existing member reference is already linked: check any retained
selection against that link without replacing it.

For a BIR `new`, `memberSignature` is the frontend-selected OPEN constructor declaration vector (including any
compiler-authored enclosing/capture slots), while `argTypes` is the substituted use-site vector. Kotlin-authored
constructors additionally carry `declarationId`; their selected construction and delegation edges carry
`constructorDeclarationId` and `delegationDeclarationId`. These current declaration identities select the physical
constructor even when ordinary value erasure collapses its parameter vector. Signature-only CLR declarations retain
their exact native descriptors. For a projected CLR constructor, dll2klib records the open CLR parameter signature
as a declaration key. kotc forwards it as `constructorNativeKey` on direct construction and projected CLR
annotation applications, or `delegationNativeKey`
on a base call. bir2cir binds the constructor reference using that key on the selected owner, even when a
nested type in the projected signature has fewer Kotlin arguments than CLR slots. Optional constants
also come from that declaration. If a published inline body names a type through a different assembly
scope, the scopes must resolve to the same CLR definition; matching type names alone do not suffice.
The key contains no metadata row
numbers and is not rewritten when Kotlin type arguments are erased. An alias constructor's explicit binding
consumes its source identity. For a same-unit constructor, `bir2cir` uses the Kotlin identity to select one
declaration, closes it in the constructed owner's final
physical frame, materializes any required representation conversion, retains the resulting use-site `argTypes` for
argument coercion, and replaces the declaration fact with scalar `localCtorIndex`. For an external constructor, the
resolved `memberRef` carries the physical parameter vector and `argTypes` is consumed. Neither `memberSignature` nor
a constructor candidate set or selected source declaration ID reaches CIR. References to constructor definitions survive body
stripping as module-local MethodDef tokens, just like ordinary method references.
Selection against `memberSignature` compares open declaration slots, without owner substitution or an alternate
use-site match. This applies to referenced constructors as well: `.ctor(T)` and `.ctor(Int)` remain distinct when
the constructed owner uses `T = Int`. Owner substitution occurs only after the selected declaration is known.

A carrier key holds ONE reference, never a list. A candidate set reaching a consumer is precisely the failure
this shape removes: whoever received it would have to choose, and choosing is the producer's decision.

The carriers are `memberRef` on a node, and on a DECLARATION `baseCtorRef` (a constructor's delegation to an
external base) and `clrOverrideRef` (the external base virtual a method overrides — the MethodImpl target).
An external-base override also carries `requiresClrOverride:true`, a durable emission instruction independent of
the operand: the schema requires the instruction and reference together, while the member identity remains scalar.
Each carrier is the sole external-member identity for its operation. Consumers read that current scalar reference
directly and do not recognize earlier owner/name/signature layouts.

### 2.2.1 Internal indexes do not define another type format
The BIR/CIR **wire format** carries no stringly-typed compound type token (§1): every `type`/`ret`/`elem`/
`funcType`/`base`/`interfaces`/`sig` slot is a structured `Type` node or an array of them. Consumer indexes preserve
that structure: constructed owners are decomposed as `Fqn.Name` plus `Fqn.Args`, and bir2cir reflection keys use
structural `TypeKey` / `SignatureKey` values. ilemit may render a `TypeNode` one-way into a private dictionary key,
but no reader parses such a key back into a type and no owner name is scanned for embedded generic arguments.

In BIR, a selected native declaration carries its reference scope in
`fqn.assembly`. An imported Kotlin declaration carries `fqn.kotlinAssembly`
from the selected declaration, including when its frontend KLIB supplies a
Kotlin classifier name rather than a CLR metadata name. bir2cir reads the
metadata name, alias and parameter frame from that producer's selected
definition. If the definition is absent, physical projection fails rather
than consulting the unscoped indexes. Compiler vocabulary that does not name
a declaration (for example, the unmanaged pointer form) remains unscoped.
The Kotlin origin
must survive substitution and inheritance projection but does not select an
ABI or appear in a physical CIR slot.
Retained `suspendFnType` and `retSuspendFnType` describe Kotlin source
signatures for re-import, not CLR linking operands, and keep that origin.
bir2cir selects the physical representation and declaring owner, then
writes its link scope to `fqn.assembly`. Selecting a distinct alias or
carrier uses that declaration's scope, not the originating classifier's by
default. Receiver, signature and result operands use the same selected
declaration facts as their related member reference. A member reference
stores the scope of its own declaring head beside the head, not twice in it.
ilemit links a scope naming the output assembly directly to its emitted
TypeDef. For external scopes it follows normal CLR type forwarding; the
copy-local set cannot give an unrelated type priority over a selected one.
The external `memberRef` form does not name an output MethodDef or FieldDef;
those members use the compiler's local definition linkage.
An unscoped ECMA primitive names the target core primitive. A scoped nominal
TypeRef is distinct even if it uses the same spelling as a primitive.
For a local non-generic TypeDef whose name collides with a primitive token
(including a shorthand), bir2cir writes `localDefinition: true` on the CIR
`fqn`. This is an exact link to the output TypeDef, without an assembly name
or arguments. A primitive token without this link is never captured by an
identically named output type.

An unscoped `fqn` therefore means one of three things, and no layer re-resolves it by spelling:
a declaration of the module being compiled, an ECMA primitive token (plus the document's canonical
`void`), or compiler vocabulary, meaning a spelling the compiler authors for the compile stdlib or
the target platform. bir2cir reads unscoped owner facts (aliases, frames, carriers, companion and
existential associations) only from those two configured sources. A spelling that only another
reference declares has lost its scope upstream, and reading it fails ("the producer dropped its assembly
scope"). When two admitted sources disagree, reading also fails ("the consumer must carry the
declaration's assembly"). It never answers "absent" for such a spelling. The compiler runtime namespace
(`DotKt.Runtime.CompilerServices`) is the compile stdlib's alone: the compiler authors those spellings for
its own runtime and for the module-private carriers it synthesizes, so another reference's namesake there is
never read, and a spelling the compile stdlib does not declare has no reference fact. A type read from
reference metadata is scoped the same way: a scanned row, and a semantic hierarchy edge, names a TypeDef by
its exact metadata name in the assembly the consumer reaches it through, except that a TypeDef of the compile
stdlib is spelled as the vocabulary it is. The physical hierarchy keeps every edge exact and scoped. A
`memberRef`'s declaring head is read in the `memberRef`'s own `assembly`. A compiler-authored physical
operand that needs a stdlib or platform TypeDef selects it from that configured provider as part of
its owning lowering. Subsequent phases carry the selected link scope; CIR projection does not repair
a missing scope by looking up vocabulary. In CIR, ilemit resolves an unscoped `fqn` only to an emitted
TypeDef of the output or to a core-assembly primitive.
Anything else is an earlier layer's drop and fails; ilemit has no unscoped search of the compile
references.

Kotlin callable IDs are minted in the declaring compilation's domain, not
globally from the package and signature alone. The SDK and command-line
driver supply the output's identity as the source domain. The stdlib's
frontend KLIB, reference assembly and runtime assembly share one domain.
An imported callable retains its producer's ID; default expressions,
inline payloads and their external uses are not rebased to the caller.
Newly lifted callables use the emitter's same logical module domain plus
their source file coordinate and a file-local allocation ordinal, hashed
independently of their generated CLR name. The declaration and its delegate
operand share the same allocated ID.
A direct `kotc` invocation that supplies BIR for an independently linkable
assembly sets the process environment variable `DOTKT_DECLARATION_MODULE`
to its target name.

### 2.3 `@ClrProperty(access:Int)` bitmask → structured flags (no encoded int)
The stdlib `@ClrProperty` accessor binding encodes read/write as an **int bitmask** (`READ=1`/`WRITE=2`,
`bir2cir Program.cs:580` `out int access`). A "mysterious int" — replace with explicit booleans
`{"read":true,"write":true}` (or two attr fields). Same principle for any binding-annotation argument that
packs structure into an int/string. (`@ClrIntrinsic("System.String.Format")` stays a string — it names one
BCL method, not an encoded structure — but its target should resolve through the shared naming, not ad-hoc.)

### 2.4 Synthetic type/name generation — collision-free + documented (no lossy regex-mangle)
Synthetic CLR type names are built by **lossy regex-mangle** of a type FQN
(`"<>dotkt_ClrH_" + Regex.Replace(fqn, "[^A-Za-z0-9]", "_")` and peers). The abbreviation zoo — `ClrH`
(CLR helper), `K*` (`KIterator`/`KIterable`/`KProperty` Kotlin synthetics), `RW`/`RO` (read-write/read-only
property), `tryval` (try-expr temp), `obj` (object-expr) — encodes a TYPE into a NAME
lossily: `kotlin.Char` and a hypothetical `kotlin$Char` collide (both → `kotlin_Char`), and it is not
reversible. FREEZE: derive synthetic names through a **single registry** that assigns a stable, collision-free
unique name per DISTINCT structured `Type` (dedup by the `Type` node, not by the mangled string), with the
prefix set (`ClrH`/`KIterator`/…) DOCUMENTED here as an enum. Name-mangling is not a serialization DSL, but a
lossy type→string encoding is the same durable-ABI smell (structure hidden in a string) and a real collision bug.

### 2.6 Naming convention — ONE rule for the whole format vocabulary
Every identifier in the serialization vocabulary is **lowerCamelCase**, uniformly: node `k` values, type
`t` values (§1), ALL field names (§2.5.1), `mods` keys (§2.1), `vis` enum values, and carrier field names. Rules:
- **Multi-word → camelCase boundaries; never case-hiding-flat.** `byref`→`byRef`, `isinst`→`isInst`,
  `staticfieldset`→`staticFieldSet`. A boundary between words is always a case change.
- **No cryptic single letters / silent truncations** where they hide meaning: `l`/`r`→`lhs`/`rhs` (applied);
  `e` is KEPT as the DOCUMENTED single-operand field (§2.5 part 1); `bin`/`un`→`binOp`/`unaryOp` (applied,
  de-abbreviated — no short-operator exception).
- **Accepted acronym tags** (documented, treated as a single lowercase unit — like the top-level `k`/`t`
  keys themselves): `fqn`, `tv`, `fn`. These are universal 2-3 letter type-tag units, NOT case-hiding
  multiword flattenings; they stay lowercase. (If one ever appears mid-identifier it becomes `Fqn`/`Tv`/`Fn`.)
- **Documented EXCEPTIONS (different domain, intentionally not lowerCamel):**
  - **.NET attribute TYPE names** are UpperCamel — `KotlinBodyAttribute`, `KotlinDotKtAbiAttribute`,
    `KotlinStdlibCallableAttribute` — because they are CLR types and MUST follow the CLR/BCL convention. Their
    *constructor-arg / field* names still follow the lowerCamel rule.
  - **carrier codec tags** use the `type/version` shape — `"bir-json/1"`, `"bir-msgpack/1"` and `"dotkt-abi/1"` — and are not vocabulary
    identifiers; the `/` separates codec from schema-major.
- **SCOPE — vocabulary, NOT payload data.** This policy governs the format's OWN identifiers (the
  meta-language: `k`/`t` tags, field names, `mods` keys, decl kinds). It does **NOT** govern the DATA those
  fields carry — the Kotlin/CLR **symbol names** in a `name` value (`{"t":"fqn","name":"…"}`), which follow
  their SOURCE language's conventions and are copied verbatim. Concretely: the BIR type TAG for a by-ref is
  `byRef` (our vocabulary → lowerCamel), but the user-facing Kotlin by-ref SYMBOL is `kotlin.clr.byref`
  (lowercase BY DESIGN — a Kotlin API name, carried as a `name` value, untouched by this policy). Same for
  `kotlin.Int`, `System.String`, a user's `myFun` — `name` values are object-language data, never re-cased.
- **The validator enforces the canonical sets** (§4/§5): any `k`/`t`/field/mod/decl-kind spelling not in the
  frozen spec — wrong casing, an undocumented abbreviation, a synonym — reddens the gate. There is no
  case-insensitive fallback and no alias table; the spelling in this spec is THE spelling. (The validator
  checks VOCABULARY spelling, never a `name`-value's payload.)

### 2.7 Call-evaluation plan — `callEval` / `bindRef` / `delegationBindings` (BIR-only)

**Why it exists.** A Kotlin call evaluates its receiver, then each supplied argument, then the callee's omitted
defaults — each exactly once, however many emitted positions read it. On the CLR the readers are not one position: a
same-module default splices an earlier value, and an imported default (including a generated data-class `copy` default)
uses a `[DotKt.Runtime.CompilerServices.KotlinBodyAttribute]` carrier to bind `{defaultArgReceiver kind}` / `{defaultArgParam n}` to the call's own
values. While a call
was represented TWICE — as expressions substituted into those readers, and as independently hoisted `var`s sorted
ahead of the call — an illegal storage answer forced one of the two to be abandoned, and **no point in that design
satisfies all three of single evaluation, Kotlin order and legal storage at once**. That is a property of the
representation, not of any gate: three successive attempts each fixed one invariant by breaking another (evidence:
PR #270's three iterations and the read-only enumeration at commit `cb4ff8d`, reachable via `refs/pull/270/head`).
The plan replaces the two representations with one.

**Shape.**

```json
{"k":"callEval","type":<Type>,"bindings":[<binding>…],"expr":<the call node>}
{"k":"bindRef","id":"dotkt$b3","sty":<Type>}
```

A binding is a plain object (not a `{k}` node):

| field | meaning |
|---|---|
| `id` | the evaluation-plan key selected by `bindRef`. It does not identify a BIR local or a CIR slot (see *Id namespaces* below). |
| `phase` | `recv` \| `arg` \| `default` — where the value comes from (documentation and diagnostics; the array order already carries the evaluation order) |
| `kind` | `value` \| `address`. An `address` is a slot the physical operation consumes as an addressable location (a byref argument or a value-type/constrained receiver): an ordering marker, never pointer storage |
| `stable` | may this value be READ more than once (a literal, an immutable local/parameter read)? Judged ONCE by the producer and consumed downstream, never re-derived |
| `type` | the CALLER-instantiated semantic type of the value |
| `role` | the source-level phrase a storage refusal names the value by (`receiver of 'copy'`); travels onto the lowered `var` |
| `expr` | the value. For a cross-module omitted default this is the `{"k":"defaultArg"}` RESERVATION `DefaultArgSplice` fills |

**Order rules.** `bindings` is in Kotlin evaluation order, and that order IS the array order — there is no sort key:

1. the dispatch receiver, then the extension receiver;
2. the supplied arguments, in the declaration's positional sequence (contexts then regulars, §2.2);
3. the filled defaults, in the callee's declaration order.

Every reader of a bound value is a `bindRef`. A `bindRef` is a pure READ and may be cloned freely — cloning a read is
not cloning an evaluation, which is the whole point.

**Granularity.** A plan is emitted only where a value can acquire a SECOND reader: a same-module default that reads
one of the call's values, a cross-module omission (a `defaultArg` reservation), or a `callInline` (below).
Without one the positional argument array IS the
evaluation plan — one reader per value, positional order. The standing invariant is the converse: **any transform that
gives a call value a second consumer must go through a plan.** An executable `defaultArg` outside one is refused by
`DefaultArgSplice`. Applied attributes are not executable calls: an omitted imported default occupies its fixed
constructor slot in `args` until bir2cir fills it from metadata. Absent named CLR properties and fields have no slot.

**`callInline`.** `declarationId` selects the body and `owner` carries the scoped type, if present.
`callee` is a callable name, not a type, even when a classifier has exactly the same qualified name.
A spliced inline call's body becomes the caller's, and it may read a parameter any number of times,
in a loop, inside a closure, or not at all — so every value the call SUPPLIES has a second reader by construction, and
a `callInline` binds every one of them. The general rule still decides whether a plan exists at all: a call that
supplies NO value binds nothing and emits no plan — the lambda-only inline call, `run { … }` or a user
`inline fun go(block: () -> Unit)` invoked as `go { }`, where the only argument is the body being spliced. The bound
values are:

- the DISPATCH receiver, then the EXTENSION receiver, then the supplied arguments in positional order — the same order
  rule as every other call. `recvs.dispatch` / `recvs.extension` / `args[i]` hold the `bindRef`s.
- a SPLICED LAMBDA is not a value and is not bound by a call plan: a literal carrier (`inlineLambda`) or a read of the
  enclosing inline function's selected lambda parameter supply the body that `InlineSplice` splices.
  A `noinline` lambda IS a value (a real delegate) and is bound like any other argument.
- an OMITTED default is `null` in its slot. It is NOT a call-site value: Kotlin evaluates a default in the CALLEE's
  scope, after every supplied value, so `InlineSplice` fills it from the callee's own carrier and binds it to a local
  of the spliced block — which is exactly that position, because the call site's bindings are materialised ahead of
  the block. That local is always TYPED, from the callee's parameter closed against the call site; an untyped one
  would reach the suspend lowering as a `kotlin.Any` slot, so it is refused at the splice instead.

**Local binding and storage.** BIR `binding` selects a declaration occurrence, not a name. Both BIR transports encode handles
as encounter ordinals relative to the standalone file or executable payload (including its nested bodies and attached
lifts); every decode creates separate in-memory keys. An inline/default instantiation freshens the bindings it owns, not
free uses. CIR reads and writes use `operand:{kind:"argument"|"local",index}`; a variable or loop declares `slot`, and a
handler with a bound exception also declares `slot`. Argument indices refer to `params`, excluding implicit `this`.
Constructor delegation operands and the body share one frame. Each static field initializer has its own frame,
even when several initializers are emitted in the same `.cctor`. A slot selects an emitter local in that frame;
it is not the index in the final IL locals signature, which may include emitter temporaries. Debug/source names
do not select storage.

**Inline capture inputs.** Every `inlineLambda.captures` entry carries a required expression `value` in the enclosing
frame. In mode `free`, `binding` selects the same enclosing declaration as the body. In mode `binding`, it declares the
independent body input. In mode `dispatch`, the body uses its dedicated `this` instead. The input expression is not a
replacement way to infer which body binding to use.

**Deferred mutable captures.** An `inlineLambda.captures` descriptor for a mutable local not already represented by
shared storage carries `sharedCellType`, a structured type referencing its `refTypes` declaration in the current
generic frame. A local function's leading capture parameter carries the same fact when it forwards that location.
kotc reuses a cell declaration for the same capture shape within one file. A module-wide ordinal distinguishes
local allocations, while a fingerprint of the originating file's package, basename and capture shape
keeps a published inline body's cells distinct from unrelated consumer cells. The facade is not a file identity.
A body carried into another module (an inline payload or a default carrier) names the producer's cell and never
carries a copy: the producer's object literals and closures that capture the same local already take that exact
type. bir2cir therefore selects every cell construction by the cell's constructor identity
`PhysicalOnlyId(<cell>, "cell-constructor")` from the moment kotc's `new` enters bir2cir, records the same selection
on each inline capture that names the cell (`sharedCellConstructorId`), and publishes the cell's `v` field as
`PhysicalOnlyId(<cell>, "cell-storage")`. A carried field operand or `sharedCellStorageId` names that published field,
so a consumer that allocates the cell for a materialized capture selects both declarations without reading a name.
An inline capture also carries `sharedCellTypeParams`, the cell's complete generic declarations in the cell's own
frame. Those bounds are instantiated against `sharedCellType.args` when declaring a materialized carrier's frame;
ordinary inline substitution must not reinterpret the independent cell-declaration frame.
This fact does not require allocation: direct inline invocation and direct local-function reads can retain the
original local. When a carrier is materialized, `InlineSplice` uses the declared shared location even for a read-only
capture, and propagates that requirement through local-function declaration identities and their capture arguments.
After materialization decisions, `LocalFunctionLowering` passes a remaining mutable capture of a directly called
non-suspend local function as a CLR managed reference, with explicit `byrefLoad`/`byrefStore` operations. A call
borrows the original location rather than taking a value snapshot. Suspend or callable-reference captures require
storage that outlives a direct call and are represented by shared cells instead.
Both BIR and CIR indirect operations evaluate a required `ptr` expression. A variable holding a managed reference
supplies an ordinary local read of that pointer; a store through it changes the pointee, not the pointer slot.
The enclosing variable, forwarding parameters, and materialized captures must agree on the same storage. The hint
survives inline metadata and type substitution but is consumed before CIR; `ilemit` never decides capture sharing.

A Kotlin IR composite is an ordered sequence, not a lexical scope. In statement
position its statements are emitted in place; in value position a BIR
`valueBlock` with `transparentScope: true` evaluates its prefix and returns
its last value. Prefix variables remain visible to later expressions in the
enclosing scope, including uses as CLR managed-reference arguments. An ordinary
block keeps its own scope. Once physical local storage is selected, CIR needs
only the ordered statements and result, not the Kotlin scope distinction.

`InlineSplice` consumes the bindings rather than minting a local per parameter: it substitutes each `bindRef` into the
payload body, and `CallEvalLowering` decides the physical form once, like any other plan. When a use needs an
addressable slot or an assignment target, pinning selects a local binding. This does not evaluate the input again.

The passes that run BETWEEN the splice and `CallEvalLowering` therefore see a `callEval` where they expect a call.
The ones that ask *what does this expression produce* peel it exactly as they peel a `valueBlock` — the bindings are
statements evaluated ahead of the call, so the value is the wrapped call's (`BirGraphStaticType`, `BirNodeType`,
the splice's own covariant-construction widening). The ones that MOVE statements cannot: a
binding is not a statement until this pass makes it one, so a splice that wants a spliced block flattened into its own
statements has to leave a plan alone. `CallEvalLowering` therefore folds what it created — a `valueBlock` whose
`result` is a `valueBlock` becomes one block, in place, evaluation order untouched — which is what restores the single
layer downstream expects.

**Reading a plan's bindings.** A binding is inlined back into its reader only when that reader sits on the node's
EAGER SPINE — the chain of operand positions evaluated once, in order, unconditionally, when the node itself is
evaluated. A read reached through a statement list, a conditionally-taken branch, a loop body or a closure is
evaluated at a different time, a different number of times, or not at all, so the binding is MATERIALISED instead.
`CallEvalLowering` lists the eager kinds rather than the lazy ones, so an unfamiliar kind costs one local rather than a
reordered evaluation. A `stable` binding is exempt: re-reading an immutable value observes neither a side effect nor a
different value, wherever the read is.

**Nesting.** Plans nest — a default that is itself a call with defaults, an inline splice's own bindings wrapped
around a block that reads its caller's. `CallEvalLowering` walks POST-ORDER, so the inner plan lowers first and an id
it does not know is left alone: it belongs to a plan further out, whose lowering substitutes it. The rule that makes
that sound is that **every `bindRef` resolves OUTWARD to an enclosing plan's binding, declared before the reading
position** — a binding's own `expr` sees only the bindings ahead of it in its plan, plus everything in scope outside.
`scripts/verify-schema.py` checks it structurally on BIR; a `bindRef` naming nothing would otherwise survive to the
pass's terminal chokepoint with no way back to the producer that emitted it.

**Id namespaces.** kotc mints `dotkt$bN`; bir2cir mints `cir$bN`, both from their own counters, and `$` is not
writable in a plain Kotlin identifier, so neither can alias a user name or the other's. An id is unique only within
its PRODUCER, which matters at the two points where a plan is CLONED into another document — an inline
`[KotlinBody]` body spliced at a call site, a `@KotlinBody` carrier materialised into a reserved binding. Both
re-mint the ids they carry (`CallEvalLowering.FreshenPlanIds`), so a plan spliced twice into one frame, or a
consumer's own `bindRef` substituted into a producer's carrier, cannot collide. If an evaluation needs a temporary,
`CallEvalLowering` declares a new local and gives each read its binding. Neither the plan id nor the temporary's
display name selects that local.

**Declaration-position call sites.** A constructor delegation (`: this(…)` / `: super(…)`, including a per-entry enum
body's base call) has its arguments on the constructor DECLARATION, with no wrapping expression. Its plan rides the
declaration as `delegationBindings`, an array of the same bindings; `thisArgs`/`baseArgs` read them. An enum entry's
`NAME(args)` needs nothing special — a static field initializer is an expression position.

During an inner constructor's delegation, enclosing-instance reads start from its supplied enclosing-instance
parameter, not from the new object's still-uninitialized capture field. This applies to every enclosing receiver
in a nested chain. After delegation, instance initializers and ordinary bodies use the field-rooted receiver chain.
kotc authors these Kotlin receiver facts; later stages do not reconstruct initialization-phase semantics.

**Default representation entry.** Imported default expressions are source-vocabulary graphs, even when their
carrier is attached to an already-physical referenced declaration. Materialize omitted defaults before nullable
generic representation selection. An inline call carries its materialized defaults in
`preparedDefaults`, parallel to `args`; receiver and earlier-parameter tokens stay deferred until the inline
splice has evaluated and bound those arguments. Representation selection must visit carried helper, closure,
and suspend-lambda declarations in their own generic frames, separately from their construction applications.
Temporary declaration staging is internal to bir2cir and is removed after representation selection; it neither
changes the emitted API nor authorizes ilemit to reconstruct a missing frame. A prepared default is already in
the caller's physical frame and must not undergo source type substitution again when its tokens are bound.
Inline-body metadata preserves this prepared graph for consumers; it is consumed with the inline call and
does not survive into CIR. Late inline expansion must not re-materialize a raw source default using physical
arguments. A missing prepared default is malformed internal input, not a reason to enter a fallback path.

**Lowering contract.** Inline bodies and imported defaults expand in one recursive traversal. An omitted default
is materialized before visiting its children, so inline calls inside defaults and defaults inside inline bodies
are both expanded; lifted helper bodies use the same traversal. Join and ownership normalization follow only
after that expansion completes. Call-evaluation lowering consumes a plan once its readers are final.
Normally this is after expansion. A non-identity alias base adapter must first consume its already-complete
delegation plan (no unfilled defaults), before it moves the argument readers into `preStmts`.
Nested calls keep their own plans. Both paths use the same materialization rules:

- a binding with exactly ONE reader is inlined back into that reader (the emitted CIR is what it would have been with
  no plan at all) — unless doing so would REORDER it: an inlined binding is evaluated at its reader's position, and
  the plan's order is not the argument array's, so a binding read later in the node than a binding that follows it in
  the plan is materialised instead;
- a binding with SEVERAL readers becomes a `var`, evaluated once and loaded per reader; a `stable` binding is inlined
  at every reader instead;
- a binding NOTHING reads is still evaluated as a `var` — Kotlin evaluates every value a call supplies — unless
  evaluating it is unobservable, in which case it is dropped;
- **order is never traded.** The invariant, stated once: *the emitted pre-call statement sequence is ordered by plan
  position, and a binding that emits ANY pre-call statement forces every earlier non-stable binding to emit one too.*
  Every binding is handled at its own position in ONE stream, so this holds whatever mix of kinds a plan carries — it
  is about pre-call WORK, not about which bindings happen to become `var`s;
- an `address` binding never becomes a value-copy `var` — no storage holds a managed pointer — and splits by what its location's
  ROOT is. An lvalue FORMER (`local`/`field`/`arrayGet`/…) designates storage without evaluating anything itself, so
  only the impure VALUES it is computed from move, in the location's own operand order, leaving a pure location in the
  slot: `byref(mk().f)` pins `mk()`, `byref(a[i()])` pins `i()`, `byref(x)` pins nothing. Any other root IS an
  evaluation, so the whole location moves to the binding's position — into a `ref T` local (`byrefOf`) when the
  location's own DECLARED type is a byref, else into a plain `T` local whose ADDRESS the slot takes, which is what
  taking the address of an rvalue means. The decision is by declared type, never by node shape: storing a `T` into a
  `T&` slot is unverifiable IL, and the frontend accepts `byref(<rvalue call>)`. Every pinned local is TYPED — an
  untyped local is unverifiable IL, so a node the shared deriver (`bir-common/NodeType.cs`) cannot type is a hole in
  the deriver and says so, never a `kotlin.Any` fallback. Stage 0 uses this same form for value-type and constrained
  receivers and for selected byref parameters (including lifted captures) left of a suspension. Evaluate location
  inputs and byref argument checks at their source position, then retake the address after resumption without
  spilling a managed pointer or copying the pointee. Operand role, rather than node kind alone,
  determines the surviving path: the receiver of a field owned by a value type remains an addressable link, while
  an array, index, stack-buffer bound, call root, or reference-type receiver is a computed value fixed at its plan
  position. Thus an `arrayGet` may be a surviving receiver in `array[i].field` but a pinned value when used as another
  access's index. ilemit consumes the surviving CIR path recursively as `ldelema`/`ldflda`. A real property accessor
  and `Nullable<T>.Value` remain rvalues and therefore use the ordinary temporary-address fallback; only a CIR access
  explicitly resolved as a field denotes field storage;
- a delegation's plan becomes the constructor's `preStmts`, which ilemit emits ahead of the `this`/`base` call.

It decides NOTHING about storage. A `var` here is a request for a scoped local; whether a coroutine state machine may
keep it in the frame or must promote it to an instance field — and whether the CLR admits the type at all — is
`SuspendColdLowering`'s single decision, from liveness at state-machine construction
(`docs/dotkt-semantics.md` §4d/§7).

**A SECOND producer, for a second reason: suspension order.** kotc emits a plan where a value can acquire a second
READER. bir2cir's suspend lowering emits one where a value must be evaluated on a particular SIDE of a suspension, which
is a different question with the same answer. Its owning stage 0 (`SuspendOperandPlan.Source.cs`, invoked once across
all roots by `SuspendColdLowering.ApplyNamedSource` through `SuspendModuleContext.PrepareStage0`) runs after slot
materialization and before any named or lambda state machine is built, still before the single DOM frontier. It
wraps a node whose operands contain a suspension in a plan binding every operand in array order, and lowers it on
the spot through `TypedCallEvalLowering.MaterialiseOwned`, sharing the call-evaluation policy and supplying the ordering itself:
every operand LEFT of the last suspension-bearing one is forced to a `var`, and so is that operand when the node is
itself a suspend call — which is what lifts a nested suspension out of a suspending call's own argument list, where the
state machine would otherwise write the outer resume label and let the inner suspension overwrite it. The last-position
scan follows the current frame's CFG, including the authored control flow of a suspending `for` body. Genuine nested
lambda frames stay opaque.
Operands to the RIGHT are left in their slots, because Kotlin evaluates them after the resume; forcing one would be the very reorder the
plan prevents. So the plan's `force` input, when present, IS the ordering answer and the two general order rules above
are skipped — they would only re-derive it, or contradict it.

**WHICH nodes, exactly — this is coverage, not a universal rule.** Stage 0 acts on the kinds and exact value-bearing
slots its operand descriptor (`EvalOrderOf`) names. These are binary operations and object equality (`lhs`, `rhs`),
concatenation (`parts`), calls and constructions (`recv` when present, then `args`), array reads and writes (`array`,
`index`, then `value`), field and CLR-property writes (`recv` when present, then `value`), delegate/Object/constrained
calls, array and collection construction (`size`/`init` or `elems`), and maps (each entry's `key`, then `value`). The
descriptor also walks the expression of each spread-vararg part. It records both extraction order and the source slot,
so reassembly cannot silently omit a newly covered
operand. This remains a kind-specific contract rather than generic schema recursion: **nothing downstream may treat
"a descriptor-bearing node" and "any node" as the same set**. In particular, storage/liveness analysis stays
conservative about operands generally (`SuspendLiveness.ReReadOperands` re-reads every operand it finds).

Nothing else changes: the bindings are ordinary `cir$b…` bindings in bir2cir's own id namespace, `stable` is the
same Q1 answer (`ValueStability.IsReReadable`), and the vocabulary still does not survive its own lowering. A stage-0
plan that materialises nothing rewrites nothing — a node with no suspension among its operands is left byte-identical,
which is what keeps suspension-free code out of the diff.

**A THIRD producer, for a third reason: a parameter the CLR mapping maps AWAY.** `MemberCallSubstitution` lowers a
Kotlin constructor onto a BCL one that has no slot for one of its arguments — `HashSet(initialCapacity, loadFactor)`
onto the capacity-only overload, because the CLR has no load-factor concept. Kotlin evaluated that argument, so the
question "what does a value with no reader cost" is exactly the one the plan already answers: the mapping binds every
ORIGINAL argument in Kotlin order, gives the KEPT ones a `bindRef` in their slot and the mapped-away ones no reader at
all, and lowers it on the spot through the same `Materialise` (no `force`, so both general order rules apply — the
prefix rule is what stops a kept value sliding behind a mapped-away one). Asking Q2 a second time at that site instead
is what the single-classifier rule forbids. The result is a `valueBlock`, or the bare call when nothing materialises —
which is every construction whose mapped-away argument is a literal, so the `HashSet(16, 0.75f)` idiom is unchanged.

Because this producer runs after `TypedCallEvalLowering.Apply`, the block it mints is not folded by that earlier
source-plan normalization and may nest inside another block's `result`. Consumers recurse, so nesting is tolerated rather
than normalized here. At final CIR admission, after suspend lowering and physical value coercions,
`TypedPhysicalOperandNormalization` gives returns, loop transfers, stack allocations and protected-region entries
inside ordered operands an empty physical evaluation stack. It materializes each hazardous operand as a whole,
snapshots preceding values in order, and keeps conditional/loop prefixes at their guarded or repeated evaluation
site. Managed-reference argument locations and native value receivers retain storage identity rather than becoming
copied value temporaries. Generic receivers use the exact CLR `Type.IsValueType` fact: value instantiations retain
their address, while reference instantiations snapshot the receiver value before later operands can reassign it.
Catch/structured-loop declarations scope spill typing to their bodies, and constructor delegation operands use
`preStmts` before the implicit `this` stack prefix. Nested declarations own a separate evaluation stack.
Spill slots use the current authored CLR call/constructor contracts and lexical declarations, not earlier Kotlin
result stamps. Compiler-created address temporaries therefore never enter semantic suspension hoisting.
Suspend lowering relies on this pass for the same transfers: it moves the statements of a `valueBlock` or `cond` out of
their expression only when they contain a suspension. A `return`, `throw` or jump without one keeps its evaluation
site, including inside a structured loop that suspend lowering leaves in place.

**Phase.** `callEval`, `bindRef` and `delegationBindings` are BIR-only. Constructor `preStmts` preserve IR
statements before delegation (including full value class field initialization); materialized argument
bindings follow those statements in CIR. `CallEvalLowering`
asserts the split at its own exit, and `scripts/verify-schema.py` enforces it structurally on both documents. Stage 0's
plans are made and lowered within one pass, so they too never appear in a serialized document.

Materialized value bindings, including spliced lambda parameter bindings, retain a transient single-initialization
fact through cold lowering. Once constructor
references are resolved, bir2cir can retain an allocation's exact CLR type in such a local, rather than its broader
Kotlin projected surface. If suspension spills the binding, its field layout stays unchanged; reads use an explicit
conversion backed by that same allocation fact, including local-to-local and local-to-field copies into further
operand temporaries. Only bindings carrying the producer-authored fact participate in this propagation. These facts are
local to the generated method frame and are consumed before CIR serialization in runtime/application builds.
Metadata-only reference builds skip this physical value-flow pass; their retained initializer IR may still carry
the inert annotation, which has no emitter semantics. These facts do not narrow user storage or
public declaration signatures, which may legally carry other generic instantiations, including value-type elements.

**`defaultCarrier.lifted` is unchanged.** A carrier's lifted method declarations remain a RAW TOKEN payload parsed out
of the `KotlinBodyAttribute(index, codec, byte[] content)` payload, not plan vocabulary: they are declarations re-hoisted into the
consuming file class, and nothing about them is a call-site value. Only the carrier's `expr` is token-substituted, and
its `{defaultArgReceiver kind}` / `{defaultArgParam n}` tokens resolve to the call's `bindRef`s. Receiver `kind`
distinguishes `dispatch`, `extension` and an inner constructor's `enclosing` instance; an ordinary `{this}` nested
inside a closure/SAM/suspend-lambda is that synthesized frame's own receiver and is not a carrier token.
An inner constructor's farther enclosing receivers are chains rooted at its `enclosing` token, never at
`dispatch`: the object being constructed does not exist at the omitted-argument evaluation site. Each lexical
capture read in these constructor-default chains retains its private-access fact so bir2cir can resolve the
referenced declaration and select the cross-module access mechanism. Carrying defaults temporarily installs these bindings and restores ordinary
receiver bindings before rendering the constructor body or subsequent members.

## 3. Labels & naming (conventions consumed as opaque strings)
- SM / coroutine method names: `<name>$dotkt_suspend` (cold entry), `<name>$sm` (state machine class) —
  chosen by bir2cir, opaque to ilemit. Resume labels: integer CFG `id`s (ilemit consumes only `label`/
  `goto`/`brIf` with int ids; no textual resume-label vocabulary).
- Synthetic types `<>dotkt_*`; capture fields `__outer`/`$this`/`__self`; temp vars via a fresh counter.

## 4. Shared helper API (single-source — the anti-drift linchpin)

The `type` union and its `x-dotkt-model` annotations in `bir-cir.schema.json` own the structural
type declarations and boundary codecs. `scripts/generate-ir-model.py` emits the C# partial records,
streaming JSON reader/writer and Kotlin sealed hierarchy/JSON writer; `--check` verifies checked-in
generated files without rewriting them. Model annotations
describe language-specific API placement, not another wire schema: for example, C# retains the
rank/SZ-array view while Kotlin does not acquire CLR physical signature fields. The schema gate
checks generation and the Kotlin model's JSON output alongside the existing shared C# self-tests.

Source alias declarations use the referenced `kotlin-typealias.schema.json`. Its model annotations
generate Kotlin and C# source records and boundary codecs too: `discriminator` and `variantSuffix` place
closed cases in sealed unions, and language-specific integer annotations retain source metadata widths.
The `literalText` codec annotation reuses the schema's shared UTF-16 literal contract without introducing
a second model or generic extension-data bag.
The producer carries typed declarations, annotations and source type references until file output;
bir2cir reads this domain directly into the C# model before creating the remaining BIR DOM, then
freezes typed declarations to carrier bytes. dll2klib decodes those bytes directly into the same
source model and projects its facts to KLIB; neither path constructs an alias JSON DOM or reparses
JSON text. The schema gate checks actual Kotlin output through both compiled C# codecs and the
KLIB type/annotation projection. These are not executable CLR types. Semantic relations remain in the owning
producer and validator rather than becoming CLR representation choices in the generator.

Semantic equality, classifier identity, delegate-argument order and CLR representation decisions
remain in their owning helpers/passes. JSON boundary encoding is separate from structural model
declarations. This generated type vocabulary is an incremental foundation; it does not itself
replace expression/declaration DOM manipulation or implement the binary transport.

ONE type read/write per language, used by EVERY site. No other code parses/builds a `Type`.

**Kotlin (kotc)** — `kotc.bir.TypeNode` (sealed) + `TypeNode.toJson()`.
`birType(IrType): TypeNode` produces the node; nothing emits a type string.

**C# (bir2cir / ilemit / dll2klib)** — the shared, generated `DotKt.Bir.TypeNode` record hierarchy plus
`ReadJson(ref Utf8JsonReader)` / `WriteJson(Utf8JsonWriter, TypeNode)` boundary codecs are defined in
`DotKt.Ir.dll`, referenced by all three tools. `Parse(string)` and `ToJson(TypeNode)` use these codecs
directly, without constructing a JSON DOM.
The `Read(JsonElement)` / `Read(JsonNode?)` / `Write(TypeNode)` DOM adapters remain for passes and consumers
not yet migrated to typed documents; they are not a serialization/reparse handoff between typed passes.
Physical CLR fields and variants belong only to the C# model: `Fn.Clr` is absent in kotc
BIR and required on ilemit-facing function types; ranked arrays, pointers, function pointers and signature
modifiers retain the exact phase contracts in §1. Serialized types are read only through `TypeNode`; internal CLR identity lookup and
signature-key canonicalization consume the resulting nodes rather than parsing wire-format strings.

## 5b. Reference declarations (dll2klib → kotc)

`dll2klib` projects one reference assembly to one packed metadata KLIB. The
[declaration-scope extension](design-dll2klib.md#klib-representation) keeps
already-bound type references distinct when assemblies export the same Kotlin
spelling. `kotc` restores the scope at deserialization, independently of source
name lookup and visibility. Physical CLR ownership on a projected declaration
is carried by `kotlin.clr.ClrExternal` and forwarded into BIR without
reinterpretation.

For projected CLR fields, this carries an opaque `fieldKey` for the selected
FieldDef. It identifies the scoped declaring type, field name, static/instance
kind, and open CLR field signature, independently of the metadata row number.
Field operands carry that key in BIR as `nativeFieldKey`. bir2cir binds it to
the exact FieldDef and applies the constructed declaring type along the
receiver's base chain. CIR carries the resulting field reference, not the key.
Read, write, and managed-address operations use the same binding.

The fixed `kotlin.clr` intrinsic vocabulary is declared in the CLR stdlib and loaded from its frontend KLIB.

## 7. Structural validation
`scripts/verify-schema.py` (corpus runner `tests/ir/run-schema.sh`, Makefile target `verify-schema`) is the
structural enforcer for this contract. Because `Type` is drift-proof by construction but node FIELD names are
NOT (§2.5 — there is no single shared node model), the validator is node-format's ONLY safety net: it walks the
freshly-emitted BIR + CIR and reddens the gate on any drift.

**What it checks**
- **Types are nodes (§1) — the core invariant.** Enforced by an INVERSE allow-list: the finite set of keys that
  MAY carry a bare string (`STR_OK` — the format vocabulary `k`/`t`, object-language `name` payloads, enum
  entry/underlying/physical-value payloads, the enum keys `scope`/`op`/`vis`/`variance`/`kind`, and the documented
  owner/member NAME islands §2.2.1 plus an external attribute's exact `attrAssembly` metadata scope) is
  fixed; a bare string at ANY other key is a type-token leak and reds. Array string elements are allowed only for
  documented role and flag lists (`STRARR_OK`); generic declarations carry records. The
  `kotlinCompanion.owner`/`.visibility` exception is path-scoped to that declaration fact; it does not re-admit a
  bare `owner` type slot elsewhere. This fails closed across the whole tree — a future
  string type token anywhere reddens without the validator having to enumerate every type slot.
- **Canonical node kinds + type tags (§2.5/§2.6).** Every `{k}` must be in the frozen `KINDS` set (the union of
  every kind the current toolchain emits across a full fresh build — regenerate with `--dump-kinds`); every emitted
  BIR/CIR `{t}` is in `{fqn,tv,star,projection,fn,nullable,oblivious,array,byRef}`. `star` and `projection` are valid only in BIR and must be
  eliminated by bir2cir before CIR. A typo, a retired spelling (`bin`/`un`/
  `isinst`/`isinstRef`/
  `setFieldExpr`/`staticFieldSet`), or an ad-hoc new kind reds. Casing is enforced by set membership.
- **Well-formed types (§1):** each `{t}` carries its required fields with the right value shapes; a `{k}`+`{t}`
  mixed object (roles are disjoint) reds.
- **Current rich-enum declaration facts:** `enumRich:true` and the exact `richEnum` member map occur together only
  on a root `types[]` class declaration, accept empty or populated entry maps, and are absent from CIR.
- **`mods` keys ⊆ the frozen set, `vis` ∈ the enum (§2.1).**

**Coverage** = freshly emitted stdlib and application BIR/CIR. `tests/ir/run-schema.sh` drives the structural
validator, and `make verify` includes the schema and sanity gates.

**Carrier (§0) scope.** The `[KotlinBody]` and `[KotlinDotKtAbi]` payloads ride as CLR attributes on the
emitted assembly, not as document nodes, so they are out of the document walk. The shared codecs check the
selected encoding on read. Round-trip tests exercise consumed carriers end-to-end. The document walk validates
structured IR where it appears in the emitted corpus; it does not unpack and revalidate each assembly
attribute's encoded body.

**Residual string type slots structuralized to land the enforcer clean** (bir2cir/kotc were still injecting a few
bare-FQN strings the wire format forbids):
- `to` is deliberately shared: under `k:"conv"` it is a structured target type; under `k:"for"`/`k:"forRange"` it
  is a range endpoint expression. The parent `k`, never the child's value shape or global key uniqueness, owns the role.
- Synthetic `<>dotkt_KProperty` interface refs (kotc `synthDelegate`/`kPropertyDefs`) — `str(iface)`/literal → `fqnJson`.
- `newSuspendLambda`'s `typeParams` is one complete declaration frame (name, variance, reification and bounds),
  not a type-usage slot or a second name-only view. A DISTINCT `typeArgs` (a type-USAGE list) is the SM **construction channel** (#75
  Batch B, 2A): each generic `newSuspendLambda` carries the ORIGINAL enclosing type for every dense SM parameter, so
  `SuspendLambdaLowering` instantiates `new smName<typeArgs…>(…)` without interpreting a declaration position in the
  enclosing generic frame. Omission on a generic node is malformed internal ABI; only a non-generic node may omit the
  list. A non-dispatch capture declares its own `binding` for the body; its name describes the generated field only.
  The enclosing dispatch receiver, when captured, is identified by `outer:true`; bir2cir consumes that explicit marker
  when routing body `this`. The required `capValues` carries exactly one enclosing-frame expression per capture, positional with
  `captures`, or an empty array if there are no captures. Every capture expression is selected at construction;
  neither the descriptor's name nor its receiver role supplies a missing operand. `funcType` is the canonical Kotlin function
  type: an extension receiver appears
  only in `funcType.recv`, while `funcType.params` contains regular parameters. The node's physical `params` remains
  receiver-first because those descriptors supply the state-machine field names and `create` arguments. Receiver
  reads in `body` select that leading parameter explicitly; a bare `this` is therefore reserved for a captured enclosing
  dispatch receiver and bir2cir never guesses which meaning was intended.
The OWNER-FQN and SIG-KEY string islands (§2.2.1) are deliberately OUT of scope — they are not document type slots
(owner is its own slot kind; the sig-key is a transient reflection-comparison key), so `STR_OK` allow-lists the
narrow owner/member-name keys and the validator never flags them. As of #48, `ownerType` is NO LONGER one of those
keys: kotc emits EVERY owner slot (`owner`/`ownerType`) as a structured `{t:"fqn",…}` node (the last bare-string
sites — top-level file-class calls, `__mref` interop forwarders, class-delegation forwarders — now use `fqnJson`),
so `ownerType` is removed from `STR_OK` and the owner-FQN island survives ONLY as ilemit's private in-assembly
`_types` string-keyed lookup, never on the wire.

**`sty` — the frontend static-type stamp (#122, BIR-only transient).** kotc stamps the instantiated `node.type` as a
structured `{t:…}` `sty` slot on every value node (`local`/`callStatic`/`callInstance`/`field`/`lateinitGet`/
`staticField`) at its `expr()` chokepoint, so bir2cir's `StaticType` CONSUMES the frontend-resolved operand type
instead of re-resolving a callee return against the ref.dll. bir2cir carries it across the passes that synthesize
new nodes (MemberCallSubstitution / NetInteropBinding stamp `sty` onto the clr* nodes they build) and STRIPS it in
`BirTypeLowering` before CIR — like `overrides`, it is bir2cir-internal metadata, never reaches CIR/ilemit. Its
VALUE is a `{t:…}` node, so `verify-schema` validates it as a type node with no `STR_OK` entry. The
primitive-shorthand LEAF vocabulary (`int`/`void`/`object`) inside a structured `fqn.name` stays a sanctioned
below-kotc CLR-resolution form (ilemit normalizes toward it via `PrimShorthandName`), NOT a value-slot string.

**One deriver, two layers.** *What type does this node produce* is answered in ONE place per fact. `bir-common/
NodeType.cs` owns the NODE-LOCAL answer — a stamp, then whatever slot the kind carries its own result type in,
recursing through the caller's deriver for the kinds whose type is an operand's. `StaticType.Surface` is founded
on it and adds ONLY what a node cannot know about itself: the enclosing lexical scope (a synthesized `local`
read), and the name-keyed `kotlin.Array<E>` spelling its classifiers match instead of the structural `{t:array}`
a declared slot needs. A stamp-less desugar is typed through its own shape — a `cond` by its LIVE branch (a
`throw`/`return` arm produces no value, so it cannot answer for one that does), a `valueBlock` by the `var` it
declares — because the alternative is a spill slot with no type, which is unverifiable IL and so a refusal to
compile accepted source. This covers a `cond` with ONE live arm, such as `!!`. When both arms yield a value, they
can differ (`Nullable<int>` and an erased `object`, or `int` and `long`), so kotc states the join's `type` and each
arm is converted to it.

**Stamp PRECEDENCE — `sty`, then `ret`, then `dynRet`.** One order, stated once in `bir-common/NodeType.cs` and
inherited by every reader (#199). `sty` is the frontend's INSTANTIATED type, stamped per CALL SITE, so where it
exists it is the precise answer. `ret` is emitted only when the callee or its owner is GENERIC — exactly where it
may name the UNinstantiated declared type — so reading it first typed a generic-owner call by its declaration
instead of by its use. `dynRet` is last: on a kotc-emitted `callInstance` it duplicates the instantiated type, and
a bir2cir synthesizer that stamps only `dynRet` means it. No reader restates this order; a second copy is how the
four variants that preceded this paragraph came to disagree.

> **INVARIANT — a pass that changes a node's RESULT TYPE rewrites or deletes its `sty`.** The stamp is a claim
> about the value the node produces, not a historical note about the node it used to be. A pass that re-owns,
> erases, substitutes or narrows a call/field result (`UncheckedGenericCastReturnErasure`,
> `ConstructedMemberReturnSubstitution`, `InheritedMemberOwnerBinding`, the `clr*`
> reshapes) must carry `sty` with the change or drop it, alongside the `ret`/`dynRet` it already updates. A stale
> `sty` surviving on a retyped node is a bug in THAT pass — never a reason to demote the stamp below `ret`.

That invariant is MECHANICALLY CHECKED, not merely stated (#305). bir2cir runs `SourceStampSanity` over each
owning file's fully-passed BIR immediately before `BirTypeLowering` — the last point at which the stamp
still exists — and refuses a `sty` that names a different type than the `ret`/`dynRet` beside it. The shared
`IrSanity.StampAgrees` documents the accepted-equivalence set and the corpus it is calibrated on; the short version
is that the relation is a REFUTATION test (a type VARIABLE, a `*`, `kotlin.Nothing`, a nullability wrapper, a
spelling difference between the kotlin.*/shorthand/System.* vocabularies, and any
pair of unlike or different-arity shapes all AGREE), so it names only the class that motivated it: a same-shape
pair whose argument names a genuinely different type. A MISSING stamp is not a disagreement — dropping it is one of
the two things this invariant permits.

A pass that CAN compute the new instantiated type rewrites the stamp; a pass that cannot — because what it wrote is
the physical, erased or declared shape rather than this call site's instantiation — deletes it through
`bir-common/NodeType.cs` `DropStampIfStale`, which deletes it *when, and only when, the new result refutes it*. The
qualifier is not caution, it is correctness in both directions: a stamp the new result still describes is worth
keeping (`ret` would answer the same, so nothing is gained by dropping), while a physical erasure that genuinely
changes the result must not leave a semantic stamp that downstream trusts first. For constructed member returns,
exact equality with `sty` is also the slot-level closed-frame marker: an equal `ret`/`dynRet` already belongs to the
caller frame and is not substituted again; a distinct callee-relative result is closed through the constructed owner.
Any bir2cir synthesizer that authors a caller-frame result must carry that exact `sty`, just as kotc does; the
inherited-class/interface forwarding bridge is one such producer. This makes caller-closed calls stable across source
admission and construction-boundary normalization without adding a third `tv` scope. `DropStampIfStale` asks
`IrSanity.StampAgrees`, the same relation the check refutes with, so a pass and the chokepoint cannot answer the
question differently; the check consequently cannot fire on a pass that discharges its obligation this way, which is
the intended outcome and not a gap. The chokepoint is for the pass that has not been written yet.

**No `kotlin.Any` for a slot whose type could not be derived.** A declared slot — a state-machine field, a spill
local, a plan binding — with an underivable type is a REFUSAL that names the shape, not a box: `kotlin.Any` hides
a type the CLR would refuse and converts an earlier layer's dropped stamp into a runtime unbox fault. The
`kotlin.Any` occurrences that remain are ABI, not fallback (the cold entry's `Any?` return, `Continuation<Any>`,
`Result<Any?>`); `docs/dotkt-semantics.md` §7b holds the site-by-site triage. The refusals cannot fire on the BIR
the frontend produces, which is why they are witnessed by synthetic documents under `tests/ir/lowering/reject-*`
rather than by Kotlin source.
