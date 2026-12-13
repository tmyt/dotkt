using System.Runtime.CompilerServices;
using System.Threading.Tasks;

namespace AwaitProtocolContract
{
    public class ProtectedAwaitable
    {
        protected TaskAwaiter<string> GetAwaiter() => Task.FromResult("protected").GetAwaiter();
    }

    public sealed class DifferentCompletion
    {
        public TaskAwaiter<string> GetAwaiter() => Task.FromResult("plain").GetAwaiter();
        public Task<int> ConfigureAwait(bool flag) => Task.FromResult(42);
    }

    public sealed class WrongReceiver
    {
        public TaskAwaiter<string> GetAwaiter() => Task.FromResult("plain").GetAwaiter();
        public Configured<string> ConfigureAwait(bool flag) => new();
    }

    public sealed class Configured<T> { }

    public static class ConfiguredExtensions
    {
        public static TaskAwaiter<string> GetAwaiter(this Configured<int> value) =>
            Task.FromResult("wrong").GetAwaiter();
    }

    public sealed class IncompatibleClassConstraint
    {
        public TaskAwaiter<string> GetAwaiter() => Task.FromResult("plain").GetAwaiter();
        public ReferenceView<int> ConfigureAwait(bool flag) => new();
    }

    public sealed class IncompatibleInterfaceConstraint
    {
        public TaskAwaiter<string> GetAwaiter() => Task.FromResult("plain").GetAwaiter();
        public NominalView<string> ConfigureAwait(bool flag) => new();
    }

    public sealed class IncompatibleConstructorConstraint
    {
        public TaskAwaiter<string> GetAwaiter() => Task.FromResult("plain").GetAwaiter();
        public ConstructibleView<PrivateConstructor> ConfigureAwait(bool flag) => new();
    }

    public sealed class DependentReferenceConstraint<T, U> where T : U where U : class
    {
        public TaskAwaiter<string> GetAwaiter() => Task.FromResult("plain").GetAwaiter();
        public ReferenceView<T> ConfigureAwait(bool flag) => new();
    }

    public interface IAwaiterRequired { }
    public sealed class PrivateConstructor { private PrivateConstructor() { } }
    public sealed class ReferenceView<T> { }
    public sealed class NominalView<T> { }
    public sealed class ConstructibleView<T> { }

    public static class ConstrainedExtensions
    {
        public static TaskAwaiter<string> GetAwaiter<T>(this ReferenceView<T> value) where T : class =>
            Task.FromResult("reference").GetAwaiter();
        public static TaskAwaiter<string> GetAwaiter<T>(this NominalView<T> value) where T : IAwaiterRequired =>
            Task.FromResult("nominal").GetAwaiter();
        public static TaskAwaiter<string> GetAwaiter<T>(this ConstructibleView<T> value) where T : new() =>
            Task.FromResult("constructible").GetAwaiter();
    }
}
