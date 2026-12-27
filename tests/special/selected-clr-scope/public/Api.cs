namespace ScopeCase;

[kotlin.coroutines.RestrictsSuspension]
public class RestrictedReceiver
{
    public RestrictedReceiverAwaiter GetAwaiter() => new();
}
public sealed class InheritedRestrictedReceiver : RestrictedReceiver { }
public sealed class RestrictedReceiverAwaiter : System.Runtime.CompilerServices.INotifyCompletion
{
    public bool IsCompleted => false;
    public int GetResult() => 49;
    public void OnCompleted(System.Action continuation) => continuation();
}

public interface IValue { int Read(); }
public interface ISource<out T> { T Produce(); }
public class Witness<T> { }
public interface ISelectedDefault
{
    int ReadDefault() => 51;
    int Value => 52;
    int get_Collision() => 53;
    public sealed int get_ClosedCollision() => 54;
}
public interface IProjectedDefault<T>
{
    int Value => 55;
}
public class Slot<T>
{
    public virtual T ReadValue(T value) => value;
    public string ReadTag() => "public slot";
    public string Tag => "public property";
}
public interface NativeParcel<T> { T ReadParcel(); }
sealed class Parcel : NativeParcel<string>
{
    public string ReadParcel() => "public parcel";
}
public class Node : Slot<string>
{
    public virtual string ReadText(string value) => "public:" + value;
}
public abstract class NodeSource { public abstract Node Current { get; } }
public interface IBound { }
public interface IConstrained { string Read<T>() where T : IBound; }
public sealed class BoundValue : IBound { }
public interface IOwnerConstrained<T> where T : Slot<string>
{
    int ReadOwner<U>() where U : T, IBound;
}
public sealed class BoundNode : Node, IBound { }
public delegate Node Transform(Node value);
public delegate int Callback(int value);
[System.Flags]
public enum Mode { Default = 42 }

public static class Factory
{
    public static int Field = 42;
    public static Node Make() => new();
    public static kotlin.ranges.IntRange MakeRangeNamesake() => new();
    public static NativeParcel<string> MakeParcel() => new Parcel();
    public static int Invoke(Callback callback) => callback(41);
    public static bool VerifyDefault(ISelectedDefault value) =>
        value.ReadDefault() == 51 && value.Value == 52 && value.get_Collision() == 53
        && value.get_ClosedCollision() == 54;
    public static bool VerifyProjectedDefault(object value) =>
        value is IProjectedDefault<object> projected && projected.Value == 55;
    public static int ReadOwner(IOwnerConstrained<Node> value) => value.ReadOwner<BoundNode>();
    public static bool Verify(NodeSource source, Transform transform, IConstrained constrained)
    {
        var node = source.Current;
        if (node is null || !ReferenceEquals(node, transform(node))) return false;
        try { _ = constrained.Read<BoundValue>(); return false; }
        catch (System.InvalidOperationException error) { return error.Message == "selected override"; }
    }
    public static int ReadMode(Mode mode = Mode.Default) => (int)mode;
    public static bool IsNodeType(object type) => ReferenceEquals(typeof(Node), type);
    public static bool IsNodeAttribute(object declaring, string method) =>
        ((System.Runtime.CompilerServices.IteratorStateMachineAttribute)
            System.Attribute.GetCustomAttribute(((System.Type)declaring).GetMethod(method),
                typeof(System.Runtime.CompilerServices.IteratorStateMachineAttribute))).StateMachineType == typeof(Node);
}
