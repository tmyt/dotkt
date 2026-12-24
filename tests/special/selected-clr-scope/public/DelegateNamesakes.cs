namespace System
{
    public class MulticastDelegate { }
    public delegate TResult Func<in T, out TResult>(T input);
}

namespace DotKt.Runtime.CompilerServices
{
    public delegate TResult KFunc<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10,
        T11, T12, T13, T14, T15, T16, T17, TResult>(T1 input);
}

namespace ScopeCase
{
#pragma warning disable CS0436 // This base is a regular class, not the core delegate TypeDef.
    public class CallbackBase : System.MulticastDelegate
    {
        public int Value => 42;
    }
#pragma warning restore CS0436

    public static class NativeCallbackFactory
    {
#pragma warning disable CS0436 // Deliberately return this assembly's own nominal delegate.
        public static System.Func<int, int> Create() => value => value + 35;
#pragma warning restore CS0436
    }

    public sealed class NativeCallbackSource<T>
    {
#pragma warning disable CS0436 // Use the nominal delegate from the same assembly as the source.
        public readonly System.Func<int, int> Transform = value => value * 6;
        public System.Func<int, int> Callback() => NativeCallbackFactory.Create();
#pragma warning restore CS0436
    }
}
