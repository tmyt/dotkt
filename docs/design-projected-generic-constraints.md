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
expressed in that frame, expose a protected virtual core. Its type variables
describe the values actually passed to it, **not** the nominal Kotlin
witness. A CLR subclass can, for example, reverse the operands:

```csharp
protected override T selectCore<T>(T left, T right, Func<T, T, T> implementation)
    => base.selectCore(right, left, implementation);
```

Kotlin calls and the exact CLR caller both use the existing projected
virtual slot. It keeps its full proof frame and its selected class and
interface edges. For a concrete implementation, the projected slot creates
the callback itself. A typed adapter connects it to the selected nonvirtual
Kotlin body. The default core invokes the callback; an exact Kotlin `super`
call instead invokes the selected body directly. Inherited interface
defaults forward the core along the same selected implementation edge
without re-entering projected dispatch.

For an abstract source declaration, the projected slot is still concrete:
it passes a null callback to the abstract core. The protected core is the
only abstract CLR requirement. A C# class can override it, or implement it
explicitly for an interface, without supplying any proof arguments.

This customization does not yet cover owner-dependent bounds such as
`A : K` or shapes that cannot express their operands, result, and
constraints in the material reference-type frame.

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
