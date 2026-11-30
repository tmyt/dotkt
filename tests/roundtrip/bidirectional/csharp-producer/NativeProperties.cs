namespace BidirectionalInterop;

public interface ICaptionMethod
{
    string get_Caption();
}

public abstract class CaptionBase
{
    public virtual string Caption => "base";
}

public abstract class NativePropertyBase : CaptionBase
{
    public abstract System.IComparable Item { get; set; }
    protected virtual int ProtectedValue => 1;
    public int ReadProtected() => ProtectedValue;
}
