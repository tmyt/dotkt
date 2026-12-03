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
