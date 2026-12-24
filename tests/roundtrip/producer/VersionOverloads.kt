package roundtrip.versions

import kotlin.clr.ClrName

fun <T> previous(first: T, @IntroducedAt("1") second: T = first): T = second

enum class Mode {
    Only;
    fun plus(x: Int, @IntroducedAt("2") y: Int = 1) = x + y
}

class Versioned(val start: Int, @IntroducedAt("1.1") val increment: Int = start + 1) {
    companion {
        @ClrName("single")
        fun add(x: Int) = x
        @ClrName("sum")
        fun add(x: Int, @IntroducedAt("2") y: Int = 1) = x + y
    }

    fun total(a: Int, @IntroducedAt("1.1") b: Int = a + increment,
              @IntroducedAt("1.1") c: Int = b + 1, @IntroducedAt("2") d: Int = c + 1): Int =
        start + a + b + c + d
}
