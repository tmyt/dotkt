package ScopeCase

class Authored<T>(val localValue: T)

actual fun localAuthoredValue(): String = Authored("local").localValue
