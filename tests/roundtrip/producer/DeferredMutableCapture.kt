package roundtrip.deferredcapture

fun installedCallback(effect: () -> Unit): () -> Unit {
    var callback: () -> Unit = {}
    val install = { callback = effect }
    install()
    return { callback() }
}

inline fun <T> deferredReader(crossinline read: () -> T): () -> T = { read() }

inline fun <T> readerFromUpdatedLocal(initial: T, next: T, transform: (T) -> T): () -> T {
    var current = initial
    val read = deferredReader { current }
    current = transform(next)
    return read
}
