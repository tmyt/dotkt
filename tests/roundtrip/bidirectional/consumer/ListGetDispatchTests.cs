using NUnit.Framework;

public class ListGetDispatchTests
{
    [Test]
    public void SourceGetRequiresTheActuallySelectedNativeGetter() => ListGetDispatchChecks.Run();

    [Test]
    public void IndexedInsertPreservesKotlinStorageAndNativeOverrides() => ListGetDispatchChecks.CheckInsert();
}
