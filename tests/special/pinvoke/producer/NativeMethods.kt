import System.Runtime.InteropServices.CallingConvention
import System.Runtime.InteropServices.CharSet
import System.Runtime.InteropServices.DllImportAttribute
import System.Runtime.InteropServices.Marshal
import System.Runtime.InteropServices.MarshalAsAttribute
import System.Runtime.InteropServices.UnmanagedType
import System.Runtime.InteropServices.InAttribute
import System.Runtime.InteropServices.OutAttribute
import System.Text.StringBuilder
import System.IntPtr
import System.UIntPtr
import kotlin.clr.ClrRef

@DllImportAttribute("dotkt_pinvoke_probe")
external fun difference_i32(left: Int, right: Int): Int
@kotlin.clr.ClrName("difference_i32")
fun managedSum(left: Int, right: Int): Int = left + right

@DllImportAttribute(
    "dotkt_pinvoke_probe",
    EntryPoint = "add_i32",
    CallingConvention = CallingConvention.Cdecl,
    SetLastError = true,
)
external fun add(left: Int, @IntroducedAt("2") right: Int = 22): Int

@DllImportAttribute("dotkt_pinvoke_probe", EntryPoint = "increment_i32")
external fun increment(value: ClrRef<Int>)

@DllImportAttribute("dotkt_pinvoke_probe", EntryPoint = "none_i32", CharSet = CharSet.None)
external fun none(value: Int): Int

@DllImportAttribute("dotkt_pinvoke_probe", EntryPoint = "ansi_i32", CharSet = CharSet.Ansi)
external fun ansi(value: Int): Int

@DllImportAttribute("dotkt_pinvoke_probe", EntryPoint = "auto_i32", CharSet = CharSet.Auto)
external fun auto(value: Int): Int

@DllImportAttribute(
    "dotkt_pinvoke_probe",
    EntryPoint = "options_i32",
    CallingConvention = CallingConvention.Cdecl,
    CharSet = CharSet.Unicode,
    ExactSpelling = true,
    SetLastError = true,
    PreserveSig = false,
    BestFitMapping = false,
    ThrowOnUnmappableChar = false,
)
external fun options(value: Int): Int

@DllImportAttribute("dotkt_pinvoke_probe", EntryPoint = "set_error_i32", SetLastError = true)
external fun setError(value: Int): Int

@DllImportAttribute("dotkt_pinvoke_probe", EntryPoint = "mode_i32")
external fun modeEcho(value: Mode): Mode

@DllImportAttribute("dotkt_pinvoke_probe", EntryPoint = "intptr_identity")
external fun echoIntPtr(value: IntPtr): IntPtr

@DllImportAttribute("dotkt_pinvoke_probe", EntryPoint = "uintptr_identity")
external fun echoUIntPtr(value: UIntPtr): UIntPtr

@DllImportAttribute("dotkt_pinvoke_probe", EntryPoint = "check_utf16",
    CharSet = CharSet.Unicode, ExactSpelling = true)
external fun checkUtf16(value: String?): Int

// The explicit parameter encoding must override the import's Unicode default.
@DllImportAttribute("dotkt_pinvoke_probe", EntryPoint = "check_utf8",
    CharSet = CharSet.Unicode, ExactSpelling = true)
external fun checkUtf8(@MarshalAsAttribute(UnmanagedType.LPUTF8Str) value: String): Int

// Returned/replaced pointers transfer malloc ownership to the CLR on this Unix fixture.
@DllImportAttribute("dotkt_pinvoke_probe", EntryPoint = "return_utf16", CharSet = CharSet.Unicode)
external fun returnUtf16(mode: Int): String?

@DllImportAttribute("dotkt_pinvoke_probe", EntryPoint = "replace_utf8")
external fun replaceUtf8(@InAttribute @OutAttribute @MarshalAsAttribute(UnmanagedType.LPUTF8Str) value: ClrRef<String?>, mode: Int): Int

@DllImportAttribute("dotkt_pinvoke_probe", EntryPoint = "out_utf16", CharSet = CharSet.Unicode)
external fun outUtf16(@OutAttribute value: ClrRef<String?>, mode: Int)

@DllImportAttribute("dotkt_pinvoke_probe", EntryPoint = "fill_utf16", CharSet = CharSet.Unicode)
external fun fillUtf16(@OutAttribute value: StringBuilder?, capacity: Int): Int

@DllImportAttribute("dotkt_pinvoke_probe", EntryPoint = "fill_utf8", CharSet = CharSet.Unicode)
external fun fillUtf8(@OutAttribute @MarshalAsAttribute(UnmanagedType.LPUTF8Str) value: StringBuilder?, capacity: Int): Int

@DllImportAttribute("dotkt_pinvoke_probe", EntryPoint = "append_utf16", CharSet = CharSet.Unicode)
external fun appendUtf16(@InAttribute @OutAttribute value: StringBuilder, capacity: Int): Int

// Borrowed memory is deliberately NOT a String return: the runtime must not free it.
@DllImportAttribute("dotkt_pinvoke_probe", EntryPoint = "borrowed_utf16")
external fun borrowedUtf16(): IntPtr

fun observedLastError(value: Int): Int {
    check(setError(value) == -1)
    return Marshal.GetLastPInvokeError()
}
