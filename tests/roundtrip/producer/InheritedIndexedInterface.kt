package roundtrip.indexedinterfaces

interface IndexedSource<T> : MutableList<T> { override fun get(index: Int): T }
interface IndexedLeft : IndexedSource<String>
interface IndexedRight : IndexedSource<String>
interface IndexedKeys : IndexedLeft, IndexedRight

fun declaredIndex(value: IndexedSource<String>): String = value[0]
fun inheritedIndex(value: IndexedKeys): String = value[0]
