package ScopeCase

expect fun localAuthoredValue(): String

fun dependencyAuthoredValue(): String = authored().value

fun dependencyInlineValue(): Int = authored().use { it.length }

fun retainAuthored() = authored()
