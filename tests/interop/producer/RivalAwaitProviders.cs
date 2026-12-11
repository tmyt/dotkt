using System;
using System.Runtime.CompilerServices;

// The second provider for ../producer-nrt's RivalAwaitable.Pending<T> (see RivalAwaitProviders.cs there).
namespace RivalAwaitSecond
{
    public static class SecondAwaitExtensions
    {
        public static RivalAwaitable.TaggedAwaiter<T> GetAwaiter<T>(this RivalAwaitable.Pending<T> pending) =>
            new(pending.Value, "second");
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
}
