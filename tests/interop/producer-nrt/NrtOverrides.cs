namespace NrtOverrides;

public abstract class Base
{
    public abstract string Describe(string name);
    public abstract string Required(string name);
    public abstract object Make(string name);
    public abstract string this[string name] { get; }
    public string Describe(int number) => number.ToString();
}

public class Wrapper : Base
{
    public override string Describe(string? name) => name ?? "missing";
    public override string Required(string name) => name;
    public override string Make(string? name) => name ?? "made";
    public override string this[string? name] => name ?? "indexed";
}

public class Invariant<T> { }

public abstract class GenericBase<T> where T : class
{
    public abstract string Choose(T name, int index);
    public abstract string Choose(int index, T? name);
    public abstract int Count(Invariant<T?> value);
}
public abstract class Intermediate<U> : GenericBase<U> where U : class { }
public class GenericWrapper : Intermediate<string>
{
    public override string Choose(string? name, int index) => name ?? "first";
    public override string Choose(int index, string? name) => name ?? "second";
    // The CLR slot is invariant even when its reference annotations disagree.
#pragma warning disable CS8610
    public override int Count(Invariant<string> value) => 1;
#pragma warning restore CS8610
}

public interface IDescription
{
    string? Describe(string name);
}

public class InterfaceWrapper : IDescription
{
    public virtual string Describe(string? name) => name ?? "missing";
    public string Describe(int number) => number.ToString();
}

public class InterfaceOverride : InterfaceWrapper
{
    public override string Describe(string? name) => name ?? "overridden";
}

public class UnrelatedDescription
{
    public virtual string Describe(string? name) => "base";
}

public class JoinsDescription : UnrelatedDescription, IDescription { }

public class JoinedDescriptionOverride : JoinsDescription
{
    public override string Describe(string? name) => "joined override";
}

public interface IGenericDescription<T> where T : class
{
    string Render(Invariant<T?> value);
}

public interface IStringDescription : IGenericDescription<string> { }

public class GenericInterfaceWrapper : IStringDescription
{
#pragma warning disable CS8614
    public virtual string Render(Invariant<string> value) => "generic";
#pragma warning restore CS8614
}

public interface IArrayDescription<T> where T : class
{
    string Read(T[]? value);
}

public class MixedInterfaceWrapper : IArrayDescription<string>, IArrayDescription<object>
{
    string IArrayDescription<string>.Read(string[]? value) => "explicit";
    public virtual string Read(string[] value) => "separate";
#pragma warning disable CS8767
    public virtual string Read(object[] value) => value is null ? "implicit" : "object";
#pragma warning restore CS8767
}
