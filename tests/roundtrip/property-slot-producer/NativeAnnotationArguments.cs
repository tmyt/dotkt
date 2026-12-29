using System;

namespace RoundtripPropertyInterop;

public enum AnnotationChoice
{
    Other = 1,
    Unique = 2,
}

public abstract class NativeAnnotationArgumentsBaseAttribute : Attribute
{
    public int Mode { get; set; }
}

[AttributeUsage(AttributeTargets.Class)]
public sealed class NativeAnnotationArgumentsAttribute(AnnotationChoice choice) : NativeAnnotationArgumentsBaseAttribute
{
    public AnnotationChoice Choice { get; } = choice;
    public byte[] Bytes { get; set; } = [];
    public new AnnotationChoice Mode { get; set; }
    public AnnotationChoice[] Modes { get; set; } = [];
}

public abstract class NativeClassSlotsBaseAttribute : Attribute
{
    public object[] Types { get; set; } = [];
}

[AttributeUsage(AttributeTargets.Class)]
public sealed class NativeClassSlotsAttribute(Type fixedType, AnnotationChoice choice, int mode = 1) : NativeClassSlotsBaseAttribute
{
    public NativeClassSlotsAttribute(AnnotationChoice choice, int mode = 2) : this(typeof(AnnotationChoice), choice, mode) { }
    public Type FixedType { get; } = fixedType;
    public AnnotationChoice Choice { get; } = choice;
    public int Mode { get; } = mode;
    public Type? Field;
    public new Type[] Types { get; set; } = [];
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
