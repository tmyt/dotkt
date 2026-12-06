namespace System.Collections
{
    public interface IEnumerable { int ReadLegacy(); }
}

namespace System.Collections.Generic
{
    public interface IEnumerable<T> { T Read(); }
    public interface IEnumerator<T>
    {
        T Current { get; }
        bool MoveNext<U>();
    }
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

    public class GenericSource<T> where T : new()
    {
        public T GetEnumerator() => new T();
    }

    public sealed class ClosedSource : GenericSource<StructuralEnumerator> { }
}
