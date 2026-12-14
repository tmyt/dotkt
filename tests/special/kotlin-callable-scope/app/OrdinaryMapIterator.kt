fun checkOrdinaryMapIterators() {
    val input: MutableMap<String, Int> = HashMap()
    input.put("original", 23)
    val entry = input.iterator().next()
    check(entry.key == "original")
    entry.setValue(24)
    val readOnly: Map<String, Int> = input
    check(readOnly.iterator().next().value == 24)
    for (item in input) item.setValue(item.value + 1)
    check(input["original"] == 25)
}
