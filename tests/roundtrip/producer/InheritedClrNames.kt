package inheritedclrnames

interface StringSlot { fun read(): String }
interface ValueSlot<T> { fun read(): T }
interface PropertySlot { val tag: String }
open class PropertyBody { val tag: String get() = "property" }
class ProducedProperty : PropertyBody(), PropertySlot
interface MutableSlot<T> { var value: T }
class ExtensionCell<R>(var n: Int)
interface ExtensionSlot<T> { var <R> ExtensionCell<R>.value: T }
interface RedeclaredExtensionSlot<T> : ExtensionSlot<T> { override var <R> ExtensionCell<R>.value: T }
interface TaggedExtensionSlot<T> : RedeclaredExtensionSlot<T> {
    fun <R> exchange(cell: ExtensionCell<R>, next: T): T {
        val old = cell.value
        cell.value = next
        return old
    }
}
interface IntExtensionDefault : RedeclaredExtensionSlot<Int> {
    override var <R> ExtensionCell<R>.value: Int
        get() = n
        set(value) { n = value }
}
open class MutableBody<T>(initial: T) { var value: T = initial }
open class StringBody {
    @kotlin.clr.ClrName("ReadText")
    fun read(): String = "producer"
}
class ProducedString : StringBody(), StringSlot, ValueSlot<String>
open class OwnerBody<T>(private val value: T) {
    @kotlin.clr.ClrName("ReadValue")
    fun read(): T = value
}
interface MethodSlot { fun <T> identity(value: T): T }
interface BoundSlot<T> { fun <R : T> identity(value: R): R }
interface BoundValue
class BoundPayload : BoundValue
open class BoundBody<T> {
    @kotlin.clr.ClrName("BoundIdentity")
    fun <R : T> identity(value: R): R = value
}
class ProducedBound : BoundBody<BoundValue>(), BoundSlot<BoundValue>
open class MethodBody {
    @kotlin.clr.ClrName("Identity")
    fun <T> identity(value: T): T = value
}
open class UnitBody {
    @kotlin.clr.ClrName("ReadUnit")
    fun read() {}
}

interface NamedSlotFirst {
    @kotlin.clr.ClrName("ReadFirstSlot")
    fun label(): String
}
interface NamedSlotSecond {
    @kotlin.clr.ClrName("ReadSecondSlot")
    fun label(): String
}
interface NamedSlotDefault {
    @Suppress("INAPPLICABLE_JVM_NAME")
    @kotlin.jvm.JvmName("ReadDefaultSlot")
    fun defaultLabel(): String = "default"
}
abstract class NamedSlotBase {
    @kotlin.clr.ClrName("UseTextSlot")
    open fun use(value: CharSequence): String = "text"

    @kotlin.clr.ClrName("UseWriterSlot")
    open fun use(value: Appendable): String = "writer"

    @kotlin.clr.ClrName("ReadClassSlot")
    abstract fun label(): String

    @get:kotlin.clr.ClrName("ReadNamedValue")
    @set:kotlin.clr.ClrName("WriteNamedValue")
    abstract var namedValue: Int
}
class ProducedNamedSlots : NamedSlotBase(), NamedSlotFirst, NamedSlotSecond, NamedSlotDefault {
    override fun use(value: CharSequence): String = "producer-" + super.use(value)
    override fun use(value: Appendable): String = "producer-" + super.use(value)
    override fun label(): String = "producer"
    override var namedValue: Int = 3
}
class ProducedInterfaceSlots : NamedSlotFirst, NamedSlotSecond {
    override fun label(): String = "both"
}

interface NamedSlotRedeclaration : NamedSlotFirst {
    override fun label(): String
}

class DelegatedNamedSlot(delegate: NamedSlotFirst) : NamedSlotFirst by delegate

interface NamedDefaultOverride : NamedSlotDefault {
    override fun defaultLabel(): String = "overridden default"
}

abstract class NamedSuspendBase {
    @kotlin.clr.ClrName("FetchSlot")
    open suspend fun fetch(): Int = 1
    @kotlin.clr.ClrName("ReadSuspendSlot")
    abstract suspend fun read(): Int
}

suspend fun throughNamedSuspendBase(value: NamedSuspendBase): Int = value.fetch() * 10 + value.read()

private var readOnlyTag = 0
private var mutableTag = 0

@get:kotlin.clr.ClrName("ReadOnlyMapTag")
private var Map<Int, Int>.mapTag: Int
    get() = readOnlyTag
    set(value) { readOnlyTag = value }

@set:kotlin.clr.ClrName("WriteMutableMapTag")
private var MutableMap<Int, Int>.mapTag: Int
    get() = mutableTag
    set(value) { mutableTag = value }
