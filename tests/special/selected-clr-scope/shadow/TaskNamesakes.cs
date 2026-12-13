// Namesakes of the core Task runtime and the root continuation's cancellation types. The consumer's suspend members
// still bridge through the core assembly's Task/Task<T>/TaskCompletionSource<T>: the runner awaits LocalTextSink.load
// as a real Task<string>, and the consumer's suspend main drains through the core Task<T>.
namespace System.Threading.Tasks
{
    public class Task { }
    public class Task<TResult> { }
    public class TaskCompletionSource<TResult> { }
}

namespace System
{
    public class OperationCanceledException { }
}

namespace System.Runtime.CompilerServices
{
    public struct TaskAwaiter<T> { }
}

namespace System.Threading
{
    public struct CancellationToken { }
}
