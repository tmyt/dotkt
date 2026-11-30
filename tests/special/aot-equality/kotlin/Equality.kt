fun opaqueEquals(left: Any?, right: Any?): Boolean = left == right
fun opaqueHash(value: Any?): Int = value.hashCode()
fun projectedSize(value: Any): Int = (value as List<*>).size
fun projectedFirst(value: Any): Any? = (value as List<*>)[0]
fun projectedMutableFirst(value: Any): Any? = (value as MutableList<*>)[0]
fun projectedMutableSize(value: Any): Int = (value as MutableList<*>).size
