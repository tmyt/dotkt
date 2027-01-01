# Compiler architecture

DotKt reuses the stock Kotlin frontend and replaces the backend with a CLR pipeline whose
frontend dependencies are ordinary KLIBs:

```text
CLR reference DLLs -> dll2klib -> reference KLIBs --+
                                                     v
Kotlin source + stdlib frontend KLIB ------------> kotc -> BIR -> bir2cir -> CIR -> ilemit -> CIL
                                                                      ^
                                                            CLR reference metadata
```

## Layer responsibilities

| Stage | Inputs | Owns | Must not own |
|---|---|---|---|
| `dll2klib` | One referenced CLR assembly plus the resolved reference catalog | ECMA-335 declaration metadata projected into Kotlin vocabulary as one metadata-only KLIB | CLR implementation bodies or downstream physical lowering |
| `kotc` | Kotlin source, stdlib frontend KLIB, reference KLIBs | PSI/FIR/IR processing and BIR serialization | CLR physical representation or BCL policy |
| `bir2cir` | BIR, stdlib reference assembly, referenced CLR assemblies | Kotlin-to-CLR type/call substitution, inline and suspend lowering, CIR production | Frontend symbol resolution |
| `ilemit` | CIR, exact target compile references, and temporary runtime references | Mechanical CIL emission through `System.Reflection.Emit`; target metadata encoding | Kotlin-language or stdlib-binding policy, target inference from its execution runtime |

`Bir2Cir.Lower` returns CIR objects from `DotKt.Ir.dll` (the existing `DotKt.Cir` namespace),
and `IlEmit.Emit` consumes the same objects without a file or codec handoff. Hosts should reference
the assemblies from the same `DotKt.Toolchain` version. The tool folders carry identical IR copies
so that each CLI can still run on its own; there is no separate IR package.
See [Hosting ilemit](bir-cir-spec.md#hosting-ilemit).

The SDK hosts both APIs in one MSBuild task; it still runs kotc and dll2klib
as separate tools. MSBuild hands the task resolved references, resource and
assembly options, and output paths. The compiler APIs retain responsibility
for lowering and emission. For custom hosts, `BirBuffer.Read` reads a supported
BIR file, and `Bir2Cir.Lower` accepts `BirLoweringOptions` to select Release
and reflection-restricted semantics and receive diagnostics. Lowering calls
are serialized within one loaded compiler instance. The standalone
`bir2cir` and `ilemit` CLIs remain available for inspection and independent
build pipelines.

Hosts can pass the target framework moniker (for example, `.NETCoreApp,Version=v10.0`)
through `BirTargetRuntime.FromFrameworkMoniker` to `BirLoweringOptions.TargetRuntime`.
The CLI equivalent is `--target-framework-moniker`. This supplies the runtime
floor for behavior without a metadata marker; omitting it leaves that floor
unknown. It never adds types or members to the compile references.

The compiler execution runtime is not the emitted target. `ilemit` receives the same exact compile-reference set
selected by MSBuild, keeps it in one target `MetadataLoadContext`, and treats it as the sole authority for contract
identity. Runtime references only disambiguate contract/runtime twins and supply deployment assets; they do not add
compile-time member availability.
See [Target-reference emission universe](design-target-reference-emission.md).

## Application build outputs

A no-op build skips the backend. Missing outputs or relevant input changes
invalidate it; changes confined to emission (such as PDB or assembly resource
settings) can rerun the backend without running kotc. The task does not depend
on an in-memory cache surviving across builds. CIR files are opt-in
[inspection exports](bir-cir-spec.md#cir-files), not a compiler handoff.

The SDK asks for a declaration-only reference assembly only when `ProduceReferenceAssembly` is
enabled. It uses the same resolved declaration graph as the implementation, preserving signatures,
constraints and Kotlin metadata while omitting executable bodies. This is distinct from the stdlib's
binding assembly below.

For source-line debugging, `kotc` provides lexical Kotlin source spans, `bir2cir` retains those
facts on authored operations as it lowers them, and `ilemit` attaches sequence points to their
actual IL offsets. The external Portable PDB and implementation DLL carry matching identities.
Reference images do not have PDBs, and exported executable metadata carriers do not copy the
producer's visible source positions into another module.

## Imported source-metadata Strings

Class and package String constants use ordinary KLIB `STRING` values and
refer to the fragment's string table. Kotlin's constant evaluator reads them
from metadata without a runtime getter or a DLL reread.

Typealias annotation Strings are retained in structured DLL metadata, not native
CLR SerString. At DLL-to-KLIB serialization, tables needing unpaired UTF-16 units
declare `dotkt_string_table_codec=utf16le-base64-indexed`. Each fragment's final
row lists the selected indexes; only those rows contain raw UTF-16LE/Base64.
Normal values and all existing source indexes remain unchanged.

The metadata-provider adapter restores the table before constructing Kotlin's
standard declaration/annotation deserializers. App and native/stdlib sessions
retain the original library order, visibility, forward declarations and source
metadata. Independent KLIB readers must use `clrKlibNameResolver` for these
fragments. The index row is transport data, never a source
string, and restoration must precede semantic use. This does not change Kotlin
String types or the native CLR custom-attribute SerString limitation. See
[the KLIB representation contract](design-dll2klib.md#klib-representation).

## Standard-library artifacts

The CLR stdlib has three deliberately separate views:

| Artifact | Consumer | Purpose |
|---|---|---|
| `kotlin-stdlib-clr-frontend.klib` | `kotc` | Kotlin declarations and language metadata used for frontend resolution |
| `DotKt.Private.Stdlib.dll` | `bir2cir` | Reference-only metadata carrying `@ClrTypeAlias`, `@ClrIntrinsic`, and related bindings |
| `DotKt.Stdlib.dll` | Emitted applications; `bir2cir` for exact physical linkage | Shipping implementations and physical signatures |

The SDK build links the two final images once. It places `DotKt.Private.Stdlib.dll.links` beside
the reference DLL, not in the application. The two module MVIDs identify the pair. TypeDef,
MethodDef and FieldDef tables map a selected reference row directly to its runtime token; zero
means no shipped definition. The runtime row owns the physical name, owner and signature.
For inherited defaults a separate, sparse relation links each runtime MethodImpl bridge
body to the reference MethodDef it forwards to. One source may have multiple bridges;
the slot itself comes from the runtime MethodImpl, not the reference interface map.

The same sidecar also indexes reference MethodDefs and FieldDefs, including
compile-only members. TypeDefs participate in the twin map, but an external
type operand already has a scoped classifier. Only a member operand needs
this second kind of link. When publishing inline bodies,
defaults, constructor adapters, or inherited method lineage, `bir2cir` uses that key
in place of the private stdlib MVID and token. On import it resolves the key in the
consuming reference image before lowering the body or indexing the inherited slot.
Local fixups and exact references to other DLLs keep their own identities.
When no executable MethodDef describes a stdlib callable reference, its equality token
uses the same portable key. A signature-only row can supply this key without becoming
an invocation target. The original definition keys are only needed when building the SDK.

For V1, the member key is SHA-256 over the ECMA-335 table byte (Field 0x04,
MethodDef 0x06) and the UTF-8 definition key. For a source callable,
[`SourceCallableKey`](../toolchain/kotc/src/main/kotlin/kotc/backend/SourceCallableKey.kt)
encodes the already selected declaration in its own frame. The grammar uses
explicit role and type tags (including a distinct vararg role), ordered parameters and bounds, owner and method
binder **positions**, and length-prefixed names with their scopes. It does
not hash BIR JSON, the spelling of a type parameter, a metadata row number
or an enumeration order. This is neither a lookup by signature nor a second
identity table in user DLLs. Only keys used outside the producing build need
to survive a rebuild; local allocation and the temporary twin join are private.

The split prevents frontend declarations, binding metadata, and executable implementations from being treated as one interchangeable artifact.

A compiler-authored representation declaration can carry its exact Kotlin classifier through the existing
`KotlinDotKtAbi` representation metadata. That declaration association survives in both stdlib twins, unlike ordinary runtime
parameter/result source-slot metadata. `dll2klib` decodes a local TypeDef and an exactly resolved referenced
TypeRef from the same trusted definition metadata; it never recovers source identity from physical names.

## Binding invariants

1. `kotlin.*` symbols come from the frontend KLIB; CLR declarations come from per-assembly reference KLIBs.
2. `kotc` emits Kotlin identities and frontend facts. It does not decide BCL owners, member names, or call shapes.
3. `bir2cir` is the binding layer. It reads reference-assembly metadata and rewrites Kotlin identities to CLR types and calls.
4. `@ClrIntrinsic` and related annotations are substitution metadata consumed by `bir2cir`; they are not runtime dispatch mechanisms.
5. `ilemit` consumes resolved CIR and must not recover Kotlin semantics or implement stdlib recognition.
6. BIR and CIR use the structured vocabulary defined by [bir-cir-spec.md](bir-cir-spec.md) and [bir-cir.schema.json](bir-cir.schema.json).
7. `kotc` serializes each Kotlin `*` as a BIR `star`; it never substitutes `Any`. `bir2cir` alone selects the CLR
   representation: trusted DotKt existential ABI, a known non-generic BCL surface, or the exact-token foreign-CLR
   reflection runtime. `ilemit` sees only the already-authored CIR calls and types.
8. Kotlin companion-extension association remains a BIR semantic fact. `bir2cir` alone partitions the declarations
   by receiver and authors the released C# 14 extension graph. For a generic receiver it also separates the
   source-named, receiver-parameterized C# wrapper from the receiverless Kotlin semantic core; `ilemit` emits both
   descriptions one-to-one and does not reconstruct that relationship.
9. A Kotlin call carries the exact declaration selected by FIR through BIR. `bir2cir` maps that identity to one
   physical CLR member before erased signatures can become ambiguous, and rewrites the declaration and every use from
   the same map. It may use erasure to allocate a stable physical name, but must never use the erased owner/name/signature
   to repeat Kotlin overload resolution. Duplicate CIR method signatures are malformed input; `ilemit` refuses them
   instead of inventing an order-dependent name.

10. An explicit Kotlin `@ClrEnum` keeps its source declaration order as Kotlin meaning while using the selected
    integral values as CLR representation. `bir2cir` authors the trusted type/field carriers that preserve that
    order across generic runtime access and DLL round-trip; `ilemit` only stamps the supplied attributes and literal
    constants. Neither consumer reconstructs ordinals from CLR numeric order or FieldDef order.

11. Every external member `ilemit` encodes as an operand comes from the CIR node's resolved `memberRef`. It performs
    exact metadata lookup — declaring type in the named assembly, one member whose whole signature equals the one
    stated — and no selection: no name-and-arity candidate set, no most-derived rule, no assignability, no
    reflection-order first-wins. A node that names no member is an earlier-layer drop and fails loudly.

    A member of the assembly under construction has no assembly identity to reference, so CIR names it by its exact
    local definition slot instead (`localMethodDefinitionSlot`, `localFieldDefinitionSlot`, the property and event
    accessor slots, and the local slot of a MethodImpl descriptor); ilemit links that slot and checks it against the
    stated owner application, the same way it links an external reference. An override of an external base virtual,
    System.Object's slots included, carries its exact `clrOverrideRef`. Every operand's owner and method type-argument
    counts equal the selected definition's generic arity; a disagreement fails at emit.

    Two things reflect on a member by name and are NOT that, because neither can name a different member:

    - **Delegate mechanics.** ECMA-335 II.14.6 defines a delegate as a class with exactly one `Invoke` and exactly
      one `.ctor(object, native int)`. Fetching either on a delegate type has no candidate set to choose from; it is
      the same kind of act as knowing `newobj` needs a constructor token. This also covers the per-arity
      `Func`/`Action` adapters the emitter synthesizes for instantiations over a type still being built, which
      belong to no CIR node and so have no reference to carry.
    - **Assembly boilerplate.** `typeof` (`GetTypeFromHandle`) and the attribute/metadata stamping the output format
      obliges, which describe the emitted assembly rather than anything a Kotlin program said.
    The test is whether an EXTERNAL member reaches a CIL operand, NOT whether the Kotlin source wrote the call.
    A Kotlin operation the backend expands into a BCL call — `enumValues()` into `Enum.GetValues`, string `+` into
    `String.Concat`, an emitted enumerator's slots
    into `IEnumerator`'s — encodes an external member however the shape got there, so those members arrive named
    like any other: bir2cir stamps them as a per-document `wellKnownRefs` table, keyed by role. They take no
    per-site decision, which is why one table says them all rather than a carrier per node. The EXPANSION stays in
    the emitter; that is a question about which layer owns the shape, and it is separable from whether the member
    is resolved.

    `tests/ir/check-emitter-residual.sh` checks the emitter for by-name lookups using literal names,
    computed names and predicates over an enumerated candidate set.

## Build modes

`bir2cir` distinguishes metadata, runtime, and application builds. The frontend emits one BIR representation; mode-specific physical representation is selected below the frontend boundary. See [design-compiler-modes.md](design-compiler-modes.md) for the artifact matrix.

## Sources of truth

- [dotkt-semantics.md](dotkt-semantics.md): user-visible Kotlin-to-CLR behavior and deliberate Kotlin/JVM differences.
- [bir-cir-spec.md](bir-cir-spec.md): serialized backend contract.
- [design-compiler-modes.md](design-compiler-modes.md): mode-specific lowering and attribute rules.
- [GitHub Issues](https://github.com/tmyt/dotkt/issues): the only task and bug backlog.
- The implementation and verification scripts: final authority for current mechanics when explanatory documents lag.
