// Public namesakes of @ClrTypeAlias targets. Each alias selects its target in the provider its declaration names
// (or in the target core library when it names none); none of these same-named TypeDefs may be selected for it.
namespace System
{
    public class Exception { }
    public interface IDisposable { }
    public interface IComparable<T> { }
}

namespace System.Collections.Generic
{
    public class HashSet<T> { }
    public interface IReadOnlyList<T> { }
}
