import kotlin.collections.iterator as selectedIterator

fun checkSelectedMapIterators() {
    val input: MutableMap<String, Int> = HashMap()
    input.put("original", 23)
    val selected = selectedIterator(input)
    check(selected.next().key == "selected")
}
