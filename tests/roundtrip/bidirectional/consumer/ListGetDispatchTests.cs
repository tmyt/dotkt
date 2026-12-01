using NUnit.Framework;

public class ListGetDispatchTests
{
    [Test]
    public void SourceGetRequiresTheActuallySelectedNativeGetter() => ListGetDispatchChecks.Run();
}
