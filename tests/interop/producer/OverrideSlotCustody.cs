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
