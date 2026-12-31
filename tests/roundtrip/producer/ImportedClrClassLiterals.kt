package roundtrip.annotationproperties

import RoundtripPropertyInterop.AnnotationChoice
import RoundtripPropertyInterop.NativeAnnotationMarshaler
import RoundtripPropertyInterop.NativeClassSlotsAttribute
import RoundtripPropertyInterop.NativeClassSlotsFixedTypeChoiceMode
import System.Runtime.CompilerServices.IteratorStateMachineAttribute
import System.Runtime.InteropServices.MarshalAsAttribute
import System.Runtime.InteropServices.UnmanagedType
import System.Runtime.InteropServices.VarEnum

@NativeClassSlotsFixedTypeChoiceMode(ImportedClrTypeSlots::class, AnnotationChoice.Unique, Field = System.Uri::class,
    Types = [ImportedClrTypeSlots::class, System.Uri::class])
class ImportedClrTypeSlots {
    @IteratorStateMachineAttribute(ImportedClrTypeSlots::class)
    fun fixedOnly() {}

    fun marshal(
        @MarshalAsAttribute(UnmanagedType.CustomMarshaler, MarshalTypeRef = NativeAnnotationMarshaler::class,
            MarshalCookie = "type") external: String,
        @MarshalAsAttribute(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_RECORD,
            SafeArrayUserDefinedSubType = ImportedClrTypeSlots::class) local: Any
    ): Any = local

    fun marshalNameWins(
        @MarshalAsAttribute(UnmanagedType.CustomMarshaler, MarshalType = "explicit-name", MarshalTypeRef = ImportedClrTypeSlots::class)
        first: String,
        @MarshalAsAttribute(UnmanagedType.CustomMarshaler, MarshalTypeRef = ImportedClrTypeSlots::class, MarshalType = "explicit-name")
        second: String
    ): String = first + second
}

fun ordinaryClrTypeSlot(type: System.Type) = NativeClassSlotsAttribute(type, AnnotationChoice.Unique)
