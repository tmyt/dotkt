namespace System
{
    public struct Boolean { }
}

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

    public sealed class NonBooleanEnumerator
    {
        public int Current => 42;
        public System.Boolean MoveNext() => default;
    }

    public sealed class NonBooleanSource
    {
        public NonBooleanEnumerator GetEnumerator() => new();
    }

    public class GenericSource<T> where T : new()
    {
        public T GetEnumerator() => new T();
    }

    public sealed class ClosedSource : GenericSource<StructuralEnumerator> { }
}
