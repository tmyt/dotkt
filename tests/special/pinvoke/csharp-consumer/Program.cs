if (NativeMethodsKt.add(20, 22) != 42 || NativeMethodsKt.add(20) != 42)
    throw new InvalidOperationException("C# could not invoke the DotKt-declared primitive P/Invoke method");
var value = 9;
NativeMethodsKt.increment(ref value);
if (value != 10)
    throw new InvalidOperationException("C# could not invoke the DotKt-declared byref P/Invoke method");
if (NativeMethodsKt.observedLastError(2345) != 2345)
    throw new InvalidOperationException("C# did not observe the native last-error value through the DotKt declaration");
if (NativeMethodsKt.echoIntPtr(new IntPtr(123)) != new IntPtr(123))
    throw new InvalidOperationException("C# could not invoke the DotKt-declared IntPtr P/Invoke method");
if (NativeMethodsKt.echoUIntPtr(new UIntPtr(456)) != new UIntPtr(456))
    throw new InvalidOperationException("C# could not invoke the DotKt-declared UIntPtr P/Invoke method");
if (NativeMethodsKt.returnUtf16(1) != "日😀" || NativeMethodsKt.returnUtf16(0) != null)
    throw new InvalidOperationException("C# string return/null marshalling changed");
string? text = "日😀";
var alias = text;
if (NativeMethodsKt.replaceUtf8(ref text, 1) != 1 || text != "日😀!" || alias != "日😀" ||
    NativeMethodsKt.replaceUtf8(ref text, 2) != 1 || text != "日😀!" ||
    NativeMethodsKt.replaceUtf8(ref text, 0) != 1 || text != null || alias != "日😀")
    throw new InvalidOperationException("C# ref string replacement/unchanged/null or managed alias changed");
NativeMethodsKt.outUtf16(out text, 1);
if (text != "日😀") throw new InvalidOperationException("C# out string allocation changed");
NativeMethodsKt.outUtf16(out text, 0);
if (text != null) throw new InvalidOperationException("C# out string null changed");
var buffer = new System.Text.StringBuilder(8);
if (NativeMethodsKt.fillUtf16(buffer, buffer.Capacity + 1) != 3 || buffer.ToString() != "日😀")
    throw new InvalidOperationException("C# writable buffer changed");
buffer.Clear().Append("x");
if (NativeMethodsKt.appendUtf16(buffer, buffer.Capacity + 1) != 4 || buffer.ToString() != "x日😀")
    throw new InvalidOperationException("C# input/output buffer changed");
var small = new System.Text.StringBuilder(1);
if (NativeMethodsKt.fillUtf16(small, small.Capacity + 1) != 0 || small.ToString() != "" ||
    NativeMethodsKt.fillUtf16(null, 0) != -1)
    throw new InvalidOperationException("C# insufficient-capacity/null buffer changed");
buffer.Clear();
if (NativeMethodsKt.fillUtf8(buffer, buffer.Capacity + 1) != 7 || buffer.ToString() != "日😀" ||
    NativeMethodsKt.fillUtf8(null, 0) != -1)
    throw new InvalidOperationException("C# explicit UTF8 buffer override changed");
if (System.Runtime.InteropServices.Marshal.PtrToStringUni(NativeMethodsKt.borrowedUtf16()) != "日😀")
    throw new InvalidOperationException("C# explicit borrowed pointer adapter changed");
Console.WriteLine("C# consumes DotKt P/Invoke: OK");
