package abi.baseline

import kotlin.clr.ClrField

open class ReplayBase {
    @ClrField var publishedValue: Int = 17
    open fun inheritedValue(input: Int): Int = 20 + input
}

class ReplayStep : ReplayBase()

fun replayValue(input: Int): Int = 30 + input
