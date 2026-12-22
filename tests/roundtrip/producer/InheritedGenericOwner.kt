package roundtrip.inheritedowner

import InheritedGenericOwners.GenericBridge
import InheritedGenericOwners.IntBridge

private class NativeStorage {
    private val saved = GenericBridge<IntBridge>()
    fun read() = saved
}

fun nativeOwner(): GenericBridge<IntBridge> = NativeStorage().read()
fun passNativeOwner(value: GenericBridge<IntBridge>): GenericBridge<IntBridge> = value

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
