using System;

namespace RoundtripPropertyInterop;

public enum AnnotationChoice
{
    Other = 1,
    Unique = 2,
}

[AttributeUsage(AttributeTargets.Class)]
public sealed class NativeAnnotationArgumentsAttribute(AnnotationChoice choice) : Attribute
{
    public AnnotationChoice Choice { get; } = choice;
    public byte[] Bytes { get; set; } = [];
}

[AttributeUsage(AttributeTargets.Class)]
public sealed class NativeClassSlotsAttribute(Type fixedType) : Attribute
{
    public Type FixedType { get; } = fixedType;
    public Type? Field;
    public Type[] Types { get; set; } = [];
}

public static class NativeClassLiteralProbe
{
    public static bool MatchesDefinitions(object framework, object user, object nested, object local, object current) =>
        ReferenceEquals(framework, typeof(System.Collections.Generic.List<>)) &&
        ReferenceEquals(user, typeof(InheritedGenericOwners.GenericBridge<>)) &&
        ReferenceEquals(nested, typeof(NativeLiteralOuter<>.Leaf)) &&
        local is Type localType && current is Type currentType && localType.Assembly == currentType.Assembly;
}

public class NativeLiteralOuter<T>
{
    public class Leaf { }
    internal class Leaf<U> { }
}
