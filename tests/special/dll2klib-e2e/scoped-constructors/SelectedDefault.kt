package scoped.constructor

internal const val constructorLabel = "selected"

open class DefaultChoice<T>(argument: T, val label: String = "$constructorLabel:$argument")
