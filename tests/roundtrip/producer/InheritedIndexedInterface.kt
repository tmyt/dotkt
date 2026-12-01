package roundtrip.indexedinterfaces

interface IndexedSource<T> : MutableList<T> { override fun get(index: Int): T }
interface IndexedLeft<T> : IndexedSource<T>
interface IndexedRight : IndexedSource<String>
interface IndexedKeys : IndexedLeft<String>, IndexedRight

fun declaredIndex(value: IndexedSource<String>): String = value[0]
fun inheritedIndex(value: IndexedKeys): String = value[0]
fun appliedIndex(value: IndexedLeft<String>): String = value[0]

interface WideReader { fun read(): Any }
private interface NarrowReader : WideReader { override fun read(): String }
@Suppress("EXPOSED_SUPER_INTERFACE")
interface ExportedReader : NarrowReader

class PublicReader : ExportedReader { override fun read(): String = "narrow" }
