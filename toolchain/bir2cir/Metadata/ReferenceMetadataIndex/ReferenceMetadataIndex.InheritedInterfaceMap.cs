using System.Reflection;
using DotKt.Bir;
using static ReferenceMetadataReader;

sealed partial class ReferenceMetadataIndex
{
    // A projected super.iterator() must call the named base's implementation, not
    // redispatch the interface on the derived receiver. Follow native mappings,
    // including an explicit MethodImpl whose body need not be named GetEnumerator.
    internal (MethodInfo Method, TypeNode.Fqn Owner) RawEnumeratorBaseTarget(TypeNode.Fqn owner)
    {
        var iface = _universe.CoreType("System.Collections.IEnumerable");
        var slot = iface.GetMethods(DeclaredInstanceSlots).Single(m => m.Name == "GetEnumerator");
        if (NativeInterfaceBaseTarget(owner, new(MetadataInterfaceRoot(iface, []), slot)) is { } selected)
            return (selected.Method, selected.Owner.Owner);
        throw new InvalidOperationException($"super.iterator() on '{owner.Name}' has no accessible concrete base implementation of IEnumerable.GetEnumerator()");
    }

}
