using System.Runtime.InteropServices;

namespace ClrPInvoke;

public static class NativeMethods
{
    [DllImport("dotkt_pinvoke_probe", EntryPoint = "add_i32", CallingConvention = CallingConvention.Cdecl)]
    public static extern int Add(int left, int right);

    [DllImport("dotkt_pinvoke_probe", EntryPoint = "increment_i32")]
    public static extern void Increment(ref int value);
}

[AttributeUsage(AttributeTargets.Class)]
public sealed class ProjectionProbeAttribute : Attribute
{
    public ProjectionProbeAttribute(int Value) { }
    public int Value;
    public int[] Values { get; set; } = [];
}

[AttributeUsage(AttributeTargets.Class)]
public class OverloadProbeAttribute : Attribute
{
    protected OverloadProbeAttribute() { }
    public OverloadProbeAttribute(int Value) { }
    public OverloadProbeAttribute(string Value) { }
    public int Value;
    public string? Name { get; set; }
}

public class ProtectedOnlyAttribute : Attribute
{
    protected ProtectedOnlyAttribute(int value) { }
}

public class NullableOverloadAttribute : Attribute
{
    public NullableOverloadAttribute(string? value) { Fixed = true; }
    public NullableOverloadAttribute(string value, params int[] rest) { }
    public bool Fixed { get; }
}

public class NamedOrObjectAttribute : Attribute
{
    public NamedOrObjectAttribute() { }
    public NamedOrObjectAttribute(object value) { Name = "ctor:" + value; }
    public string Name { get; set; } = "";
}

public sealed class ChainProbeAttribute : Attribute
{
    public ChainProbeAttribute() { }
    public ChainProbeAttribute(string text) { }
    public ChainProbeAttribute(string text, bool enabled, int code = 42) { }
    public string? Name { get; set; }
}

public static class AttributeHost
{
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
    public sealed class ChoiceAttribute : Attribute
    {
        public ChoiceAttribute(int code) { }
        public ChoiceAttribute(string label) { }
    }
}
