import NativePointers.Api
import NativePointers.GenericApi
import NativePointers.CallbackBase
import NativePointers.ICdeclSlot
import NativePointers.NullableApi
import NativePointers.AnnotatedApi
import kotlin.clr.ClrFunctionPointer
import kotlin.clr.byref
import kotlin.clr.signature.Managed
import kotlin.clr.signature.Cdecl

fun managed(p: ClrFunctionPointer<Managed, (Int) -> Int>): ClrFunctionPointer<Managed, (Int) -> Int> = Api.Echo(p)
fun cdecl(p: ClrFunctionPointer<Cdecl, (Int) -> Int>): ClrFunctionPointer<Cdecl, (Int) -> Int> = Api.EchoCdecl(p)
fun nullableSignature(): ClrFunctionPointer<Managed, (String?) -> String> = Api.NullableSignature
fun modifiedSignature() = Api.Modified(Api.GetModified())
fun nestedSignature() = Api.NestedEcho(Api.GetNested())
fun unitValueSignature() = Api.UnitValue
fun unitVoidSignature() = Api.UnitVoid
fun rectangularSignature() = Api.Rectangular
fun dataPointerSignature() = Api.DataPointer
fun rectangularPointers() = Api.EchoRectangularPointers(Api.RectangularPointers)
fun wideSignature() = Api.Wide
fun nullableValueSignature() = Api.EchoNullable(Api.NullableValue)
fun nativeNullableGeneric(api: NullableApi<Int>) = api.Value
fun annotatedGeneric(api: AnnotatedApi<Int>) = api.Value
fun nativeIntSignature() = Api.GetNativeInt()
fun nativeUIntSignature() = Api.GetNativeUInt()
fun genericListSignature() = Api.GenericList
fun nestedTypeSignature() = Api.NestedType
fun delegateParameterSignature() = Api.DelegateParameter
fun arrayElement(array: Array<ClrFunctionPointer<Managed, (Int) -> Int>>, value: ClrFunctionPointer<Managed, (Int) -> Int>): ClrFunctionPointer<Managed, (Int) -> Int> {
    array[0] = value
    return array[0]
}

fun choose(p: ClrFunctionPointer<Managed, (Int) -> Int>): Int = Api.Call(p, 21)
fun choose(p: ClrFunctionPointer<Cdecl, (Int) -> Int>): Int = Api.CallCdecl(p, 21)

open class PointerCallbackBase {
    open fun Clash(p: ClrFunctionPointer<Managed, (Int) -> Int>, f: (String) -> Int): Int = f("x") + 2
}

class CallbackOverride : CallbackBase() {
    override fun Echo(value: ClrFunctionPointer<Managed, (Int) -> Int>): ClrFunctionPointer<Managed, (Int) -> Int> = value
    override val Callback: ClrFunctionPointer<Managed, (Int) -> Int> get() = Api.Get()
}

private interface CdeclDefault : ICdeclSlot {
    @kotlin.clr.ClrName("ExplicitCdeclEcho")
    fun echoNamed(value: ClrFunctionPointer<Cdecl, (Int) -> Int>): ClrFunctionPointer<Cdecl, (Int) -> Int> = value
    override fun Echo(value: ClrFunctionPointer<Cdecl, (Int) -> Int>): ClrFunctionPointer<Cdecl, (Int) -> Int> =
        echoNamed(value)
}
private class CdeclSlot : CdeclDefault

fun <T, U> generic(api: GenericApi<T>, p: ClrFunctionPointer<Managed, (T, U) -> U>): ClrFunctionPointer<Managed, (T, U) -> U> =
    api.Echo<U>(p)

fun <T> genericField(api: GenericApi<T>, p: ClrFunctionPointer<Managed, (T) -> T>): ClrFunctionPointer<Managed, (T) -> T> {
    api.Value = p
    api.Property = api.Value
    return api.Property
}

open class SuspendPointerBase<T> {
    open suspend fun consume(value: T, pointer: ClrFunctionPointer<Managed, (Int) -> Int>): Int = -1
}

private fun applyCaptured(key: NativePointers.Capture<out System.IO.Stream>) {
    var value = 21
    check(Api.ApplyCaptured(key, byref(value), Api.Get()) == 42 && value == 42)
}

fun main() {
    applyCaptured(NativePointers.Capture<System.IO.MemoryStream>())
    check(Api.CallCdeclSlot(CdeclSlot()) == 42)
    val pointer = managed(Api.Get())
    Api.Value = pointer
    Api.Property = Api.Value
    val array = Api.EchoArray(Api.GetArray())
    Api.Array = array
    println(Api.Call(Api.Property, 21) + Api.CallCdecl(cdecl(Api.GetCdecl()), 21) + Api.CallArray(array, 21) +
        choose(Api.Get()) + choose(Api.GetCdecl()) + Api.CallOverride(CallbackOverride()) +
        Api.Call(arrayElement(array, pointer), 21) + Api.CallNativeInt(nativeIntSignature()) + Api.CallNativeUInt(nativeUIntSignature()) +
        Api.CallPropertyOverride(CallbackOverride()))
}
