package roundtrip.indexedinterfaces

interface IndexedSource<T> : MutableList<T> { override fun get(index: Int): T }
interface IndexedLeft<T> : IndexedSource<T>
interface IndexedRight : IndexedSource<String>
interface IndexedKeys : IndexedLeft<String>, IndexedRight

fun declaredIndex(value: IndexedSource<String>): String = value[0]
fun inheritedIndex(value: IndexedKeys): String = value[0]
fun appliedIndex(value: IndexedLeft<String>): String = value[0]

interface WideReader {
    fun read(): Any
    fun <T> visible(value: T): T
}
private interface NarrowReader : WideReader {
    override fun read(): String
    fun <T> hidden(value: T): T
}
@Suppress("EXPOSED_SUPER_INTERFACE")
interface ExportedReader : NarrowReader

class PublicReader : ExportedReader {
    override fun read(): String = "narrow"
    override fun <T> visible(value: T): T = value
    override fun <T> hidden(value: T): T = value
}
