package roundtrip.valueclass

import kotlin.clr.ClrName

value class Token internal constructor(@get:ClrName("ReadTokenStorage") internal val raw: Int) {
    val computed: Int get() = raw + 1
    fun doubled(): Int = raw * 2
}

fun tokenOf(raw: Int): Token = Token(raw)
fun tokenValue(token: Token): Int = token.doubled()
