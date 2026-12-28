package backendsession

@kotlin.clr.ClrName("FirstSelection")
internal fun <T> selected(value: T): String = "first:" + value

fun fromDefault(block: () -> Int = { 1 }): Int = block()
