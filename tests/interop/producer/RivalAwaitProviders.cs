using System;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

// The second provider for ../producer-nrt's RivalAwaitable.Pending<T> (see RivalAwaitProviders.cs there).
namespace RivalAwaitSecond
{
    public static class SecondAwaitExtensions
    {
        public static RivalAwaitable.TaggedAwaiter<T> GetAwaiter<T>(this RivalAwaitable.Pending<T> pending) =>
            new(pending.Value, "second");

        public static TaskAwaiter<string> GetAwaiter(this RivalAwaitContracts.ConfiguredAwaitView view) =>
            Task.FromResult(view.Value).GetAwaiter();
    }
}

namespace RivalAwaitFrames
{
    public sealed class Pending<A, B>
    {
        public B Value { get; }
        public Pending(B value) => Value = value;
    }

    public sealed class ArrayPending<T>
    {
        public T Value { get; }
        public ArrayPending(T value) => Value = value;
    }

    public static class AwaitExtensions
    {
        public static TaskAwaiter<X> GetAwaiter<X, Y>(this Pending<Y, X> pending) =>
            Task.FromResult(pending.Value).GetAwaiter();

        public static TaskAwaiter<T[]> GetAwaiter<T>(this ArrayPending<T> pending) =>
            Task.FromResult(new[] { pending.Value }).GetAwaiter();
    }
}

// A derived awaitable whose `new GetAwaiter()` hides the base one with a different awaiter: each static type awaits
// through its own declaration.
namespace HidingAwaitable
{
    public class BaseAwaitable
    {
        public BaseAwaiter GetAwaiter() => new();
    }

    public class DerivedAwaitable : BaseAwaitable
    {
        public new DerivedAwaiter GetAwaiter() => new();
    }

    public readonly struct BaseAwaiter : INotifyCompletion
    {
        public bool IsCompleted => true;
        public string GetResult() => "base";
        public void OnCompleted(Action continuation) => continuation();
    }

    public readonly struct DerivedAwaiter : INotifyCompletion
    {
        public bool IsCompleted => true;
        public string GetResult() => "derived";
        public void OnCompleted(Action continuation) => continuation();
    }

    public sealed class ExplicitCompletionAwaitable(int id)
    {
        public Awaiter GetAwaiter() => new(id);

        public struct Awaiter(int registration) : INotifyCompletion
        {
            private int _result;
            public bool IsCompleted => false;
            public int GetResult() => _result;

            public void OnCompleted(Action continuation) =>
                throw new InvalidOperationException("The public method is not the completion slot");

            void INotifyCompletion.OnCompleted(Action continuation)
            {
                int original = registration;
                _result = 42;
                continuation();
                if (registration != original)
                    throw new InvalidOperationException("A later await overwrote the active registration");
            }
        }
    }

    public interface IConfiguredAwaitableBase<T>
    {
        TaskAwaiter<T> GetAwaiter();
    }

    public interface IInheritedConfiguredAwaitable : IConfiguredAwaitableBase<string> { }

    public sealed class InheritedConfiguredAwaitable
    {
        public TaskAwaiter<string> GetAwaiter() => Task.FromResult("ordinary").GetAwaiter();
        public IInheritedConfiguredAwaitable ConfigureAwait(bool captureContext) => new Configured();

        private sealed class Configured : IInheritedConfiguredAwaitable
        {
            public TaskAwaiter<string> GetAwaiter() => Task.FromResult("inherited").GetAwaiter();
        }
    }

    // ConfigureAwait is overloaded; only ConfigureAwait(bool) is the capture control.
    public sealed class OverloadedConfigure
    {
        public LabelAwaiter GetAwaiter() => new("plain");
        public ConfiguredByOptions ConfigureAwait(int options) => new();
        public ConfiguredByFlag ConfigureAwait(bool captureContext) => new(captureContext);
    }

    public readonly struct ConfiguredByOptions
    {
        public LabelAwaiter GetAwaiter() => new("options");
    }

    public readonly struct ConfiguredByFlag
    {
        private readonly bool _captureContext;
        public ConfiguredByFlag(bool captureContext) => _captureContext = captureContext;
        public LabelAwaiter GetAwaiter() => new("flag:" + _captureContext);
    }

    public readonly struct LabelAwaiter : INotifyCompletion
    {
        private readonly string _label;
        public LabelAwaiter(string label) => _label = label;
        public bool IsCompleted => true;
        public string GetResult() => _label;
        public void OnCompleted(Action continuation) => continuation();
    }

    public sealed class ApplicableConfigured<T>
    {
        public T Value { get; }
        public ApplicableConfigured(T value) => Value = value;
    }

    public sealed class RivalConfiguredReceiver
    {
        public TaskAwaiter<string> GetAwaiter() => Task.FromResult("plain").GetAwaiter();
        public ApplicableConfigured<string> ConfigureAwait(bool captureContext) => new("applicable");
    }

    public static class RivalConfiguredExtensions
    {
        public static TaskAwaiter<T> GetAwaiter<T>(this ApplicableConfigured<T> value) =>
            Task.FromResult(value.Value).GetAwaiter();
        public static TaskAwaiter<string> GetAwaiter(this ApplicableConfigured<int> value) =>
            Task.FromResult("wrong").GetAwaiter();
    }

    public interface IConfiguredResult<out T> { }
    public abstract class ConfiguredResultBase { }
    public sealed class ConfiguredResult : ConfiguredResultBase, IConfiguredResult<string> { }
    public sealed class ConstrainedConfigured<T> { }

    public sealed class ConstrainedConfiguredReceiver
    {
        public TaskAwaiter<string> GetAwaiter() => Task.FromResult("plain").GetAwaiter();
        public ConstrainedConfigured<ConfiguredResult> ConfigureAwait(bool captureContext) => new();
    }

    public static class ConstrainedConfiguredExtensions
    {
        public static TaskAwaiter<string> GetAwaiter<T>(this ConstrainedConfigured<T> value)
            where T : ConfiguredResultBase, IConfiguredResult<object>, new() =>
            Task.FromResult("constrained").GetAwaiter();
    }

    public static class InapplicableConfiguredExtensions
    {
        public static TaskAwaiter<string> GetAwaiter<T>(this ConstrainedConfigured<T> value) where T : IDisposable =>
            Task.FromResult("wrong constraint").GetAwaiter();
    }

    public sealed class ConfigurablePending<T>
    {
        public PendingConfiguredView<T> ConfigureAwait(bool captureContext) => new();
    }

    public sealed class PendingConfiguredView<T> { }

    public static class ConfigurablePendingExtensions
    {
        public static TaskAwaiter<string> GetAwaiter<T>(this ConfigurablePending<T> value) where T : ConfiguredResultBase =>
            Task.FromResult("plain extension").GetAwaiter();
        public static TaskAwaiter<string> GetAwaiter<T>(this PendingConfiguredView<T> value) where T : ConfiguredResultBase =>
            Task.FromResult("open constraint").GetAwaiter();
    }

    public interface IConfiguredPair<A, B> : IConfiguredAwaitableBase<B> { }

    public sealed class ConfigurablePair<A, B>(B direct, B configured)
    {
        public B Direct => direct;
        public IConfiguredPair<A, B> ConfigureAwait(bool captureContext) => new Configured(configured);

        private sealed class Configured(B value) : IConfiguredPair<A, B>
        {
            public TaskAwaiter<B> GetAwaiter() => Task.FromResult(value).GetAwaiter();
        }
    }

    public static class ConfigurablePairExtensions
    {
        public static TaskAwaiter<B> GetAwaiter<B, A>(this ConfigurablePair<A, B> pending) =>
            Task.FromResult(pending.Direct).GetAwaiter();
    }

    public sealed record NominalAwaitResult(string Label);

    public sealed class NominalConfiguredResult
    {
        public TaskAwaiter<NominalAwaitResult> GetAwaiter() => Task.FromResult(new NominalAwaitResult("direct")).GetAwaiter();
        public ConfiguredTaskAwaitable<NominalAwaitResult> ConfigureAwait(bool capture) =>
            Task.FromResult(new NominalAwaitResult("nominal configured")).ConfigureAwait(capture);
    }

    public sealed class DependentConfiguredView<T> { }
    public sealed class BaseConstrainedPending<T, U> where T : U where U : ConfiguredResultBase
    {
        public TaskAwaiter<string> GetAwaiter() => Task.FromResult("plain").GetAwaiter();
        public DependentConfiguredView<T> ConfigureAwait(bool capture) => new();
    }

    public static class AdditionalAwaitExtensions
    {
        public static TaskAwaiter<int> GetAwaiter(this int value) => Task.FromResult(value + 37).GetAwaiter();
        public static TaskAwaiter<string> GetAwaiter(this string value) => Task.FromResult(value + "-selected").GetAwaiter();
        public static TaskAwaiter<string> GetAwaiter<T>(this DependentConfiguredView<T> view) where T : class =>
            Task.FromResult("concrete reference bound").GetAwaiter();
    }
}
