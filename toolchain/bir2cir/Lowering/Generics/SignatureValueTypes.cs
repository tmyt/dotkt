using System.Linq;
using DotKt.Bir;

// Signature modifiers and explicit array bounds distinguish metadata declarations, never CLR stack values.
// Preserve the original signature for linkage; use this projection only in value-flow analysis.
static class SignatureValueTypes
{
    // The ECMA void signature atom has no declaring assembly. A scoped
    // nominal declaration with the same spelling still carries a value.
    internal static bool IsVoid(TypeNode type) => type is TypeNode.Fqn {
        Name: "void" or "System.Void", Args: null, DeclarationAssembly: null, ProducerRelative: not true, LocalDefinition: not true,
    };

    internal static bool IsUnitOrVoid(TypeNode type) =>
        IsVoid(type) || BirTypeLowering.IsKotlinUnitToken(type);

    // Receiver binding uses the value's type, independently of whether the
    // invocation later needs its address. A managed pointer is not the owner.
    internal static TypeNode Receiver(TypeNode result) => result is TypeNode.ByRef address ? address.Of : result;

    internal static TypeNode Of(TypeNode type) => type switch
    {
        TypeNode.Mod modifier => Of(modifier.Of),
        TypeNode.Fqn named when named.Args != null => named with { Args = named.Args.Select(Of).ToArray() },
        TypeNode.Nullable nullable => new TypeNode.Nullable(Of(nullable.Of)),
        TypeNode.Oblivious oblivious => new TypeNode.Oblivious(Of(oblivious.Of)),
        TypeNode.Array array => new TypeNode.Array(Of(array.Elem), array.Rank, array.SzArray),
        TypeNode.ByRef reference => new TypeNode.ByRef(Of(reference.Of)),
        TypeNode.Ptr pointer => new TypeNode.Ptr(Of(pointer.Of)),
        TypeNode.Projection projection => new TypeNode.Projection(projection.Variance, Of(projection.Of)),
        TypeNode.Fn function => new TypeNode.Fn(function.Suspend, Of(function.Ret), function.Params.Select(Of).ToArray(),
            function.Recv == null ? null : Of(function.Recv), function.Clr, function.Ctx?.Select(Of).ToArray()),
        _ => type,
    };
}
