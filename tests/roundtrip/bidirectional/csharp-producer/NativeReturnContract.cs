namespace NativeReturnContract;

public abstract class ResultBase
{
    public abstract object Fetch();
}

public interface IResult
{
    object Fetch();
}

public interface ICallbackResult
{
    System.Func<object> Callback();
}
