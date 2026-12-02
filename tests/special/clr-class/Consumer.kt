import clrclassfixture.Box
import clrclassfixture.MutableBox
import clrclassfixture.NativeItems

fun main() {
    check(Box(42).value == 42)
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
