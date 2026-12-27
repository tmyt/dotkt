using System.Reflection;
using DotKt.Bir;

sealed partial class TargetRuntimeCapabilities
{
    internal sealed record InstanceLeaf(MemberRefNode Reference, string Dispatch);
    internal sealed record VectorLikeEncoding(InstanceLeaf RuntimeType, InstanceLeaf ElementType, MemberRefNode Allocate);
    internal sealed record SingleTargetEncoding(InstanceLeaf Operation, bool UsesInvocationList);

    VectorLikeEncoding vectorLike;
    SingleTargetEncoding singleTarget;

    internal VectorLikeEncoding VectorLike() => vectorLike ??= BindVectorLike();
    internal SingleTargetEncoding DelegateSingleTarget() => singleTarget ??= BindDelegateSingleTarget();

    VectorLikeEncoding BindVectorLike()
    {
        var array = RequireRuntimeType("System.Array");
        var type = RequireRuntimeType("System.Type");
        var obj = RequireRuntimeType("System.Object");
        var count = RequireRuntimeType("System.Int32");
        var getType = RequireMethod(obj, "GetType", type, instance: true, []);
        var factory = ScopedMethod(array, "CreateInstanceFromArrayType", array, instance: false, [type, count]);
        if (factory != null)
            return new(Instance(getType), null, Reference(factory));

        var getElementType = RequireMethod(type, "GetElementType", type, instance: true, []);
        factory = RequireMethod(array, "CreateInstance", array, instance: false, [type, count]);
        return new(Instance(getType), Instance(getElementType), Reference(factory));
    }

    SingleTargetEncoding BindDelegateSingleTarget()
    {
        var owner = RequireRuntimeType("System.Delegate");
        var boolean = RequireRuntimeType("System.Boolean");
        var getters = owner.GetProperties(DeclaredInstance).Where(property => property.Name == "HasSingleTarget"
            && property.GetIndexParameters().Length == 0 && property.GetMethod is { IsPublic: true } getter
            && HasReturn(getter, boolean) && HasSignature(getter, CallingConventions.Standard | CallingConventions.HasThis, []))
            .Select(property => property.GetMethod).Take(2).ToArray();
        return getters is [var selected]
            ? new(Instance(selected), UsesInvocationList: false)
            : new(Instance(RequireMethod(owner, "GetInvocationList", owner.MakeArrayType(), instance: true, [])), UsesInvocationList: true);
    }

    Type RequireRuntimeType(string name) => references.ResolveRefTypeIn(name, RuntimeScope)
        ?? throw new InvalidOperationException($"bir2cir: missing stdlib runtime contract type '{name}' in {RuntimeScope}");

    static MethodInfo RequireMethod(Type owner, string name, Type result, bool instance, Type[] parameters)
        => ScopedMethod(owner, name, result, instance, parameters)
        ?? throw new InvalidOperationException($"bir2cir: missing stdlib runtime contract member '{owner.FullName}.{name}'");

    static MethodInfo ScopedMethod(Type owner, string name, Type result, bool instance, Type[] parameters)
    {
        var flags = instance ? DeclaredInstance : BindingFlags.Static | BindingFlags.Public | BindingFlags.DeclaredOnly;
        var convention = CallingConventions.Standard | (instance ? CallingConventions.HasThis : 0);
        var methods = owner.GetMethods(flags).Where(method =>
            method.Name == name && HasSignature(method, convention, parameters) && HasReturn(method, result)).Take(2).ToArray();
        return methods is [var selected] ? selected : null;
    }

    MemberRefNode Reference(MethodInfo selected)
        => ClrMemberReferences.MetadataDeclaration(references, selected, references.ScopedTypeNode(selected.DeclaringType));

    InstanceLeaf Instance(MethodInfo selected) => new(Reference(selected), selected.IsVirtual ? "callvirt" : "call");
}
