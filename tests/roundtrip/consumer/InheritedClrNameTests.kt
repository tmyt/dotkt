import NUnit.Framework.TestAttribute
import NUnit.Framework.Legacy.ClassicAssert.AreEqual as assertEquals
import NUnit.Framework.Legacy.ClassicAssert.AreSame as assertSame
import inheritedclrnames.*
import mpp.app.InheritedInterfaceSlots

private class ConsumedNamedString : StringBody(), StringSlot, ValueSlot<String>
private class ConsumedNamedOwner : OwnerBody<String>("constructed"), ValueSlot<String>
private class ConsumedNamedMethod : MethodBody(), MethodSlot
private class ConsumedNamedBound : BoundBody<BoundValue>(), BoundSlot<BoundValue>
private class ConsumedNamedUnit : UnitBody(), ValueSlot<Unit>
private class ConsumedProperty : PropertyBody(), PropertySlot
private class ConsumedMutable : MutableBody<String>("before"), MutableSlot<String>
private class ConsumedExtensionDefault : IntExtensionDefault, TaggedExtensionSlot<Int>
private class ConsumedNamedSlots : NamedSlotBase(), NamedSlotFirst, NamedSlotSecond, NamedSlotDefault {
    override fun use(value: CharSequence): String = "consumer-" + super.use(value)
    override fun use(value: Appendable): String = "consumer-" + super.use(value)
    override fun label(): String = "consumer"
    override var namedValue: Int = 5
}
private class ConsumedInterfaceSlots : NamedSlotFirst, NamedSlotSecond {
    override fun label(): String = "both imported"
}
private class ConsumedRedeclaredSlot : NamedSlotRedeclaration {
    override fun label(): String = "redeclared"
}
private open class DefaultCollisionBase {
    @kotlin.clr.ClrName("ReadDefaultSlot")
    open fun unrelated(): String = "unrelated"
}
private class ConsumedDefaultCollision : DefaultCollisionBase(), NamedSlotDefault
private class ConsumedNamedSuspendSlots : NamedSuspendBase() {
    override suspend fun fetch(): Int = 2
    override suspend fun read(): Int = 3
}

class InheritedClrNameRoundtripTests {
    @TestAttribute
    fun inheritedInterfaceMembersDispatchAcrossThreeAssemblies() {
        val throughMid: InheritedInterfaceSlots = object : InheritedInterfaceSlots {
            override val tag: String get() = "property"
            override fun read(): String = "method"
        }
        assertEquals("property", throughMid.tag)
        assertEquals("method", throughMid.read())
    }

    @TestAttribute
    fun importedInheritedFinalPropertiesKeepAccessorSlots() {
        val producer: PropertySlot = ProducedProperty()
        val consumer: PropertySlot = ConsumedProperty()
        assertEquals("property", producer.tag)
        assertEquals("property", consumer.tag)
        val body = ConsumedMutable()
        val mutable: MutableSlot<String> = body
        assertEquals("before", mutable.value)
        mutable.value = "after"
        assertEquals("after", body.value)
        val tagged: TaggedExtensionSlot<Int> = ConsumedExtensionDefault()
        val cell = ExtensionCell<String>(9)
        assertEquals(9, tagged.exchange(cell, 42))
        assertEquals(42, cell.n)
        with(tagged) {
            cell.value = 73
            assertEquals(73, cell.value)
        }
    }

    @TestAttribute
    fun producerAndConsumerMappingsKeepKotlinNames() {
        val producer: StringSlot = ProducedString()
        val consumer = ConsumedNamedString()
        val plain: StringSlot = consumer
        val generic: ValueSlot<String> = consumer
        assertEquals("producer", producer.read())
        assertEquals("producer", plain.read())
        assertEquals("producer", generic.read())
        assertEquals("producer", consumer.read())

        val child = ConsumedNamedSlots()
        val base: NamedSlotBase = child
        val builder = StringBuilder("slot")
        val text: CharSequence = builder
        val writer: Appendable = builder
        val textSlot: (CharSequence) -> String = child::use
        val writerSlot: (Appendable) -> String = base::use
        assertEquals("consumer-text", child.use(text))
        assertEquals("consumer-writer", base.use(writer))
        assertEquals("consumer-text", textSlot(text))
        assertEquals("consumer-writer", writerSlot(writer))
        assertEquals("consumer", base.label())
        assertEquals("consumer", (child as NamedSlotFirst).label())
        assertEquals("consumer", (child as NamedSlotSecond).label())
        assertEquals("default", (child as NamedSlotDefault).defaultLabel())
        base.namedValue = 17
        assertEquals(17, child.namedValue)
        val importedBoth = ConsumedInterfaceSlots()
        assertEquals("both imported", (importedBoth as NamedSlotFirst).label())
        assertEquals("both imported", (importedBoth as NamedSlotSecond).label())
        val produced: NamedSlotBase = ProducedNamedSlots()
        assertEquals("producer-text", produced.use(text))
        assertEquals("producer-writer", produced.use(writer))
    }

    @TestAttribute
    fun importedGenericFramesResolveRenamedDeclarations() {
        val owner: ValueSlot<String> = ConsumedNamedOwner()
        val method: MethodSlot = ConsumedNamedMethod()
        assertEquals("constructed", owner.read())
        assertEquals("method", method.identity("method"))
        assertEquals(42, method.identity(42))
        val bounded: BoundSlot<BoundValue> = ConsumedNamedBound()
        val produced: BoundSlot<BoundValue> = ProducedBound()
        val payload = BoundPayload()
        assertSame(payload, bounded.identity(payload))
        assertSame(payload, produced.identity(payload))
    }

    @TestAttribute
    fun importedEmptyUnitBodySuppliesRealUnit() {
        val source: ValueSlot<Unit> = ConsumedNamedUnit()
        assertSame(Unit, source.read())
    }

    @TestAttribute
    fun renamedInterfaceSlotsRetainTheirBodiesAndRelations() {
        val redeclared: NamedSlotRedeclaration = ConsumedRedeclaredSlot()
        val original: NamedSlotFirst = redeclared
        assertEquals("redeclared", redeclared.label())
        assertEquals("redeclared", original.label())
        assertEquals("redeclared", DelegatedNamedSlot(original).label())
        val overrideDefault: NamedSlotDefault = object : NamedDefaultOverride {}
        assertEquals("overridden default", overrideDefault.defaultLabel())
        val colliding = ConsumedDefaultCollision()
        assertEquals("default", (colliding as NamedSlotDefault).defaultLabel())
        assertEquals("unrelated", colliding.unrelated())
    }

    @TestAttribute
    fun importedNamedSuspendSlotsDispatchThroughTheProducer() {
        val derived = ConsumedNamedSuspendSlots()
        assertEquals(23, runCrossModuleSuspend { throughNamedSuspendBase(derived) })
        assertEquals(23, runCrossModuleSuspend { derived.fetch() * 10 + derived.read() })
    }
}
