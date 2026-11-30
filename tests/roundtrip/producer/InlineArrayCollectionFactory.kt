package roundtrip.inlinearrayfactory

inline fun <E> packArray(make: () -> Array<E>): ArrayList<Array<E>> = arrayListOf(make())
inline fun <E> packArrayOpaque(make: () -> Array<E>): Any = arrayListOf(make())
inline fun <E> packNullableArray(make: () -> Array<E>?): ArrayList<Array<E>?> = arrayListOf(make())
inline fun <T> packValue(make: () -> T): ArrayList<T> = arrayListOf(make())
inline fun <E> packForwardedArray(make: () -> Array<E>): ArrayList<Array<E>> = packValue(make)
fun exactIntRows(value: Array<Int>): ArrayList<Array<Int>> = arrayListOf(value)
