package roundtrip.inheritedowner

import InheritedGenericOwners.GenericBridge
import InheritedGenericOwners.IntBridge

private class NativeStorage {
    private val saved = GenericBridge<IntBridge>()
    private val nested = GenericBridge<GenericBridge<Int>>()
    fun readNumber() = nested.Echo(GenericBridge<Int>()).Echo(42)
    fun read() = saved
}

fun nativeOwner(): GenericBridge<IntBridge> = NativeStorage().read()
fun scopedBox() = InheritedGenericOwners.ScopedBox<Int>()
fun passNativeOwner(value: GenericBridge<IntBridge>): GenericBridge<IntBridge> = value
fun visitNative(action: IntBridge.() -> Unit, vararg values: IntBridge) {
    for (value in values) value.action()
}
fun <N : IntBridge> N.useNativeOwner(target: GenericBridge<IntBridge>): N {
    check(target.Echo(this) === this && NativeStorage().readNumber() == 42)
    return this
}

class ImportedIntOwner : InheritedGenericOwners.IntBridge()
class ImportedGenericOwner<T : Any> : InheritedGenericOwners.GenericBridge<T>() {
    fun forward(value: T): T = Echo(value)
}
class ImportedNestedOwner : InheritedGenericOwners.NestedBridge()

interface ImportedDisposable : System.IDisposable
class ImportedHandle : ImportedDisposable {
    var count = 0
    override fun Dispose() { count++ }
}
fun disposeInProducer(value: ImportedDisposable) = value.Dispose()
