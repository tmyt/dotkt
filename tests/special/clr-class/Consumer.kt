import clrclassfixture.Box
import clrclassfixture.MutableBox
import clrclassfixture.NativeItems
import kotlin.clr.ClrClass

@ClrClass
class Envelope<T>(val payload: Box<T>)

private fun isBox(value: Any): Boolean = value is Box<*>

fun main() {
    val box = Envelope(Box(42)).payload
    check(box.value == 42 && isBox(box) && !isBox("not a box"))
    val text = MutableBox("before")
    text.value = "after"
    check(text.value == "after")
    val items = System.Collections.Generic.List<Int>()
    items.Add(7)
    val dto = NativeItems(items, null)
    val native: System.Collections.Generic.IList<Int> = dto.items
    check(native.Count == 1 && dto.note == null)
    println("ORDINARY_CLR_CLASS_OK")
}
