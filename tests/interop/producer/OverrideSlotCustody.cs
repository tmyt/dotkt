#nullable enable
namespace OverrideSlotCustody;

// An overridable member with a same-name overload whose CLR parameter differs only by the
// declaration the frontend selected; the override must bind the selected MethodDef.
public class OverloadedBase
{
    public virtual string Accept(object value) => "base-object";
    public virtual string Accept(string value) => "base-string";
    public string CallObject(object value) => Accept(value);
    public string CallString(string value) => Accept(value);
}

// An intermediate base redeclares the same name with `new`; the Kotlin override selects
// the intermediate's own slot, never the hidden root slot.
public class HiddenRoot
{
    public virtual string Describe() => "root";
    public string CallRoot() => Describe();
}
public class HidingMiddle : HiddenRoot
{
    public new virtual string Describe() => "middle";
    public string CallMiddle() => Describe();
}

// A generic base whose overloads are distinguished only by nullability of a type argument position.
public class NullableOverloads<T> where T : class
{
    public virtual string Take(T value) => "base-T";
    public virtual string Take(int? value) => "base-int?";
    public virtual string Take(int value) => "base-int";
    public string CallT(T value) => Take(value);
    public string CallNullable(int? value) => Take(value);
    public string CallInt(int value) => Take(value);
}

public interface IRepeatedDefaults<T>
{
    int Read() => typeof(T) == typeof(int) ? 11 : 12;
    int Value { get => DefaultState<T>.Value; set => DefaultState<T>.Value = value; }
}

internal static class DefaultState<T>
{
    internal static int Value;
}

public class RepeatedDefaults : IRepeatedDefaults<int>, IRepeatedDefaults<string>
{
    int IRepeatedDefaults<string>.Read() => 22;

    public string InvokeDefaults()
    {
        var ints = (IRepeatedDefaults<int>)this;
        var strings = (IRepeatedDefaults<string>)this;
        ints.Value = 31;
        strings.Value = 32;
        return $"{ints.Read()}:{strings.Read()}:{ints.Value}:{strings.Value}";
    }

    public string InvokeValuesInOrder()
    {
        var ints = (IRepeatedDefaults<int>)this;
        var strings = (IRepeatedDefaults<string>)this;
        ints.Value = 41;
        var first = $"{ints.Value}:{strings.Value}";
        strings.Value = 42;
        return $"{first}:{ints.Value}:{strings.Value}";
    }
}

public interface IHandler<T> { int Handle(T value); }
public class PublicHandlers : IHandler<int>, IHandler<string>
{
    public virtual int Handle(int value) => 11;
    public virtual int Handle(string value) => 22;
    public int InvokeHandlers() => 100 * ((IHandler<int>)this).Handle(42)
        + ((IHandler<string>)this).Handle("x");
}

public interface IReader<T> { int Read() => 10; }
public class GenericHandlers<T> : IReader<T>, IReader<System.Collections.Generic.List<T>>
{
    public virtual int Read() => 20;
    public int InvokeReaders() => 100 * ((IReader<T>)this).Read()
        + ((IReader<System.Collections.Generic.List<T>>)this).Read();
}

public class GenericDefaults<T> : IReader<int>, IReader<System.Collections.Generic.List<T>>
{
    public int InvokeReaders() => 100 * ((IReader<int>)this).Read()
        + ((IReader<System.Collections.Generic.List<T>>)this).Read();
}
