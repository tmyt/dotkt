using System;
using System.Collections;
using System.Collections.Generic;

namespace Probe.StructuralEnumeration;

public struct PatternCursor
{
    private int position;
    public bool MoveNext() => ++position <= 2;
    public int Current => position;
}

public sealed class StructuralSource
{
    public PatternCursor GetEnumerator() => new PatternCursor();
}

public sealed class StructuralSourceWithOtherFaces : IEnumerable<int>
{
    public PatternCursor GetEnumerator() => new PatternCursor();
    IEnumerator<int> IEnumerable<int>.GetEnumerator() => ((IEnumerable<int>)new[] { -1 }).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => new[] { -2 }.GetEnumerator();
}

public struct PatternCursor<T>(T value)
{
    private bool moved;
    public bool MoveNext() => !moved && (moved = true);
    public T Current => value;
}

public class StructuralBase<T>(T value)
{
    public PatternCursor<T> GetEnumerator() => new(value);
}

public sealed class ConstructedStructuralSource<TIgnored, TValue>(TValue value) : StructuralBase<TValue>(value);

public sealed class RefLikeElementCursor
{
    public bool MoveNext() => true;
    public Span<int> Current => new int[1];
}

public sealed class RefLikeElementSource
{
    public RefLikeElementCursor GetEnumerator() => new();
}
