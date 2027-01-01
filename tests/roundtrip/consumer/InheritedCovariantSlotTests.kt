package inheritedcovariantroundtrip

import NUnit.Framework.TestAttribute
import inheritedcovariantreference.*

private class ImportedReading(override val number: Double) : DoubleReading

class Derived<T>(value: T) : Base<T>(value), Producer<T>
class Concrete : Base<String>("before"), Producer<String>
interface LocalProducer<in T> { val channel: Sink<T> }
class LocalDerived<T>(value: T) : Base<T>(value), LocalProducer<T>
open class FactoryMiddle : FactoryBase(), Factory
class FactoryLeaf : FactoryMiddle() {
    override val item: Narrow get() = Narrow("leaf getter")
    override fun make(): Narrow = Narrow("leaf method")
}
open class LocalFactoryBase {
    val item: Narrow get() = Narrow("local getter")
    val optional: Narrow get() = Narrow("local optional")
    fun make(): Narrow = Narrow("local method")
    fun <T> makeFrom(seed: T, text: String): Narrow = Narrow(text)
}
class LocalFactory : LocalFactoryBase(), Factory

open class ImportedClassFactory : ClassFactoryNarrow() {
    var empty = false
    override val item: Narrow get() = Narrow("imported class getter")
    override fun make(): Narrow? = if (empty) null else Narrow("imported class method")
    override fun <T> makeFrom(seed: T, text: String): Narrow = Narrow(text)
}
class ImportedClassFactoryLeaf : ImportedClassFactory() {
    override val item: Narrow get() = Narrow("imported leaf getter")
    override fun make(): Narrow? = Narrow("imported leaf method")
}

private class ImportedBoundReturn<T : Value>(private val item: T) : BoundReturnBase() { override fun value(): T = item }
private class ImportedBoxedReturn : BoxedReturnBase() { override fun value(): Int = 7 }
private abstract class ImportedEchoMiddle : EchoMiddle()
private class ImportedEcho : ImportedEchoMiddle() { override fun <T> echo(value: T): T = value }
private class ImportedLeftValue : OverloadLeft
private class ImportedRightValue : OverloadRight
private abstract class ImportedOverloadMiddle : OverloadMiddle()
private class ImportedOverloads : ImportedOverloadMiddle() {
    override fun <T : OverloadLeft> choose(value: T): Int = 1
    override fun <T : OverloadRight> choose(value: T): Int = 2
}

private open class NarrowInheritedProperty : InheritedPropertyBase() {
    override val item: Narrow get() = Narrow("narrow")
}

private class InheritedPropertyLeaf : NarrowInheritedProperty() {
    override val item: Narrow get() = Narrow("leaf")
}

private class NarrowGenericInheritedProperty : GenericInheritedPropertyBase<Value>() {
    override val item: Narrow get() = Narrow("generic")
}
private class BoundedInheritedProperty<T : Value>(override val item: T) : InheritedPropertyBase()
private class BoxedInheritedProperty : BoxedInheritedPropertyBase() {
    override val item: Int get() = 7
}
private class UnavailableInheritedProperty : InheritedPropertyBase() {
    override val item: Nothing get() = throw NoSuchElementException("no item")
}

class InheritedCovariantSlotTests {
    @TestAttribute
    fun exportedBridgeOwnersRetainTheirNarrowKotlinSurface() {
        val exported = ExportedFactory()
        val narrowProperty: Narrow = exported.item
        val narrowMethod: Narrow = exported.make()
        val narrowGeneric: Narrow = exported.makeFrom(7, "exported generic")
        check(narrowProperty.text == "base getter")
        check(narrowMethod.text == "base method")
        check(narrowGeneric.text == "exported generic")
        val factory: Factory = exported
        check(factory.item.text == "base getter")
        check(factory.make().text == "base method")
        val derived = ExportedDerived("before")
        val channel: Channel<String> = derived.channel
        val producer: Producer<String> = derived
        producer.channel.send("after")
        check(channel === derived)
        check(channel.last == "after")
    }

    @TestAttribute
    fun importedBaseFillsImportedGenericAndConcreteInterfaceGetters() {
        val reading: DoubleReading = ImportedReading(4.5)
        val genericReading: Reading<Double> = reading
        val starReading: Reading<*> = reading
        check(reading.value == 4.5 && genericReading.value == 4.5 && starReading.value == 4.5)
        // Both Kotlin base views can use the erased entry. Invoke each CLR declaration independently.
        val typedSlot = (reading as System.Object).GetType().GetInterfaces().single { it.IsGenericType }
        val erasedSlot = typedSlot.GetInterfaces().single()
        check(typedSlot.GetProperty("value")!!.GetValue(reading) == 4.5)
        check(erasedSlot.GetMethods().single().Invoke(reading, null) == 4.5)

        val strings = Derived("before")
        val producer: Producer<String> = strings
        check(producer.channel === strings)
        producer.channel.send("after")
        check(strings.last == "after")
        val star: Producer<*> = strings
        check(star.channel === strings)
        val integers = Derived(1)
        val integerProducer: Producer<Int> = integers
        integerProducer.channel.send(2)
        check(integers.last == 2)
        val concrete = Concrete()
        val concreteProducer: Producer<String> = concrete
        concreteProducer.channel.send("concrete")
        check(concrete.last == "concrete")
    }

    @TestAttribute
    fun importedBaseFillsLocalInterfaceGetter() {
        val value = LocalDerived("before")
        val producer: LocalProducer<String> = value
        check(producer.channel === value)
        producer.channel.send("local")
        check(value.last == "local")
    }

    @TestAttribute
    fun importedCovariantGettersAndMethodsKeepVirtualDispatch() {
        val narrow = NarrowInheritedProperty()
        val base: InheritedPropertyBase = narrow
        val face: InheritedPropertySlot = narrow
        check(narrow.item.text == "narrow" && base.item.text == "narrow" && face.item.text == "narrow")
        val propertyLeaf: NarrowInheritedProperty = InheritedPropertyLeaf()
        check(propertyLeaf.item.text == "leaf")
        check((propertyLeaf as InheritedPropertyBase).item.text == "leaf")
        check((propertyLeaf as InheritedPropertySlot).item.text == "leaf")
        // Exercise the actual base-class CLR MethodDef, not just its Kotlin interface view.
        val baseClass = (narrow as System.Object).GetType().BaseType!!
        check((baseClass.GetProperty("item")!!.GetValue(propertyLeaf) as Value).text == "leaf")
        val generic = NarrowGenericInheritedProperty()
        val genericBase: GenericInheritedPropertyBase<Value> = generic
        val genericFace: GenericInheritedPropertySlot<Value> = generic
        check(generic.item.text == "generic" && genericBase.item.text == "generic" && genericFace.item.text == "generic")
        val boundedProperty = BoundedInheritedProperty(Narrow("bounded getter"))
        check((boundedProperty as InheritedPropertyBase).item === boundedProperty.item)
        check((boundedProperty as InheritedPropertySlot).item === boundedProperty.item)
        val boxedProperty = BoxedInheritedProperty()
        check((boxedProperty as BoxedInheritedPropertyBase).item == 7)
        check((boxedProperty as BoxedInheritedPropertySlot).item == 7)
        val unavailable: InheritedPropertySlot = UnavailableInheritedProperty()
        try {
            unavailable.item
            error("getter returned")
        } catch (failure: NoSuchElementException) {
            check(failure.message == "no item")
        }
        val value = Narrow("bounded")
        val bounded: BoundReturnBase = ImportedBoundReturn(value)
        check(bounded.value() === value)
        val boxed: BoxedReturnBase = ImportedBoxedReturn()
        check(boxed.value().compareTo(7) == 0)
        val echo: EchoMiddle = ImportedEcho()
        check(echo.echo(7) == 7 && echo.echo("echo") == "echo" && echo.echo<String?>(null) == null)
        // Successful dispatch alone cannot distinguish an override from a
        // forwarding MethodImpl on a new, unrelated public virtual slot.
        val method = (echo as System.Object).GetType().GetMethod("echo")!!
        check(method.GetBaseDefinition().DeclaringType!!.FullName == "inheritedcovariantreference.EchoBase")
        val overloads: OverloadMiddle = ImportedOverloads()
        check(overloads.choose(ImportedLeftValue()) == 1 && overloads.choose(ImportedRightValue()) == 2)
        val middle: Factory = FactoryMiddle()
        check(middle.item.text == "base getter")
        check(middle.make().text == "base method")
        check(middle.optional?.text == "optional")
        check(middle.makeFrom(1, "integer argument").text == "integer argument")
        check(middle.makeFrom("seed", "string argument").text == "string argument")
        val local: Factory = LocalFactory()
        check(local.item.text == "local getter")
        check(local.optional?.text == "local optional")
        check(local.make().text == "local method")
        check(local.makeFrom(2, "local generic").text == "local generic")
        val leaf: Factory = FactoryLeaf()
        check(leaf.item.text == "leaf getter")
        check(leaf.make().text == "leaf method")
        val concrete = ImportedClassFactory()
        val classBase: ClassFactoryBase = concrete
        check(classBase.item.text == "imported class getter" && classBase.make()?.text == "imported class method")
        check(classBase.makeFrom(7, "imported class generic").text == "imported class generic")
        concrete.empty = true
        check(classBase.make() == null)
        val classLeaf: ClassFactoryBase = ImportedClassFactoryLeaf()
        check(classLeaf.item.text == "imported leaf getter" && classLeaf.make()?.text == "imported leaf method")
    }
}
