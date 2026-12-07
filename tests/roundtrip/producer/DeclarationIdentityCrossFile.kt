package roundtrip.identity

fun crossFileFacadeIdentity(): Int = FacadeIdentityKt(facadeIdentityDefault()).stored()()

public fun MutableMap<Int, Int>.roundtripCrossFileIdentity(): Int = 326
