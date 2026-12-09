package scoped.constructor

internal const val constructorLabel = "namesake"

open class DefaultChoice<T>(argument: T, val label: String = "$constructorLabel:$argument")
