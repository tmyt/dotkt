# Constraint witnesses for Kotlin star projections and F-bounds

A *witness* is a CLR type argument used to prove a bound for a particular
physical generic entry. A Kotlin value's storage representation is not
necessarily a valid witness for that entry. See
[DotKt semantics §2](dotkt-semantics.md#2-generics-are-reified--nullable-sensitive-uses-carry-a-separate-witness)
for the source-language and interop rules.

## Select the declaration before closing its bounds

`kotc` supplies Kotlin declaration identities, binders, projections, and
authored bounds. `bir2cir` selects the physical entry for an operation and
closes the constraints of that entry. The choice depends on the selected slot:
even a concrete Kotlin type argument can have a value carrier that does not
satisfy a CLR class constraint. A Kotlin override marker, by contrast, is a
semantic reference, not a CLR application to close.

In [carrier projection](../toolchain/bir2cir/Lowering/Generics/FBoundStarProjectionErasure/FBoundStarProjectionErasure.ProjectionContext.cs),
`PhysicalWitnessApplication` pairs the selected declaration's arguments with
its physical layout and constraints. A witness slot reads all three at the
same ordinal. Owner parameters and method parameters have separate binders;
closing a dependent bound substitutes its siblings in the appropriate frame.
For a late local application, layout and formals come from the same current
physical declaration, not an earlier source occurrence of the same name and
arity. For an imported application, the
[reference reader](../toolchain/bir2cir/Metadata/ReferenceMetadataIndex/ReferenceMetadataIndex.PhysicalParameterFacts.cs)
reads the selected physical declaration, using the shipped runtime twin for
constraint rows where applicable. Source bounds still describe the Kotlin
declaration; they cannot supply a missing physical constraint.

The selected entry can be different from the type of the resulting value. A
projected constructor call closes the factory's witness frame, not the exact
TypeDef's frame: the TypeDef of a captured inner class can have weaker
constraints than the factory. Across assemblies, the constructor binding
selects the published factory on the selected owner's carrier. For a split
virtual call, the [exact forwarder and projected entry](../toolchain/bir2cir/Lowering/Generics/FBoundStarProjectionErasure/ProjectedCallableEntries.cs)
share one override point. The forwarder retains the source declaration's
modality in roundtrip metadata; the implementation's extra CLR arguments do
not become Kotlin type parameters. `ilemit` emits the resolved entry without
selecting witnesses.

## CLR overrides of split virtual methods

For a scalar method whose parameters and result are method type variables,
the caller and the implementation need different contracts. For example,
given `select<T>(left: T, right: T): T where T : Root, T : Mark`, a C#
caller can use `select<Leaf<int>>(left, right)` with both constraints. The
implementation must also accept a Kotlin call with `Leaf<*>` containing
two different closed leaf types. The material type of both operands may
implement `Mark` without deriving from `Root`.

When each material row is a reference type and its constraints can be
expressed in that frame, expose a protected class core or a public interface
core. Its type variables
describe the values actually passed to it, **not** the nominal Kotlin
witness. A material core exposes the reference-type requirement and the
declared bounds that hold on the material row. Storage proofs inherited
through a nominal base stay on the projected entry: adding an interface
to that base must not add a constraint to a C# implementation of the core.
A CLR subclass can, for example, reverse the operands:

```csharp
protected override T selectCore<T>(T left, T right, Func<T, T, T> implementation)
    => base.selectCore(right, left, implementation);
```

Kotlin calls and the exact CLR caller both use the existing projected
virtual slot. It keeps its full proof frame and its selected class and
interface edges. For a concrete implementation, the projected slot creates
the callback itself. A typed adapter connects it to the selected nonvirtual
Kotlin body. The default core invokes the callback; an exact Kotlin `super`
call instead invokes the selected body directly. Each interface implementation
binds the interface core separately. A CLR subclass may reimplement the
interface without changing calls through the class. The default interface
bridge supplies a callback to the selected class or inherited implementation,
including any frame adjustment on that edge.

For an abstract source declaration, the projected slot is still concrete:
it passes a null callback to the abstract core when no Kotlin implementation
is present. The core is the only abstract CLR requirement. A C# class can
override it, or implement it explicitly for an interface, without supplying
any proof arguments.

When the projected frame proves every constraint of the ordinary CLR
signature, use that signature as the override point. A type argument used as
a scalar operand or result must use its material row, so the CLR override
receives the type of the actual value. An unused binder can use its nominal
row when the material row cannot prove its class bound. For example,
`fun <T : Material> count(): Int` exposes `int count<T>() where T : Material`,
and an interface-bound `fun <T : Mark> echo(x: T): T` exposes the ordinary
typed slot, including for CLR structs that implement `Mark`. Dispatch to a
Kotlin implementation retains its original witnesses; dispatch from the
ordinary entry closes the full projected frame from exact CLR arguments.

If a material row cannot prove every ordinary CLR constraint, a material
core can expose direct material values and unchanged CLR scalar slots in
the same signature. Its optional implementation callback uses a CLR
`Action` for a void result or `Func` for a value result, including scalar
parameters unrelated to the method type argument. The chosen core is the
only CLR override obligation. A compiler reading either image follows the
recorded role of the selected declaration to distinguish the two kinds of
override point. Independent scalar slots are implemented on the selected
owner even when the owner itself is generic.

This non-suspend customization does not cover owner-dependent bounds such as
`A : K` or shapes that cannot express their operands, result, and
constraints in the material reference-type frame. Supported suspend
families use the split described below.

An owner-dependent call through a weaker interface can need a bound that
only the concrete implementation promises. In particular, `B : V` can be a
value type even when `V` is an interface. An operation on the interface
cannot use CLR generic variance to supply an operation on the struct.
The Kotlin entry therefore carries the selected upper bound separately
for the nominal, material and storage arguments. Each such argument has
a direct CLR constraint to its upper bound. A forwarding implementation
uses the corresponding edge, not the upper bound of another representation.

## Owner-dependent suspend families

The [ordinary Task caller](coroutine-abi.md#owner-constrained-virtual-suspend-methods)
and the material core are selected for the same Kotlin slot family. The
caller supplies one CLR argument for each Kotlin method binder and proves
the owner constraint in that frame. Direct suspend callback inputs become
delegates returning Task. The caller closes the exact entry's proof frame
from its statically supplied arguments, without deriving a type from a
value at runtime.

The material core instead uses the projected frame's material arguments
and an optional implementation callback. A Kotlin nominal witness for
`U : T` does not prove that the material `U` implements `T`, so that
constraint does not appear on the core. The projected Task and continuation
entries keep their independent nominal, material, and storage proofs. A
Kotlin call to a Kotlin body retains those proofs and its original
continuation. When dispatch reaches a CLR core, the continuation entry
adapts the operands at that boundary and awaits the selected Task with the
same completion. An exact Kotlin `super` call keeps its selected
nonvirtual body and Kotlin proofs.

Owner substitution does not select a different family. With a covariant
Kotlin result, a class adapter retains the wider Task signature on the
selected base edge, but seals the wider core because `Task<R>` and its
implementation callback cannot be used as the narrower ones. Further CLR
class overrides use the narrower core. Interface edges retain their own
declaring signatures and may select explicit CLR reimplementations without
changing dispatch through the class.

The reference and implementation images retain the caller and core
signatures and the selected links among the projected entries, core, and
authored body. `bir2cir` follows those links across assemblies; `ilemit`
does not infer one entry from the name or signature of another. The
[scoped return carrier fixture](../tests/special/dll2klib-e2e/scoped-return-carrier/task-consumer/Program.cs)
checks the typed caller and core separately from the projected proof
protocol.

## Independent proofs versus one native argument

```kotlin
open class Root
interface Mark
class Leaf<T>(val item: T) : Root(), Mark
class Holder<A> where A : Root, A : Mark { var item: A? = null }

fun useHolder() {
    val holder = Holder<Leaf<*>>()
    val first = Leaf(1)
    val second = Leaf("two")
    holder.item = first
    check(holder.item === first)
    holder.item = second
    check(holder.item === second)
}
```

The value carrier for `Leaf<*>` does not derive from `Root`, and `Root`
does not implement `Mark`. The projected Kotlin holder can use separate
class and interface witnesses without changing the identity of the stored
value. A native `NativeBase<A>` or `INative<A>` that requires both bounds
on **one** CLR argument cannot use this split. A shared base
`Mid : Root(), Mark` can be a single witness if the projected argument
supplies that base and the use permits it. An invariant native interface
uses the same closed construction for reading and writing, and a managed
address must refer to the original location with its exact pointee type.

For a reference-only class bound and a storage-safe interface bound, a
projected owner reserves one material argument that can also satisfy the
method's reference and interface constraints. It carries the storage proofs
already declared for that source parameter, including those supplied by a
base class. A method forwarding the parameter uses the same rule; adding a
call in the body must not change the owner's constraints. Interface bounds
alone do not justify a reference-type constraint.

The selected native construction determines which occurrences must use one
argument. A repeated binder in a dependent constraint keeps its identity
through that construction. An independent slot can require a different
argument, even when the Kotlin source uses the same type parameter for both.
Forwarding preserves each selected role; it does not choose a witness by
looking at the runtime type of the operand.

An implementation can occupy both a Kotlin interface slot and an existing
CLR class virtual. When independent constructions cannot be expressed by
one CLR type argument, the selected Kotlin body can consume the interface
frame directly. This is valid only for a final physical target or when the
receiver is exactly the declaring class. Otherwise the bridge must respect
virtual dispatch. The fixed CLR call then requires a single legal closing
of the native signature. It must not execute a copied base implementation
in place of a possible override. Kotlin class modality alone does not
prove that a CLR slot is final.

These obligations also matter when a Kotlin factory forwards the argument
into a native construction: its caller must supply the joint witness even
if allocation happens later. The compile-fail fixtures contrast the holder
with a [native base](../tests/compile-fail/ProjectedNativeBase.kt),
[native interface](../tests/compile-fail/ProjectedNativeInterface.kt), and
[forwarded native construction](../tests/compile-fail/ForwardedNativeBase.kt).

An exact argument is not replaced by a type inferred from an operand at
runtime. In the
[roundtrip fixture](../tests/roundtrip/consumer/ConstrainedNullableBoundTests.kt),
a slot closed with `ExactStream` still uses `ExactStream` when passed a
`DerivedStream` value. The corresponding projected interface-only call uses
the designated `IProjectedMark` witness for its hidden argument. The native
peer reports the type it received, making the difference observable.
