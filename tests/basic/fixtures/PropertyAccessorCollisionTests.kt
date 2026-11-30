import NUnit.Framework.TestAttribute
import NUnit.Framework.Legacy.ClassicAssert.AreEqual as assertEquals

private fun Collection<Int>.erasedReceiver(): Int = 1
private fun Collection<Int>?.erasedReceiver(): Int = 2

private class ExplicitNameCollision {
    @kotlin.clr.ClrName("run") fun selected(): Int = 7
    fun run(): Int = 8
    fun run(value: Int): Int = value
    val String.x: Int get() = 1
    val String?.x: Int get() = 2
    fun extensionValues(nullable: String?): Int = "".x * 10 + nullable.x
}

private interface BoxedAccessorSlot { val x: Any; fun get_x(): Any }
private open class NumericAccessorBase { open val x: Int get() = 1 }
private class NumericAccessor : NumericAccessorBase(), BoxedAccessorSlot {
    override val x: Int get() = 17
    override fun get_x(): Any = "method"
}

private interface NamedDefaultSlot { @kotlin.clr.ClrName("Entry") fun f(): Int = 1 }
private class NamedDefaultImpl : NamedDefaultSlot {
    override fun f() = 3
    @kotlin.clr.ClrName("f") fun other() = 2
}

private var propertyAccessorTopStorage: Int = 1
var propertyAccessorTopValue: Int
    get() = propertyAccessorTopStorage
    set(value) { propertyAccessorTopStorage = value }
fun get_propertyAccessorTopValue(): Int = 20
fun set_propertyAccessorTopValue(value: Int) { propertyAccessorTopStorage = value + 100 }

class PropertyAccessorInstanceCollision {
    private var storage: Int = 2
    var value: Int
        get() = storage
        set(next) { storage = next }
    fun get_value(): Int = 30
    fun set_value(next: Int) { storage = next + 100 }
}

class PropertyAccessorCompanionObjectCollision {
    companion object {
        private var storage: Int = 3
        var value: Int
            get() = storage
            set(next) { storage = next }
        fun get_value(): Int = 40
        fun set_value(next: Int) { storage = next + 100 }
    }
}

class PropertyAccessorCompanionStaticCollision {
    companion {
        private var storage: Int = 4
        var value: Int
            get() = storage
            set(next) { storage = next }
        fun get_value(): Int = 50
        fun set_value(next: Int) { storage = next + 100 }
    }
}

class PropertyAccessorExtensionCollision(var storage: Int)
var PropertyAccessorExtensionCollision.value: Int
    get() = storage
    set(next) { storage = next }
fun PropertyAccessorExtensionCollision.get_value(): Int = 60
fun PropertyAccessorExtensionCollision.set_value(next: Int) { storage = next + 100 }

class PropertyAccessorCompanionExtensionCollision
private var propertyAccessorCompanionExtensionStorage: Int = 5
companion var PropertyAccessorCompanionExtensionCollision.value: Int
    get() = propertyAccessorCompanionExtensionStorage
    set(next) { propertyAccessorCompanionExtensionStorage = next }
companion fun PropertyAccessorCompanionExtensionCollision.get_value(): Int = 70
companion fun PropertyAccessorCompanionExtensionCollision.set_value(next: Int) {
    propertyAccessorCompanionExtensionStorage = next + 100
}

private interface StringItemProperty {
    val String.item: Int
}

private interface IntItemProperty {
    val Int.item: Int
}

private class OverloadedPropertyAccessorImpl : StringItemProperty, IntItemProperty {
    override val String.item: Int get() = length
    override val Int.item: Int get() = this + 100

    fun stringItem(value: String): Int = value.item
    fun intItem(value: Int): Int = value.item
}

private interface RenamedDefaultMethodSlot : Comparable<RenamedDefaultMethodSlot> {
    override fun compareTo(other: RenamedDefaultMethodSlot): Int = 81
}

private open class DefaultMethodPhysicalCollisionBase {
    fun CompareTo(other: RenamedDefaultMethodSlot): Int = 82
}

private open class DefaultMethodPhysicalCollision : DefaultMethodPhysicalCollisionBase(), RenamedDefaultMethodSlot
private class DerivedDefaultMethodPhysicalCollision : DefaultMethodPhysicalCollision() {
    override fun compareTo(other: RenamedDefaultMethodSlot): Int = 85
}

private interface GenericRenamedDefaultMethodSlot<T> : Comparable<GenericRenamedDefaultMethodSlot<T>> {
    override fun compareTo(other: GenericRenamedDefaultMethodSlot<T>): Int = 83
}

private open class GenericDefaultMethodPhysicalCollisionBase<T> {
    fun CompareTo(other: GenericRenamedDefaultMethodSlot<List<T>>): Int = 84
}

private class GenericDefaultMethodPhysicalCollision<T> :
    GenericDefaultMethodPhysicalCollisionBase<T>(), GenericRenamedDefaultMethodSlot<List<T>>

private interface ExplicitNamedDefaultMethodSlot {
    @kotlin.clr.ClrName("explicitNamedDefaultMethod")
    fun sourceNamedDefaultMethod(): Int = 86
    @kotlin.clr.ClrName("explicitNamedDefaultMethod")
    fun sourceNamedDefaultMethod(f: String.(Int) -> Int): Int = "xx".f(3) + 1
}

private open class ExplicitNamedDefaultMethodCollisionBase {
    fun explicitNamedDefaultMethod(): Int = 87
    open fun explicitNamedDefaultMethod(f: (String, Int) -> Int): Int = f("xx", 3) + 2
}

private class ExplicitNamedDefaultMethodCollision :
    ExplicitNamedDefaultMethodCollisionBase(), ExplicitNamedDefaultMethodSlot

private interface ExplicitNamedGenericDefaultSlot<T> {
    @kotlin.clr.ClrName("explicitNamedGenericDefault")
    fun sourceNamedGenericDefault(): Int = 88
}

private class ExplicitNamedGenericDefault : ExplicitNamedGenericDefaultSlot<String>

private interface NullableGenericInheritedDefault<T> {
    var value: T?
        get() = null
        set(next) {}

    fun echo(value: T?): T? = value
}

private class NullableGenericInheritedDefaultInt : NullableGenericInheritedDefault<Int>
private class NullableGenericInheritedDefaultString : NullableGenericInheritedDefault<String>

private interface SiblingRead<T> { val value: T; fun read(): T }
private interface SiblingWrite<T> : SiblingRead<T> { override var value: T }
private interface SiblingTagged<T> : SiblingWrite<T> { val tag: String }
private interface SiblingIntDefault : SiblingWrite<Int> {
    override var value: Int
        get() = stored
        set(value) { stored = value }
    var stored: Int
    override fun read(): Int = stored
}
private class SiblingDefaultInstance : SiblingIntDefault, SiblingTagged<Int> {
    override var stored = 7
    override val tag get() = "tag"
}

class PropertyAccessorCollisionTests {
    @TestAttribute
    fun identicalClrSignaturesKeepKotlinOverloadSelection() {
        val present: Collection<Int> = listOf(7)
        val optional: Collection<Int>? = present
        assertEquals(1, present.erasedReceiver())
        assertEquals(2, optional.erasedReceiver())
        val exact = ExplicitNameCollision()
        assertEquals(7, exact.selected())
        assertEquals(8, exact.run())
        assertEquals(9, exact.run(9))
        assertEquals(12, exact.extensionValues(null))
        val boxed: BoxedAccessorSlot = NumericAccessor()
        assertEquals(17, boxed.x)
        assertEquals("method", boxed.get_x())
        val named: NamedDefaultSlot = NamedDefaultImpl()
        assertEquals(3, named.f())
    }

    @TestAttribute
    fun propertiesAndSourceShapedFunctionsKeepDistinctPhysicalBodies() {
        propertyAccessorTopValue = 6
        assertEquals(6, propertyAccessorTopValue)
        assertEquals(20, get_propertyAccessorTopValue())
        set_propertyAccessorTopValue(7)
        assertEquals(107, propertyAccessorTopValue)

        val instance = PropertyAccessorInstanceCollision()
        instance.value = 8
        assertEquals(8, instance.value)
        assertEquals(30, instance.get_value())
        instance.set_value(9)
        assertEquals(109, instance.value)

        PropertyAccessorCompanionObjectCollision.value = 10
        assertEquals(10, PropertyAccessorCompanionObjectCollision.value)
        assertEquals(40, PropertyAccessorCompanionObjectCollision.get_value())
        PropertyAccessorCompanionObjectCollision.set_value(11)
        assertEquals(111, PropertyAccessorCompanionObjectCollision.value)

        PropertyAccessorCompanionStaticCollision.value = 12
        assertEquals(12, PropertyAccessorCompanionStaticCollision.value)
        assertEquals(50, PropertyAccessorCompanionStaticCollision.get_value())
        PropertyAccessorCompanionStaticCollision.set_value(13)
        assertEquals(113, PropertyAccessorCompanionStaticCollision.value)

        val extension = PropertyAccessorExtensionCollision(0)
        extension.value = 14
        assertEquals(14, extension.value)
        assertEquals(60, extension.get_value())
        extension.set_value(15)
        assertEquals(115, extension.value)

        PropertyAccessorCompanionExtensionCollision.value = 16
        assertEquals(16, PropertyAccessorCompanionExtensionCollision.value)
        assertEquals(70, PropertyAccessorCompanionExtensionCollision.get_value())
        PropertyAccessorCompanionExtensionCollision.set_value(17)
        assertEquals(117, PropertyAccessorCompanionExtensionCollision.value)

        val topProperty = ::propertyAccessorTopValue
        val topFunction = ::get_propertyAccessorTopValue
        assertEquals(107, topProperty.get())
        assertEquals(20, topFunction())
        val memberProperty = instance::value
        val memberFunction = instance::get_value
        assertEquals(109, memberProperty.get())
        assertEquals(30, memberFunction())

        val overloaded = OverloadedPropertyAccessorImpl()
        assertEquals(3, overloaded.stringItem("abc"))
        assertEquals(107, overloaded.intItem(7))

        val defaultCollision = DefaultMethodPhysicalCollision()
        assertEquals(81, (defaultCollision as RenamedDefaultMethodSlot).compareTo(defaultCollision))
        assertEquals(82, defaultCollision.CompareTo(defaultCollision))
        val derivedDefaultCollision = DerivedDefaultMethodPhysicalCollision()
        assertEquals(85, (derivedDefaultCollision as RenamedDefaultMethodSlot).compareTo(derivedDefaultCollision))

        val genericDefaultCollision = GenericDefaultMethodPhysicalCollision<String>()
        assertEquals(83, (genericDefaultCollision as GenericRenamedDefaultMethodSlot<List<String>>)
            .compareTo(genericDefaultCollision))
        assertEquals(84, genericDefaultCollision.CompareTo(genericDefaultCollision))

        val explicitDefaultCollision = ExplicitNamedDefaultMethodCollision()
        assertEquals(86, (explicitDefaultCollision as ExplicitNamedDefaultMethodSlot).sourceNamedDefaultMethod())
        assertEquals(87, explicitDefaultCollision.explicitNamedDefaultMethod())
        assertEquals(6, (explicitDefaultCollision as ExplicitNamedDefaultMethodSlot).sourceNamedDefaultMethod { length + it })
        assertEquals(7, explicitDefaultCollision.explicitNamedDefaultMethod { s, n -> s.length + n })
        val explicitGenericDefault: ExplicitNamedGenericDefaultSlot<*> = ExplicitNamedGenericDefault()
        assertEquals(88, explicitGenericDefault.sourceNamedGenericDefault())

        val nullableInt: NullableGenericInheritedDefault<Int> = NullableGenericInheritedDefaultInt()
        nullableInt.value = 1
        assertEquals(null, nullableInt.value)
        assertEquals(42, nullableInt.echo(42))
        val nullableString: NullableGenericInheritedDefault<String> = NullableGenericInheritedDefaultString()
        nullableString.value = "ignored"
        assertEquals(null, nullableString.value)
        assertEquals("ok", nullableString.echo("ok"))
        val sibling = SiblingDefaultInstance()
        val mutable: SiblingWrite<Int> = sibling
        val tagged: SiblingTagged<Int> = sibling
        mutable.value = 8
        assertEquals(8, tagged.value)
        tagged.value = 9
        assertEquals(9, (sibling as SiblingRead<Int>).value)
        assertEquals(9, sibling.stored)
        assertEquals(9, tagged.read())
    }
}
