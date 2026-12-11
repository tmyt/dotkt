// Namesakes of the core Task runtime. The consumer's suspend members still bridge through the core assembly's
// Task/Task<T>/TaskCompletionSource<T>: the runner awaits LocalTextSink.load as a real Task<string>.
namespace System.Threading.Tasks
{
    public class Task { }
    public class Task<TResult> { }
    public class TaskCompletionSource<TResult> { }
}
