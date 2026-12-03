using System;
using System.Runtime.InteropServices;

namespace RoundtripPropertyInterop;

public sealed class NativeAnnotationMarshaler : ICustomMarshaler
{
    public static ICustomMarshaler GetInstance(string cookie) => new NativeAnnotationMarshaler();
    public void CleanUpManagedData(object value) { }
    public void CleanUpNativeData(IntPtr value) { }
    public int GetNativeDataSize() => -1;
    public IntPtr MarshalManagedToNative(object value) => IntPtr.Zero;
    public object MarshalNativeToManaged(IntPtr value) => string.Empty;
}
