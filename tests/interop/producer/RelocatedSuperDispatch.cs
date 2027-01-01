namespace NativeSuperDispatch;

public class RelocatedSuperBase<T>
{
    public virtual int Pick(T value) => 1;
    public virtual int Pick(string text) => 2;

    protected virtual int PickProtected(T value) => 3;
    protected virtual int PickProtected(string text) => 4;

    public virtual int Size { get; set; } = 5;
    public virtual int SizeOf<U>(U item) where U : class => 6;
}

public class RelocatedMiddle<T>(T value) : RelocatedSuperBase<string>
{
    public virtual T Read() => value;
}
