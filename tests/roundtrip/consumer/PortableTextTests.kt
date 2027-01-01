package roundtriptests.portabletext

import NUnit.Framework.TestAttribute
import roundtrip.portabletext.*

class PortableTextTests {
    @TestAttribute fun emptyStringConstructionWorksDirectlyAndThroughPublishedInline() {
        check(String() == "")
        check(emptyDefault() == "")
        val constructor: () -> String = ::String
        check(constructor() == "")
        check(withEmptyText { "[$it]" } == "[]")
    }

    @TestAttribute fun importedBodiesAndSavedReferencesPreserveTextOperations() {
        check(replaceText("ab", "", "_", false) == "_a_b_")
        check(replaceText("oneONE", "one", "x", true) == "xx")
        check(savedReplacement()("ababa", "ba", "!", false) == "a!!")
        check(replaceFirstChar("\u212AKk", 'k', '!') == "!Kk")
        check(repeatedText("xy", 3) == "xyxyxy")
        check(capitalizedText("éclair") == "Éclair")
        check(controlCharacter(0x1f.toChar()) && controlCharacter(0x9f.toChar()))
        check(!controlCharacter(0x20.toChar()) && !controlCharacter(0xd800.toChar()))
        check(uppercaseText("straße\uFB03") == "STRASSEFFI")
        check(lowercaseText("IİΣ") == "ii\u0307ς")
        check(titlecaseCharacter('\u01C6') == "\u01C5" && titlecaseCharacter('ß') == "Ss")
        check(savedUppercase()("straße") == "STRASSE")
        check(inlineLowercase("AΣ\u0301") == "aς\u0301")
        val upper = System.Char.ConvertFromUtf32(0x10400)
        val lower = System.Char.ConvertFromUtf32(0x10428)
        check(lowercaseText(upper + "Σ") == lower + "ς" && uppercaseText(lower) == upper)
        val isolated = charArrayOf(0xd800.toChar(), 'ß', 0xdc00.toChar()).concatToString()
        check(uppercaseText(isolated) == charArrayOf(0xd800.toChar(), 'S', 'S', 0xdc00.toChar()).concatToString())
    }

    @TestAttribute fun importedInlineReplacementEvaluatesCallbackOnce() {
        var calls = 0
        val suffix = "!"
        check(observeReplacement("aaaa", "aa", "x") { calls++; it + suffix } == "xx!")
        check(calls == 1)
        check(observeReplacement("ab", "", "_") { calls++; it } == "_a_b_")
        check(calls == 2)
        check(observeReplacement("abc", "not found", "_") { calls++; it } == "abc")
        check(calls == 3)
    }
}
