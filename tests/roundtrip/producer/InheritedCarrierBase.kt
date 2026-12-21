package inheritedcarrier

interface RunnableContract { fun run(): Int }
interface NameContract<T> { fun name(): T }
interface LabelReader<T> { val label: String }
interface LabelSource<T> : LabelReader<T> { override var label: String }
abstract class LabelBase<T> : LabelSource<T> {
    fun readLocally(): String = label
}
class IntLabel : LabelBase<Int>() { override var label = "initial" }
interface OtherLabel<T> { val label: String }
abstract class IntermediateLabel<T> : LabelReader<T>
abstract class SharedLabel<T> : IntermediateLabel<T>(), OtherLabel<T>
class SharedIntLabel : SharedLabel<Int>() { override val label = "shared" }

abstract class Root : RunnableContract {
    @get:kotlin.clr.ClrName("\$star\$read")
    var tag: Int = 42
    override fun run(): Int = 43
}
abstract class Middle : Root(), NameContract<String> {
    override fun name(): String = "referenced"
}
class TaggedLeaf<T>(val item: T) : Middle()

open class GenericBase<T>(private val item: T) : NameContract<T> {
    override fun name(): T = item
}
open class GenericMiddle : GenericBase<String>("indirect")
fun genericBaseName(value: GenericBase<*>): Any? = value.name()
interface UnitContract<T> { fun stamp(): Int }
abstract class UnitMiddle : UnitContract<Unit> {
    override fun stamp(): Int = 45
}

interface BaseAction<T> {
    fun perform(reason: IllegalArgumentException? = null): Int

    @Deprecated("old", level = DeprecationLevel.HIDDEN)
    fun perform(reason: Throwable? = null): Boolean
}

interface OtherAction<T> {
    @Deprecated("old", level = DeprecationLevel.HIDDEN)
    fun perform(reason: Throwable?): Boolean
}

interface ChildAction<T> : BaseAction<T>, OtherAction<T>

fun localAction(action: ChildAction<Int>): Int = action.perform()

class IntAction : ChildAction<Int> {
    override fun perform(reason: IllegalArgumentException?): Int = if (reason == null) 42 else 0
    @Deprecated("old", level = DeprecationLevel.HIDDEN)
    override fun perform(reason: Throwable?): Boolean = false
}
