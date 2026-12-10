package fieldprojection

import kotlin.clr.ClrField

open class FieldBox<T>(seed: T) {
    @ClrField var value: T = seed
    private val String.value: Int get() = length
    fun extensionValue(text: String): Int = text.value
}
class FieldMiddle<A, B>(seed: B) : FieldBox<B>(seed)
class ReadonlyFieldBox<T>(seed: T) { @ClrField val value: T = seed }
class CovariantFieldBox<out T>(seed: T) { @ClrField val value: T = seed }
class RestrictedFieldBox<T>(seed: T) {
    @ClrField var value: T = seed
        internal set
}

fun readField(box: FieldBox<*>): Any? = box.value
fun stringFieldBox(): Any = FieldBox("native")
fun intFieldBox(): Any = FieldBox(42)
fun nullableFieldBox(): Any = FieldBox<Int?>(null)
fun writeRestrictedField(box: RestrictedFieldBox<in String>, value: String) { box.value = value }
private val initialFieldBox: FieldBox<*> = FieldBox(45)
val initializedProjectedField: Any? = initialFieldBox.value

object FieldSeed { fun value(): Int = 19 }

inline fun <T> updateField(box: FieldBox<T>, update: (T, Int) -> T): T {
    box.value = update(box.value, FieldSeed.value())
    return box.value
}

@ClrField val topLevelReadOnly: Int = initialValue()
@ClrField var topLevelWritable: Int = 40
@ClrField var topLevelRestricted: Int = 41
    private set

private fun initialValue(): Int = 42
fun writeTopLevelRestricted(value: Int) { topLevelRestricted = value }
