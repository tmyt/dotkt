package clrclassfixture

import System.Text.Json.Serialization.JsonPropertyNameAttribute
import System.Runtime.CompilerServices.CompilerGeneratedAttribute
import kotlin.clr.ClrClass

@ClrClass
@CompilerGeneratedAttribute
class Box<T>(@property:JsonPropertyNameAttribute("wire_value") val value: T)

@ClrClass
class MutableBox<T>(var value: T)

@ClrClass
class NativeItems<T>(val items: System.Collections.Generic.IList<T>, val note: String?)

class KotlinNeighbor<T>(val items: MutableList<T>) {
    fun append(item: T, repeat: Int = 2): Int {
        kotlin.repeat(repeat) { items.add(item) }
        return items.size
    }
}
