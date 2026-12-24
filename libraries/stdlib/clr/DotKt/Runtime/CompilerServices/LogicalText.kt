package DotKt.Runtime.CompilerServices

// Native operations are reached only after the nominal operation slot has
// been ruled out. No receiver is converted to a string for storage.
@PublishedApi
internal fun nativeLength(value: Any): Int =
    if (value is String) value.length else (value as StringBuilder).length

@PublishedApi
internal fun nativeChar(value: Any, index: Int): Char =
    if (value is String) value[index] else (value as StringBuilder)[index]

@PublishedApi
internal fun nativeSlice(value: Any, start: Int, end: Int): Any =
    if (value is String) value.substring(start, end) else (value as StringBuilder).substring(start, end)

@PublishedApi
internal fun nativeAppendChar(value: Any, c: Char): Any = (value as StringBuilder).append(c)

@PublishedApi
internal fun nativeAppendText(value: Any, text: CharSequence?): Any = (value as StringBuilder).append(text)

@PublishedApi
internal fun nativeAppendRange(value: Any, text: CharSequence?, start: Int, end: Int): Any =
    (value as StringBuilder).append(text, start, end)
