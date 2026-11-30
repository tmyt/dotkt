/*
 * Copyright 2026 DotKt contributors.
 * Use of this source code is governed by the Apache 2.0 license that can be found in the license/LICENSE.txt file.
 */

package kotlin.text

// The pinned full-casing algorithms check the surrogate pair before this
// narrow UTF-16 leaf. No culture or host Unicode classification participates.
internal fun Char.Companion.toCodePoint(high: Char, low: Char): Int =
    0x10000 + ((high.code - MIN_HIGH_SURROGATE.code) shl 10) + (low.code - MIN_LOW_SURROGATE.code)
