public abstract class CollectionViewAccessorOwner
{
    public abstract System.Collections.Generic.IList<int> mutableItems { get; }
    public abstract System.Collections.Generic.IReadOnlyList<int> readonlyItems { get; }
}
