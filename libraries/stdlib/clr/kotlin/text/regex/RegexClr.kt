/*
 * Copyright 2010-2021 JetBrains s.r.o. and Kotlin Programming Language contributors.
 * Use of this source code is governed by the Apache 2.0 license that can be found in the license/LICENSE.txt file.
 */

@file:Suppress("ACTUAL_WITHOUT_EXPECT", "NO_ACTUAL_FOR_EXPECT", "UNCHECKED_CAST", "NOTHING_TO_INLINE", "NO_ACTUAL_CLASS_MEMBER_FOR_EXPECTED_CLASS")

package kotlin.text

import System.Text.RegularExpressions.Match
import System.Text.RegularExpressions.MatchEvaluator

/**
 * Provides enumeration values to use to set regular expression options.
 */
public actual enum class RegexOption {
    /** Enables case-insensitive matching. Case comparison is Unicode-aware. */
    IGNORE_CASE,

    /** Enables multiline mode.
     *
     * In multiline mode the expressions `^` and `$` match just after or just before,
     * respectively, a line terminator or the end of the input sequence. */
    MULTILINE,

    /** Enables literal parsing of the pattern.
     *
     * Metacharacters or escape sequences in the input sequence will be given no special meaning.
     */
    LITERAL,

    /** Enables Unix lines mode. In this mode, only the `'\n'` is recognized as a line terminator. */
    UNIX_LINES,

    /** Permits whitespace and comments in pattern. */
    COMMENTS,

    /** Enables the mode, when the expression `.` matches any character, including a line terminator. */
    DOT_MATCHES_ALL,

    /** Enables equivalence by canonical decomposition. */
    CANON_EQ
}


/**
 * Represents the results from a single capturing group within a [MatchResult] of [Regex].
 *
 * @param value The value of captured group.
 * @param range The range of indices in the input string where group was captured.
 */
public actual data class MatchGroup(public actual val value: String, public val range: IntRange)

/**
 * Represents a compiled regular expression.
 * Provides functions to match strings in text with a pattern, replace the found occurrences and split text around matches.
 */
@Suppress("NO_ACTUAL_CLASS_MEMBER_FOR_EXPECTED_CLASS") // Counterpart for @Suppress("ACTUAL_FUNCTION_WITH_DEFAULT_ARGUMENTS")
@kotlin.clr.ClrTypeAlias("System.Text.RegularExpressions.Regex", "System.Text.RegularExpressions")
public actual class Regex {

    /** Creates a regular expression from the specified [pattern] string and the default options.  */
    public actual constructor(pattern: String)

    /** Creates a regular expression from the specified [pattern] string and the specified single [option].  */
    public actual constructor(pattern: String, option: RegexOption) : this(
        pattern,
        when (option) {
            RegexOption.IGNORE_CASE -> ClrRegexOptions.IGNORE_CASE
            RegexOption.MULTILINE -> ClrRegexOptions.MULTILINE
            RegexOption.COMMENTS -> ClrRegexOptions.COMMENTS
            RegexOption.DOT_MATCHES_ALL -> ClrRegexOptions.DOT_MATCHES_ALL
            RegexOption.LITERAL, RegexOption.UNIX_LINES, RegexOption.CANON_EQ -> ClrRegexOptions.NONE
        }
    )

    /** Creates a regular expression from the specified [pattern] string and the specified set of [options].  */
    public actual constructor(pattern: String, options: Set<RegexOption>) : this(
        pattern,
        when (
            (if (RegexOption.IGNORE_CASE in options) 1 else 0) or
                (if (RegexOption.MULTILINE in options) 2 else 0) or
                (if (RegexOption.DOT_MATCHES_ALL in options) 16 else 0) or
                (if (RegexOption.COMMENTS in options) 32 else 0)
        ) {
            0 -> ClrRegexOptions.NONE
            1 -> ClrRegexOptions.IGNORE_CASE
            2 -> ClrRegexOptions.MULTILINE
            3 -> ClrRegexOptions.IGNORE_CASE_MULTILINE
            16 -> ClrRegexOptions.DOT_MATCHES_ALL
            17 -> ClrRegexOptions.IGNORE_CASE_DOT_MATCHES_ALL
            18 -> ClrRegexOptions.MULTILINE_DOT_MATCHES_ALL
            19 -> ClrRegexOptions.IGNORE_CASE_MULTILINE_DOT_MATCHES_ALL
            32 -> ClrRegexOptions.COMMENTS
            33 -> ClrRegexOptions.IGNORE_CASE_COMMENTS
            34 -> ClrRegexOptions.MULTILINE_COMMENTS
            35 -> ClrRegexOptions.IGNORE_CASE_MULTILINE_COMMENTS
            48 -> ClrRegexOptions.COMMENTS_DOT_MATCHES_ALL
            49 -> ClrRegexOptions.IGNORE_CASE_COMMENTS_DOT_MATCHES_ALL
            50 -> ClrRegexOptions.MULTILINE_COMMENTS_DOT_MATCHES_ALL
            else -> ClrRegexOptions.IGNORE_CASE_MULTILINE_COMMENTS_DOT_MATCHES_ALL
        }
    )

    // Terminal physical constructor for the two Kotlin option adapters above. Alias-constructor delegation carries
    // their authored expressions to consumers; bir2cir resolves this exact signature to the BCL RegexOptions overload.
    private constructor(pattern: String, options: ClrRegexOptions)

    /** The pattern string of this regular expression. */
    // System...Regex has no `Pattern` property; Regex.ToString() (a METHOD) returns the pattern string.
    // Rule-3 body: route through the toString() method binding — an @ClrIntrinsic("ToString") ON the property
    // mis-routes as a clrPropGet looking up a *property* named `ToString` (no such member) -> ilemit emit-crash.
    public actual val pattern: String
        get() = toString()

    /** The set of options that were used to create this regular expression.  */
    // Decode the compiled System...RegexOptions [Flags] bitmask into the Kotlin RegexOption set. The [Flags] enum reduces to
    // its Int32 underlying value, so [nativeOptionsBits] reads it as a plain Int (same technique as CharClr.nativeUnicodeCategory).
    // Only the four RegexOption values with a direct System...RegexOptions bit can appear here; LITERAL/UNIX_LINES/CANON_EQ have
    // no .NET RegexOptions bit (deliberate CLR choice — they are unrepresentable in a compiled .NET Regex, so never round-trip).
    public actual val options: Set<RegexOption>
        get() {
            val bits = nativeOptionsBits
            val result = LinkedHashSet<RegexOption>()
            if (bits and 1 != 0) result.add(RegexOption.IGNORE_CASE)       // RegexOptions.IgnoreCase
            if (bits and 2 != 0) result.add(RegexOption.MULTILINE)         // RegexOptions.Multiline
            if (bits and 16 != 0) result.add(RegexOption.DOT_MATCHES_ALL)  // RegexOptions.Singleline
            if (bits and 32 != 0) result.add(RegexOption.COMMENTS)         // RegexOptions.IgnorePatternWhitespace
            return result
        }

    // The compiled RegexOptions read as its raw Int32 bitmask (System...Regex.Options; the [Flags] enum IS its Int32 value).
    // A second binding to get_Options alongside [nativeOptions]: matchEntire forwards the opaque handle for overload resolution,
    // while [options] decodes the bits — same BCL getter, two Kotlin views.
    @kotlin.clr.ClrIntrinsic("Options")
    private val nativeOptionsBits: Int get() = TODO("clr binding should be implemented")

    /** Indicates whether the regular expression matches the entire [input]. */
    // Annotation-bug fix: dropped @ClrIntrinsic("IsMatch") — IsMatch is a *partial* match, but Kotlin `matches` is a full
    // (anchored) match. Realized as a full (anchored) match via [matchEntire] over the System...Match adapter.
    public actual infix fun matches(input: CharSequence): Boolean = matchEntire(input) != null

    /** Indicates whether the regular expression can find at least one match in the specified [input]. */
    @kotlin.clr.ClrIntrinsic("IsMatch")
    public actual fun containsMatchIn(input: CharSequence): Boolean = TODO("clr binding should be implemented")

    // First match at or after [startIndex], wrapped by the [ClrMatchResult] adapter over System...Match.
    @Suppress("ACTUAL_FUNCTION_WITH_DEFAULT_ARGUMENTS")
    public actual fun find(input: CharSequence, startIndex: Int = 0): MatchResult? {
        val text = input.toString()
        if (startIndex < 0 || startIndex > text.length)
            throw IndexOutOfBoundsException("Start index out of bounds: $startIndex, input length: ${text.length}")
        return findFrom(text, startIndex)
    }

    private fun findFrom(text: String, startIndex: Int): MatchResult? {
        if (!nativeRightToLeft) {
            val match = nativeMatch(text, startIndex)
            return if (match.success) ClrMatchResult(match, lazy { nativeGroupNumbers() }) else null
        }
        // The engine owns overlaps, zero-width advancement and capture selection.
        // Prepending its actual matches exposes Kotlin source order without recompiling or slicing the input.
        var match = nativeMatch(text, text.length)
        val groups = lazy { nativeGroupNumbers() }
        var first: MatchResult? = null
        while (match.success && match.index >= startIndex) {
            first = InputOrderMatchResult(match, groups, first)
            if (match.index == startIndex && match.length == 0) break
            match = match.nextMatch()
        }
        return first
    }

    @Suppress("ACTUAL_FUNCTION_WITH_DEFAULT_ARGUMENTS")
    public actual fun findAll(input: CharSequence, startIndex: Int = 0): Sequence<MatchResult> {
        if (startIndex < 0 || startIndex > input.length) {
            throw IndexOutOfBoundsException("Start index out of bounds: $startIndex, input length: ${input.length}")
        }
        return generateSequence({ find(input, startIndex) }, MatchResult::next)
    }

    // #162: a TRUE anchored full match — NOT a leftmost search filtered by span. A leftmost `Regex.Match` accepts the
    // FIRST match found, which for an alternation like `a|ab` over "ab" is the shorter `a`; the old span filter then
    // returned null even though the full-input match `ab` exists (and lazy quantifiers hit the same class). Anchor the
    // engine instead: wrap the pattern as `\A(?:<pattern>)\z` (the non-capturing group scopes a top-level alternation and
    // preserves the user's capture-group NUMBERS — `(?:...)` captures nothing) and match with the SAME compiled options,
    // so the regex engine backtracks to a full-input match when one exists. On success the match spans the whole input by
    // construction, so no index/length span re-check is needed.
    public actual fun matchEntire(input: CharSequence): MatchResult? {
        // The native engine consumes a String snapshot.
        val text = input.toString()
        val anchored = "\\A(?:" + pattern + ")\\z"
        val options = nativeOptions
        val match = nativeAnchoredMatch(text, anchored, options)
        // The static Match overload caches compiled patterns. A foreign Regex can override ToString(),
        // so read capture numbers from the pattern actually matched, only if a collection needs them.
        return if (match.success) ClrMatchResult(match, lazy { Regex(anchored, options).nativeGroupNumbers() }) else null
    }

    // The compiled BCL RegexOptions of this instance (System...Regex.Options), read as the opaque [ClrRegexOptions]
    // handle so it feeds the static anchored-match overload below WITHOUT a RegexOptions->Int decode — this handle is
    // only forwarded, never inspected (the public [options] property reads the SAME get_Options as an Int via
    // [nativeOptionsBits] to decode the bitmask). Reproducing the ORIGINAL options on the anchored re-match preserves
    // IGNORE_CASE / MULTILINE / etc. that governed this regex.
    @kotlin.clr.ClrIntrinsic("Options")
    private val nativeOptions: ClrRegexOptions get() = TODO("clr binding should be implemented")

    // Keep the full input for lookbehind and anchors; only accept a match starting at the requested index.
    @SinceKotlin("1.7")
    @WasExperimental(ExperimentalStdlibApi::class)
    public actual fun matchAt(input: CharSequence, index: Int): MatchResult? {
        val text = input.toString()
        if (index < 0 || index > text.length) {
            throw IndexOutOfBoundsException("index out of bounds: $index, input length: ${text.length}")
        }
        val match = nativeMatch(text, index)
        return if (match.success && match.index == index) ClrMatchResult(match, lazy { nativeGroupNumbers() }) else null
    }

    @SinceKotlin("1.7")
    @WasExperimental(ExperimentalStdlibApi::class)
    public actual fun matchesAt(input: CharSequence, index: Int): Boolean {
        val text = input.toString()
        if (index < 0 || index > text.length) {
            throw IndexOutOfBoundsException("index out of bounds: $index, input length: ${text.length}")
        }
        val match = nativeMatch(text, index)
        return match.success && match.index == index
    }

    public actual fun replace(input: CharSequence, replacement: String): String =
        replaceString(input.toString(), replacement, firstOnly = false)

    // Walk the matches over the System...Match adapter, splicing in transform()'s result for each match (mirrors Kotlin/JVM;
    // avoids bridging a Kotlin lambda to a System...MatchEvaluator delegate).
    public actual fun replace(input: CharSequence, transform: (MatchResult) -> CharSequence): String {
        var match: MatchResult? = find(input, 0) ?: return input.toString()

        var lastStart = 0
        val length = input.length
        val sb = StringBuilder(length)
        do {
            val foundMatch = match!!
            sb.append(input, lastStart, foundMatch.range.start)
            sb.append(transform(foundMatch))
            lastStart = foundMatch.range.endInclusive + 1
            match = foundMatch.next()
        } while (lastStart < length && match != null)

        if (lastStart < length) {
            sb.append(input, lastStart, length)
        }

        return sb.toString()
    }

    public actual fun replaceFirst(input: CharSequence, replacement: String): String =
        replaceString(input.toString(), replacement, firstOnly = true)

    private fun replaceString(text: String, replacement: String, firstOnly: Boolean): String {
        val count = if (firstOnly) 1 else -1
        // This text is literal in both grammars; the native literal path doesn't materialize captures.
        if ('$' !in replacement && '\\' !in replacement) return nativeReplace(text, replacement, count)
        var parsed: List<ReplacementPart>? = null
        val evaluator = MatchEvaluator { match ->
            // No match means no validation. Reuse the same program for every subsequent match.
            val parts = parsed ?: parseReplacement(replacement).also { parsed = it }
            when (parts.size) {
                0 -> ""
                1 -> parts[0].value(match)
                else -> buildString { for (part in parts) append(part.value(match)) }
            }
        }
        return nativeReplace(text, evaluator, count)
    }

    // Kotlin/Native-Wasm replacement grammar; CLR group numbers need not be contiguous.
    private fun parseReplacement(replacement: String): List<ReplacementPart> {
        val parts = ArrayList<ReplacementPart>()
        var index = 0
        var literalStart = 0
        while (index < replacement.length) {
            val c = replacement[index++]
            if (c != '\\' && c != '$') continue
            if (index - 1 > literalStart) parts.add(ReplacementPart(replacement.substring(literalStart, index - 1)))
            require(index < replacement.length) { "Incomplete replacement" }
            if (c == '\\') {
                literalStart = index++
                continue
            } else if (replacement[index] == '{') {
                val start = ++index
                while (index < replacement.length) {
                    val ch = replacement[index]
                    if (ch !in 'a'..'z' && ch !in 'A'..'Z' && ch !in '0'..'9') break
                    index++
                }
                require(index > start && replacement[start] !in '0'..'9' &&
                        index < replacement.length && replacement[index] == '}') { "Invalid named group reference" }
                val name = replacement.substring(start, index++)
                val number = nativeGroupNumberFromName(name)
                require(number >= 0) { "No group with name <$name>" }
                parts.add(ReplacementPart(null, number))
            } else {
                require(replacement[index] in '0'..'9') { "Invalid capturing group reference" }
                var number = replacement[index++] - '0'
                while (index < replacement.length && replacement[index] in '0'..'9') {
                    val digit = replacement[index] - '0'
                    if (number > (Int.MAX_VALUE - digit) / 10) break
                    val next = number * 10 + digit
                    if (nativeGroupNameFromNumber(next).isEmpty()) break
                    number = next
                    index++
                }
                if (nativeGroupNameFromNumber(number).isEmpty())
                    throw IndexOutOfBoundsException("Group with index $number does not exist")
                parts.add(ReplacementPart(null, number))
            }
            literalStart = index
        }
        if (literalStart < replacement.length) parts.add(ReplacementPart(replacement.substring(literalStart)))
        return parts
    }

    @kotlin.clr.ClrIntrinsic("GroupNameFromNumber")
    private fun nativeGroupNameFromNumber(number: Int): String = TODO("clr binding should be implemented")

    @kotlin.clr.ClrIntrinsic("GroupNumberFromName")
    private fun nativeGroupNumberFromName(name: String): Int = TODO("clr binding should be implemented")

    @kotlin.clr.ClrIntrinsic("GetGroupNumbers")
    internal fun nativeGroupNumbers(): IntArray = TODO("clr binding should be implemented")

    @kotlin.clr.ClrIntrinsic("Replace")
    private fun nativeReplace(input: String, evaluator: MatchEvaluator, count: Int): String =
        TODO("clr binding should be implemented")

    @kotlin.clr.ClrIntrinsic("Replace")
    private fun nativeReplace(input: String, literal: String, count: Int): String =
        TODO("clr binding should be implemented")

    // Native matching remains the CLR engine's responsibility.
    @kotlin.clr.ClrIntrinsic("Match")
    private fun nativeMatch(input: String, startat: Int): ClrMatch = TODO("@Clr System.Text.RegularExpressions.Regex.Match(string,int)")

    @kotlin.clr.ClrIntrinsic("RightToLeft")
    private val nativeRightToLeft: Boolean get() = TODO("clr binding should be implemented")

    @Suppress("ACTUAL_FUNCTION_WITH_DEFAULT_ARGUMENTS")
    public actual fun split(input: CharSequence, limit: Int = 0): List<String> {
        requireNonNegativeLimit(limit)

        if (limit == 1) return listOf(input.toString())
        var match: MatchResult? = find(input)
        if (match == null) return listOf(input.toString())

        val result = ArrayList<String>(if (limit > 0) limit.coerceAtMost(10) else 10)
        var lastStart = 0
        val lastSplit = limit - 1 // negative if there's no limit

        do {
            result.add(input.substring(lastStart, match!!.range.start))
            lastStart = match.range.endInclusive + 1
            if (lastSplit >= 0 && result.size == lastSplit) break
            match = match.next()
        } while (match != null)

        result.add(input.substring(lastStart, input.length))

        return result
    }

    @SinceKotlin("1.6")
    @Suppress("ACTUAL_FUNCTION_WITH_DEFAULT_ARGUMENTS")
    public actual fun splitToSequence(input: CharSequence, limit: Int = 0): Sequence<String> {
        requireNonNegativeLimit(limit)

        return sequence {
            var match = if (limit == 1) null else find(input)
            if (match == null) {
                yield(input.toString())
                return@sequence
            }

            var nextStart = 0
            var splitCount = 0

            do {
                val foundMatch = match!!
                yield(input.substring(nextStart, foundMatch.range.first))
                nextStart = foundMatch.range.endInclusive + 1
                match = foundMatch.next()
            } while (++splitCount != limit - 1 && match != null)

            yield(input.substring(nextStart, input.length))
        }
    }

    @kotlin.clr.ClrIntrinsic("ToString")
    public override fun toString(): String = TODO("clr binding should be implemented")

    public actual companion object {
        /**
         * Returns a regular expression that matches the specified [literal] string literally.
         * No characters of that string will have special meaning when searching for an occurrence of the regular expression.
         */
        public actual fun fromLiteral(literal: String): Regex = Regex(escape(literal))

        /**
         * Returns a regular expression pattern string that matches the specified [literal] string literally.
         * No characters of that string will have special meaning when searching for an occurrence of the regular expression.
         */
        @kotlin.clr.ClrIntrinsic("Escape")
        public actual fun escape(literal: String): String = TODO("clr binding should be implemented")

        /**
         * Returns a literal replacement expression for the specified [literal] string.
         * No characters of that string will have special meaning when it is used as a replacement string in [Regex.replace] function.
         */
        public actual fun escapeReplacement(literal: String): String {
            if ('\\' !in literal && '$' !in literal) return literal
            val result = StringBuilder(literal.length)
            for (c in literal) {
                if (c == '\\' || c == '$') result.append('\\')
                result.append(c)
            }
            return result.toString()
        }

        // #162: the STATIC 3-arg overload System...Regex.Match(string input, string pattern, RegexOptions options) — used
        // by [matchEntire] to run an anchored `\A(?:...)\z` re-match with the instance's own compiled options. Static (a
        // companion member, like [escape]); the (String, String, RegexOptions) arg types pin this overload uniquely.
        @kotlin.clr.ClrIntrinsic("Match")
        internal fun nativeAnchoredMatch(input: String, pattern: String, options: ClrRegexOptions): ClrMatch =
            TODO("@Clr System.Text.RegularExpressions.Regex.Match(string,string,RegexOptions)")
    }
}

/** System...RegexOptions binding vocabulary. Explicit values keep the Kotlin-to-CLR option mapping in the stdlib
 *  declaration while [kotlin.clr.ClrTypeAlias] makes each value inhabit the BCL enum slot directly. Values read from
 *  CLR may carry additional RegexOptions bits; Kotlin code must keep those values opaque and forward them unchanged. */
@kotlin.clr.ClrTypeAlias("System.Text.RegularExpressions.RegexOptions", "System.Text.RegularExpressions")
@kotlin.clr.ClrEnum
internal enum class ClrRegexOptions(value: Int) {
    NONE(0),
    IGNORE_CASE(1),
    MULTILINE(2),
    IGNORE_CASE_MULTILINE(3),
    DOT_MATCHES_ALL(16),
    IGNORE_CASE_DOT_MATCHES_ALL(17),
    MULTILINE_DOT_MATCHES_ALL(18),
    IGNORE_CASE_MULTILINE_DOT_MATCHES_ALL(19),
    COMMENTS(32),
    IGNORE_CASE_COMMENTS(33),
    MULTILINE_COMMENTS(34),
    IGNORE_CASE_MULTILINE_COMMENTS(35),
    COMMENTS_DOT_MATCHES_ALL(48),
    IGNORE_CASE_COMMENTS_DOT_MATCHES_ALL(49),
    MULTILINE_COMMENTS_DOT_MATCHES_ALL(50),
    IGNORE_CASE_MULTILINE_COMMENTS_DOT_MATCHES_ALL(51),
}

// === System.Text.RegularExpressions adapters ===
// These @ClrIntrinsic classes ARE the BCL types (Match/Group/GroupCollection); their members are metadata-only TODO stubs
// bound to BCL members (properties → bare name, methods/indexers → accessor name). The BODY methods of [Regex] above build
// the Kotlin `MatchResult`/`MatchGroupCollection` surface over them via the [ClrMatchResult]/[ClrMatchGroupCollection]
// adapter classes (which ARE emitted as real Kotlin classes).

private class ReplacementPart(private val literal: String?, private val group: Int = 0) {
    fun value(match: Match): String = literal ?: match.Groups[group].Value
}

/** Binds System.Text.RegularExpressions.Capture/Group members used by a captured group. */
@kotlin.clr.ClrTypeAlias("System.Text.RegularExpressions.Group", "System.Text.RegularExpressions")
internal class ClrGroup {
    @kotlin.clr.ClrIntrinsic("Success")
    val success: Boolean get() = TODO("clr binding should be implemented")
    @kotlin.clr.ClrIntrinsic("Value")
    val value: String get() = TODO("clr binding should be implemented")
    @kotlin.clr.ClrIntrinsic("Index")
    val index: Int get() = TODO("clr binding should be implemented")
    @kotlin.clr.ClrIntrinsic("Length")
    val length: Int get() = TODO("clr binding should be implemented")
}

/** Binds System.Text.RegularExpressions.GroupCollection membership, count and indexers. */
@kotlin.clr.ClrTypeAlias("System.Text.RegularExpressions.GroupCollection", "System.Text.RegularExpressions")
internal class ClrGroupCollection {
    @kotlin.clr.ClrIntrinsic("ContainsKey")
    fun containsKey(name: String): Boolean = TODO("clr binding should be implemented")
    @kotlin.clr.ClrIntrinsic("Count")
    val count: Int get() = TODO("clr binding should be implemented")
    @kotlin.clr.ClrIntrinsic("get_Item")
    operator fun get(index: Int): ClrGroup = TODO("clr binding should be implemented")
    @kotlin.clr.ClrIntrinsic("get_Item")
    operator fun get(name: String): ClrGroup = TODO("clr binding should be implemented")
}

/** Binds System.Text.RegularExpressions.Match (inherits Value/Index/Length/Success; adds Groups + NextMatch). */
@kotlin.clr.ClrTypeAlias("System.Text.RegularExpressions.Match", "System.Text.RegularExpressions")
internal class ClrMatch {
    @kotlin.clr.ClrIntrinsic("Success")
    val success: Boolean get() = TODO("clr binding should be implemented")
    @kotlin.clr.ClrIntrinsic("Value")
    val value: String get() = TODO("clr binding should be implemented")
    @kotlin.clr.ClrIntrinsic("Index")
    val index: Int get() = TODO("clr binding should be implemented")
    @kotlin.clr.ClrIntrinsic("Length")
    val length: Int get() = TODO("clr binding should be implemented")
    @kotlin.clr.ClrIntrinsic("Groups")
    val groups: ClrGroupCollection get() = TODO("clr binding should be implemented")
    @kotlin.clr.ClrIntrinsic("NextMatch")
    fun nextMatch(): ClrMatch = TODO("clr binding should be implemented")
}

private class InputOrderMatchResult(match: ClrMatch, groups: Lazy<IntArray>, private val following: MatchResult?) :
    ClrMatchResult(match, groups) {
    override fun next(): MatchResult? = following
}

/** Kotlin `MatchResult` over a System...Match. Real emitted class (not @ClrIntrinsic). */
internal open class ClrMatchResult(private val nativeMatch: ClrMatch, private val groupNumbers: Lazy<IntArray>) : MatchResult {
    override val range: IntRange
        get() = nativeMatch.index until (nativeMatch.index + nativeMatch.length)
    override val value: String
        get() = nativeMatch.value
    override val groups: MatchGroupCollection = ClrMatchGroupCollection(nativeMatch.groups, groupNumbers)

    private var groupValues_: List<String>? = null

    override val groupValues: List<String>
        get() {
            if (groupValues_ == null) {
                val numbers = groupNumbers.value
                groupValues_ = object : AbstractList<String>() {
                    override val size: Int get() = numbers.size
                    override fun get(index: Int): String {
                        // Unlike Java Matcher.group, the CLR indexer returns an empty group out of bounds.
                        AbstractList.checkElementIndex(index, size)
                        return nativeMatch.groups[numbers[index]].value
                    }
                }
            }
            return groupValues_!!
        }

    override fun next(): MatchResult? {
        // System...Match.NextMatch() advances to the next match (stepping past zero-width matches), so no manual index math.
        val m = nativeMatch.nextMatch()
        return if (m.success) ClrMatchResult(m, groupNumbers) else null
    }
}

/** Kotlin collection behavior over native CLR capture primitives. */
internal class ClrMatchGroupCollection(
    private val nativeGroups: ClrGroupCollection,
    private val groupNumbers: Lazy<IntArray>
) : MatchNamedGroupCollection, AbstractCollection<MatchGroup?>() {
    override val size: Int get() = nativeGroups.count
    override fun isEmpty(): Boolean = false

    // Numeric lookup uses CLR group numbers; collection positions only enumerate declared groups.
    override fun iterator(): Iterator<MatchGroup?> = groupNumbers.value.asSequence().map { this[it] }.iterator()

    override fun get(index: Int): MatchGroup? {
        val g = nativeGroups[index]
        return if (g.success) MatchGroup(g.value, g.index until (g.index + g.length)) else null
    }

    override fun get(name: String): MatchGroup? {
        require(nativeGroups.containsKey(name)) { "No group with name <$name>" }
        val g = nativeGroups[name]
        return if (g.success) MatchGroup(g.value, g.index until (g.index + g.length)) else null
    }
}
