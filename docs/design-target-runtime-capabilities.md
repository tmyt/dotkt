# Target runtime capabilities for .NET 8 and .NET 9

Design for [#2550](https://github.com/tmyt/dotkt/issues/2550). This is a migration plan,
not a change to the list of supported targets. .NET 6 and device-specific packaging
are out of scope.

## Two decisions, not one version switch

| Consumer target | Application compile references | Stdlib asset family |
|---|---|---|
| net8.0 | Resolved net8.0 set | net8.0 |
| net9.0 | Resolved net9.0 set | net8.0 |
| net10.0 | Resolved net10.0 set | net10.0 |
| net11.0 | Resolved net11.0 set | net10.0 |

A family is built **once against its own floor**. Compatibility means reusing
that stdlib, not substituting net8.0 framework references for a net9.0 project.
A net9.0 app can call APIs exposed by its own references. It cannot acquire a
different Kotlin stdlib surface or retroactively change a net8.0 library's
implementation. Existing targets retain their current public API.

Keep the [three reference universes](design-target-reference-emission.md)
separate. Run the compiler, build tasks and tools on their existing hosts.
A targeting pack is sufficient to compile; installing a runtime is necessary
for executing that target's probes, not for selecting its code generation.
Neither the host runtime nor loaded implementation DLLs supply target features.

## Where the decision belongs

Follow Roslyn's separation between the
[compilation capability query](https://github.com/dotnet/roslyn/blob/main/src/Compilers/CSharp/Portable/Compilation/CSharpCompilation.cs#L4577-L4578)
and the [assembly's checks of well-known runtime members](https://github.com/dotnet/roslyn/blob/main/src/Compilers/CSharp/Portable/Symbols/AssemblySymbol.cs#L460-L504).
Only the following inputs participate:

1. Resolve a BCL type or member **once**, in its target contract scope. Follow
   forwarders through the compile catalog. Check the exact accessible signature,
   including static/instance, generic arity, parameter and result types. Retain
   the selected definition for emission. An unrelated assembly defining the
   same name, another overload, or a newer target version is not evidence.
2. For runtime features with a dedicated metadata marker, check the exact
   well-known member on the target core type (e.g. a specific
   `RuntimeFeature` field). Do not execute `IsSupported` on the host.
3. Only for a runtime behavior with **no** such marker, consult a single
   runtime-contract policy. Pass the target framework identifier and declared
   runtime floor from the SDK or direct driver to the backend. Do not derive
   it from the host, an assembly's version, an RID or a directory name.
   Unknown floors cannot assert an unmarked feature. A version never supplies
   a missing symbol.

Place the capability queries in `bir2cir`, beside `ReferenceMetadataIndex`,
using the compilation's existing `ReferenceMetadataUniverse` and catalog.
Keep its low-level metadata reader policy-free. Cache borrowed definitions
only for that compile set's lifetime; the policy also depends on the target
contract. Do not persist a feature bitmap in BIR, in a DLL or across service
requests. Include the contract and reference inputs in incremental build keys.

`kotc` receives the applicable Kotlin declarations and emits Kotlin semantics.
`bir2cir` selects a physical implementation, including all concrete member
operands, before writing CIR. No lowerer receives a TFM to parse. `ilemit`
still writes the target framework attribute but never chooses an alternative
implementation. The CLI, in-process API, MSBuild and stdlib build must agree
on the target inputs.

## Evidence and first decisions

Metadata-only probe: one .NET 10 process, a fresh `MetadataLoadContext` per
`Microsoft.NETCore.App.Ref` pack, resolving only that pack's `ref/netX.0/*.dll`
with `System.Runtime` as core. Inspect the core types and the scoped
`System.Collections` definition, not the program's own reflection types.

| Contract inspected | 8.0.0 | 9.0.0 | 10.0.12 | 11.0.0 |
|---|---|---|---|---|
| `UnsafeAccessorAttribute(UnsafeAccessorKind)` | yes | yes | yes | yes |
| Dedicated generic UnsafeAccessor marker on `RuntimeFeature` | no | no | no | no |
| `RuntimeFeature.ByRefLikeGenerics` | no | yes | yes | yes |
| `OrderedDictionary<K,V>`, capacity/comparer constructor and `Add(K,V)` | no | yes | yes | yes |
| `Array.CreateInstanceFromArrayType(Type, int)` | no | yes | yes | yes |
| `bool Delegate.HasSingleTarget` getter | no | yes | yes | yes |
| `Delegate.GetInvocationList()`, `Type.GetElementType()`, `Array.CreateInstance(Type, int)` | yes | yes | yes | yes |

These observations are neither a table to hard-code nor runtime test results.

### Access after relocation

Keep the existing lexical-access and selected-declaration analysis in
`UnsafeAccessorLowering`. Decide once per edge, before synthesizing the
accessor declaration. Apply the choice to methods, constructors, field
addresses, delegate targets and the private forwarders made by
`PrepareInlineSuper`.

* Leave legal direct accesses direct. Where an accessor is needed, require the
  exact target attribute, kind and named members used by that encoding.
* For a generic declaring type or method, including a closed use of an open
  definition, also require generic accessor support. The attribute alone
  cannot establish this. In the centralized policy the .NETCoreApp floor
  must be at least 9, per the [runtime contract](https://learn.microsoft.com/en-us/dotnet/api/system.runtime.compilerservices.unsafeaccessorattribute#remarks).
  `ByRefLikeGenerics` describes a different feature. Preserve both generic
  frames and their constraints. Do not disable non-generic accessors on 8.
* Where the encoding is unavailable, use a direct forwarding body in the
  compiler-owned type with legal access, normally the declaring type. For
  protected access use the original authorized receiver and lexical scope.
  Reuse the selected member and substitutions; preserve dispatch kind,
  evaluation order and byref aliasing. Do not return a field copy for an
  address, or bypass readonly/init-only restrictions. Keep initialization
  in the legal constructor where necessary.
* A library exporting an inline/default body must prepare any required
  externally callable entry **before export**, while the lexical owner is
  available. Publish only the required bridge, linked directly by the
  exported body, in both reference and runtime images. Same-assembly entries
  need no public visibility. Consumers cannot inject a method into a referenced
  DLL. Do not widen the original declaration, search for a bridge by name,
  suppress assembly access checks or switch to reflection.

Prove the bridge with real relocated bodies before enabling support. In
particular, a private owner may itself be inaccessible from another assembly.
Keep that operation on the producer side behind an accessible signature;
if no legal entry exists, that is a design blocker to resolve, not permission
to ship invalid IL or narrow the supported Kotlin contract.

### Stdlib build and packaging

Separate declaration availability from alternative implementations:

* The return type of `toClrOrderedDictionary` is itself unavailable on 8.
  Isolate that extension and `ClrNativeOrderedMap` in one optional CLR source
  unit. Include it before FIR generation only when the target surface supports
  the type and required members. Use the same scoped binding queries in the
  stdlib build, not another version list. Omit it from the entire 8 family,
  including 9. Keep `toClrDictionary` available. Do not silently change return
  types or filter declarations after generating KLIB.
* For stdlib-internal operations, give the CLR leaves one semantic operation
  each. Select the physical call in `bir2cir` against the target references,
  not by substituting unrelated user calls. Both array copy paths
  (`ArraysClr.kt` and `_ArraysClr.kt`) need a new vector of the **actual**
  element type. Prefer `CreateInstanceFromArrayType`; otherwise use the
  runtime array type's element type and `Array.CreateInstance(Type, int)`.
  This is for vectors only, not a general rewrite for arbitrary array shapes.
  Test the fallback under trimming/AOT; member existence does not prove that
  a dynamic allocation is supported. For the nominal delegate single-target
  test use the getter when present, otherwise use invocation-list length
  equal to one. Preserve target identity and multicast order.
* Do not fork upstream common sources. Keep normal app calls to absent BCL
  members unavailable; the alternatives implement stdlib operations only.

Replace the singleton layout in `scripts/pack-nuget.sh` and
`DotKt.Toolchain.props` with complete families. Select the runtime
`DotKt.Stdlib.dll` via the resolved package asset. Use that same family's
key to locate the frontend KLIB, `DotKt.Private.Stdlib.dll` and its
`.links` in the matching toolchain package before frontend compilation.
The links belong to those exact images. Do not pick private assets by host
TFM or pair a net10.0 reference image with a net8.0 runtime. The direct
driver must select the equivalent family explicitly. Treat asset paths and
links as build inputs. Separate compile-pack lookup in `scripts/lib.sh`
from finding an installed runtime for execution.

## Delivery order and acceptance

1. Thread the target contract through `HostedBackend` and the direct CLI,
   keeping existing targets unchanged. In `tests/target-universe`, hold the
   floor fixed while changing a scoped member, its signature and a same-name
   decoy. Then hold the accessor contract fixed while varying the declared
   floor. Compile 8, 10, then 8 in one host; verify identical target bindings
   on both 8 requests and no dependency on a locally installed 8 runtime.
2. Exercise the access strategy locally and across DLLs: generic owner and
   generic method independently and together, non-generic control, mutable
   field address, constructor, delegate and relocated inline super access.
   Verify selected declarations and execute on actual runtimes. Include
   `ArrayDeque` construction; ILVerify alone cannot validate runtime
   accessor matching.
3. Build both stdlib families. Inspect public Kotlin and CLR signatures and
   exact emitted external references. Exercise array copies, delegate and
   ordered-map semantics, plus a consumer of a separately built library.
4. Only then enable 8 and 9 in the SDK. Restore packaged samples from an
   isolated feed/cache for all four targets. Check the selected private and
   runtime artifacts, assembly scopes, target attribute and ILVerify against
   each target. Execute on the matching runtime without major roll-forward.
   Include a net9.0-only framework call with the net8.0 stdlib and unchanged
   net10.0/net11.0 controls. Do not claim device support from desktop tests.
