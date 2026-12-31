public sealed class GlobalProbe
{
    public int Value => 1;
}

namespace kotlin
{
    public sealed class FunctionMeter<T>
    {
        public int invoke() => 42;
    }
}

// Together with Probe.StructConstraintBox, exercise owner constraints from two package workers.
public sealed class GlobalStructOwner<T> where T : struct
{
    public T? Optional(T value) => value;
}

public static class GlobalWidgetExtensions
{
    public static int GlobalBump(this Probe.Widget widget, int value) => widget.Add(value) + 2;
}

// These distinct packages share a virtual index; lookup affects parameter nullability in both.
namespace OverrideProjection.First
{
    public abstract class Base { public abstract string Describe(string value); }
    public sealed class Derived : Base { public override string Describe(string? value) => value ?? ""; }
}
namespace OverrideProjection.Second
{
    public sealed class Derived : First.Base { public override string Describe(string? value) => value ?? ""; }
}

namespace PropertySlots
{
    // The first is a real short-name declaration. The second makes the
    // projected attribute's full name ambiguous to unmodified K2.
    public sealed class Occupied { }
    public sealed class AmbiguousAttribute { }
}
