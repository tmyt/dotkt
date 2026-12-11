namespace kotlin.coroutines
{
    internal sealed class RestrictsSuspension : System.Attribute { }
    internal interface CoroutineContext { }
}

namespace kotlin.coroutines.cancellation
{
    internal sealed class CancellationException { }
}

namespace ScopeCase
{
    [kotlin.coroutines.RestrictsSuspension]
    internal sealed class SuspendReceiver { }

    [kotlin.coroutines.RestrictsSuspension]
    public sealed class ForeignSuspendReceiver { }
}
