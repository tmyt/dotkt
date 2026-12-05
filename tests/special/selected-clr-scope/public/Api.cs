namespace ScopeCase;

public interface IValue { int Read(); }
public class Slot<T> { }
public class Node : Slot<string> { }
public delegate int Callback(int value);
public enum Mode { Default = 42 }

public static class Factory
{
    public static int Field = 42;
    public static Node Make() => new();
    public static int Invoke(Callback callback) => callback(41);
    public static int ReadMode(Mode mode = Mode.Default) => (int)mode;
    public static bool IsNodeType(object type) => ReferenceEquals(typeof(Node), type);
    public static bool IsNodeAttribute(object declaring, string method) =>
        ((System.Runtime.CompilerServices.IteratorStateMachineAttribute)
            System.Attribute.GetCustomAttribute(((System.Type)declaring).GetMethod(method),
                typeof(System.Runtime.CompilerServices.IteratorStateMachineAttribute))).StateMachineType == typeof(Node);
}
