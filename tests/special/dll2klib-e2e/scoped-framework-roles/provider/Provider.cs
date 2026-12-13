#nullable enable
extern alias nominal;

namespace ScopedRoles;

public sealed class OrdinaryClass : nominal::System.Attribute { }

public static class Factory
{
    public static nominal::System.Object MakeObject() => new();
    public static nominal::System.Void MakeVoid() => new();
    public static object MakeCoreObject() => "core";
    public static void CompleteCoreVoid() { }
    public static int NativeLength(System.Array value) => value.Length;
    public static nominal::System.Array MakeArray() => new();
    public static int NominalRead(nominal::System.Array value) => value.Read();
    public static int CompareErased(object left, object? right) => ((System.IComparable)left).CompareTo(right);
}
