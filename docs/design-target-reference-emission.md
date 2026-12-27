# Target-reference emission universe

DotKt has three distinct CLR assembly universes. Their owners and identities remain separate even
when two `System.Type` objects have the same `FullName`.

| Universe | Selected by | Purpose |
|---|---|---|
| compiler host | the runtime executing `ilemit` | runs Reflection.Emit and the tool itself; owns no output identity |
| target compile references | MSBuild's resolved compile set or the direct driver's targeting-pack set | authority for contract type/member availability and metadata identity |
| target runtime references | MSBuild's resolved runtime set, including copy-local assets | disambiguates contract/runtime twins in the compile set; owns RID asset selection |

`bir2cir` resolves Kotlin meaning against target compile references and serializes the resulting CLR
identities into CIR. `ilemit` encodes those identities. The compiler's own execution TFM does not
select the framework written to a user assembly.

Installing a target's runtime is necessary to execute on that runtime, not to
select code generation. See [Choose a .NET target](user/targeting.md) for build
prerequisites, supported targets, and their stdlib families.

## Target context

`ilemit` requires `--compile-refs` and constructs one long-lived `MetadataLoadContext` through
`ManagedReferenceCatalog`. Its `TargetReferenceUniverse` validates the supplied managed references
and target core assembly, loads the exact selected paths, and rejects missing or ambiguous identities.
There is no directory scan, TPA discovery, or host fallback for target references.

The SDK, direct driver, stdlib self-build, and special test drivers pass their compile set explicitly.
An absent or empty set is a CLI error. Target-context types are used throughout emitted declarations,
constraints, generic construction, member operands, attributes, helper calls, and override wiring.
A target generic definition combined with an emit-time type parameter uses the CLR's
`Type.MakeGenericSignatureType` adapter and mechanically re-anchored member wrappers.

Raw output carries target assembly scopes directly; it does not need post-emit scope repair.
Host objects may execute the compiler, but do not supply alternate target type or member identities.

## Target capabilities

`bir2cir` owns target-dependent representation choices. Its
`TargetRuntimeCapabilities` belongs to one `ReferenceMetadataIndex` and uses
that compilation's reference catalog. It resolves exact accessible declarations
in their framework assembly scopes, follows scoped forwarders, and checks the
signatures required by the encoding. A same-named type from another assembly,
a different overload, or a member present only on the host is not evidence.
Selected member operands are carried into CIR. The compiler does not probe the
host runtime or store a capability bitmap in BIR or in output assemblies.

The SDK and direct driver also supply a declared framework moniker; the backend
parses it into a framework identifier and runtime floor before lowering.
This is needed for generic `UnsafeAccessor`: its attribute metadata does not
advertise generic support. Both the exact accessor encoding and a declared
`.NETCoreApp` runtime floor of at least 9 are required. An unknown floor does
not enable it, and a newer floor does not make up for a missing encoding.
`ByRefLikeGenerics` is a separate feature. Non-generic accessors remain
available on .NET 8 where their metadata contract is present.

When a relocated access needs a generic accessor that the runtime does not
support, lowering can emit a relay in a compiler-owned scope that has legal
access. The relay retains the selected declaration, generic frames, dispatch,
and any live field address. Exported inline and default bodies prepare required
entries in the producer, where lexical access is known; consumers link the
published entry instead of widening the original member or selecting it again.

## Stdlib families

Each stdlib family is built against its own floor. NuGet selects compatible
runtime and toolchain assets; the selected toolchain family's KLIB, private
reference DLL, and `.links` go with that family's runtime DLL. The direct
driver uses the same family selection. Neither path changes the app's
framework compile references to the stdlib floor. See
[Standard-library artifacts](architecture.md#standard-library-artifacts) for
the separation of these files and their link identities.

The stdlib build uses the same scoped capability checks. It adds the
`OrderedDictionary` source fragment before FIR only when the floor references
provide the required type, constructor, and method, preserving the Kotlin
facade. Other stdlib operations keep the same Kotlin surface and choose a
physical implementation in `bir2cir`. On .NET 8, vector allocation uses
the runtime array's element type with `Array.CreateInstance(Type, int)` in
place of `CreateInstanceFromArrayType`; the delegate single-target test uses
invocation-list length when `HasSingleTarget` is absent. These are stdlib
lowerings, not substitutes for unavailable framework APIs in app code.

## CIR member identity

Every external member crosses the CIR boundary as a scalar `memberRef` containing the target
assembly, exact declaring type, name, generic arity, calling convention, return and parameter
signatures, and custom modifiers. `ilemit` maps that identity to exactly one target metadata
declaration and fails on zero or multiple matches. It does not repeat overload resolution or select
by assignability, inheritance preference, or reflection order.

The emission-only exceptions and role-keyed `wellKnownRefs` contract are documented in
[architecture.md](architecture.md). Member identity and serialized signatures are defined in
[bir-cir-spec.md](bir-cir-spec.md).

## Verification

`tests/target-universe` inspects the raw emitted artifact, covering primitive and constructed generic
signatures, delegates, assembly/framework attributes, external bases/interfaces, public signatures,
and absence of assembly-local nullable metadata TypeDefs. SDK, reverse-interop, ILVerify, stdlib,
coroutine, and roundtrip gates also exercise direct target-scoped emission.
The [target-universe gate](../tests/target-universe/run.sh) checks scoped
capabilities; the [packaged family gate](../tests/packaged-sdk/stdlib-families/run.sh)
checks the selected assets and execution on matching runtimes.
