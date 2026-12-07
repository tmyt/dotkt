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

public sealed class CompetingGenericFaces<T>(T value) : IEnumerable<T>
{
    IEnumerator<T> IEnumerable<T>.GetEnumerator() => ((IEnumerable<T>)new[] { value }).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => new[] { "raw" }.GetEnumerator();
}

public sealed class RawFirstEnumerable : IEnumerable, IEnumerable<int>
{
    IEnumerator IEnumerable.GetEnumerator() => new[] { -2 }.GetEnumerator();
    IEnumerator<int> IEnumerable<int>.GetEnumerator() => ((IEnumerable<int>)new[] { 42, 43 }).GetEnumerator();
}

public class SharedIteratorSlot : IEnumerable<string>
{
    public IEnumerator<string> GetEnumerator() => ((IEnumerable<string>)new[] { "native" }).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => new[] { "raw" }.GetEnumerator();
}

public class DistinctIteratorSlot : IEnumerable<string>
{
    public virtual IEnumerator<string> GetEnumerator() => ((IEnumerable<string>)new[] { "pattern" }).GetEnumerator();
    IEnumerator<string> IEnumerable<string>.GetEnumerator() => ((IEnumerable<string>)new[] { "typed" }).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => new[] { "raw" }.GetEnumerator();
}

public abstract class AbstractIteratorFactory
{
    public abstract PatternCursor GetEnumerator();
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

public sealed class RefLikePermittingCursor<T> where T : allows ref struct
{
    private bool moved;
    public bool MoveNext() => !moved && (moved = true);
    public T Current => default!;
}

public sealed class RefLikePermittingSource<T> where T : allows ref struct
{
    public RefLikePermittingCursor<T> GetEnumerator() => new();
}

public interface IRefLikePermittingConsumer
{
    bool HasNext<T>(RefLikePermittingSource<T> source) where T : allows ref struct;
}
