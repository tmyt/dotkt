package roundtrip.versions

fun <T> previous(first: T, @IntroducedAt("1") second: T = first): T = second

class Versioned(val start: Int, @IntroducedAt("1.1") val increment: Int = start + 1) {
    fun total(a: Int, @IntroducedAt("1.1") b: Int = a + increment,
              @IntroducedAt("1.1") c: Int = b + 1, @IntroducedAt("2") d: Int = c + 1): Int =
        start + a + b + c + d
}
