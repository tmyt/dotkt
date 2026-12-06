namespace kotlin.coroutines
{
    internal sealed class RestrictsSuspension : System.Attribute { }
}

namespace ScopeCase
{
    [kotlin.coroutines.RestrictsSuspension]
    internal sealed class SuspendReceiver { }

    [kotlin.coroutines.RestrictsSuspension]
    public sealed class ForeignSuspendReceiver { }
}
