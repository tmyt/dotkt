package abi.baseline

import kotlin.clr.ClrField

// Add earlier rows with the same member spellings and distinct results.
class AReplayDecoy {
    @ClrField var publishedValue: Int = -1
    fun inheritedValue(input: Int): Int = -20 - input
}

fun replayValue(input: Boolean): Int = if (input) -3 else -4

open class ReplayBase {
    @ClrField var publishedValue: Int = 61
    fun inheritedValue(input: Boolean): Int = if (input) -5 else -6
    open fun inheritedValue(input: Int): Int = 70 + input
}

class ReplayStep : ReplayBase()

fun replayValue(input: Int): Int = 82 + input
