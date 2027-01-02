# Consuming a DotKt assembly AS KOTLIN — metadata attributes

## Goal

A DotKt-compiled assembly is a normal .NET assembly, so it can be consumed from C#.
But to consume it **as Kotlin** — another `.ktproj` using it with Kotlin syntax — the Kotlin-language facts that
have **no native .NET representation** must travel with the assembly and be restored on the consumer's FIR. This is
the foundation for shipping compiled Kotlin libraries (kotlinx-coroutines, serialization, …) for the CLR and
consuming them as Kotlin. See [design-dll2klib.md](design-dll2klib.md) for reference projection.

## When is a separate attribute justified?

Start at the consumer. Check the FIR declaration, then the selected CLI row and
its native relationships, then the existing binding and executable payloads.
Do not add a carrier for a new lowering pass, flag, or syntactic feature. A new
attribute needs a reader that cannot use those facts, and a reason that the
existing attribute's site, multiplicity or runtime contract cannot serve it.
Document the reader and test the observable result across a DLL boundary.

The module-wide declaration graph is not an attribute. Each ordinary Kotlin
image embeds one private `DotKt.KotlinMetadata` manifest resource. Its MessagePack
envelope holds the FIR KLIB header and fragments (including declaration links)
and supplemental callable operands, not a standalone KLIB archive. Only an
assembly with the trusted DotKt producer marker supplies Kotlin declarations.
The shared PE reader captures the resource bytes with the metadata reader
before releasing the image. Each projector can then decode its own fragments.

The [carrier catalog](../toolchain/bir-common/CompilerCarrierCatalog.cs) is the
attribute wire contract. Seven kinds are available to ordinary producers. The reference
and runtime standard libraries each have their own additional kind.
Names below omit the CLR `Attribute` suffix.

| Carrier | Owner and reason |
|---|---|
| KotlinStdlibCallable | Bare marker on a Kotlin-callable MethodDef (including a constructor) in the reference stdlib only. Its frontend KLIB is separate. Membership is independent of ABI differences and of the reference/runtime map. |
| KotlinDotKtAbi | The selected TypeDef, member, parameter or return row determines the record schema. Properties use their selected accessor slots. A field's slot belongs inside its member record. These describe how to use the physical representation, not a second Kotlin API. |
| KotlinBody | The executable BIR needed across modules, not present in FIR metadata. On methods and constructors, index -1 denotes the whole body; on a parameter the index selects the source default. |
| KotlinClassifierIdentity | Runtime KClass token, declaration, name and interface retention for erased, local, substituted or physically relocated classifiers. The declaration token has a trimming contract. |
| KotlinCompanionInstance | The declaring type points to its companion carrier. Its Type argument retains public fields for runtime singleton lookup. |
| KotlinAliasedCompanionInstance | Repeated runtime assembly registrations for types owned by another assembly. Only the companion Type argument retains public fields for singleton lookup. |
| KotlinBasicEnum | Runtime classification on an enum TypeDef (including empty enums) and a direct Type link to the producer's canonical box holder. Its readonly fields carry the actual enum values; order and field names are not keys. |
| KotlinBasicEnumOrdinal | A literal's Kotlin ordinal is neither its CLR Constant nor a FieldDef position. |
| KotlinEnumRuntimeApi | A class-backed enum has no native enum table. Runtime reflection uses the selected static values/valueOf methods. Instance name and ordinal use interface dispatch, not a metadata lookup. |

The last six records are read by the standard library using CLR reflection, not
by a KLIB reader. They must remain usable without a compiler, protobuf or
MessagePack decoder. Combining them into one tagged bag would lose typed
constructor arguments, target restrictions or trimming information.

A source declaration key lasts for the build. For an ordinary DLL, the FIR
record and each local operand in a saved executable body refer directly to the
selected definition in that image. After metadata allocation, `ilemit` fills
producer-specified four-byte token sites before compression. It does not choose
targets. `dll2klib` qualifies the row with the module MVID when projecting it
to KLIB compiler plugin data. Neither a persistent declaration hash nor an
external mapping file is needed for that DLL. Splice-local declarations without
an emitted definition keep their local references.

Only the SDK's stdlib has distinct compile and execution images. During its build, `bir2cir` assigns opaque CIR definition keys and
`ilemit` reports their actual TypeDef, MethodDef and FieldDef tokens after
metadata allocation. Each temporary `.definitions` file is tied to one MVID.
The source-built frontend KLIB takes its selected rows from the reference report.
The SDK joins the two reports once; only the row map (`.links`) accompanies
the reference assembly in the package.

### Native facts are authoritative

FIR supplies the source surface. Native CLI rows supply actual layout, event
accessors, constants and external interop attributes. Do not infer Kotlin
modifiers from CLR flags or duplicate those modifiers in a binding record.
The selected declaration joins these views even when a plugin rewrites a
signature. Reference assemblies keep both views when bodies are stripped.

Each published FIR class links directly to its selected TypeDef, including
classes that have no instance methods. A method's owner is its **physical**
owner, not evidence of a particular Kotlin class or file facade. A facade
or an unlinked source owner needs a positive role. A plain implementation
needs no marker; users may apply `CompilerGenerated` too.
A Property does not own a parallel
slot: readers use the getter result or setter value selected by MethodSemantics.

### KotlinDotKtAbiAttribute

Stores only DotKt-specific ABI facts that cannot be obtained from Kotlin metadata or ECMA-335 metadata.

“Obtained” means following explicit links, not inferring relationships from names or signatures.
Do not normalize names, search candidates, or reverse a lowering decision.
For example, the declaring TypeDef of a selected MethodDef is a CLI fact.
Which Kotlin declaration a generated entry implements is not established by
inspecting that implementation class, its members, or its method bodies.
Keep the explicit source link or lowering edge even when the current
implementation would make the answer seem obvious.

Start with the FIR fragment and the ECMA-335 tables in the selected module.
Nothing about a Kotlin API is read from the **presence** of a binding.
The following are the only inputs to the effective view shared by the
KLIB projector (`dll2klib`, **K**) and the reference binder
(`bir2cir`, **B**). Start with no ABI attribute.

```
Source      = occurrence in this FIR fragment (including an accessor or a slot)
Row         = definition in this image (module + typed metadata token)
Association = Source -> Row, with a role when one declaration has multiple entries
DotKt ABI   = lowering-only edge | invocation decision | representation difference
Occurrence  = linked FIR position | selected entry position | same CLI slot | residual type
```

The module carries the declaration edges with the FIR occurrences, not a
second table of Kotlin names or permanent compiler IDs. A row-local binding
has its origin in its attachment site. Type and method binders are different
domains. A position in one is never a position in the other. An external
operand retains its selected scope. A reference assembly gets its own row
operands; the stdlib reference/runtime map remains a separate product.

No normalization, stripping prefixes, signature matching, candidate search
or inversion of a lowering pass is a source of facts. A direct comparison is
allowed **after** selection to omit an identical value. A different entry
does not acquire its target's semantics by following dispatch edges. If the
two source views and the explicit associations answer the question, no
other field is needed.
The following allowlist identifies the decision, the missing information
and what would be lost without it. Omit empty groups.

**Read order.** First fix the endpoints: the FIR operand, body operand or
generated edge selects an exact row in one module. Read the Kotlin declaration
from that FIR occurrence and the physical signature, associations, constraints
and attributes from that CLI row. Neither replaces the other. Apply only the
explicit ABI decisions below, in the binder of the selected entry. A missing
delta means the direct view, never a search. A non-positional entry does not
inherit a slot just because both arities match. An occurrence reference names
one source and one position; it never tries a second source.
For linked declarations this includes negative facts: no reified parameters
means none. Only entries without that declaration can supply their own
constructor kind or reified positions.

**Read paths.** Both tools compile the same `FirBindingIndex` and
`MetadataAttributes` implementation. K projects the original fragments and
queries the selected type, member, identity and slot views. B's
`ReferenceMetadataReader` indexes those views by module and row, including
returns with no Param row. Neither persists this joined view. Ordinary
Kotlin entry membership comes from FIR links plus the supplemental MethodDefs
in the `DotKt.KotlinMetadata` resource, even if a row also has a delta. The reference stdlib
has a separately built frontend KLIB. `FinalizeDeclarationRecords` marks its
source-callable entries with `KotlinStdlibCallable`. `IndexDeclarations`
can therefore select those rows before the reference/runtime file exists.
Without this relation, a MethodDef with no ABI differences could not be
distinguished from an implementation helper. An ABI record never grants membership.
The runtime image is not an alternative Kotlin declaration source. Its
TypeDefs can still be referenced by another DLL's signature. For such a
TypeRef, K's `ReferenceKotlinPath` follows the resolution scope and reads
the selected TypeDef's ABI role via `OwnsKotlinAbi`. That role does not
make any MethodDef callable, nor can a class name establish that role.

**Write paths.** The locations below are keys within a selected record:
T = TypeDef (`TypeMetadataCodec`), M = MethodDef or FieldDef
(`MemberMetadataCodec`), C = callable within M20, S = Param or the field
slot within M12 (`SlotMetadataCodec`). `FinalizeTypeMetadata` and
`PendingTypeVariance.Apply` are the normal and deferred type writers; the
latter compares the final CLI variance of that same declaration. Facades
use the same type writer. `MemberAttribute` handles methods, constructors
and fields. `StampSlot` handles parameters and returns. Nested codecs write
only those records; `ilemit` performs token fixups and transport, not selection.
Node pools, offsets and compression are encoding, not new facts.

#### Definition and storage edges

| Location and producer | Retained fact | Consumer decision | Why neither input answers it; failure if missing |
|---|---|---|---|
| `DotKt.KotlinMetadata` • FIR serializer + `IndexSourceDeclarations` | FIR class → TypeDef, including its native-exposure choice | K/B select this classifier and its ABI | Placement and a plugin may change its owner. Neither ClassId nor a similarly named TypeDef establishes the pairing. |
| `DotKt.KotlinMetadata` • FIR serializer + `LocalDefinitions` | FIR callable, constructor, accessor or field → MethodDef or FieldDef | K projects the physical operand; B invokes it | Names, order and arity cannot disambiguate overloads, moves or renames. A field-like event uses the selected adder and the native event association, not a fictional getter. |
| `DotKt.KotlinMetadata` entries / T0, T1, M0 • `FinalizeDeclarationRecords`, `StampTypeHeaders`, `StampStdlibImplementations` | Supplemental callable MethodDef, unlinked role (authored, facade, or implementation in the stdlib reference image) and constructed-dispatch role | K/B distinguish an exported obligation, source owner, generated contract and private helper | A generated or retained entry can have no FIR row. Neither visibility, `CompilerGenerated` nor the existence of another binding decides Kotlin ABI membership. |
| M13–19,21 • `GeneratedFrom`, `FinalizeMethodMetadata` | Generated edge kind and selected target row(s): inherited obligation, projection, continuation, factory, constraint entry/dispatch, constructed dispatch, inherited projection | B selects the implementation or view; K hides helper entries | MethodImpl describes virtual dispatch, not a cold entry, generic factory or source lineage. Losing the kind or target would require inspecting a body or reselecting a method. |
| M22 • `MaterializeProjectedStorage` | `ProjectedBase`: storage method or constructor → original declaration | B binds a subclass to the projected storage base member, including the base constructor | The selected source entry can be on another owner. A factory or a virtual slot does not identify the storage constructor or the corresponding override target. |
| M23 • `ProjectVirtual`, `DeclareCustomization` | `ClrVirtual`: ordinary CLR virtual slot → Kotlin entry | B binds CLR overrides and implementations to the ordinary customization point | MethodImpl cannot distinguish the intended CLR customization point from a Kotlin adapter. Overriding the adapter can bypass CLR overrides. |
| M24 • scalar, projected and task lowering | `KotlinBase`: nonvirtual implementation → Kotlin entry | B binds a Kotlin `super` call to the selected base implementation | Neither the virtual slot nor its adapter identifies the split body. Re-entering the adapter can dispatch back to the override. |
| M25 • `DeclareCustomization` | `ClrMaterialVirtual`: virtual slot with material arguments and an implementation callback → Kotlin entry | B connects overrides and implementations when there is no ordinary CLR slot for this entry | The callback signature does not identify the declaration being customized. Treating this as M23 would select the wrong calling convention. |
| M2,5 • `ShortenedPropertyAccessors`, `FinalizeMethodMetadata` | Implementation origin, accessor pair and source association; event adder or inherited event edge | K/B associate generated accessors and override bodies with the logical member | A MethodImpl body need not be the ordinary accessor. FIR supplies the linked property's name and accessor role. MethodSemantics identifies a native pair, not an independent source association. |
| M0 • `FinalizeMethodMetadata` | Name operand on a generated view: use the selected target’s logical spelling | K/B keep the spelling of a projection, continuation or constructed entry | A generated name can differ from both the underlying MethodDef and the source name. The reference selects the target's name, not its calling convention or types. A genuinely different alias remains on the view. |
| M7, T10–11 • lateinit lowering, `FinalizeTypeMetadata` | Lateinit-state method, singleton field, value storage field and optional getter | B tests initialization, loads singletons and accesses unboxed storage | The CLI does not connect an accessor to an initialization test, a type to its unboxing endpoint or an object to its singleton. Use the selected rows; never inspect bodies or look for a generated spelling. |
| T12 • stdlib built-in binding | Unsigned vector element kind on the selected private array TypeDef | B distinguishes direct native vectors from the nominal Kotlin carrier, using T11 for the storage edges | The carrier stores a **signed** vector and shares that backing with other Kotlin views. Neither the field nor the collection supertype declares the unsigned CLR ABI of a direct slot. The source class name and native component bits cannot select that ABI. |
| `DotKt.KotlinMetadata` / T9 • `StampRichEnumHeader`, `FirOwner.Delta` | Rich enum class → name/ordinal fields, values/valueOf methods and entry FieldDefs in FIR order | K/B bind generated enum operations to the exact definitions | A class-backed enum has no CLI enum table. The class's FIR extension carries the row operands. Only a source-less header (e.g. the stdlib) carries these edges and entry names in the ABI record. The runtime reflection API does not participate in compiler lookup. |
| T4,6–7 • `StampRepresentationTypeHeader`, `FinalizeTypeMetadata` | Placement edge: companion or static host → owning type; representation → source type | K projects nesting and enum entries; B resolves static and erased views | Lifted types are ordinary CLI classes. Follow the companion or classifier identity Type operand. A static host needs its owner's TypeDef token because no CLI association identifies it. Protected nesting uses the child's own visibility, never a name list. For descendants moved to a static host, runtime `KClass` cannot read FIR. The classifier identity retains the source name; a stdlib declaration without FIR shares this fact. |
| T8 • managed-reference lowering + `FinalizeTypeMetadata` | Managed-reference interface → owner, optional original declaration, slot map, slot and invoker methods | B invokes a captured managed-reference contract | Physical generic indices and the calling endpoint of a synthesized contract are not source parameters or virtual overrides. |

For M22–25 the record is on the generated MethodDef. Its value is a MessagePack
binary containing one little-endian 32-bit MethodDef token in **that image**.
`ReadModuleFacts` indexes the reverse edge by (selected token, role) within the
module. Never carry the token into a different image or infer a missing edge
from names, signatures or bodies. M22 selects a storage member; M24 selects
a nonvirtual body. These are independent decisions. In contrast, M13 and M21
carry ordered arrays of selected definition operands, which can cross images.

#### Invocation and type decisions

| Location and producer | Retained fact | Consumer decision | Why neither input answers it; failure if missing |
|---|---|---|---|
| T3,5, C8 • generic representation lowering | Owner or method frame: companion indices by role and any non-default permutation; capture correspondence | B instantiates types and calls; K distinguishes captured arguments from source parameters | CLI variables have no Kotlin owner/storage/nullable/element role. Do not replay demand analysis. The row gives the total width, and the explicitly tagged companion positions identify the other slots. |
| C2,6–7 • callable allocation + `PrepareMetadata` | Nullable and reflected witness positions, ownership of an allocated override signature | B supplies hidden operands and plans the overriding signature | A CLI parameter or modifier does not say which source variable needs a witness or which lowering owns a virtual slot's modifiers. Parameter types themselves stay in the CLI. |
| M11 • `StampProjectedMethod` | Invocation plan: facet → primary, bound and native role; address, native and managed-reference arguments; optional representation endpoint | B builds the concrete generic/ref call | Neither the primary/facet relation nor the by-address and reference witnesses are part of the logical signature. Without them the binder can choose a different construction or lose aliasing. |
| M10–11,16 • inner lowering + `StampProjectedConstructor` | Factory → constructor/inner type, captured and primary arguments, argument positions including a bottom argument | B constructs an inner or projected instance | The factory signature has no enclosing-instance map or source construction; these cannot be derived from matching generic arities. |
| M0, C4, S1–4 • `SlotIdentity`, `FirMethodTypes.Project`, `StampSlot`, `Fields` | Non-positional layout, source-occurrence references and ABI type differences for a signature, parameter, result or field | K/B interpret the physical operand as an exact, erased or suspend-function view | Reordered, inserted and erased operands need their actual mapping and role. Equal type graphs at different positions are not a link. A direct reference replaces a type payload only within the original binder scope. |
| M0, S0,5–7 • `PreferFirRoles`, `SlotFacts` | Receiver/context position differences; context count, receiver-function and bottom distinctions not already supplied by a source type | K reconstructs the calling form; B supplies receiver/contexts | Ordinary CLI arguments, delegates and a void/object result do not encode the receiver, contexts or Nothing distinction. Do not repeat a distinction present on the selected FIR type. |
| M0,4 • `FinalizeMethodMetadata` | Suspend convention and logical result difference | K exposes suspend; B selects the cold call and logical result | A Task, continuation or synchronous entry need not implement the original calling convention. A changed result may refer to different binders. A dispatch edge is not its result type. |
| T1,5, M3 • `SourceTypeFacts.Merge`, `PhysicalInterfaceIdentity`, `FirOwner.Delta`, `PendingTypeVariance.Apply`, `SameDeclaredBounds` | Independent binder frame, generic bound, variance and parent/interface differences, including a cleared bound and the affected direct InterfaceImpl ordinal | B closes applications and follows the selected source contract; K projects the Kotlin hierarchy | Even a linked TypeDef may have a different binder at the same index after transformation. Reusing FIR constraints in that frame, or treating split, erased or synthetic CLR bounds as source facts, would impose a different constraint or supertype. |
| T0–3, M0–1, C1,3,5 • `StampTypeHeaders`, `CallableDelta`, `MemberVisibility` | Unlinked surface only: distinct logical spelling, visibility, modality, constructor kind, reified positions, inner/object/value distinction or inherited exposure | K/B interpret an exported synthetic obligation, omitted source declaration or the separately built stdlib | There is no directly linked FIR fact here. If the CLI itself gives the answer use it. A widened entry, synthetic bridge or private storage cannot otherwise say which source surface it represents. This is not an alternative source declaration for a linked API. |
| M0,8 • companion placement, `FinalizeMethodMetadata` | Receiver on the selected host, or omitted for an external companion extension; explicit extension for a distinct or unlinked entry | K/B use the entry's actual logical argument positions; K exposes an external extension with its receiver | A static MethodDef does not say which receiver was removed or whether to expose an extension. The linked FIR declaration already supplies its receiver, name and kind. |

An ABI role and its type are separate decisions. For S2–4, `StampSlot` and
`Fields` can refer to the selected FIR occurrence, the entry's own lowered
signature, or the CLI type of that same field or parameter (including the
return). The last form is read by `NativeSignatureReader.DeclarationSlot`;
it carries only the role, not another copy of the physical type. A local
type literal is for a remaining type difference, not for caching that read.
In particular, a suspend bridge's `Nothing` or `Nothing?` is its logical
result (FIR or the generated entry's M4), not a bottom marker on the
physical Task. S6 is for an otherwise unrepresented bottom return.
An accessor's unique CLI Property name is available by MethodSemantics
on the reference stdlib just as it is in an ordinary module. Missing FIR
in that image does not justify persisting the same name in C1.

The two operands of M2 are independent. B needs a selected implementation
edge to bind generated forwarders. That edge alone does not expose a name.
Where K/B need a source spelling for a renamed slot, `nameFrom` points at
the MethodDef or its callable; `name` is only a spelling neither provides.
An implementation-only bridge has no such spelling. Its target need not
share its name, and the declaring implementation class is not a name source.

Nothing else is admitted. In particular, a serializer is not given an
effective Kotlin declaration to dump. The producer owns the choices and
their locations. The readers join the recorded endpoints to the selected
rows once, then use the resulting view for both reference binding and KLIB
projection. They never pick an alternative declaration when a link is absent.
Ordinary FIR-linked declarations do not need binding attributes merely
because they exist. Byte size and row counts are measurements, not rules.

### What the join supplies
Absence of a binding is the normal case, not an indication that the selected
row is foreign. For ordinary DLLs, start with a FIR occurrence and its selected
definition. Follow MethodDef ownership in the same image. Compare actual facts
at the end of lowering, not spelling, declaration order or overload counts.

| Question | Authoritative source | What still needs a binding |
|---|---|---|
| Which Kotlin class owns an instance declaration? | The enclosing FIR class and its own TypeDef operand | An unlinked owner or a physical host that does not identify one source class |
| Where is the package / nested class boundary? | FIR's qualified-name table, including the kind of each component | A distinct classifier, scope or representation, not a repeat of the source path just because its CLR owner moved |
| What does a type parameter mean? | FIR declares variance and bounds, including the absence of constraints. Captured parameters belong to the enclosing frame. | A physical frame describes extra storage variables and their mapping. A bound in a different representation or outside the linked declaration's own table needs a delta. |
| Which type occupies a constructor parameter? | FIR parameter of the selected constructor, when the original parameter occurrences and owner binders survive | A non-positional layout is marked by the producer, including added arguments. Width alone does not establish correspondence. An erased slot can refer to its FIR argument instead of serializing the type again. |

These rules do not make the mere presence of a field, slot attribute or
compiler-generated annotation a Kotlin declaration. An additional source of
truth would need to distinguish two valid programs with the same available FIR
and CLI facts but different required behavior. Neither the reference/runtime
stdlib row map nor an executable body's definition operands are substitutes
for a missing source declaration.
A generated private MethodImpl body without its own callable declaration does
not publish another copy of the contract's Kotlin slots. Private backing storage
and its token are distinct from an imported Kotlin field. A saved body or
value class can select the FieldDef without a second source type on it.
Likewise a closure's storage and the constructor that initializes it are not
source declarations. Literal reads and projected field getters still need
their own slot facts when their source and CLI types differ.

For a direct slot, FIR describes the source type and the selected CLI signature
supplies the native type identity. A top-level external generic type needs no
extra slot payload when combining those two facts reproduces the exact type,
including argument scopes. This is a comparison against one selected row, not
a lookup by name. The same rule applies to a callable signature and to
constraints in the selected source parameter's physical frame. For example,
`fun <N : Node> N.attach(target: Ref<Element>): N` may need an extra storage
parameter for `N`. The frame describes that relationship; the presence of
the frame does not require a second copy of `Ref<Element>` or `Node`.
For a private method without a FIR link, omit a slot only if the CLI row
itself supplies the same type. An additional classifier path, a changed
binder or an erased representation cannot be recovered by inspecting a
metadata name. Keep that information on the entry.

Keep the chosen base and ordered interface edges when they differ from
the physical hierarchy. In the same binder frame, a type expression can
refer to a supertype position of that FIR class instead of copying the
expression. This shares a value, not a declaration. Lowering fixes the
association with the affected physical edge; neither reader chooses a
parent by comparing classifiers, type arguments or signatures.

Use the visibility of the linked FIR class, callable or field's property
even when CLR access was widened. FIR also supplies callable modality
and a value class's underlying property name. The selected storage field
and optional getter remain physical edges. A field-like event uses its adder to identify
the Event row, not as a source method. Unlinked entries retain visibility
differences not represented by their own physical declaration.
Member binding key 5 records only accessor facts missing from both the
linked FIR property and the selected native Property/MethodSemantics edge.
Without a native pair, keep the opaque association; without either link,
also keep the role. If an accessor needs the same distinct name as the
callable on this MethodDef, `useOwnName` references that spelling directly.
This is different from omitting the name, which leaves the FIR or native
Property default in effect. Keep an association
referenced by a bridge or required to select the Kotlin declaration behind an interface
MethodImpl body, even when the CLR property and role agree. Source links, events and
inherited-declaration facts remain separate from the CLR accessor relationship.
For an accessor without a FIR link, the callable name also defaults to the
unique Property name. Its MethodDef is still selected explicitly; neither
reader strips a prefix from the physical method name.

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

The separate BCL `[assembly: AssemblyMetadata("DotKt.Abi", "1")]` descriptor selects the
assembly's ABI profile. Both the reference and implementation images carry exactly one
descriptor. Once provenance is established, the compiler readers require a supported
profile before inspecting DotKt payloads; the descriptor alone does not make an
unmarked CLR assembly a Kotlin producer. The
[Kotlin import window](design-binary-compatibility.md#kotlin-import-window)
determines when to warn and when to use CLR metadata alone. Retired profiles
do not require a decoder for these attributes.

`bir2cir` emits only compiler attribute definitions reached by its final physical declarations, including
assembly attributes, type-token operands and dependencies of retained attribute definitions. A file without
a materialized CLR facade does not get facade attributes.

Provenance determines which carriers may be trusted. In an ordinary module,
`dotkt.type` identifies Kotlin declarations, and `dotkt.nativeType` explicitly
selects the CLR projection of an `@ClrClass` TypeDef. The remaining physical
rows are compiler-owned, **not** additional source classifiers. In particular,
a closure can use the compiler's calling conventions without publishing a
classifier spelling or a per-closure marker. No role is inferred from a name
or a `CompilerGenerated` annotation.
The separately projected stdlib has its frontend graph outside the module
and records the roles of its own definitions in the reference image. A
generated TypeDef there needs an implementation role only if no explicit
owner or representation edge already establishes its Kotlin ABI. Both
readers recognize an existential view from its explicit T4 source type,
not the class name or a compiler-generated annotation. A supplemental
abstract obligation can surface in the KLIB; a distinct continuation or
projection entry is callable but not another abstract source declaration.
A constructed-dispatch view, a representation and a file facade have
independent ABI decisions. Both readers use
the declaration that owns a signature to choose its projection, so a CLR
property of type `IList<T>` is not restored as a Kotlin collection merely
because another class in the same DLL needs that restoration.

## Pipeline

```text
  kotc:     serializes FIR and selected declaration links; projects executable IR into BIR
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
all declaration carriers, and nullable metadata. The
[published profile](design-binary-compatibility.md#2-freeze-the-publication-format-not-the-compiler)
defines which carrier facts must survive an SDK upgrade. The in-memory models
that produce them are private. Import the stored profile directly; never infer
missing facts from names or bodies.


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
| generic (own or captured slots) | `sidecar` | normally top-level, with the owner's `+` nesting path flattened to `$` followed by `$companion$`. If a CLR nested access restriction applies, place the same frame-free carrier inside the required enclosing scope (e.g. `p.Outer+Inner$companion$Factory`). |

A carrier that captured the enclosing `Foo<T>` frame would be a *different closed type* — and therefore have a
different singleton and static region — for `Foo<int>` than for `Foo<string>`. Kotlin declares one companion on the
class declaration, and that companion does not have the owner's `T` as a parameter of its own, so it uses a
frame-free sidecar instead. The outer source-name field remains
an ordinary CLR static, of which a generic owner has one per closed instantiation; each is initialized from the single
carrier singleton, so `Foo<int>.Companion` and `Foo<string>.Companion` read the same reference and share companion
state. Leaving the owner costs the carrier CLR nested access to the owner's private declarations; the lexical-access
lowering chooses an `[UnsafeAccessor]` or a legal declaring-type relay without widening any target declaration.
A basic CLR enum still owns the nested carrier and round-trips as an enum, but has no outer source-name CLR field.
The reference-valued singleton field and its initialization belong to the carrier, not the enum TypeDef.
Preserving the native enum shape takes precedence over exposing a C# accessor on the enum itself.
The physical owner carries `KotlinCompanionInstance(System.Type)`, naming the exact carrier TypeDef in its module.
The linked FIR class supplies its owner, name and visibility; only a missing or different
source view needs key 6 in `KotlinDotKtAbi`. The singleton storage is a separate FieldDef operand. `ilemit` emits the authored CIR attributes 1:1.

`dll2klib` and reference indexing share the PE association check before projecting types. It requires a unique
local type operand for each source carrier. It does not choose an owner from the carrier's placement or arity. A runtime-only link need not have a source record. `dll2klib` then attaches the physical type to the owner as a metadata
`COMPANION_OBJECT`, retaining supertypes and instance members while hiding the selected singleton field. It sets
`companion_object_name` and `nested_class_name`; no path recognizes a
companion from a CLR suffix, the word `Companion`, or member names. Consequently a named companion and an unrelated
nested class called `Companion` remain distinct, and arbitrary CLR statics remain direct static declarations without
masquerading as a restored Kotlin companion. A protected companion on an externally
visible owner is projected with protected Kotlin class/member flags; its carrier is NestedPublic because generated
reference/state-machine helpers are not subclasses of the source outer class. `dll2klib` also maps carrier type
signatures back to the exact nested companion classifier ID,
not a similarly rendered dotted top-level name. A valid but source-invisible association
(a private/internal semantic companion or any companion whose owner/carrier is not externally visible) remains hidden and does not create a public companion.

### The erased slot type — which slots carry it, and why it needs the NRT byte too

`bir2cir` erases a possibly-value `X?` to `object` in every reified ARGUMENT and an open `Nullable(Tv)` everywhere
(carrier-argument erasure, `docs/dotkt-semantics.md` §9c-bis). The erasure role refers to the selected FIR
occurrence or lowered signature where available. A literal type is needed only for a different shape or
binder. The role is attached to the actual operand:

| slot | carrier rides |
|---|---|
| method return | `retAttrs` |
| method parameter | the parameter's `attrs` |
| **constructor** parameter | the parameter's `attrs` |
| field | the FieldDef member delta |
| property | the selected getter return / setter value, never the Property row |

Erasure covers a concrete argument as well as an open one: an open `Nullable(Tv)` anywhere,
or a possibly-value `X?` in a reified argument — `List<Int?>`,
`Box<Int?>`, `Array<Int?>`, `(Int?) -> R`, `List<List<Int?>>`. Without it a reader sees only the `object` argument
and restores `List<Any?>`, a DIFFERENT Kotlin type a consumer's own `List<Int?>` cannot bind to. A direct `Int?`
HEAD is deliberately not eligible: it keeps its `System.Nullable<int32>` and reads back without help.

### `KotlinDotKtAbi` hierarchy — the edge a per-slot carrier cannot reach

A SUPERTYPE ARGUMENT erases like any other reified argument, and it is the one erased position with no declaration
slot to hang a carrier on. Left unrestored it is a **Kotlin SOURCE break**, not an internal one: a consumer that
re-imports `class E : Sink<Int?>` sees `Sink<Any?>`, so `val s: Sink<Int?> = E()` no longer compiles. Member carriers
cannot repair it — every member's own slot is already exact, and what was lost is the identity of the EDGE — and
source compatibility is the one thing an internal representation decision may not spend. So the edges ride a
TYPE-LEVEL carrier:

| carrier | rides | payload |
|---|---|---|
| `KotlinDotKtAbi` key 4 | TypeDef | the exact Kotlin TypeNode represented by a physical declaration |
| `KotlinDotKtAbi` key 5 | TypeDef | `{base?, interfaces?, firParents?, interfaceRows?, bounds?, variances?, nullableFrame?}`; source edges and generic deltas |

The payload is the same opaque TypeNode encoding every other carrier uses, so no new format is introduced; `bounds`
maps a TYPE parameter's index to the pre-erasure list of that parameter's upper bounds, which erase for the same
reason and are lost the same way. Each member is recorded only where the erasure actually moved that position — an
edge it did not touch is not in the hierarchy record, so the consumer's own projection decisions for it stand — and an
ordinary type with no deltas has no hierarchy section. `base` replaces the single base edge by its declaration
role; `bounds` is applied to the type parameter at that index.

For a changed interface, keep the source expression from the first pass that needs it. Subsequent passes
still operate on that same edge, even when a nullable representation adds physical arguments. When a pass
removes or combines edges it remaps the affected ordinals. The result, `interfaceRows`, associates each
correction with a direct InterfaceImpl on this TypeDef, or -1 for a source-only edge. Distinct protocols
can share one physical row. Neither a FIR supertype list nor the final InterfaceImpl rows identify this
lossy mapping. `firParents` supplies any of the source expressions already present in the linked FIR class.

Both dll2klib and bir2cir apply these links to the direct rows before following ancestors or projecting
the remaining interfaces. A correction does not suppress other constructions of that interface. Physical
dispatch and MethodImpl still use the original CLI declarations.

Variance comes from the selected CLR `GenericParam` flags unless the source slot differs. `bir2cir` compares the
source slot with the final physical flag using the declaration frame. `variances` keeps only differences, such as
Kotlin class covariance or an interface whose physical signatures require a CLR-invariant parameter.

The static factory for a projected Kotlin constructor carries a `factory` invocation plan in
`KotlinDotKtAbi` key 11. It records the number of primary CLR slots, the captured outer prefix, and, in factory
slot order, the primary slot, required interface bound (in the owner's binder), and native-argument
requirement of each extra slot. The reference assembly retains this relation. The consumer selects
the factory by declaration identity and matches the named bound against its shipped MethodDef's
constraint rows; their order is not a contract. This does not add a source constructor to the KLIB.

A projected generic method carries a `method` invocation plan in the same key on its physical MethodDef.
Its `facets` array identifies the primary CLR method parameter for each appended interface
witness, in projected-entry order. Next, `nativeArguments` lists the primary parameter indices whose
actual CLR type arguments must be preserved inside native generic containers. A selected native
construction can require a dependency between its CLR arguments without imposing that relation on
all other uses of those Kotlin parameters. The optional `relatedArguments` vector follows the native
slots and links each such independent slot to its primary CLR method parameter. The vector may repeat
a primary across distinct constructions. Within a single construction, repeated occurrences of
one participating binder share a slot. No related slots are allocated when the vector is absent.
The open TypeSpecs on the selected MethodDef identify each
group and its constraints, not the vector alone. Location slots are identified by `addresses`,
the zero-based operand indices whose actual managed pointees supply the invariant CLR arguments.
These slots describe storage, not class or interface proofs. Replacing a byref
pointee with a location variable can hide the only occurrence of a dependent
construction. Only in that case, `locationUses` links the group to the selected
exact MethodDef: each triple gives the zero-based operand, the zero-based
preorder index of a named generic construction in that operand, and the
projected method parameter indices for its arguments. Neither type names nor
constraints are copied. An importer follows the exact link rather than
guessing the value type from the physical location (which may be `object&`).
Omit the link when the projected signature already exposes the group.

Finally, for a method with `referenceArguments`, append four **blocks**, each in that
vector's primary-index order: the reference-only choice, then the upper bounds of
the primary, material and storage arguments respectively. With no vector there
are no such slots. These are separate proofs even when a particular call supplies
the same type for all three bounds. Changing a block's order changes the meaning
of a compiled call even if the CLR arity stays the same.

The declaring owner and method keep separate binders. The
mapping comes from the selected reference declaration; the constraints come from the shipped
projected MethodDef. The consumer does not reconstruct extra slots from the exact forwarder.

Only an override slot needs the allocator's decision (`signatureAllocation: true`).
When binding an override from another DLL, B must carry the selected slot's
allocated parameter signature into the override. An optional modifier alone is
not this fact: function-signature modifiers have their own bridge owner and must
not trigger another allocation bridge. A direct call, including a constructor
or static call, already selects a MethodDef with its exact modifiers. No bit
is needed for these calls or in the runtime-only stdlib.

For ordinary DLLs the FIR-derived KLIB envelope in `DotKt.KotlinMetadata` owns the source
declarations. Its `dotkt.binding` and `dotkt.setter` operands select MethodDefs. Both
readers index those rows by module and token before rewriting the graph. A property
link to an event adder selects the Event row, not a Kotlin getter. No binding is
needed to mark an ordinary source method, rename it, mark a primary constructor,
repeat a getter name or describe an overload whose selected FIR signature
already supplies its positional slots. Unit, Nothing and transformed signatures are not
native scalar proofs. A lookup never reselects by spelling. Both tools read the container and receiver roles from the same selected
FIR records, independently of post-plugin placement. A moved declaration that would imply a different owner role needs
an explicit physical role; this takes precedence over the linked default.

Kotlin callable entries without a FIR declaration (e.g. retained abstract
overrides and generated dispatch entries) have a supplemental MethodDef
operand in the module envelope, independently of their ABI deltas. Collect
those operands when finalizing the entries. The selected FIR name or the
actual method/property name is the default. A generated view can explicitly
use its target's spelling (`TargetName`); a dispatch edge alone never grants
this. Only a distinct logical spelling is literal.
A compiler-supplied concrete override has a declaration identity in the
private stdlib image but no callable marker or frontend KLIB row binding.
The Kotlin frontend selects the language operation, not a call to that
contract row. No reader needs to infer the distinction from the image's stubs.
A field-like event links to the Event row through the adder; it does not
make the adder a source declaration.
A physical helper and a callable can both link to the same underlying method;
the link alone cannot distinguish them. No lookup depends on a binding attribute
being present. An executable payload belongs to its own MethodDef. A saved
constructor call selects its module and MethodDef directly; no supplemental
constructor entry or primary/secondary marker is needed in ordinary DLLs.

Member key 20 is a callable delta, not a serialized ID. Keys 1
(name), 3 (constructor kind) and 5 (reification) are unnecessary on FIR-linked
methods. Unlinked methods may still need names and reification. The separately built stdlib
uses its own declaration source and reference/runtime map. Key 2 concerns override allocation. Keys 4 (signature for
lowered calls and source slot references), 6/7 (nullable/reflected witnesses)
and 8 (frame) describe how to invoke the selected CLR definition. A witness is
not a source parameter; its physical type is already in the CLI signature.
When the selected FIR function supplies the exact type graph, key 4 is a
projection: bit 0 selects its signature and bit 1 applies it directly to slots.
A witness or a frame describes the CLR representation, not whether the
entry uses the FIR signature. Keep the projection decision explicit.
For a mixed signature with the same source arity, key 4 carries the projection
bits and just the differing types, keyed by source position (0 for the result,
1 onwards for parameters). Neither an added CLR witness nor a parameter move
changes these indices. Without a corresponding FIR signature or matching
positions, the callable supplies its own types.
For a property exposed as a field, the `dotkt.field` operand selects its
FieldDef. Its default is the linked property's FIR result. A distinct role
such as pre-erasure type can refer to position 0. An unlinked field
or a genuinely different lowered type cannot use that occurrence.

The selected FIR method supplies its bounds (including explicit empty bounds)
and positional slot types by default, even without any binding attribute or
return Param row. This does not create an overload signature. Lowering records
a changed slot type, a distinct physical role, or a non-positional layout;
only a proven remapped occurrence can refer to another source position. When IR plugins run,
kotc compares the original binders, parameter occurrences and types with the selected
IR target before projecting it. An altered layout is a BIR-only input to that decision,
not a new persistent declaration key. Both readers project the same FIR fragment,
including classifier scopes and the captured outer binders of inner classes.
Only the writer compares type
graphs, after representation selection; no comparison chooses a declaration.
Where lowering retains the complete ordered source parameter and return
mapping and the original generic binders, an existing key 4 signature supplies
the exact slot types directly (`slots`). Neither a copy nor an attribute pointing
back to the same occurrence is emitted. Both readers use the owning MethodDef
even if its result has no Param row. A non-positional signature (`params`)
does not imply that correspondence: e.g. a reordered parameter can reference
its proven source occurrence, never a position inferred from matching arity.
The compiler-generated flag is not a statement about origin. A generated
declaration can have a source occurrence; a new copy does not acquire one
by looking the same. Share a type only when the original declaration and
every binder used by that type survive. Replacing a method binder does
not replace an owner binder at the same index. Closed types need neither.
In an inner class, map the captured prefix and the class's own parameters
back to source positions using the declared representation frame. An outer
instance consumes a CLR operand but no FIR value parameter. The different
arity prevents positional defaults, not references to proven occurrences.
Likewise a removed receiver does not remove the unique linked FIR return.
For a source-facing Task entry, FIR supplies the suspend flag and logical
result by default. A transformed layout or a different representation retains
its explicit result. A return-site role may refer to the logical result;
this never makes that type the physical Task return or a direct slot.
The intermediate Task with partially lowered type arguments is not a third
return contract. Context count and suspend-function shape are direct type
facts when present on the selected occurrence, even without a return Param.
On generated projections, constraint entries and constructed dispatch bridges,
the suspend flag and result describe the entry itself. Do not follow a chain
of dispatch edges to reconstruct the logical result of a generated method.
For a FIR-linked callable, its extension receiver and context parameters
define the default leading parameter roles. A companion extension's classifier
does not consume a parameter. Diverging physical layouts and unlinked methods
retain explicit roles. Physical bridges, visibility differences, placement, and parameter/return
transformations not represented by native rows retain their own deltas.
The assembly's `DotKt.Abi` profile defines the schemas of both
`KotlinDotKtAbi(byte[])` and `KotlinBody(int, byte[])`. V1 uses MessagePack.
As in the FIR resource, the first byte distinguishes an uncompressed payload
(0) from one raw DEFLATE stream (1); it is not a second version selector.

For a native CLR attribute, [the projected annotation view](design-dll2klib.md#clr-annotation-constructors)
links the supplied fixed arguments to one exact public instance constructor.
Every view exposes the eligible writable named members; those assignments never select a constructor.
Positional annotation arguments bind only to the selected constructor's fixed parameters. A projected CLR field or
property must be supplied by name (`@A(Name = "x")`), even if it is the only available argument.
Those members describe assignments in an annotation application, not optional CLR constructor parameters.
Constructing an attribute as an ordinary Kotlin value passes only its real constructor arguments; use
`.apply { ... }` for subsequent field or property assignments.
Purely synthesized physical constructors do not acquire a source-kind fact.

Type and method bounds have independent owners. Type key 5 carries type bounds; member key 3
carries method bounds. A linked FIR declaration supplies its source bounds, including an empty
list. Without that source fact, readers start with the selected CLR GenericParam's nominal
constraints and apply any recorded source delta in the declaration's frame. A delta replaces the
whole bound list for its parameter; an empty list can remove an implementation-only constraint.
Thus an unchanged bound requires no duplicate record, and an erased bound like `Sink<Int?>` need
not be reconstructed from a physical `Sink<object>`. The CLR-only half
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
The records merge by base role, direct interface occurrence and source parameter index before the
attribute is authored. When both transforms touch one occurrence, the first retained TypeNode wins;
corrections to other occurrences remain independent. Thus `class B : Box<List<String>>` re-imports with that Kotlin edge,
not a reconstructed CLR classifier, without teaching dll2klib which transform produced the correction.

### Declaration-owned generic representation frames

`nullableFrame` records the source/physical generic correspondence in `KotlinDotKtAbi` key 5
or a method's `KotlinDotKtAbi` payload (C8). It explicitly identifies the nullable,
storage, nullable-storage, element, nullable-element, non-null-element and non-null
companions by their source indices. The selected TypeDef or MethodDef gives the total slot count;
all slots other than these companions are source slots. Canonical order is
the source slots followed by companions in the listed order. A noncanonical
frame also records the physical-to-canonical permutation. This makes an enclosing type's complete physical prefix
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
or argument count. Apply each correction to its linked direct InterfaceImpl **before** projecting or filtering
interfaces. The restored type still goes through the visibility walk: an inaccessible application can contribute
public ancestors without itself becoming public. A nullable representation frame may add physical type arguments to either
kind of edge; those arguments must not prevent restoration of the exact source TypeNode. Untouched interface edges
keep their normal projection.

### Restoring a carried slot's nullability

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
  inner is one the byte walk emits a byte for. For example, an override bridge may use a physical
  `object` slot for a declared, concrete `Int?`; the carrier must retain that `?`.

### Binding uses of a carried slot

`dll2klib` reads the carrier to restore the **Kotlin surface** a consumer compiles against. The
consumer then emits calls against the *restored* surface — `unwrapSlot(Slot<Int?>)` — while the producer's CLR slot is
`Slot<object>`. `bir2cir` reads the same carrier from the selected reference declaration
(`ReferenceMetadataIndex.TryNullableSlotsOfReachedDeclaration` and related readers).
For nullable-generic erasure it closes the use as `Subst(Erase(declared), typeArgs)`, the same rule
as for a local declaration. `Slot<Nullable<int32>>` is not assignment-compatible with
`Slot<object>`; restoring the Kotlin type does not make the CLR constructions interchangeable.

The reader's discipline, in order:

- **the carrier first.** It is the only statement that a given `object` came from an erasure at all.
- **the physical declaration supplies direct slots.** With no erasure carrier, an open physical
  slot such as `Slot<T>.get_value(): !0` can be instantiated from its selected declaration.
  A closed physical signature can be used as such when the operation requires it, but a bare
  `System.Object` is not evidence that any source type was erased.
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
- **array allocation agrees with the slot.** For possibly-value `X`, a Kotlin
  `Array<X?>` uses the canonical `object[]` on both sides of the call boundary.

## `inline` bodies, semantic `reified`, and the nullable-witness ABI

From the **consumer surface**, an imported inline body and a reified type parameter are separate facts:

- **CLR generics carry the runtime type**, so a Kotlin `inline fun <reified T>` remains an ordinary CLR generic
  method. CLR generics do not carry Kotlin's nullable-instantiation bit or full type argument structure.
  For a published callable, `bir2cir` seeds both witness sets with every semantic reified index, in
  declaration order, even if the body ignores it. This fixes both the physical parameter vector and
  the evidence available to a replacement body. Private implementations and lifts receive only
  structurally demanded evidence, propagated through exact call and lift correspondences.
  Each selected position adds a single hidden `ValueTuple<Int32, System.Type, Func<object, object>, object>`:
  nullability/nominal flags, runtime classifier, optional classifier predicate, and reflected Kotlin type.
  Outside the full-shape set, the fourth slot can carry an erased collection's class token or be null.
  Forwarding preserves the caller's shape rather than reconstructing it from CLR storage.
  An ordinary type parameter nested in a forwarded argument denotes its declaration. For recursive
  bounds, `reflectedParameter` must retain a live view of its bounds array: the caller fills the
  back-references after allocating the parameter, before exposing the completed type. Suspend function
  shapes keep their Kotlin arguments and return type but have no nominal CLR classifier.
  FIR records semantic `reified` indices. `[KotlinDotKtAbi]` records physical witness indices and the
  subset requiring a reflected type; `dll2klib` hides the extra arguments and restores the semantic
  indices, while consumer `bir2cir` passes the declared evidence. Consequently the ordinary
  Kotlin `TYPE_PARAMETER_AS_REIFIED` rule remains in force across DLL→KLIB boundaries. A body
  lifted into a closure, SAM shim, suspend state machine, or generated object captures the witness using the lift's
  explicit type-argument correspondence. Physical call arguments are materialized only after Kotlin factory and
  intrinsic recognition, so those semantic passes continue to see exactly the source-visible arity.
- Reification alone does not require importing a function body. A Kotlin
  call can pass the required witnesses directly.

For a public static or final method with a scalar CLR projection, the ordinary
.NET method is a separate entry if the Kotlin entry needs extra operands.
For example, C# calls `DefaultsKt.describe<string, int?>()`. The wrapper
forwards to the selected Kotlin definition and supplies evidence for **all**
of its reified parameters, including those ignored by the current body.
The wrapper is not a second Kotlin overload. An unchanged constructed or
delegate parameter can also pass through the wrapper when no representation
slots need rebasing. Concrete callbacks on a reified entry use the same
typed delegate adapters as ordinary callback parameters and results.
An extension group's signature tracks the selected executable entry,
including its actual constraints; the group has no body from which to
derive witness demand.

Only runtime type arguments are available at that boundary. Nullable reference
annotations do not survive as distinct CLR types: `string` and `string?` both
mean a non-null String, whereas `int?` means a nullable Int. An exact foreign
constructed type stays closed for runtime checks; its reflected arguments
are invariant. Do not infer Kotlin collection mutability, projections or
compiler-owned type arguments from a CLR construction. Kotlin calls continue
to use the original evidence even when a CLR entry also exists.

The CLR reified convention
keeps the supplied CLR type argument even at a definitely-not-null use.
The use constrains the value; it does not introduce a second CLR type parameter.

### Inline calls across modules

The Kotlin `inline` modifier belongs to the linked FIR declaration. It allows
the consumer frontend to check the call, including whether a lambda may return
from its enclosing function. It does not supply executable code.

When a call needs a splice, `kotc` projects the call and its lambda to BIR.
The producer's `bir2cir` has preserved the expanded Kotlin body and the selected
transitive lifts it depends on in the method's `KotlinBody` payload (index
`-1`). The consumer's `bir2cir` reads that payload from the selected method,
instantiates fresh local and control-flow identities, and binds parameters
to the call's evaluated arguments. A non-local return in the spliced lambda
targets the caller. `ilemit` only emits the resulting CIR.

A separately callable entry and an expansion have different lifetimes.
The entry reserves the non-null argument and selected array component for
each published reified parameter independently of body demand. It can
dispatch to a private implementation with extra storage arguments. The
inline payload stays on the selected entry and contains the implementation
body itself, never a call into that private dispatch chain. When the body
uses a separate generic frame, its `expansionFrame` binds operands for the
splice only. Replacing the body may change that frame without changing any
existing MethodSpec or redirecting an already inlined call.

When an instance body needs extra representations of the enclosing
type parameters, `capturedDispatch` explicitly binds its receiver.
The expansion frame consumes the method arguments followed by the
selected dispatch arguments in application order. The receiver is
evaluated once, separately from extension and value arguments. Neither
the extra slots nor the receiver binding changes the callable signature.

The local index used for splicing snapshots definitions before expansion.
Publication snapshots the result **after** nested splices, including their
transitive lifts. If B inlines A, a later consumer of B expands the version
of A that B compiled against. It never applies the argument positions of
that version to a replacement A's private expansion frame. Ordinary calls
that remain in the body still refer to their selected public entries.

See [carrier envelopes](bir-cir-spec.md#carrier-envelopes) for the payload
and [inline calls](dotkt-semantics.md#3-inline-calls-and-non-local-returns)
for evaluation order.

## Verification and related contracts

`tests/roundtrip/` exercises separate Kotlin producers and consumers; its bidirectional C# tests also
inspect the physical signatures and metadata. Receiver restoration is covered by
`tests/roundtrip/consumer/fixtures/InlineDefaultReceiverRoundtripTests.kt` and
`tests/roundtrip/consumer/fixtures/MemberExtensionIndexerRoundtripTests.kt`. Ordinary function slots
are covered by `tests/roundtrip/consumer/FunctionVarianceTests.kt`. Constructed nullable hierarchy edges
and method bounds are covered by [InnerAccessorFrameTests.kt](../tests/roundtrip/consumer/InnerAccessorFrameTests.kt)
and [CrossModuleMetadataTests.kt](../tests/roundtrip/consumer/CrossModuleMetadataTests.kt).

The full behavioral contract and projection limits are in [dotkt-semantics.md](dotkt-semantics.md)
§§6 and 10. [design-compiler-modes.md](design-compiler-modes.md) defines which artifacts retain
metadata. GitHub Issues is the source of truth for remaining work.
