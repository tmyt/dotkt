# Consuming a DotKt assembly AS KOTLIN — metadata attributes

Status: current implementation record. Source restoration is exercised by `tests/roundtrip/`.

## Goal

A DotKt-compiled assembly is a normal .NET assembly, so it can be consumed from C# (reverse interop, R-1).
But to consume it **as Kotlin** — another `.ktproj` using it with Kotlin syntax — the Kotlin-language facts that
have **no native .NET representation** must travel with the assembly and be restored on the consumer's FIR. This is
the foundation for shipping compiled Kotlin libraries (kotlinx-coroutines, serialization, …) for the CLR and
consuming them as Kotlin. See [design-dll2klib.md](design-dll2klib.md) for reference projection.

## What needs an attribute (and what doesn't)

Only Kotlin facts that plain .NET metadata cannot express or cannot express with Kotlin semantics:

| Kotlin construct | .NET emission | Recoverable from plain metadata? | Carrier |
|---|---|---|---|
| `infix fun` | ordinary method | no (pure call-syntax modifier) | `Infix` flag in `[KotlinMemberMetadata]` |
| `operator fun` | CLR `op_*` when the operator has a CLR ABI equivalent; otherwise ordinary method | no for ordinary methods; CLR `op_*` names are recoverable but still need Kotlin operator status for Kotlin re-consumption | `Operator` flag in `[KotlinMemberMetadata]` |
| `suspend fun` | `Task<T>`-returning method | no (the Task ABI hides the suspend-ness) | `Suspend` flag and logical result in `[KotlinMemberMetadata]` |
| `data class` / `data object` | ordinary CLR class with generated members | no; member names and shapes do not establish source data identity | `Data` in `[KotlinTypeMetadata]`, retained in runtime and reference DLLs; `Object` is a separate flag in the compile-time view |
| source `@LowPriorityInOverloadResolution` on a function | ordinary source-function MethodDef, including a public suspend Task bridge | no | `LowPriority` flag in `[KotlinMemberMetadata]`, restored as the standard Kotlin function annotation |
| top-level `fun` | static method of a `<File>Kt` class | no (.NET has no top-level functions) | file-facade role in `[KotlinTypeMetadata]` on the materialized file class |
| extension receiver (`fun T.f()`) | ordinary leading positional parameter | no | declaration receiver role in `[KotlinSlotMetadata]` on that parameter; restores a receiver for top-level/member functions and property accessors |
| context parameter | ordinary positional parameter after an extension receiver, before regular parameters | no | context-parameter role in `[KotlinSlotMetadata]` on each context parameter |
| ordinary function-containing declaration slot | identity-preserving delegate carrier, possibly nested inside a generic type | no | exact type role in `[KotlinSlotMetadata]` preserves the source slot before representation changes |
| suspend function type | object state-machine carrier | no | suspend-function role in `[KotlinSlotMetadata]` preserves the source type |
| `typealias` | no CLR TypeDef | no | assembly-level `[KotlinTypeAlias(version, bytes)]` preserves the actualized declaration, source visibility, parameters, types, and annotations |
| Kotlin declaration annotation | a CLR custom attribute at the corresponding site when the application is representable | yes when the source application and target can be recovered exactly | `[KotlinSourceAnnotations(version, bytes)]` preserves source-only sites or facts; plugin callable source records preserve their own source signatures |
| plugin-transformed function | transformed MethodDef | no | assembly-level `[KotlinSourceCallable(version, bytes)]` carries the source signature for Kotlin callers, keyed by the transformed declaration ID |
| plugin-transformed property getter | getter MethodDef on the CLR property | no | the same assembly attribute carries the Kotlin property signature, keyed by the transformed getter ID; accessor annotations use normal declaration annotation sites |
| named/default `companion object` | compiler-reserved singleton carrier, nested in a non-generic owner and hoisted beside a generic one | physical owner: yes, from the existing companion-instance link; source identity and visibility: no | `KotlinTypeMetadata` key 6 carries `{owner,name,visibility}` on the physical carrier |
| ordinary Kotlin `object` value | a synthetic static field of the selected object type | no; another field can have the expected name | `KotlinTypeMetadata` key 10 links to the exact FieldDef's `KotlinDeclarationIdentity`, including in the runtime DLL |
| Kotlin value class | underlying instance field and, when accessor-routed, its getter | no; CLR does not identify the field as the source value representation | `KotlinTypeMetadata` key 11 carries the source property, exact FieldDef ID, and the storage role; the accessor role also requires the selected MethodDef ID |
| `class C { companion { … } }` member | a real static member of `C` | **yes** — a CLR static member IS the shape (`IS_STATIC_FUNCTION`/`IS_STATIC_PROPERTY`) | (none) |
| `companion fun C.foo()` / ordinary `companion val C.bar` | released C# 14 static extension-member graph; a generic receiver additionally uses a source-named CLR wrapper plus an unspeakable receiverless Kotlin core | receiver/name/kind: **yes**, from `ExtensionAttribute` + `ExtensionMarkerAttribute`; the Kotlin core link is not in that graph | `KotlinMemberMetadata` key 9 on the generic wrapper names the selected core |
| suspend companion extensions and context-parameter properties (staged migration) | receiverless, collision-free static of the `<File>Kt` class | no; this physical member does not preserve its association or role | `KotlinMemberMetadata` key 8 carries `{receiver,name,kind}` |
| C# 14 companion extension property that needs private storage for const or field annotations | standard extension Property graph plus private file-facade storage | the receiver, name and accessors are recoverable; the storage link is not | `KotlinMemberMetadata` key 6 on the implementation getter carries `{owner,field}`; the field still owns CLR `Literal` and native annotations |
| `lateinit var` | typed CLR property plus private object storage and checked getter | no; CLR metadata has no `lateinit` modifier | `Lateinit` flag on the selected getter, including an extension core, not on the field |
| lexical lateinit initialization query transported by a producer-owned default argument | a private boolean state accessor, independent of the checked getter | no; a consuming compiler cannot infer private storage from a getter body or layout | `KotlinMemberMetadata` key 7 on the selected getter carries `{owner,method,static}` |
| companion-block statics on generic `G<T>` | members of one compiler-generated, public, non-generic CLR carrier | CLR statics on `G<T>` would be duplicated per closed type and a bare generic owner is not a legal MemberRef parent | `KotlinTypeMetadata` key 7 carries `{owner,protectedNested?}`; `dll2klib` merges the declarations back into `G` |
| enum with class semantics | reference class with singleton entry fields | fields alone do not determine the source enum or its order | `KotlinTypeMetadata` key 9 is the ordered `[{name,field?}]` vector; empty is significant and absent `field` means the same exact name. `KotlinEnumRuntimeApi` alone names the two instance fields and two static methods |
| basic Kotlin enum | CLR enum | the underlying type and values are native; the Kotlin classification and ordinals are not | `KotlinBasicEnum` plus `KotlinBasicEnumOrdinal` on each enum literal; ordinal is not the CLR Constant or FieldDef position |
| a generic owner's member or inner-constructor factory with an owner-dependent managed-reference parameter | a dedicated invariant interface retaining the pointee's required owner frame | no; the ordinary erased carrier cannot transport a managed pointer as `object` | `KotlinTypeMetadata` key 8 carries `{owner, declaration?, slots, invoke}`; `declaration` identifies the source member or constructor when present, `slots` maps generic positions to the source owner's physical positions, and `invoke` names the static forwarding MethodDef. Factory slots retain their explicit selection in `KotlinMemberMetadata` key 10. This is not a Kotlin supertype and is omitted by `dll2klib` |
| inner constructor reached through an existential outer | generated factory slot on an erased or managed-reference operational interface | no; closing generic arguments or lowering function types can collapse distinct declaration descriptors | `KotlinMemberMetadata` key 10 carries `{inner, declaration, typeArgs}`. `declaration` is the exact frontend-selected constructor ID; `typeArgs` maps inner-owned arguments to the factory method frame. Consumers do not reselect from erased or closed parameter types. |
| inline function body needed for cross-module lambda/non-local-return splicing | ordinary method | no | `[KotlinInline("bir-msgpack/1", content)]` |
| `@ClrTypeAlias` constructor whose Kotlin delegation ends at a different physical signature | the selected physical CLR constructor | no; the alias TypeDef/body is absent from the runtime twin | `[KotlinConstructorAdapter(version, bytes)]` on the reference constructor, carrying the declaration parameter vector, terminal arguments, and terminal signature |
| Kotlin `val` backed by a **`@ClrField` public field** | public field | yes if the field is CLI `initonly` or `literal`; no if it remains CLR-writable | `ReadOnly` flag on the writable field only (see [design-clr-property-model.md](design-clr-property-model.md)) |
| reference-type nullability (`String?`) | .NET nullable reference metadata | yes for NRT-aware tools; must be emitted | `[Nullable]` / `[NullableContext]` |
| a nullable GENERIC `T?` on an unconstrained `T` (`fun <T> f(x: T?): T?`, `Holder<T?>`, `Array<T?>`, `(T) -> T?`) | `System.Object` at that position — the one CLR slot that carries a real null for a value AND a reference instantiation (#86) | no; `object` names neither `T` nor the `?` | erased type role in `[KotlinSlotMetadata]` **plus** the slot's own `[Nullable(2)]` byte |
| imported CLR event endpoint (`ClrEvent<T>`) | real CLR event metadata + add/remove accessors | yes for the event itself; Kotlin endpoint syntax must be synthesized | plain CLR event metadata, no DotKt attribute by default |
| `final`/`open`/`abstract` (modality) | non-virtual / virtual / abstract | **yes** — rides .NET virtual-ness | (none) |
| visibility | public/assembly/family, potentially widened for the inline ABI | recoverable when native access gives the same Kotlin visibility; CLR top-level NotPublic alone is ambiguous | TypeMetadata key 2 for an ambiguous or widened type; a visibility delta in `[KotlinMemberMetadata]` for a differing method, accessor or field |
| generics, including `reified` | real CLR generic method `<T>`; demanded classifier/nullability-sensitive operations add hidden type witnesses | runtime type: yes; Kotlin nullability/classifier/reified indices: no | `[KotlinDeclarationIdentity]` separately carries semantic `reified` indices and physical witness indices |

The callable identity record always carries the exact declaration ID. Its source-name field is a
delta: absent means the owning `MethodDef.Name` is already the Kotlin name; present means Kotlin
uses a different spelling. It is not inferred from a mangled name.

### Native facts are authoritative

The compiler uses one [carrier catalog](../toolchain/bir-common/CompilerCarrierCatalog.cs)
for definitions, transport selection and PE admission: 15 ordinary/reference carrier
kinds and one additional runtime-only alias kind. Runtime mode retains ten of the
ordinary kinds plus the alias. An individual image defines only the carriers
it uses. Admission binds exact local constructors and their valid sites; neither
named lookalikes nor carrier existence establishes Kotlin ABI ownership.

Both reference consumers pair rich enum key 9 with the API record and validate
the selected FieldDefs and MethodDefs. The runtime uses the API record alone:
it does not read compiler MessagePack metadata. Stripping bodies does not change
the selected declarations or their Kotlin source entry order.

- Read an unrenamed callable name from its owning MethodDef, and field mutability from
  `FieldAttributes.InitOnly` / `Literal` when those flags already express the Kotlin contract.
  A method whose physical name differs and a source-read-only field that is physically writable
  still need their source facts.
- Read a native import's settings from `ImplMap` and its owning MethodDef. After P/Invoke binding,
  neither source-annotation records nor pre-plugin callable records repeat the raw `DllImport`
  application for that selected declaration.
- Read a default from the owning Param's CLR Constant when it reconstructs the same value
  in the same argument slot. Keep the Kotlin expression when it needs evaluation or when the
  CLR representation does not identify the same default.
- Preserve source facts that cannot be obtained from a native metadata row. An empty
  field/property association, a changed callable signature, a generic storage substitution, or a
  different source visibility is not evidence that a carrier can be removed.

Ordinary annotations with scalar, vector, unambiguous native enum, or resolvable
class-literal arguments can be recovered from CLR constructor and CustomAttribute rows. Class
literals use the serialized CLR type token, including its declaring type and array nesting.
A matching type declaration site with only local native applications has no sideband;
member sites use their declaration ID and native row associations. The sparse
source record refers to the native applications it can recover and stores only residual
applications in their original Kotlin order. Generic and value parameters use the owning
declaration's slot correspondence, not an assumption that every physical row is a Kotlin slot.
External applications select scoped CustomAttribute occurrences explicitly; unrelated external
MemberRefs are not projected as Kotlin annotations. Fixed argument names come from the selected
constructor's Param rows, and supported named arguments come from the attribute blob.
When an ordinary application differs only by the source argument order, its source site stores
just a permutation of those native arguments, not a second copy of their values.
For pseudo-attributes an explicit source selection instead reads the CLR flag, FieldLayout,
or FieldMarshal data. Source choices that the physical row cannot identify, such as an
omitted constructor argument or an offset that was not emitted, must not be inferred from
an unrelated flag or layout. When a named pseudo-attribute operand is encoded exactly,
the sideband records only which operands were explicitly supplied and their order.
Descriptor placeholders and defaulted operands do not become source arguments.
Native nesting is read from DeclaringType. Field-only properties use their existing FieldDef
for field annotations, but have no matching Property row for property annotations. A backed or
delegated property keeps only the explicit field association where CLR alone cannot express it.
When that field is relocated to a companion extension's file facade, the source site uses the
getter's existing storage association instead of recording a second field name.
An explicit source site remains authoritative, including an empty site when a plugin only
adds physical applications. Unmapped sites and unrepresentable arguments retain source
metadata. Pre-plugin callables use this same representation for their declaration
annotation sites; the signature record retains type-use annotations, not a separate
copy of declaration annotations. `SOURCE`-retained applications belong in neither representation.

The attributes are **compiler-EMBEDDED per-assembly** as internal `DotKt.Runtime.CompilerServices.*` types (like csc's
own `NullableAttribute`/`IsReadOnlyAttribute`) — there is **no referenced `DotKt.Runtime` DLL** (that runtime is
ELIMINATED; the real CLR stdlib superseded it). They are metadata-only, never executed. The shipping runtime implementation is `DotKt.Stdlib.dll`.

`KotlinMemberMetadata` combines source-only flags, visibility deltas, source method links,
source generic bounds, logical suspend results, and property and extension edges on their owning
physical member. Its flags include `Infix=1`, `Operator=2`, `Suspend=4`, `LowPriority=8`,
`Lateinit=128` and `ReadOnly=256`.
`bir2cir` consumes the source priority annotation into that flag; `ilemit` emits the authored carrier unchanged.
`dll2klib` restores the standard `kotlin.internal.LowPriorityInOverloadResolution` annotation and
`HAS_ANNOTATIONS` on each projected source function, without interpreting names or repeating overload resolution.
Physical cold entries and state-machine helpers are not additional source declarations. This source fact is
independent of the projection policy that assigns low priority to synthetic foreign-CLR overload views.

Key 5 records only the Kotlin accessor facts missing from a unique Property/MethodSemantics
relationship on the actual declaring type. Without that relationship it carries name, role and an
opaque association; with it a different source spelling needs only the name. Keep an association
referenced by a bridge or required to select the Kotlin declaration behind an interface
MethodImpl body, even when the CLR property and role agree. Source links, events and
inherited-declaration facts remain separate from the CLR accessor relationship.

A CLR interface can inherit two constructions of the same Kotlin interface. For a method
whose type parameter is bounded by an owner parameter, the Kotlin declaration ID selects
the method but does not select the receiver construction. The compiler publishes a
construction-keyed interface with the same erased slot signature. Its type parameters
identify the construction and do not repeat the nominal owner's CLR constraints.
The nominal interface forwards both slots to the same implementation. Calls through an
unchecked Kotlin view still use the ordinary erased slot when the selected construction
is not present. The `ConstructedDispatch` type flag marks this generated interface as
physical-only so it adds no Kotlin supertype or abstract member to a downstream KLIB.

### Provenance

Full-name equality is not enough to identify these internal carriers: an ordinary C# assembly can declare a
lookalike. DotKt identifies an assembly by its BCL `[assembly: AssemblyMetadata("DotKt.Compiler", "metadata-v1")]`.
Each embedded carrier definition also has `[CompilerGenerated]`, and readers check that local definition before
using an application as Kotlin metadata. The presence of a file facade or its marker type does not identify an
assembly. An unmarked `DotKt.Runtime.CompilerServices.Kotlin*Attribute` is treated as an ordinary third-party attribute
and cannot enable Kotlin-only reverse mappings. Artifacts without the current provenance contract are outside the
supported input set; there is no namespace-only compatibility fallback because it would recreate false-positive
classification.

`bir2cir` emits only compiler attribute definitions reached by its final physical declarations, including
assembly attributes, type-token operands and dependencies of retained attribute definitions. A file without
a materialized CLR facade does not get facade attributes.

Provenance says which carriers may be trusted, not which signatures use the
Kotlin ABI. A normal Kotlin TypeDef carries the authored role in `[KotlinTypeMetadata]`
in both the reference and implementation DLL. Generated implementation
TypeDefs carry a distinct role so their internal ABI is not inferred from an
ordinary user-visible CLR attribute. The flags are independent of the role:
`ConstructedDispatch` explicitly denotes a physical Kotlin ABI view even if
the role is absent. Other flags alone do not confer ownership. Representations
and file facades retain their specific identity facts.
`@ClrClass` declarations publish only ordinary CLR metadata. Both readers use
the declaration that owns a signature to choose its projection, so a CLR
property of type `IList<T>` is not restored as a Kotlin collection merely
because another class in the same DLL needs that restoration.

## Pipeline

```text
  kotc:     records Kotlin declaration identities, modifiers, types, receivers,
            contexts, source visibility, inline/default bodies, and nullability in BIR
  bir2cir:  selects physical CLR declarations and signatures, constructs carrier attributes,
            and preserves source facts before representation changes
  ilemit:   emits the authored CIR declarations, attributes, provenance, and NRT metadata
  dll2klib: verifies provenance and restores declarations into a standard metadata-only KLIB;
            keeps exact physical linkage in compiler metadata
  kotc:     loads the consumer KLIB through the ordinary Kotlin symbol provider
  bir2cir:  binds consumer calls to the recorded declaration identity; Kotlin suspend calls
            use cold continuation entries and exported CLR callers use Task bridges
```

Carrier construction belongs to `bir2cir`; `ilemit` does not reconstruct Kotlin semantics or
infer a standard-library ABI. Stripping reference bodies preserves signatures, generic constraints,
all declaration carriers, and nullable metadata. Compiler-produced assemblies and carriers are
internal ABI; facts missing from an older artifact are not reconstructed from names or bodies.


### Companion placement — one physical link and one source record

`kotc` always emits one representation-neutral semantic companion declaration carrying
`{owner:"p.Host",name:"Factory",visibility:"public"}`. Its identity is deliberately non-physical
(`p.Host.<companion:Factory>`): `kotc` emits no CLR `INSTANCE` and does not choose a physical owner.

`bir2cir` consumes that logical declaration and creates one ordinary CLR carrier for it, spelled with a `$` the
source cannot write, so this physical namespace cannot collide with source declarations. The carrier owns the
companion's instance members, supertypes, constructor effects, and one public static self-typed `$INSTANCE`. It never
declares a generic parameter of its own — one closed TypeDef is what makes `$INSTANCE` one singleton — and where it
lives follows from the owner's genericity:

| physical owner | placement | physical identity |
|---|---|---|
| non-generic | `nested` | nested in the owner, named `$` + source name (`p.Host+$Factory`) |
| generic (own or captured slots) | `sidecar` | top-level beside the owner, the owner's `+` nesting path flattened to `$`, then the reserved `$companion$` marker (`p.Host$companion$Factory`, `p.Outer$Inner$companion$Factory`) |

A nested TypeDef of a generic type redeclares every enclosing slot, so a nested carrier of `Foo<T>` would be a
*different closed type* — and therefore a different singleton and a different static region — for `Foo<int>` than for
`Foo<string>`. Kotlin declares one companion on the class declaration, and that companion does not have the owner's
`T` as a parameter of its own, so the carrier is hoisted out of the owner instead. The outer source-name field remains
an ordinary CLR static, of which a generic owner has one per closed instantiation; each is initialized from the single
carrier singleton, so `Foo<int>.Companion` and `Foo<string>.Companion` read the same reference and share companion
state. Leaving the owner costs the carrier CLR nested access to the owner's private declarations; the ordinary
`[UnsafeAccessor]` projection restores every such lexical edge without widening any target member.
A basic CLR enum still owns the nested carrier and round-trips as an enum, but has no outer source-name CLR field:
ECMA-335 enum types cannot own the `.cctor` needed to initialize that reference-valued accessor. Degrading the enum to
a class would lose enum-entry semantics, so the C# accessor is explicitly deferred for this owner kind.
The physical owner carries `KotlinCompanionInstance(System.Type)`, naming the exact carrier TypeDef in its module.
`KotlinTypeMetadata` key 6 on that carrier retains only the semantic owner, name and visibility. Neither physical
owner identity, placement nor generic arity is serialized a second time. `ilemit` emits the authored CIR attributes 1:1.

`dll2klib` and reference indexing share the PE association check before projecting types. It requires a unique
local link to each source carrier and checks its physical placement against the actual owning TypeDef and its
GenericParam rows. A runtime-only link need not have a source record. `dll2klib` then attaches the physical type to the owner as a metadata
`COMPANION_OBJECT`, retaining supertypes and instance members while hiding the physical `$INSTANCE` field. It sets
`companion_object_name` and `nested_class_name`; no path recognizes a
companion from a CLR suffix, the word `Companion`, or member names. Consequently a named companion and an unrelated
nested class called `Companion` remain distinct, and arbitrary CLR statics remain direct static declarations without
masquerading as a restored Kotlin companion. A protected companion on an externally
visible owner is projected with protected Kotlin class/member flags; its carrier is NestedPublic because generated
reference/state-machine helpers are not subclasses of the source outer class. `dll2klib` also maps carrier type
signatures back to the exact nested companion classifier ID,
not a similarly rendered dotted top-level name. A valid but source-invisible association
(a private/internal semantic companion or any companion whose owner/carrier is not externally visible) is skipped before
projection indexes or hiding are populated, so it cannot abort assembly conversion or synthesize a public empty companion.

### The erased slot type — which slots carry it, and why it needs the NRT byte too

`bir2cir` erases a possibly-value `X?` to `object` in every reified ARGUMENT and an open `Nullable(Tv)` everywhere
(carrier-argument erasure, `docs/dotkt-semantics.md` §9c-bis), and records the pre-erasure type node on the same
slot in `[KotlinSlotMetadata]`. The position set is the full declaration surface, not a subset:

| slot | carrier rides |
|---|---|
| method return | `retAttrs` |
| method parameter | the parameter's `attrs` |
| **constructor** parameter | the parameter's `attrs` |
| field | the field's `attrs` |
| property | the property's `attrs` |

ELIGIBILITY is the erasure's own rule, so it covers a CONCRETE argument as well as an open one: a slot needs the
carrier when it has an open `Nullable(Tv)` anywhere, or a possibly-value `X?` in a reified argument — `List<Int?>`,
`Box<Int?>`, `Array<Int?>`, `(Int?) -> R`, `List<List<Int?>>`. Without it a reader sees only the `object` argument
and restores `List<Any?>`, a DIFFERENT Kotlin type a consumer's own `List<Int?>` cannot bind to. A direct `Int?`
HEAD is deliberately not eligible: it keeps its `System.Nullable<int32>` and reads back without help.

### `KotlinTypeMetadata` hierarchy — the edge a per-slot carrier cannot reach

A SUPERTYPE ARGUMENT erases like any other reified argument, and it is the one erased position with no declaration
slot to hang a carrier on. Left unrestored it is a **Kotlin SOURCE break**, not an internal one: a consumer that
re-imports `class E : Sink<Int?>` sees `Sink<Any?>`, so `val s: Sink<Int?> = E()` no longer compiles. Member carriers
cannot repair it — every member's own slot is already exact, and what was lost is the identity of the EDGE — and
source compatibility is the one thing an internal representation decision may not spend. So the edges ride a
TYPE-LEVEL carrier:

| carrier | rides | payload |
|---|---|---|
| `KotlinTypeMetadata` key 4 | TypeDef | the exact Kotlin TypeNode represented by a physical declaration |
| `KotlinTypeMetadata` key 5 | TypeDef | `{base?, interfaces?, interfaceAliasTargets?, bounds?, variances?, nullableFrame?}`; source edges and generic deltas |

The payload is the same opaque TypeNode encoding every other carrier uses, so no new format is introduced; `bounds`
maps a TYPE parameter's index to the pre-erasure list of that parameter's upper bounds, which erase for the same
reason and are lost the same way. Each member is recorded only where the erasure actually moved that position — an
edge it did not touch is not in the hierarchy record, so the consumer's own projection decisions for it stand — and an
ordinary type with no deltas has no hierarchy section. dll2klib reads these facts back (`RestoreErasedSupertypes`): `base` replaces
the single base edge by its declaration role; `interfaces` corrects projected edges by Kotlin classifier identity;
`bounds` is applied to the type parameter at that index. Physical representation arity does not select source facts.

Variance comes from the selected CLR `GenericParam` flags unless the source slot differs. `bir2cir` compares the
source slot with the final physical flag using the declaration frame. `variances` keeps only differences, such as
Kotlin class covariance or an interface whose physical signatures require a CLR-invariant parameter.

The static factory for a projected Kotlin constructor carries a `factory` invocation plan in
`KotlinMemberMetadata` key 11. It records the number of primary CLR slots, the captured outer prefix, and, in factory
slot order, the primary slot, required interface bound (in the owner's binder), and native-argument
requirement of each extra slot. The reference assembly retains this relation. The consumer selects
the factory by declaration identity and matches the named bound against its shipped MethodDef's
constraint rows; their order is not a contract. This does not add a source constructor to the KLIB.

A projected generic method carries a `method` invocation plan in the same key on its physical MethodDef.
Its `facets` array identifies the primary CLR method parameter for each appended interface
witness, in projected-entry order. Next, `nativeArguments` lists the primary parameter indices whose
actual CLR type arguments must be preserved inside native generic containers. Their slots carry the
constraints of those CLR constructions, including dependencies between their arguments, rather than
the primary Kotlin class witness. Finally, location slots are identified by `addresses`,
the zero-based operand indices whose actual managed pointees supply the invariant CLR arguments.
These slots describe storage, not class or interface proofs. The declaring owner and method keep separate binders. The
mapping comes from the selected reference declaration; the constraints come from the shipped
projected MethodDef. The consumer does not reconstruct extra slots from the exact forwarder.

The declaration-signature allocator additionally records `signatureAllocation: true` on the existing
`KotlinDeclarationIdentity` payload for declarations whose physical parameter identity it allocated. Absence is
the current unallocated form. Full reference metadata and minimal runtime linkage retain this physical obligation;
the DLL reader consumes it without exposing a Kotlin source annotation argument. An optional modifier alone is
not this fact: function-signature modifiers have their own bridge owner and must not trigger another allocation bridge.

Actual source constructors also carry `constructorPrimary: true|false` in this same identity payload, retaining
`IrConstructor.isPrimary` through both reference and runtime DLLs. The false value is explicit, not absence.
The flag determines Kotlin metadata's secondary-constructor bit; ordinary native CLR constructors without Kotlin
primary semantics are secondary.

The identity payload is a typed MessagePack map with integer keys: 0 ID, 1 distinct source name,
2 signature allocation, 3 primary-constructor flag, 4 semantic signature, 5 reified indices,
6 nullable witness indices, 7 reflected witness indices, and 8 nullable frame. Only the ID is
mandatory. An ID with the prefix `dotkt-declaration-v1:` and exactly 64 lowercase ASCII hex
digits is encoded as 32 binary bytes and restored verbatim at lookup. Other IDs retain their
IR string representation. Source-callable records, inline bodies and KLIB annotations still
refer to the same decoded ID. Native annotation site matching uses the original declaration
facts before this payload is packed; it does not decode a provisional attribute.

For a native CLR attribute, annotation applications
use the first public instance constructor in metadata order (the `UnmanagedType` overload for `MarshalAsAttribute`).
Only that constructor exposes writable named members; without a public constructor there is no annotation primary.
Positional annotation arguments bind only to that constructor's fixed parameters. A projected CLR field or
property must be supplied by name (`@A(Name = "x")`), even if it is the only available argument.
Those members describe assignments in an annotation application, not optional CLR constructor parameters.
Constructing an attribute as an ordinary Kotlin value passes only its real constructor arguments; use
`.apply { ... }` for subsequent field or property assignments.
Purely synthesized physical constructors do not acquire a source-kind fact.

Two boundaries of `bounds`, both measured. A METHOD's type-parameter bounds are not on it — this carrier is
type-level and giving a member one is a channel that does not exist — so a `fun <T : Sink<Int?>> f()` still
re-imports its bound as the physical `Sink<object>`. For a CLASS type parameter, dll2klib first projects the ordinary
CLR constraint rows directly, so an unmoved `class Box<T : Sink<String>>` retains that bound without help from the
carrier. `bounds` then replaces or adds only the pre-erasure form that the carrier actually records. The CLR-only half
is not invented as Kotlin nominal bounds: dll2klib omits a type or member parameter's implicit
`System.ValueType`/`System.Enum` rows (including the custom-modified `ValueType` row for `unmanaged`), which no Kotlin
classifier can inhabit. bir2cir validates those rows together
with the `class`, `struct`, and `new()` generic-parameter flags against each physical type construction and each
generic member use from authoritative reference metadata. Member constraints come from the exact resolved MethodDef;
their declarations remain in the callee's frame while supplied arguments are interpreted in the caller's frame.
The validation follows metadata rather than Kotlin callability: a rich Kotlin enum has a reference-class
representation and therefore is not a CLR enum, and default arguments do not make a nonzero-parameter constructor
satisfy `new()` unless a public zero-parameter `.ctor` is actually emitted.

The channel has independent producers. Nullable-generic erasure records every edge or bound its positional
`Erase` rule moves. Projection recording retains source classifier identity when physical representation loses it;
read-only collection applications retain their canonical read-only CLR heads, including when nested.
Member slots use the ordinary exact type and nullable-generic records when
different Kotlin classifiers share a physical shape; there is no separate
collection snapshot on members.
The records merge by edge head and type-parameter index before
the attribute is authored: when both transforms touch one edge, the earlier producer's less-erased TypeNode wins;
unrelated moved edges and bounds are appended. Thus `class B : Box<List<String>>` re-imports with that Kotlin edge,
not a reconstructed CLR classifier, without teaching dll2klib which transform produced the correction.

### Declaration-owned generic representation frames

`nullableFrame` records the source/physical generic correspondence in `KotlinTypeMetadata` key 5
or a method's `KotlinDeclarationIdentity` payload. Its current fields are `sourceArity`, `nullable`, `storage`,
`nullableStorage`, and `order`, with `element` and `nullableElement` when a Kotlin list construction needs
those witnesses. The companion arrays contain sorted, distinct source indices. Canonical slots are ordinary
parameters followed by nullable, storage, nullable-storage, element, and nullable-element companions; `order`
maps physical positions to those canonical slots. This makes an enclosing type's complete physical prefix
explicit even when the child's source parameters precede its captured enclosing parameters.

Declaration-relative source variables are distinct from the argument order of a Kotlin inner application.
An application lists its own arguments before enclosing arguments, recursively. `bir2cir` derives an application
view of the declared frame from explicit enclosing-owner facts for both demand analysis and materialization.
Until the inner-application projection boundary, expanded arguments retain own-first groups, with each companion
attached to its original source argument; that boundary then selects the CLR enclosing-first order. Published
frames remain declaration-owned. Source hierarchy readers translate carried declaration variables and physical
edge variables separately before substituting a Kotlin application; nullable companions are not independent
source arguments.

Inline receiver materialization carries two distinct correspondences: `dispatchTypeArgs` substitutes the payload's
declaration-physical variables, while the pass-local `dispatchOwnerTypeArgs` types the receiver in intermediate
application order. Source slot carriers and saved declaration signatures bind their nested classifier names to the
producer's exact metadata identity without changing their source argument order.

A Kotlin list construction demands its element companion independently of ordinary value storage:
both use a Kotlin generic object's existential interface, but only ordinary storage widens a native
array to `System.Array`. The element witness therefore agrees between an open generic factory and
its closed caller without changing the identity of a native array or the argument of an imported CLR list.

Each role is closed from the original source argument independently. A storage companion is not a new Kotlin
type parameter, and nullable-storage is not reconstructed from an already-erased nullable argument. Source
constraints remain on ordinary parameters: a different representation does not automatically satisfy those
constraints. `dll2klib` restores source arity and variable identity from the recorded correspondence, not from
parameter names or a physical-prefix assumption. The frame describes representations; deciding which positions
need them, and preserving exact foreign virtual ABIs, remains `bir2cir`'s responsibility.

Collection-bearing type edges are captured at the last all-Kotlin boundary, before inner applications rotate to CLR
argument order, F-bound stars become existential views, or reference nullability is stripped. Their classifier names
are bound later to exact nested metadata paths without changing the captured Kotlin argument order. A `bounds` key is
the parameter's flattened publication index, including captured outer parameters of an `inner` class; that is the
same frame ilemit emits and dll2klib assigns to `TypeParameter.Id`.

`dll2klib` restores a recorded base by its single declaration role, independently of the physical base's classifier
or argument count. Recorded interface corrections match by Kotlin classifier identity, not list position or CLR
arity: the projected interface list drops non-generic shadows and collapses the `IComparable` bridge, so physical
indices do not identify source edges. A nullable representation frame may add physical type arguments to either
kind of edge; those arguments must not prevent restoration of the exact source TypeNode. Untouched interface edges
keep their normal projection. The round-trip inherited collection and `Lazy` tests cover this source/physical arity
difference; `roundtrip-nullable-vt-generic-supertype-edge` covers erased source arguments.

At each carried slot, the erasure may be at the slot's **head** (`x: T?`) or **nested** (`Holder<T?>`, `List<Int?>`,
`Array<T?>`, `(T) -> T?`, `Holder<T?>?`). The two need different amounts of help on the way back:

- A reader **strips the carrier's outer nullability** before use — the carrier owns the inner tree, and the slot's own
  `[Nullable]` byte owns the outer `?`, exactly as it does for a carried suspend function type. So a nested erasure
  round-trips on the carrier alone, while a **head** erasure additionally needs a `[Nullable(2)]` byte or it restores
  as a non-null `T`.
- That byte cannot come from the ordinary decl-position NRT walk, which runs **after** the erasure and would walk
  `object` — whose non-null default emits no override at all. It is computed from the **pre-erasure** type by the
  recorder, and rides `DeclNullableFlags`' never-overwrite contract.
- **A VALUE head is the one case the byte cannot carry at all**, and there the carrier keeps its own outer `?`. An
  NRT byte array describes reference nodes only — `Int` contributes none — so `Int?` stripped to `Int` plus a
  `[Nullable(2)]` byte restores as a non-null `Int`. The reader therefore strips the outer nullability only when the
  inner is one the byte walk emits a byte for: everything except the Kotlin primitives (`Boolean`/`Char`/the sized
  integers and floats, signed and unsigned) and `Unit`. The slot that has this shape is the #86 D3 override bridge: a
  physical `object` over a declared, concrete `Int?`.

Dropping either channel is invisible to every runtime-shaped gate: the producer is unchanged and only a separately
compiled Kotlin **consumer** fails, at compile time, with a type mismatch against the degraded slot.

#### The carrier has two readers, and `bir2cir` is one of them

`dll2klib` reads it to restore the **Kotlin surface** a consumer compiles against. That is not the whole job: the
consumer then emits calls against the *restored* surface — `unwrapSlot(Slot<Int?>)` — while the producer's CLR slot is
`Slot<object>`, and the two are unrelated invariant reified generics that no cast reconciles. So `bir2cir` reads the
same carrier off the referenced assembly (`ReferenceMetadataIndex.TryNullableSlotsOfReachedDeclaration` and its
selected-declaration siblings) and types every USE of that
slot as `Subst(Erase(declared), typeArgs)` — the identical formula it applies to a same-module declaration. Without
that second reader the consumer compiles and then corrupts memory: a `Slot<Nullable<int32>>` handed to a callee that
reads it as `Slot<object>` faults in `CastHelpers.Unbox_Nullable`.

The reader's discipline, in order:

- **the carrier first.** It is the only statement that a given `object` came from an erasure at all.
- **the physical declaration second, and only while it still carries a `Tv`.** The producer emitted its signature
  through the same `Erase`, so a `Slot<T>.get_value(): !0` or a `List<E>.get(i): !0` is the real declaration and
  substituting the call's type arguments into it is exact. A `Tv`-free physical slot is refused: the one thing it
  could contribute is a bare `System.Object`, which without a carrier beside it is indistinguishable from a declared
  `Any` — and deriving every `Any`-returning member's use as `object` is not this family, it is all of them.
- **the declaration is the one the use selected, never a namesake.** A use carries its frontend selection: its own
  declaration id, the override edge of a fake override (the real declarations that view inherits), a native
  MethodDef key, or — for a runtime call a lowering synthesized — the shipped MethodDef that lowering named. The
  reader reads that declaration; nothing is re-found by owner and member name, so an overload set is never in play.
  A use or edge that names no declaration fails loudly rather than falling back to a name.
- **the walk only locates the selected declaration and composes its frame.** From the queried owner it follows the
  Kotlin supertype edges (a referenced Kotlin owner's producer-authored source edges, not the CLR alias its physical
  interface list names) to the TypeDef declaring the selected member, substituting each hop's arguments, so the slot
  is stated in the queried owner's own frame. A Kotlin TypeDef on the way that owns a physical MethodDef for the
  selected declarations it only inherits (`KProperty1.invoke(Object)` for `Function1.invoke`) published it under
  their inherited-projection identity on that owner, and the walk stops at it: that MethodDef is the slot the owner
  supplies. For MethodImpls, an unpublished inherited view adds no slot: the flattened override edges already name
  its declarations in their own applications. Only a published projection contributes a MethodDef on that view.
  A suspend override selects the cold entry by its physical identity, never by the Task entry. Call paths that
  reach a declaration must agree on its frame; a transitive base yields to its override; unrelated selections
  are refused. Erase the open slot in its declaring frame before applying the constructed owner arguments.
- **a refusal is not a fallback.** Where the carrier is refused the slot yields nothing; the physical declaration is
  not substituted for it, because it is the same erasure spelled without the evidence that it was one.
- **an `Array<X?>` slot is served like any other (#86 D2).** It used to be refused, because it was the one position
  where the producer did not implement what its own slot said — `Array<T>.copyOf(newSize)` declared `Array<T?>`
  (physically `object[]`) and reflectively allocated a `Nullable<V>[]`. `Array<X?>` is now canonically `object[]` for
  every possibly-value `X`, so the carrier's erasure and the emitted signature agree and the slot is derivable.
- **a call that states its result only in `sty` is out of the axis**, so a cross-module generic factory's erased
  return is still a formal-only finding. Deriving it needs the parameter half of the func-slot erasure first: the
  same call's function-type argument would otherwise be handed a delegate the consumer cannot build erased.

## `inline` bodies, semantic `reified`, and the nullable-witness ABI

From the **consumer surface**, an imported inline body and a reified type parameter are separate facts:

- **CLR generics carry the runtime type**, so a Kotlin `inline fun <reified T>` remains an ordinary CLR generic
  method `M<T>()`. CLR does not carry Kotlin's nullable-instantiation bit, so `bir2cir` computes a module-wide
  structural demand set from nullable-sensitive operations and exact call/lift correspondences, then appends hidden
  `ValueTuple<Int32, System.Type, Func<object, object>, object>` witnesses only for demanded positions. The
  fields are nullability/nominal flags, the runtime classifier, an optional classifier predicate, and the
  reflected Kotlin type. The last slot carries a Kotlin type descriptor when its structure is needed
  (for example by `typeOf<T>()`). Without that demand it can still carry an erased collection's class
  token for `T::class`; otherwise a newly constructed witness leaves the slot null. Forwarding preserves
  the caller's shape rather than reconstructing it from the CLR storage type.
  This preserves Kotlin identity when CLR storage is erased or native values cannot inherit a Kotlin class. `[KotlinDeclarationIdentity]` records semantic `reified` indices
  and physical nullable-witness indices separately; `dll2klib` restores the former and hides the latter, while
  consumer `bir2cir` uses the trusted physical indices to pass or forward each witness. Consequently the ordinary
  Kotlin `TYPE_PARAMETER_AS_REIFIED` rule remains in force across DLL→KLIB boundaries. A body
  lifted into a closure, SAM shim, suspend state machine, or generated object captures the witness using the lift's
  explicit type-argument correspondence. Physical call arguments are materialized only after Kotlin factory and
  intrinsic recognition, so those semantic passes continue to see exactly the source-visible arity.
- No full frontend body is needed merely for reification. `[KotlinInline]` carries raw BIR only when lambda/non-local
  return splicing requires the body.
- The **only** thing true inlining buys that a generic-method call can't: a **non-local return through a lambda
  parameter**. Without the body we can't inline, so such a call simply won't compile on the consumer (a normal
  "return not allowed here") — not silent breakage.

`[KotlinDeclarationIdentity]` and `[KotlinInline]` carry these separate facts. The inline matrix is:

| case | result |
|---|---|
| same-module inline (incl. non-local return, crossinline) | ✅ raw BIR splicing |
| cross-module inline without a lambda literal | ✅ ordinary method call |
| cross-module **reified** inline | ✅ real generic method; nullable-sensitive positions receive hidden witnesses that stay hidden from Kotlin source |
| cross-module inline + lambda with **non-local return** | ✅ carried as raw BIR and spliced by bir2cir |

**Where inlining happens.** DotKt does NOT run the standard JVM IR `FunctionInlining` lowering — its pipeline is the
four layers `dll2klib` / `kotc` / `bir2cir` / `ilemit` (the frontend is
`…Fir2Ir then ClrBackendPhase`, no JVM lowerings). **Inlining (the `[KotlinInline]` splice) is a `bir2cir` (BIR→CIR)
responsibility.** kotc projects the call and caller-lambda body to a `callInline` BIR node; bir2cir resolves either
the same-module raw stash or the referenced `[KotlinInline]` payload and performs the splice. Lambda-less inline funs
are left as ordinary calls for the JIT. `inline` is decoration unless a lambda literal is passed; `reified` remains
a Kotlin semantic declaration fact, independent of the structurally derived nullability-witness ABI.
Because inlining is over raw BIR, the
cross-module fix is **lighter than JVM's `@Metadata`** (no frontend IR deserializer):

1. **emit** — `bir2cir` freezes the raw inline payload
   `{v:1,fqn,owner,fileClass,recv,static,typeParams,params,ret,body,lifted}` before lowering; `ilemit` stamps those
   bytes verbatim as `[KotlinInline("bir-msgpack/1", content)]`. `lifted` closes the body transitively over every
   `generated:true` file-class method reached by a `newDelegate`.
2. **project** — `dll2klib` preserves the inline modifier in KLIB metadata; the body stays in the assembly
   and is read at splice time.
3. **resolve** — the ordinary KLIB frontend sees the function as inline, so the consumer frontend accepts a
   non-local `return` through the lambda.
4. **splice** — the consumer's `bir2cir` emits an `inlineSplice` node (the call's value/lambda bindings), reads
   `[KotlinInline].Body` from the `--ref`'d library, parses it, re-hoists carried generated methods into the
   consumer file class under fresh names, and splices the callee body HERE with substitution: a
   callee param `local` → its bound value; a `delegateInvoke` of a lambda param → the caller's lambda body (binding its
   param). A `return` in that spliced lambda body emits a `ret` from the caller → non-local return works. CFG labels are
   freshened per splice. ilemit only realizes the resulting CIR.

Scope: lambda-taking inline funcs only (the only ones whose body must travel; lambda-less calls degrade to
plain/generic methods). Splice hygiene covers callee locals, labels, generic lifted methods, transitively nested
non-capturing lambdas, member inline functions, and non-local returns.

## Verification and related contracts

`tests/roundtrip/` exercises separate Kotlin producers and consumers; its bidirectional C# tests also
inspect the physical signatures and metadata. Receiver restoration is covered by
`tests/roundtrip/consumer/fixtures/InlineDefaultReceiverRoundtripTests.kt` and
`tests/roundtrip/consumer/fixtures/MemberExtensionIndexerRoundtripTests.kt`. Ordinary function slots
are covered by `tests/roundtrip/consumer/FunctionVarianceTests.kt`.

The full behavioral contract and projection limits are in [dotkt-semantics.md](dotkt-semantics.md)
§§6 and 10. [design-compiler-modes.md](design-compiler-modes.md) defines which artifacts retain
metadata. GitHub Issues is the source of truth for remaining work.
