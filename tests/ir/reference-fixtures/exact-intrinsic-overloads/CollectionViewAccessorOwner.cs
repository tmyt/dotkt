public abstract class CollectionViewAccessorOwner
{
    public static System.Collections.Generic.IReadOnlyList<int> readonlyField = System.Array.Empty<int>();
    public abstract System.Collections.Generic.IList<int> mutableItems { get; }
    public abstract System.Collections.Generic.IReadOnlyList<int> readonlyItems { get; }
}
