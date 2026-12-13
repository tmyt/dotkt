using System;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

// One awaitable, awaited only through extension GetAwaiter methods declared in TWO assemblies: this one and
// ../producer (RivalAwaitSecond). Each provider publishes its own `await` bridge; Kotlin's imports pick one, and the
// lowering must bind the provider the selected bridge names rather than whichever assembly is searched first.
namespace RivalAwaitable
{
    public sealed class ConfiguredBySeparateProvider
    {
        public TaskAwaiter<string> GetAwaiter() => Task.FromResult("direct").GetAwaiter();
        public RivalAwaitContracts.ConfiguredAwaitView ConfigureAwait(bool capture) => new("external provider");
    }

    public sealed class Pending<T>
    {
        public readonly T Value;
        public Pending(T value) => Value = value;
    }

    public readonly struct TaggedAwaiter<T> : INotifyCompletion
    {
        private readonly T _value;
        private readonly string _tag;
        public TaggedAwaiter(T value, string tag) { _value = value; _tag = tag; }
        public bool IsCompleted => true;
        public string GetResult() => _tag + ":" + _value;
        public void OnCompleted(Action continuation) => continuation();
    }
}

namespace RivalAwaitFirst
{
    public static class FirstAwaitExtensions
    {
        public static RivalAwaitable.TaggedAwaiter<T> GetAwaiter<T>(this RivalAwaitable.Pending<T> pending) =>
            new(pending.Value, "first");
    }
}
