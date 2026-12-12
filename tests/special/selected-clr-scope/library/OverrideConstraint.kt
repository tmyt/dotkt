package scope.overrideowner

open class SelectedBound
interface Reader<T : SelectedBound> {
    fun <A : T> read(item: A): A
}
typealias SelectedReader<T> = Reader<T>
