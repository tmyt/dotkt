namespace System.Collections.Generic
{
    public interface IEnumerable<T> { T Read(); }
    public interface IEnumerator<T> { T Read(); }
}

namespace Probe
{
    public interface FakeEnumeratorSource
    {
        System.Collections.Generic.IEnumerator<int> GetEnumerator();
    }

    public sealed class StructuralEnumerator
    {
        public int Current => 42;
        public bool MoveNext() => false;
    }

    public sealed class StructuralSource
    {
        public StructuralEnumerator GetEnumerator() => new StructuralEnumerator();
    }
}
