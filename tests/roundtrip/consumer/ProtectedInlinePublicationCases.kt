package roundtriptests.protectedfamily

import roundtrip.protectedinline.PublishedInlineOperations

private class ImportedInlineOperations : PublishedInlineOperations<String>("caller", 19) {
    fun verify() {
        val other = PublishedInlineOperations(43, 17)
        check(readSelected(other) { it.value + 2 } == 45)

        var calls = 0
        updateSelected(other) {
            check(other.observed() == 17)
            calls++
            47
        }
        check(calls == 1 && other.observed() == 47 && observed() == 19)

        check(readDefault(other) { it + 1 } == 48)
    }
}

internal fun checkProtectedInlinePublication() = ImportedInlineOperations().verify()
