package kotlin.collections

fun iterator(input: MutableMap<String, Int>): MutableIterator<MutableMap.MutableEntry<String, Int>> {
    val result = HashMap<String, Int>()
    result.put("selected", input.size)
    return result.entries.iterator()
}
