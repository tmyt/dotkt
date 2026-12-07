extern alias namesake;

using System.Collections;
using System.Collections.Generic;

namespace Probe;

public sealed class ForeignEnumerable : namesake::System.Collections.Generic.IEnumerable<int>
{
    public int Read() => 42;
}

public sealed class ForeignLegacyEnumerable : namesake::System.Collections.IEnumerable
{
    public int ReadLegacy() => 42;
}

public interface ForeignEnumeratorSource
{
    namesake::System.Collections.Generic.IEnumerator<int> GetEnumerator();
}

public sealed class CoreEnumerable : IEnumerable<int>
{
    IEnumerator<int> IEnumerable<int>.GetEnumerator() =>
        ((IEnumerable<int>)new[] { 42 }).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => ((IEnumerable<int>)this).GetEnumerator();
}
