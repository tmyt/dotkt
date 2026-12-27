public abstract class ComparisonArrayObserver
{
    public int Calls { get; private set; }
    public object Last { get; private set; }

    protected int Inspect(object value)
    {
        Calls++;
        Last = value;
        return ((System.Array)value).GetValue(0) is null ? 0 : 1;
    }
}

public sealed class ExactComparisonArrayObserver : ComparisonArrayObserver, System.IComparable<object>, System.IComparable
{
    int System.IComparable<object>.CompareTo(object value) => Inspect(value);
    int System.IComparable.CompareTo(object value) => throw new System.InvalidOperationException("The typed comparison selected the raw slot");
}

public class RawComparisonArrayObserver : ComparisonArrayObserver, System.IComparable
{
    int System.IComparable.CompareTo(object value) => Inspect(value);
}

public sealed class ReflectiveComparisonArrayObserver : ComparisonArrayObserver, System.IComparable<System.Array>
{
    int System.IComparable<System.Array>.CompareTo(System.Array value) => Inspect(value);
    public int CompareTo(System.Array value) => throw new System.InvalidOperationException("The interface comparison selected the public namesake");
}
