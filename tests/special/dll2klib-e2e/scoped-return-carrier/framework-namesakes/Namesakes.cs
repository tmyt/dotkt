namespace System.Threading.Tasks
{
    public sealed class Task {}
    public sealed class Task<T> {}
    public sealed class TaskCompletionSource<T> {}
}

namespace System.Runtime.CompilerServices
{
    public struct TaskAwaiter<T> {}
}

namespace System.Threading
{
    public readonly struct CancellationToken {}
}

namespace System
{
    public class OperationCanceledException {}
}
