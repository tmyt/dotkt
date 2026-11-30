using System;
using System.Collections.Generic;

namespace EqualityInterop;

public sealed class OverriddenList : List<int>
{
    public int Calls { get; private set; }
    public override bool Equals(object? other) { Calls++; return false; }
    public override int GetHashCode() => 0;
}

public sealed class HiddenList : List<int>
{
    public HiddenList() { Add(7); Add(9); }
    public new bool Equals(object? other) => throw new InvalidOperationException("not the Object slot");
}

public class NativeHashList : List<int>
{
    public override int GetHashCode() => 73;
}
public sealed class InheritsNativeHash : NativeHashList {}

public sealed class NativeEqualsList : List<int>
{
    public override bool Equals(object? other) => false;
}

public sealed class LookupKey(int id)
{
    public static int Calls { get; set; }
    public override bool Equals(object? other) { Calls++; return other is LookupKey key && id == key.Id; }
    private int Id => id;
    public override int GetHashCode() => id;
}

public static class NativeEqualityContract
{
    public static bool HasMapLookupMetadata(System.Reflection.Assembly stdlib)
    {
        var owner = stdlib.GetType("DotKt.Runtime.CompilerServices.KotlinEqualityKt", throwOnError: true)!;
        foreach (var (methodName, declaringType) in new[] {
            ("mapLookupMethod", "System.Collections.Generic.IDictionary`2"),
            ("mapStructuralEquals", "System.Collections.Generic.IReadOnlyDictionary`2"),
        })
        {
            var method = owner.GetMethod(methodName, System.Reflection.BindingFlags.Static
                | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)!;
            if (method == null) return false;
            if (!System.Linq.Enumerable.Any(method.GetCustomAttributesData(), attribute =>
                attribute.AttributeType.FullName == "System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute"
                && attribute.ConstructorArguments.Count == 3
                && Convert.ToInt32(attribute.ConstructorArguments[0].Value)
                    == (int)System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicMethods
                && Equals(attribute.ConstructorArguments[1].Value, declaringType)
                && Equals(attribute.ConstructorArguments[2].Value, "System.Runtime"))) return false;
        }
        return true;
    }

    public static bool EqualHashAndLookup(object left, object right)
    {
        if (!left.Equals(right) || left.GetHashCode() != right.GetHashCode()) return false;
        var map = new Dictionary<object, int> { [left] = 7 };
        return map.TryGetValue(right, out var value) && value == 7;
    }
}
