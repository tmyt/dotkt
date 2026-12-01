package invalidpointercast

import kotlin.clr.ClrPointer

fun asClass(value: ClrPointer<Int>): Any = value::class
