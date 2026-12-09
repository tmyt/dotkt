package scoped.constructor

internal const val constructorLabel = "selected"

class DefaultStamp<T>(argument: T) {
    val text = "$constructorLabel:$argument"
}

open class DefaultChoice<T>(argument: T, val label: String = DefaultStamp(argument).text)
