namespace ScopeTag;

public interface IMark { }
public interface ITag<T> where T : IMark { }

public static class TagApi
{
    public static bool HasTag<T>(object value) where T : IMark => value is ITag<T>;
}
