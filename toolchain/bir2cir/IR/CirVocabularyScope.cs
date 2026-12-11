using DotKt.Bir;
using DotKt.Toolchain;

// The last bir2cir step on physical types before CIR projection. kotc scopes every imported classifier and bir2cir
// selects every referenced declaration with its assembly, so a type node without one is either a declaration of the
// module being compiled, an ECMA primitive token, or compiler vocabulary: a spelling the compiler itself authored for
// the compile stdlib (`kotlin.Unit`, `DotKt.Runtime.CompilerServices.*`) or the target platform (`System.Type`,
// `System.Collections.Generic.List`1`). Vocabulary takes its assembly here, read only from those configured
// assemblies (ReferenceMetadataIndex.VocabularyDefinition), so ilemit never resolves an unscoped name. A spelling
// that only another reference declares has lost its scope upstream; reading it fails.
sealed class CirVocabularyScope(ReferenceMetadataIndex refs, IReadOnlySet<string> emitted)
{
    readonly Dictionary<(string Name, int Arity), TypeNode.Fqn> scoped = new();

    internal TypeNode Apply(TypeNode type) => type switch
    {
        null => null,
        TypeNode.Fqn fqn => Scope(fqn),
        TypeNode.Array array => array with { Elem = Apply(array.Elem) },
        TypeNode.Nullable nullable => nullable with { Of = Apply(nullable.Of) },
        TypeNode.Oblivious oblivious => oblivious with { Of = Apply(oblivious.Of) },
        TypeNode.ByRef byRef => byRef with { Of = Apply(byRef.Of) },
        TypeNode.Ptr pointer => pointer with { Of = Apply(pointer.Of) },
        TypeNode.Mod modifier => modifier with { M = Apply(modifier.M), Of = Apply(modifier.Of) },
        TypeNode.Projection projection => projection with { Of = Apply(projection.Of) },
        TypeNode.Fn fn => fn with { Ret = Apply(fn.Ret), Params = fn.Params?.Select(Apply).ToArray(),
            Recv = fn.Recv == null ? null : Apply(fn.Recv), Ctx = fn.Ctx?.Select(Apply).ToArray() },
        TypeNode.FnPtr pointer => pointer with { Ret = Apply(pointer.Ret), Params = pointer.Params.Select(Apply).ToArray() },
        _ => type,
    };

    TypeNode.Fqn Scope(TypeNode.Fqn type)
    {
        var args = type.Args?.Select(Apply).ToArray();
        var applied = args == null ? type : type with { Args = args };
        if (type.DeclarationAssembly != null || type.ProducerRelative == true || IsLocalOrPrimitive(type.Name)) return applied;
        var arity = args?.Length ?? 0;
        if (!scoped.TryGetValue((type.Name, arity), out var head))
        {
            var definition = refs.VocabularyDefinition(type.Name, arity);
            scoped[(type.Name, arity)] = head = definition == null ? null : refs.ScopedTypeNode(definition);
        }
        return head == null ? applied : head with { Args = args, Classifier = type.Classifier };
    }

    bool IsLocalOrPrimitive(string name) => emitted.Contains(name) || refs.IsLocalEmittedTypeName(name)
        || name == "void" || ExactReferenceTypeName.IsPrimitiveName(
            ((TypeNode.Fqn)BirTypeLowering.CanonicalPhysicalSlotType(new TypeNode.Fqn(name))).Name);
}
