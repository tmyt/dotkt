/*
 * Copyright 2026 DotKt contributors.
 * Use of this source code is governed by the Apache 2.0 license that can be found in the license/LICENSE.txt file.
 */

package kotlin.text

// Keep capitalization on the same pinned Unicode tables as string casing.
internal fun Char.isLowercaseForCaseMapping(): Boolean = isLowerCaseImpl(code)
