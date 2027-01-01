#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using scoped.returncarrier;

Task unit = DefaultProducerKt.producerUnit();
Task<String> text = DefaultProducerKt.producerText();
await unit;
if ((await text).number != 37)
    throw new System.InvalidOperationException("C# did not observe the result of the Kotlin suspend bridge");

CompletionInterface<CompletionRoot> throughInterface = new InterfaceCompletion<CompletionRoot>();
CompletionClass<CompletionRoot> throughClass = new ClassCompletion();
var leaf = new CompletionLeaf();
var pause = ConsumerKt.completionPause();
// Exercise the compiler's projected Task slots directly, including the
// independent storage upper bound. This is not the ordinary CLR API.
Task<object> fromInterface = throughInterface.completeProjected<CompletionLeaf, CompletionLeaf,
    CompletionLeaf, CompletionLeaf, CompletionRoot, CompletionRoot, CompletionRoot>(leaf, pause);
Task<object> fromClass = throughClass.completeProjected<CompletionLeaf, CompletionLeaf,
    CompletionLeaf, CompletionLeaf, CompletionRoot, CompletionRoot, CompletionRoot>(leaf, pause);
if (!Equals(await fromInterface, "interface") || !Equals(await fromClass, "class"))
    throw new System.InvalidOperationException("The selected CLR class/interface completion did not dispatch to the Kotlin override");

// The CLR caller supplies one type argument and a standard Task callback.
await CheckCompletion("interface", callback => throughInterface.complete<CompletionLeaf>(leaf, callback));
await CheckCompletion("class", callback => throughClass.complete<CompletionLeaf>(leaf, callback));

int sinkPauses = 0;
CompletionSink<CompletionRoot> sink = ConsumerKt.completionSink(leaf);
CompletionSink<CompletionRoot> retained = ConsumerKt.retainCompletionSink(sink);
Func<CompletionSink<CompletionRoot>, CompletionSink<CompletionRoot>> retain = ConsumerKt.retainCompletionSink;
var queue = new System.Collections.Generic.Queue<CompletionRoot>();
CompletionSink<CompletionRoot> queued = ConsumerKt.enqueueSink(sink, queue);
CompletionSink<CompletionRoot>? optional = ConsumerKt.optionalSink(sink);
if (retain.Method.GetParameters()[0].ParameterType != typeof(CompletionSink<CompletionRoot>)
    || !ReferenceEquals(sink, retained) || !ReferenceEquals(sink, optional) || ConsumerKt.optionalSink(null) != null
    || !ReferenceEquals(sink, queued) || queue.Dequeue() is not CompletionLeaf)
    throw new InvalidOperationException("The typed Kotlin boundary must preserve the original sink");
var registry = new SinkRegistry(ConsumerKt.completionSink(leaf));
registry["target"] = sink;
CompletionSink<CompletionRoot> saved = registry["target"];
if (!ReferenceEquals(sink, saved))
    throw new InvalidOperationException("A typed getter and a virtual setter must share one CLR indexer");
Task fromSink = sink.accept<CompletionLeaf>(leaf, () =>
{
    Interlocked.Increment(ref sinkPauses);
    return Task.CompletedTask;
});
await fromSink.WaitAsync(TimeSpan.FromSeconds(15));
if (Volatile.Read(ref sinkPauses) != 1)
    throw new InvalidOperationException("The Kotlin sink must invoke its callback exactly once");

// Cross back into Kotlin so its selected cold class/interface call, not
// the public Task entry above, must dispatch to the native core.
var nativeClass = new NativeClass(leaf);
var nativeInterface = new NativeInterface(leaf);
var nativeSink = new NativeSink(leaf);
await CheckCompletion("native class", callback => ConsumerKt.completeFromKotlin(nativeClass, leaf, callback));
await CheckCompletion("native interface", callback => ConsumerKt.completeFromKotlin(nativeInterface, leaf, callback));
await ConsumerKt.acceptFromKotlin(nativeSink, leaf).WaitAsync(TimeSpan.FromSeconds(15));
if (nativeClass.Calls != 1 || nativeInterface.Calls != 1 || nativeSink.Calls != 1)
    throw new InvalidOperationException("Each selected native core must run exactly once");

static async Task CheckCompletion(string expected, Func<Func<Task>, Task<object>> complete)
{
    var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    int calls = 0;
    var pending = complete(() => { Interlocked.Increment(ref calls); return gate.Task; });
    if (pending.IsFaulted || pending.IsCanceled)
        await pending;
    if (pending.IsCompleted || Volatile.Read(ref calls) != 1)
        throw new InvalidOperationException($"{expected}: expected one callback suspended on the gate");
    gate.SetResult();
    if (!Equals(await pending.WaitAsync(TimeSpan.FromSeconds(15)), expected) || Volatile.Read(ref calls) != 1)
        throw new InvalidOperationException($"{expected}: wrong completion or repeated callback");
}

sealed class NativeClass(CompletionLeaf expectedValue) : CompletionClass<CompletionRoot>
{
    public int Calls { get; private set; }

    protected override async Task<object> completeCore<U>(
        U value, Func<Task> pause, Func<U, Func<Task>, Task<object>> implementation)
    {
        if (typeof(U) != typeof(CompletionLeaf) || !ReferenceEquals(value, expectedValue))
            throw new InvalidOperationException("The class core lost the material type or value");
        Calls++;
        if (!Equals(await base.completeCore(value, pause, implementation), "base"))
            throw new InvalidOperationException("The class core did not reach the authored Kotlin body");
        return "native class";
    }
}

sealed class NativeInterface(CompletionLeaf expectedValue) : CompletionInterface<CompletionRoot>
{
    public int Calls { get; private set; }

    async Task<object> CompletionInterface<CompletionRoot>.completeCore<U>(
        U value, Func<Task> pause, Func<U, Func<Task>, Task<object>>? implementation)
    {
        if (typeof(U) != typeof(CompletionLeaf) || !ReferenceEquals(value, expectedValue) || implementation is not null)
            throw new InvalidOperationException("The interface core lost the material value or got an unexpected default body");
        Calls++;
        await pause();
        return "native interface";
    }
}

sealed class NativeSink(CompletionLeaf expectedValue) : CompletionSink<CompletionRoot>
{
    public int Calls { get; private set; }

    Task CompletionSink<CompletionRoot>.acceptCore<U>(
        U value, Func<Task> pause, Func<U, Func<Task>, Task>? implementation)
    {
        if (!ReferenceEquals(value, expectedValue) || implementation is not null)
            throw new InvalidOperationException("The native sink lost the input or got an unexpected default body");
        Calls++;
        return Task.CompletedTask;
    }
}
