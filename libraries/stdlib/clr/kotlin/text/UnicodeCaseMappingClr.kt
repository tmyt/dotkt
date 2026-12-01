/*
 * Copyright 2026 DotKt contributors.
 * Use of this source code is governed by the Apache 2.0 license that can be found in the license/LICENSE.txt file.
 */

package kotlin.text

// The pinned full-casing algorithms check the surrogate pair before this
// narrow UTF-16 leaf. No culture or host Unicode classification participates.
internal fun Char.Companion.toCodePoint(high: Char, low: Char): Int =
    0x10000 + ((high.code - MIN_HIGH_SURROGATE.code) shl 10) + (low.code - MIN_LOW_SURROGATE.code)

// The selected upstream lowercase predicate is Ll + Other_Lowercase. Reuse
// the pinned category/property data already imported for full-casing context,
// without changing the public host-CLR classification or adding a second table.
internal fun Char.isLowercaseForCaseMapping(): Boolean =
    getCategoryValue() == CharCategory.LOWERCASE_LETTER.value || code.isOtherLowercase()
