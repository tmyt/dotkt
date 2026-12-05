using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// The adapter's storage and calls share the selected physical iterator ABI.
sealed class KotlinIteratorPhysicalProtocol
{
    const string Iterator = "kotlin.collections.Iterator";
    sealed record Slot(string Name, TypeNode[] Signature, TypeNode Return, string ReferencedId = null);

    readonly Slot _hasNext, _next;
    internal TypeNode.Fqn Carrier { get; }

    KotlinIteratorPhysicalProtocol(TypeNode.Fqn carrier, Slot hasNext, Slot next)
        => (Carrier, _hasNext, _next) = (carrier, hasNext, next);

    internal static Lazy<KotlinIteratorPhysicalProtocol> Prepare(ReferenceMetadataIndex refs,
        IReadOnlyList<BirFileDeclaration> roots, IReadOnlyDictionary<string, string> localCarriers) => new(() => {
        if (localCarriers == null) return FromReference(refs);
        if (!localCarriers.TryGetValue(Iterator, out var local))
            throw new InvalidOperationException("The stdlib output has no local iterator carrier");
        var types = roots.SelectMany(root => root.Types.OrEmpty());
        IBirTypeDeclaration Definition(string name) => types.Single(type => type.Name.OrDefault() == name);
        return FromLocal(Definition(Iterator), Definition(local));
    });

    static KotlinIteratorPhysicalProtocol FromLocal(IBirTypeDeclaration declaration, IBirTypeDeclaration carrier)
    {
        Slot Select(string member)
        {
            var source = declaration.Methods.OrEmpty().Single(method => method.DeclarationSourceName.OrDefault() == member
                && !method.Static.OrDefault() && method.Params.OrEmpty().Length == 0 && method.TypeParams.OrEmpty().Length == 0);
            var identity = FBoundStarProjectionErasure.ExistentialSlotIdentity(source.DeclarationId.Value, declaration.Name.Value);
            var slot = carrier.Methods.OrEmpty().Single(method => method.DeclarationId.OrDefault() == identity);
            return new(slot.Name.Value, slot.Params.Value.Select(FunctionSignatureIdentity.SignatureType).ToArray(), slot.Ret.Value);
        }
        return new(new TypeNode.Fqn(carrier.Name.Value), Select("hasNext"), Select("next"));
    }

    static KotlinIteratorPhysicalProtocol FromReference(ReferenceMetadataIndex refs)
    {
        var semantic = refs.SelectedStdlibKotlinType(Iterator, [new TypeNode.Tv("type", 0)]);
        if (!refs.TryReferenceExistentialCarrier(semantic, out var carrier))
            throw new InvalidOperationException("Iterator declaration has no existential physical owner");
        Slot Select(string member)
        {
            if (!refs.TryStarProjectionMember(semantic, member, null, 0, [], 0, null,
                    out var owner, out var name, out var signature, out _, out var ret, out var selection)
                || owner.Name != carrier.Name || refs.LinkAssemblyName(owner.DeclarationAssembly) != carrier.Assembly
                || selection.Slot == null)
                throw new InvalidOperationException($"Iterator member {member} has no selected existential physical slot");
            return new(name, signature, ret, selection.Slot);
        }
        return new(carrier, Select("hasNext"), Select("next"));
    }

    internal IBirExpression CallSource(IBirExpression receiver, string member, TypeNode result)
    {
        var slot = member switch { "hasNext" => _hasNext, "next" => _next, _ => throw new ArgumentOutOfRangeException(nameof(member)) };
        var call = new BirCallInstance {
            OwnerType = BirGraphValue.CopyType(Carrier), Virtual = true,
            Recv = OptionalField<IBirExpression>.Of(receiver), Method = slot.Name,
            Sig = slot.Signature.Select(BirGraphValue.CopyType).ToArray(), Ret = BirGraphValue.CopyType(slot.Return),
            Args = Array.Empty<IBirExpression>(),
        };
        if (slot.ReferencedId != null) call.DeclarationId = slot.ReferencedId;
        return slot.Return.Equals(result) ? call : new BirCast {
            Type = BirGraphValue.CopyType(result), E = OptionalField<IBirExpression>.Of(call),
        };
    }
}
