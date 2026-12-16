package roundtrip.valueclass

import kotlin.clr.ClrField
import kotlin.clr.ClrName

value class Token internal constructor(@get:ClrName("ReadTokenStorage") internal val raw: Int) {
    val computed: Int get() = raw + 1
    fun doubled(): Int = raw * 2
}

fun tokenOf(raw: Int): Token = Token(raw)
fun tokenValue(token: Token): Int = token.doubled()

open class TokenBase(val text: String)
interface TokenFacet
class ConcreteToken(text: String) : TokenBase(text), TokenFacet

value class ConstrainedToken<T>(val value: T) where T : TokenBase, T : TokenFacet

fun projectedToken(): ConstrainedToken<*> = ConstrainedToken(ConcreteToken("selected"))

value class FieldToken(@ClrField val raw: Int)
