package roundtrip.nullablemap

fun makeNullableMap(): HashMap<String?, String?> = hashMapOf(null to "null", "key" to null)
fun makeOrderedNullableMap(): LinkedHashMap<String?, String?> = linkedMapOf(null to "null", "key" to null)
fun copyNativeMap(source: Map<String?, String?>) = source.toClrDictionary()

abstract class Insert<K, V, B> {
    abstract fun B.insert(key: K, value: V)
}

class MapInsert<K, V> : Insert<K, V, LinkedHashMap<K, V>>() {
    override fun LinkedHashMap<K, V>.insert(key: K, value: V) { this[key] = value }
}
