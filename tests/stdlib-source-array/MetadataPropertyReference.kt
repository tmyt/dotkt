package metadata

import kotlin.reflect.KProperty

internal class WithProperty(val size: Int)

internal fun readProperty(value: WithProperty): Int {
    val get: (WithProperty) -> Int = WithProperty::size
    return get(value)
}

private class NameDelegate {
    operator fun getValue(receiver: Any?, property: KProperty<*>): String = property.name
}

internal val delegatedName by NameDelegate()
