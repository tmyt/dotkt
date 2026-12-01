package invalidpointercast

import kotlin.clr.ClrPointer

fun asNumber(value: ClrPointer<Int>): Int? = value as? Int
