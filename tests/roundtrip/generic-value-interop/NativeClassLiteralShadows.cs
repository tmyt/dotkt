namespace InheritedGenericOwners
{
    internal class GenericBridge<T> { }
}

namespace roundtrip.consumer
{
    internal class NativeLiteralShadow<T> { }
}

namespace DotKt.Runtime.CompilerServices
{
    // Captured calls in the consumer must bind to the selected stdlib.
    public static class StarProjectionRuntimeKt { }
    public sealed class StarProjectionType { }
    public sealed class StarProjectionMethod { }
}
