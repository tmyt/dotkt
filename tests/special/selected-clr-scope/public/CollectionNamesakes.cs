namespace System.Collections
{
    public interface IEnumerable { }
    public interface IEnumerator { }
}

namespace System.Collections.Generic
{
    public interface IEnumerator<T> { }
    public interface ICollection<T> { }
    public interface IReadOnlyCollection<T> { int Marker(); }
}

namespace ScopeCase
{
    public sealed class CollectionNamesake : System.Collections.Generic.IReadOnlyCollection<string>
    {
        public int Marker() => 42;
        public static object Get() => new CollectionNamesake();
    }
}
