using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ClrMemberResolution
{
    sealed record LocalConstructorCandidate(int Index, TypeNode[] Parameters,
        TypeNode[] DeclarationParameters);

    // Some generated constructions have not selected a constructor yet.
    // Once selected, neither open nor applied signatures may change that row.
    static LocalConstructorCandidate[] SelectLocalConstructors(
        IReadOnlyList<LocalConstructorCandidate> candidates, int argumentCount, TypeNode[] wanted,
        TypeNode[] ownerArguments, bool declarationSignature, bool closeOwnerFrame)
    {
        if (wanted == null || wanted.Length != argumentCount || wanted.Any(type => type == null)) return [];
        return candidates.Where(candidate => {
            if (candidate.Parameters == null || candidate.Parameters.Length != argumentCount) return false;
            var parameters = declarationSignature ? candidate.DeclarationParameters : candidate.Parameters;
            if (parameters.Any(type => type == null)) return false;
            return parameters.Select(type => closeOwnerFrame && ownerArguments.Length != 0
                    ? SupertypeGraph.SubstOwnerTvs(type, ownerArguments) : type)
                .Select(SupertypeGraph.TypeKey).SequenceEqual(wanted.Select(SupertypeGraph.TypeKey));
        }).ToArray();
    }

    static Dictionary<string, IBirTypeDeclaration> LocalConstructorDefinitions(
        IReadOnlyList<BirFileDeclaration> roots)
    {
        var definitions = new Dictionary<string, IBirTypeDeclaration>(StringComparer.Ordinal);
        foreach (var root in roots)
            foreach (var type in root.Types.OrEmpty())
                // Shared generated declarations can occur in multiple files.
                // Preserve the FIRST actual vector and its constructor ordinals.
                if (type.Name.HasValue) definitions.TryAdd(type.Name.Value, type);
        return definitions;
    }

    static int SelectedLocalConstructorIndex(IBirTypeDeclaration owner, string identity)
    {
        var constructors = owner.Ctors.OrEmpty();
        var selected = -1;
        for (var index = 0; index < constructors.Length; index++)
        {
            if (constructors[index].DeclarationId.OrDefault() != identity) continue;
            if (selected >= 0) throw new InvalidOperationException($"bir2cir: duplicate selected constructor '{identity}' on '{owner.Name.OrDefault()}'");
            selected = index;
        }
        return selected >= 0 ? selected : throw new InvalidOperationException(
            $"bir2cir: selected constructor '{identity}' is not declared on '{owner.Name.OrDefault()}'");
    }

    internal static int? SelectedLocalConstructorIndex(IBirTypeDeclaration owner, string identity, OptionalField<int> ordinal)
    {
        if (!ordinal.HasValue) return identity == null ? null : SelectedLocalConstructorIndex(owner, identity);
        var index = ordinal.Value;
        var constructors = owner.Ctors.OrEmpty();
        if ((uint)index >= (uint)constructors.Length ||
            identity != null && constructors[index].DeclarationId.OrDefault() != identity)
            throw new InvalidOperationException($"bir2cir: selected constructor ordinal {index} disagrees with '{owner.Name.OrDefault()}'");
        return index;
    }

    internal static void ResolveLocalConstructors(IReadOnlySet<string> bindingLocalTypes, ReferenceMetadataIndex bindingReferences, IReadOnlyList<BirFileDeclaration> roots,
        bool metadataBuild = false)
    {
        var definitions = LocalConstructorDefinitions(roots);

        void Bind(BirGraphValue call, TypeNode.Fqn owner, IBirExpression[] arguments,
            TypeNode[] useSiteSignature, TypeNode[] memberSignature, string identity, bool delegation, string context)
        {
            if (!definitions.TryGetValue(owner.Name, out var target) || !target.Ctors.HasValue) return;
            if (!delegation)
            {
                if (useSiteSignature == null)
                    throw new InvalidDataException($"bir2cir: malformed current `new` node for {context}: required `argTypes` is absent or is not an array");
                if (useSiteSignature.Length != arguments.Length)
                    throw new InvalidDataException($"bir2cir: malformed current `new` node for {context}: `argTypes` count {useSiteSignature.Length} does not match `args` count {arguments.Length}");
                for (var index = 0; index < useSiteSignature.Length; index++)
                    if (useSiteSignature[index] == null)
                        throw new InvalidDataException($"bir2cir: malformed current `new` node for {context}: `argTypes[{index}]` is not a structured Type node");
            }
            LocalConstructorCandidate Candidate(BirConstructor constructor, int index)
            {
                var parameters = constructor.Params.OrDefault();
                return new LocalConstructorCandidate(index,
                    parameters?.Select(parameter => parameter?.Type.OrDefault()).ToArray(),
                    parameters?.Select(parameter => parameter?.FunctionSignatureType.OrDefault()
                        ?? parameter?.Type.OrDefault()).ToArray());
            }
            var ownerArguments = owner.Args ?? [];
            var ordinal = call switch {
                BirNew construction => construction.LocalCtorIndex,
                BirConstructor constructor => constructor.LocalCtorIndex,
                _ => default,
            };
            LocalConstructorCandidate winner;
            if (SelectedLocalConstructorIndex(target, identity, ordinal) is int selectedIndex)
            {
                winner = Candidate(target.Ctors.Value[selectedIndex], selectedIndex);
                if (winner.Parameters?.Length != arguments.Length)
                    throw new InvalidOperationException($"bir2cir: {context} disagrees with its selected local constructor on '{owner.Name}'");
            }
            else
            {
                // A delegation signature uses the target's open frame. Only an unselected
                // use-site signature can match a constructor after closing that frame.
                var selected = SelectLocalConstructors(target.Ctors.Value.Select(Candidate).ToArray(),
                    arguments.Length, memberSignature ?? useSiteSignature, ownerArguments,
                    declarationSignature: memberSignature != null || delegation, closeOwnerFrame: memberSignature == null && !delegation);
                if (selected.Length != 1)
                    throw new InvalidOperationException($"bir2cir: {context} resolves to {selected.Length} exact local constructors on '{owner.Name}'");
                winner = selected[0];
            }
            switch (call)
            {
                case BirNew construction: construction.LocalCtorIndex = winner.Index; break;
                case BirConstructor constructor: constructor.LocalCtorIndex = winner.Index; break;
            }
            if (winner.Parameters.Length == arguments.Length && winner.Parameters.All(type => type != null))
            {
                var targets = winner.Parameters.Select(type => BirGraphValue.CopyType(ownerArguments.Length == 0
                    ? type : SupertypeGraph.SubstOwnerTvs(type, ownerArguments))).ToArray();
                if (useSiteSignature != null && useSiteSignature.Length == arguments.Length)
                    for (var index = 0; index < arguments.Length; index++)
                        if (useSiteSignature[index] is { } flowed && arguments[index] is { } argument
                            && CollectionViewFaces.IsViewSeam(flowed, targets[index]))
                            arguments[index] = new BirCast { Type = BirGraphValue.CopyType(targets[index]),
                                E = OptionalField<IBirExpression>.Of(argument) };
                switch (call)
                {
                    case BirNew construction:
                        construction.ArgTypes = targets;
                        // The old stamping consumer reads `args`, not the
                        // constructor declaration's thisArgs/baseArgs vectors.
                        for (var index = 0; index < arguments.Length; index++)
                            MarkDelegateSlot((BirGraphValue)arguments[index], CloseDelegateArgumentSlot(
                                winner.Parameters[index], ownerArguments, []), bindingReferences, bindingLocalTypes, metadataBuild);
                        break;
                    case BirConstructor constructor: constructor.DelegationSig = targets; break;
                }
            }
            switch (call)
            {
                case BirNew construction:
                    construction.MemberSignature = default;
                    construction.ConstructorDeclarationId = default;
                    break;
                case BirConstructor constructor: constructor.DelegationDeclarationId = default; break;
            }
        }

        // Delegation binding precedes the complete postorder construction walk.
        foreach (var type in definitions.Values)
        {
            var own = new TypeNode.Fqn(type.Name.Value);
            var baseType = type.Base.OrDefault() as TypeNode.Fqn;
            foreach (var constructor in type.Ctors.OrEmpty())
            {
                if (constructor.ThisArgs.HasValue)
                    Bind(constructor, own, constructor.ThisArgs.Value, constructor.DelegationSig.OrDefault(),
                        null, constructor.DelegationDeclarationId.OrDefault(), true, $"this-delegation in {own.Name}");
                else if (baseType is { DeclarationAssembly: null }
                    && definitions.ContainsKey(baseType.Name) && constructor.BaseArgs.HasValue)
                    Bind(constructor, baseType, constructor.BaseArgs.Value, constructor.DelegationSig.OrDefault(),
                        null, constructor.DelegationDeclarationId.OrDefault(), true, $"base-delegation in {own.Name}");
            }
        }

        void Walk(BirGraphValue node)
        {
            if (node is IBirExecutablePayload) return;
            node.VisitOwnChildSlots((_, role, slot) => {
                if (role != BirGenericFrameRole.FrozenSourceFact) Walk(slot.Value);
            });
            if (node is BirNew construction && construction.Type.OrDefault() is TypeNode.Fqn { DeclarationAssembly: null } owner
                && definitions.ContainsKey(owner.Name) && construction.Args.HasValue)
                Bind(construction, owner, construction.Args.Value, construction.ArgTypes.OrDefault(),
                    construction.MemberSignature.OrDefault(), construction.ConstructorDeclarationId.OrDefault(), false,
                    $"new {owner.Name}");
            if (node is BirAttribute { ConstructorDeclarationId.HasValue: true } attribute
                && attribute.Attr.OrDefault() is TypeNode.Fqn { DeclarationAssembly: null } attributeOwner
                && !attribute.MemberRef.IsPresent && !attribute.AttrAssembly.IsPresent
                && definitions.TryGetValue(attributeOwner.Name, out var attributeDeclaration))
            {
                attribute.LocalCtorIndex = SelectedLocalConstructorIndex(attributeDeclaration, attribute.ConstructorDeclarationId.Value);
                attribute.ConstructorDeclarationId = default;
                attribute.AttrClr = default;
            }
            if (node is BirConstructorDefinition { ConstructorDeclarationId.HasValue: true } token)
            {
                if (token.Owner.OrDefault() is not TypeNode.Fqn { Args: null, DeclarationAssembly: null } tokenOwner
                    || !definitions.TryGetValue(tokenOwner.Name, out var definition))
                    throw new InvalidOperationException("bir2cir: projected constructor token lacks a local declaration owner");
                token.LocalCtorIndex = SelectedLocalConstructorIndex(definition, token.ConstructorDeclarationId.Value);
                token.ConstructorDeclarationId = default;
            }
        }
        foreach (var root in roots) Walk(root);
    }
}
