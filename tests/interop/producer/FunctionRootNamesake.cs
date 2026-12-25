namespace kotlin;

public interface Function { }

public static class ForeignFunctionFactory
{
    private sealed class Implementation : Function { }
    public static Function Typed() => new Implementation();
    public static object Erased() => new Implementation();
}
