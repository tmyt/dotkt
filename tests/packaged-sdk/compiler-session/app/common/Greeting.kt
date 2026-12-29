package service.fixture

expect fun greeting(): String

inline fun sessionInline(n: Int, transform: (Int) -> Int): Int = transform(n + 2)
