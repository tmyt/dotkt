@get:kotlin.clr.ClrName("get_reservedAccessorName")
private val reservedAccessorName: Int get() = 1

@kotlin.clr.ClrName("get_reservedAccessorName")
private fun collidesWithPropertyAccessor(): Int = 2

fun main() = println(reservedAccessorName + collidesWithPropertyAccessor())
