using System.Reflection;
using NUnit.Framework;

public class VirtualIndexerRoundtripTests
{
    public class IndexedHandler : DispatchProxy
    {
        public MethodInfo Last { get; private set; }
        protected override object Invoke(MethodInfo targetMethod, object[] args)
        {
            Last = targetMethod;
            return "value";
        }
    }

    [Test]
    public void InheritedKotlinIndexersRetainTheirDeclarationAcrossAssemblies()
    {
        var keys = DispatchProxy.Create<roundtrip.indexedinterfaces.IndexedKeys, IndexedHandler>();
        var calls = (IndexedHandler)(object)keys;
        _ = roundtrip.indexedinterfaces.InheritedIndexedInterfaceKt.declaredIndex(keys);
        var declared = calls.Last;
        Assert.That(declared.DeclaringType.Assembly, Is.EqualTo(typeof(roundtrip.indexedinterfaces.IndexedKeys).Assembly));
        _ = roundtrip.indexedinterfaces.InheritedIndexedInterfaceKt.inheritedIndex(keys);
        Assert.That(calls.Last, Is.EqualTo(declared));
        _ = roundtrip.indexedinterfaces.InheritedIndexedInterfaceKt.appliedIndex(keys);
        Assert.That(calls.Last, Is.EqualTo(declared));
        _ = VirtualIndexersKt.importedInheritedIndex(keys);
        Assert.That(calls.Last, Is.EqualTo(declared));
        _ = VirtualIndexersKt.nativeReadonlyIndex(keys);
        Assert.That(calls.Last, Is.EqualTo(typeof(IReadOnlyList<string>).GetProperty("Item").GetMethod));
        _ = VirtualIndexersKt.nativeMutableIndex(keys);
        Assert.That(calls.Last, Is.EqualTo(typeof(IList<string>).GetProperty("Item").GetMethod));
        Assert.That(VirtualIndexersKt.importedNarrowRead(new roundtrip.indexedinterfaces.PublicReader()), Is.EqualTo("narrow"));
    }

    [Test]
    public void ExportedIndexersPreserveDispatchAndProtectedVisibility()
    {
        VirtualIndexers.Grid grid = new ExportedVirtualIndexer();
        Assert.That(grid[2], Is.EqualTo(119));
        grid[2] = 41;
        Assert.That(grid[2], Is.EqualTo(341));
        var restricted = new ExportedProtectedIndexer();
        Assert.That(restricted.Read(1), Is.EqualTo(31));
        restricted.Write(1, 53);
        Assert.That(restricted.Read(1), Is.EqualTo(53));
        const BindingFlags flags = BindingFlags.DeclaredOnly | BindingFlags.Instance
            | BindingFlags.Public | BindingFlags.NonPublic;
        Assert.That(typeof(ExportedProtectedIndexer).GetMethod("get_Entry", flags)!.IsFamily, Is.True);
        Assert.That(typeof(ExportedProtectedIndexer).GetMethod("set_Entry", flags)!.IsFamily, Is.True);
        VirtualIndexers.NominalGrid nominal = new ExportedCovariantIndexer();
        Assert.That(nominal[1], Is.TypeOf<VirtualIndexers.ResultDerived>());
    }
}
