namespace ScopeFriend;

public interface ITag<T> { int NativeMarker(); }

public static class Tags
{
    private sealed class Tag : ITag<string> { public int NativeMarker() => 42; }
    public static ITag<string> Make() => new Tag();
}
