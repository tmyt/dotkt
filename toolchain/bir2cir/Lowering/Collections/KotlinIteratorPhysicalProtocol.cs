using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// The adapter's storage and calls share the selected physical iterator ABI.
sealed class KotlinIteratorPhysicalProtocol
{
    const string Iterator = "kotlin.collections.Iterator";
    delegate BirCallInstance Slot(IBirExpression receiver);

    readonly Slot _hasNext, _next;
    internal TypeNode.Fqn Carrier { get; }

    KotlinIteratorPhysicalProtocol(TypeNode.Fqn carrier, Slot hasNext, Slot next)
        => (Carrier, _hasNext, _next) = (carrier, hasNext, next);

    internal static Lazy<KotlinIteratorPhysicalProtocol> Prepare(ReferenceMetadataIndex refs,
        IReadOnlyList<BirFileDeclaration> roots, IReadOnlyDictionary<string, string> localCarriers) => new(() => {
        if (localCarriers == null) return FromReference(refs);
        var types = roots.SelectMany(root => root.Types.OrEmpty());
        // Runtime mode decides how to emit this output, not which module owns
        // Iterator. Only an actual declaration here selects the local protocol.
        var declaration = types.SingleOrDefault(type => type.Name.OrDefault() == Iterator);
        if (declaration == null) return FromReference(refs);
        if (!localCarriers.TryGetValue(Iterator, out var local))
            throw new InvalidOperationException("The locally declared Iterator has no selected carrier");
        return FromLocal(declaration, types.Single(type => type.Name.OrDefault() == local));
    });

    static KotlinIteratorPhysicalProtocol FromLocal(IBirTypeDeclaration declaration, IBirTypeDeclaration carrier)
    {
        var owner = new TypeNode.Fqn(carrier.Name.Value);
        Slot Select(string member)
        {
            var source = declaration.Methods.OrEmpty().Single(method => method.DeclarationSourceName.OrDefault() == member
                && !method.Static.OrDefault() && method.Params.OrEmpty().Length == 0 && method.TypeParams.OrEmpty().Length == 0);
            var identity = FBoundStarProjectionErasure.ExistentialSlotIdentity(source.DeclarationId.Value, declaration.Name.Value);
            var slot = carrier.Methods.OrEmpty().Single(method => method.DeclarationId.OrDefault() == identity);
            return receiver => new BirCallInstance {
                OwnerType = BirGraphValue.CopyType(owner), Virtual = true, Method = slot.Name,
                LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(slot),
                Recv = OptionalField<IBirExpression>.Of(receiver), Args = Array.Empty<IBirExpression>(),
                Sig = slot.Params.Value.Select(FunctionSignatureIdentity.SignatureType).Select(BirGraphValue.CopyType).ToArray(),
                Ret = BirGraphValue.CopyType(slot.Ret.Value),
            };
        }
        return new(owner, Select("hasNext"), Select("next"));
    }

    static KotlinIteratorPhysicalProtocol FromReference(ReferenceMetadataIndex refs)
    {
        var semantic = refs.SelectedStdlibKotlinType(Iterator, [new TypeNode.Tv("type", 0)]);
        if (!refs.TryReferenceExistentialCarrier(semantic, out var carrier))
            throw new InvalidOperationException("Iterator declaration has no existential physical owner");
        Slot Select(string member)
        {
            var declaration = refs.SelectedStdlibProtocolMethod(semantic, member);
            if (!refs.TryStarProjectionMember(semantic, null, 0, 0, declaration, null,
                    out var owner, out var name, out var signature, out _, out var ret, out var selection)
                || owner.Name != carrier.Name || refs.LinkAssemblyName(owner.DeclarationAssembly) != carrier.Assembly)
                throw new InvalidOperationException($"Iterator member {member} has no selected existential physical slot");
            var target = new SelectedKotlinInstance(carrier, selection.Slot, name);
            return receiver => target.Call(OptionalField<IBirExpression>.Of(receiver),
                signature.Select(BirGraphValue.CopyType).ToArray(), [], BirGraphValue.CopyType(ret));
        }
        return new(carrier, Select("hasNext"), Select("next"));
    }

    internal IBirExpression HasNext(IBirExpression receiver, TypeNode result) => Adapt(_hasNext(receiver), result);
    internal IBirExpression Next(IBirExpression receiver, TypeNode result) => Adapt(_next(receiver), result);

    static IBirExpression Adapt(BirCallInstance call, TypeNode result)
    {
        return call.Ret.Value.Equals(result) ? call : new BirCast {
            Type = BirGraphValue.CopyType(result), E = OptionalField<IBirExpression>.Of(call),
        };
    }
}
