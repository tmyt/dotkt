import System.Span

// An ordinary function cannot pass a stack-only argument through the object vector.
fun wide(f: (Span<Int>, Int, Int, Int, Int, Int, Int, Int, Int, Int, Int, Int, Int, Int, Int, Int, Int, Int, Int, Int, Int, Int, Int) -> Int): Int =
    f(Span<Int>(arrayOf(0)), 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22)
