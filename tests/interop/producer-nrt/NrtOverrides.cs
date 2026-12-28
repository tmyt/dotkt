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

public interface IInheritedLookup
{
    string Lookup(string key);
}

public class LookupBase
{
    // The source method is non-virtual. C# supplies the CLI slot in this
    // assembly without emitting an implementing MethodDef on JoinsLookup.
    public string Lookup(string? originalKey) => originalKey ?? "base lookup";
}

public class JoinsLookup : LookupBase, IInheritedLookup { }

public interface ILookupWithContext<T> { string Lookup(string key); }
public class JoinsLookupWithContext<T> : LookupBase, ILookupWithContext<T> { }

public interface IInheritedGenericLookup<T> where T : class
{
    string Search(T key);
}

public class GenericLookupBase<T> where T : class
{
    public virtual string Search(T? originalKey) => originalKey?.ToString() ?? "base generic search";
}

public class JoinsGenericLookup : GenericLookupBase<string>, IInheritedGenericLookup<string> { }
public class OpenLookup<T> : GenericLookupBase<T>, IInheritedGenericLookup<T> where T : class { }

public class Triple<T, U, V> { }

public interface INestedLookup<T> where T : class
{
    string Find(Triple<T, string, string?> key);
}

public class NestedLookupBase
{
    public virtual string Find(Triple<Invariant<string>, string, string?> key) => "nested";
}

public class ConflictingNestedLookupBase
{
    public virtual string Find(Triple<Invariant<string>, string?, string?> key) => "conflicting nested";
}

public class JoinsCompatibleNestedLookup : NestedLookupBase, INestedLookup<Invariant<string>> { }
#pragma warning disable CS8614
public class JoinsConflictingNestedLookup : ConflictingNestedLookupBase, INestedLookup<Invariant<string>> { }
#pragma warning restore CS8614

public class JoinsReconciledDescription : Wrapper, IDescription { }

public abstract class AbstractDescription
{
    public abstract string Describe(string? name);
}
public abstract class JoinsAbstractDescription : AbstractDescription, IDescription { }

public class AmbiguousLookupBase<T> where T : class
{
    public virtual string Search(T? key) => "generic";
    public virtual string Search(string? key) => "string";
}
#pragma warning disable CS1956
public class JoinsAmbiguousLookup : AmbiguousLookupBase<string>, IInheritedGenericLookup<string> { }
#pragma warning restore CS1956

public interface IIndexLookup
{
    string this[string key] { get; set; }
}

public class IndexLookupBase
{
    private string text = "index";
    public virtual string this[string? key]
    {
        get => text;
        set => text = value;
    }
}

public class JoinsIndexLookup : IndexLookupBase, IIndexLookup { }

public interface ICompatibleDescription
{
    string? Describe(string? name);
}

public class JoinsCompatibleDescription : UnrelatedDescription, ICompatibleDescription { }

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
    public string Read(object[] value) => value is null ? "implicit" : "object";
#pragma warning restore CS8767
}

public interface IValueReader<T> { void Read(T? value); }
public class ValueReader<T> : IValueReader<T> where T : struct
{
    public virtual void Read(T value) { }
}

public interface IKeyed { void Key(int key, string? text); }
public class KeyedBase<T> : IKeyed
{
#pragma warning disable CS8767
    public virtual void Key(int key, string text) { }
#pragma warning restore CS8767
    public virtual void Key(T key, string text) { }
}
public class KeyedMiddle<T> : KeyedBase<T>
{
    public override void Key(T key, string text) { }
}
public class KeyedLeaf : KeyedMiddle<int>
{
    public override void Key(int key, string text) { }
}

public interface ITag { void Tag(string? value); }
public class TagAttribute : System.Attribute, ITag
{
#pragma warning disable CS8767
    public virtual void Tag(string value) { }
#pragma warning restore CS8767
}

public class LegacyComparer : System.Collections.IComparer, System.Collections.Generic.IComparer<string>
{
#pragma warning disable CS8767
    public int Compare(object x, object y) => 1;
#pragma warning restore CS8767
    public int Compare(string? x, string? y) => 2;
}

internal interface IHiddenDescription : IDescription
{
    string? IDescription.Describe(string name) => "default";
}
public class ClassOverridesHiddenDescription : IHiddenDescription
{
    public virtual string Describe(string? name) => "class";
}
public interface IAlternateDescription
{
    string? Describe(string name);
}
public class JoinsHiddenDescription : UnrelatedDescription, IHiddenDescription, IAlternateDescription { }
