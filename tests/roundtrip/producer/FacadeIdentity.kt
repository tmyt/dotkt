package roundtrip.identity

class FacadeIdentityKt<T>(val value: T) {
    fun stored(): () -> T = { value }
}

class FacadeIdentityKt_DotKtFile

var facadeIdentitySeed: Int = 19
fun facadeIdentityDefault(value: Int = facadeIdentitySeed): Int = value + 1
inline fun facadeIdentityInline(block: (Int) -> Int): Int = block(facadeIdentitySeed)
