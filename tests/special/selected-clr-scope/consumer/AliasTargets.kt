package scope.consumer

import System.Exception as LocalException

// Another reference declares a public namesake of every CLR alias target used here: ScopeShadow for the core and
// collection targets, ScopePublic for Regex. An alias target is selected only in its declaration's provider
// (System.Collections for HashSet, System.Text.RegularExpressions for Regex) or in the target core library, so
// none of those namesakes, including the local System.Exception, can be chosen.

// The core System.Exception alias as a base class.
class AliasTargetFailure(message: String) : RuntimeException(message)

// The core generic System.IComparable<T> alias as an implemented interface.
class AliasTargetVersion(val value: Int) : Comparable<AliasTargetVersion> {
    override fun compareTo(other: AliasTargetVersion): Int = value.compareTo(other.value)
}

// The core System.IDisposable alias as an implemented interface.
class AliasTargetResource : AutoCloseable {
    var closed = false
    override fun close() { closed = true }
}

// The generic System.Collections HashSet<T> alias, constructed and used as a type argument and a return type.
fun aliasTargetSet(): HashSet<String> = HashSet<String>().also { it.add("selected") }

fun aliasTargetArgument(values: List<HashSet<Int>>): HashSet<Int> = values[0]

// A non-generic provider alias as a type argument.
fun aliasTargetRegexes(): List<Regex> = listOf(Regex("b+"))

fun checkAliasTargets() {
    check(LocalException("local").localSentinel == "local")
    val failure: Throwable = try {
        throw AliasTargetFailure("selected failure")
    } catch (error: RuntimeException) {
        error
    }
    check(failure.message == "selected failure")
    val versions = listOf(AliasTargetVersion(2), AliasTargetVersion(1)).sorted()
    check(versions[0].value == 1 && versions[1].value == 2)
    val resource = AliasTargetResource()
    resource.use { }
    check(resource.closed)
    val set = aliasTargetSet()
    set.add("framework")
    check(set == setOf("selected", "framework"))
    check(7 in aliasTargetArgument(listOf(HashSet<Int>().also { it.add(7) })))
    check(aliasTargetRegexes()[0].matches("bb"))
}
