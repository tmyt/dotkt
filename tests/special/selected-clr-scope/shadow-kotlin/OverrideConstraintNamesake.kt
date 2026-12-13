package scope.overrideowner

internal interface PlainReader<T>

internal open class ShadowBound
internal interface Reader<T : ShadowBound> {
    fun <A : T> read(item: A): A
}
