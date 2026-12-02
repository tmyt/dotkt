using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace clrclassfixture;

[CompilerGenerated]
public sealed class Box<T>(T value)
{
    [JsonPropertyName("wire_value")]
    public T value { get; } = value;
}

public sealed class MutableBox<T>(T value)
{
    public T value { get; set; } = value;
}

public sealed class NativeItems<T>(IList<T> items, string? note)
{
    public IList<T> items { get; } = items;
    public string? note { get; } = note;
}
