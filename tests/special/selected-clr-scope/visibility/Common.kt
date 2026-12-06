package ScopeCase

expect fun localAuthoredValue(): String

fun dependencyAuthoredValue(): String = authored().value
