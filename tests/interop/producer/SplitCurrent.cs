using System;
using System.Collections.Generic;

namespace EqualityInterop;

public sealed class SplitCurrent : List<int>, IEnumerable<int>
{
    IEnumerator<int> IEnumerable<int>.GetEnumerator() => new Cursor(base.GetEnumerator());
    sealed class Cursor(IEnumerator<int> source) : IEnumerator<int>
    {
        public int Current => source.Current;
        object System.Collections.IEnumerator.Current => throw new Exception("Wrong Current");
        public bool MoveNext() => source.MoveNext();
        public void Dispose() => source.Dispose();
        public void Reset() => throw new NotSupportedException();
    }
}
