using System;
using System.Runtime.CompilerServices;

// An awaitable that hands its continuation to the test, which decides when and on which thread it runs before
// OnCompleted returns.
namespace CallbackAwaitable;

public sealed class Callback : INotifyCompletion
{
    private readonly Action<Action> _register;
    public Callback(Action<Action> register) => _register = register;
    public Callback GetAwaiter() => this;
    public bool IsCompleted => false;
    public void GetResult() { }
    public void OnCompleted(Action continuation) => _register(continuation);
}
