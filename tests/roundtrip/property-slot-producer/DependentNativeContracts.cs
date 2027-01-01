namespace RoundtripDependentNative;

public interface IMarker<Tag> { }
public interface IMarkedStore<T> where T : IMarker<string> { T Read(); void Write(T item); }
public interface IKey<T> { }
public sealed class StringKey : IKey<string> { }
public static class Family { public interface IMark<Tag> { } }
public interface IJoined<T> where T : Family.IMark<string>, IMarker<string> { }
public interface ILeft { }
public class NativePairReader
{
    public virtual string Read<A,B>(A first, B second) where A : ILeft where B : ILeft => "native base";
    public virtual T Replace<T>(ref T slot, T next) where T : ILeft { var old = slot; slot = next; return old; }
    public virtual T Pick<T>(T item) where T : Base, ILeft => item;
    public virtual T PickSelf<T>(T item) where T : Base, IKey<T> => item;
    public virtual T PickOwner<T,U>(T item, U other) where T : Base, IKey<T> where U : NarrowLeft => item;
    public virtual B PickFrom<A,B>(System.Collections.Generic.Queue<A> items, B item) where A : Base where B : A => item;
    public virtual T Peek<T>(System.Collections.Generic.Queue<T> items) where T : RecursiveParent<T> => items.Peek();
    public virtual string Describe<T>(System.Collections.Generic.Queue<T> items) where T : Base => "native base";
}
public interface IRight { }
public interface IJointProof : ILeft, IRight { }
public readonly struct JointValue : IJointProof { }
public static class NullableListWriter
{
    public static void Append<X,Y>(X value, System.Collections.Generic.List<Y> items) where X : Y => items.Add(value);
    public static System.Collections.Generic.List<X> Empty<X,Y>() where X : Y => new();
}
public sealed class NullableListSink<T,Y> where T : Y
{
    public void Append<X>(X value, System.Collections.Generic.List<Y> items) where X : Y => items.Add(value);
}
public interface IJoinedValue<T> where T : ILeft, IRight { }
public sealed class ReferenceProduct<T> where T : class, ILeft, IRight { }
public sealed class NativeProduct<T> : IJoinedValue<T> where T : ILeft, IRight
{
    public NativeProduct() { }
    public NativeProduct(T value) { Value = value; }
    public T Value { get; }
}
public static class JoinedSlot
{
    public static T Exchange<T>(IMarkedStore<T> store, T next) where T : IMarker<string>
    {
        store.Write(next);
        return store.Read();
    }
    public static bool HasActualArgument(object product, object value) =>
        product.GetType().GetGenericArguments()[0] == value.GetType();
    public static bool IsValue<T>(object value) where T : ILeft, IRight => value is IJoinedValue<T>;
    public static bool Holds<T>(IJoinedValue<T> owner, object item) where T : ILeft, IRight =>
        owner != null && item is T;
}
public class Base { }
public class NarrowLeft : ILeft { }
public class RecursiveParent<T> where T : RecursiveParent<T> { }
public class RecursiveLeaf : RecursiveParent<RecursiveLeaf> { }
public class MarkedBase : Base, IMarker<string> { }
public class FixedJoint : Base, Family.IMark<string> { }
public class FixedSlotBase<A> where A : Base, Family.IMark<string>
{
    public bool UsesJoint() => typeof(A) == typeof(FixedJoint);
}
public class Selector
{
    public virtual NullableListSink<B, A> SelectRelation<A, B>(NullableListSink<A, A> repeated, NullableListSink<B, A> related)
        where A : Base, IMarker<string> where B : A => related;
    public int Visits { get; private set; }
    protected virtual T Visit<T>(T item, ref int count) where T : Base, IMarker<string>
    { count = ++Visits; return item; }
    public virtual T Choose<T>(T first, T last) where T : Base, IMarker<string> => first;
    public virtual Y Pair<X,Y>(X first, Y second) where X : Base, IMarker<string> where Y : Base, IMarker<string> => second;
    public virtual IKey<Y> Capture<X,Y>(X value, IKey<Y> key) where X : Base, IMarker<string> => key;
#nullable enable
    public void AppendNullable<X,Y>(X witness, System.Collections.Generic.List<Y> items, Y? value)
        where X : Base, IMarker<string> => items.Add(value!);
#nullable restore
    public virtual IKey<Y> Capture<X,Y>(X value, IKey<Y> key, ref int visits) where X : Base, IMarker<string>
    { visits++; return key; }
    public virtual T Apply<T>(T value, System.Action callback) where T : Base, IMarker<string>
    { callback(); return value; }
    public virtual T Apply<T>(T value, System.Action<int> callback) where T : Base, IMarker<string>
    { callback(42); return value; }
    public virtual T Choose<T>(T first, T last, ref int visits) where T : Base, IMarker<string>
    { visits++; return first; }
}
public sealed class Owner<Tag, T> where T : IMarker<Tag> { }
