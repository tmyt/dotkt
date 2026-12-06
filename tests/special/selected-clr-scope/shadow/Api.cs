namespace ScopeCase;

internal interface ISource<T> { T Produce(); }
internal interface Witness<T> { }
internal interface IValue { int Read(); }
internal interface ISelectedDefault
{
    int ReadDefault() => -51;
    int Value => -52;
}
internal class Slot<T>
{
    public virtual int ReadValue(int value) => value - 42;
    public string ReadTag() => "shadow slot";
    public string Tag => "shadow property";
}
internal class Node : Slot<string>
{
    public virtual int ReadText(int value) => value - 42;
}
internal abstract class NodeSource { public abstract Node Current { get; } }
internal interface IBound { }
internal delegate int Callback(int value);
internal enum Mode { Default = -1 }
// Match both the ordinary and nullable-representation slots of Authored's emitted TypeDef.
internal class Authored<T, TNullable>(T value)
{
    public T get_value() => value;
    public T read() => value;
}
internal static class Factory
{
    public static int Field = -42;
    public static Node Make() => new();
    public static int Invoke(Callback callback) => callback(-42);
    public static int ReadMode(Mode mode = Mode.Default) => (int)mode;
}
internal static class CallablesKt
{
    public static int increment(int value) => -100;
    public static int increment(string value) => -200;
}
public class ReferenceAnchor { }
