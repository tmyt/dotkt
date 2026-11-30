package roundtrip.inlinearrayfactory

inline fun <E> packArray(make: () -> Array<E>): ArrayList<Array<E>> = arrayListOf(make())
inline fun <E> packArrayOpaque(make: () -> Array<E>): Any = arrayListOf(make())
inline fun <E> packNullableArray(make: () -> Array<E>?): ArrayList<Array<E>?> = arrayListOf(make())
fun exactIntRows(value: Array<Int>): ArrayList<Array<Int>> = arrayListOf(value)
