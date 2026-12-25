using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ClrMemberResolution
{
    static Dictionary<string, IBirTypeDeclaration> LocalConstructorDefinitions(
        IReadOnlyList<BirFileDeclaration> roots)
    {
        var definitions = new Dictionary<string, IBirTypeDeclaration>(StringComparer.Ordinal);
        foreach (var root in roots)
            foreach (var type in root.Types.OrEmpty())
                if (type.Name.HasValue) definitions.Add(type.Name.Value, type);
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
            TypeNode[] useSiteSignature, string identity, bool delegation, string context)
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
            var ownerArguments = owner.Args ?? [];
            var ordinal = call switch {
                BirNew construction => construction.LocalCtorIndex,
                BirConstructor constructor => constructor.LocalCtorIndex,
                _ => default,
            };
            var selectedIndex = SelectedLocalConstructorIndex(target, identity, ordinal)
                ?? throw new InvalidOperationException($"bir2cir: {context} has no selected local constructor on '{owner.Name}'");
            var parameters = target.Ctors.Value[selectedIndex].Params.OrDefault();
            if (parameters?.Length != arguments.Length)
                throw new InvalidOperationException($"bir2cir: {context} disagrees with its selected local constructor on '{owner.Name}'");
            var parameterTypes = parameters.Select(parameter => parameter?.Type.OrDefault()).ToArray();
            switch (call)
            {
                case BirNew construction: construction.LocalCtorIndex = selectedIndex; break;
                case BirConstructor constructor: constructor.LocalCtorIndex = selectedIndex; break;
            }
            if (parameterTypes.All(type => type != null))
            {
                var targets = parameterTypes.Select(type => BirGraphValue.CopyType(ownerArguments.Length == 0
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
                                parameterTypes[index], ownerArguments, []), bindingReferences, bindingLocalTypes, metadataBuild);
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
                        constructor.DelegationDeclarationId.OrDefault(), true, $"this-delegation in {own.Name}");
                else if (baseType is { DeclarationAssembly: null }
                    && definitions.ContainsKey(baseType.Name) && constructor.BaseArgs.HasValue)
                    Bind(constructor, baseType, constructor.BaseArgs.Value, constructor.DelegationSig.OrDefault(),
                        constructor.DelegationDeclarationId.OrDefault(), true, $"base-delegation in {own.Name}");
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
                    construction.ConstructorDeclarationId.OrDefault(), false,
                    $"new {owner.Name}");
            if (node is BirAttribute { ConstructorDeclarationId.HasValue: true } attribute
                && attribute.Attr.OrDefault() is TypeNode.Fqn { DeclarationAssembly: null } attributeOwner
                && !attribute.MemberRef.IsPresent && !attribute.AttrAssembly.IsPresent
                && definitions.TryGetValue(attributeOwner.Name, out var attributeDeclaration))
            {
                attribute.LocalCtorIndex = SelectedLocalConstructorIndex(attributeDeclaration, attribute.ConstructorDeclarationId.Value, attribute.LocalCtorIndex).Value;
                attribute.ConstructorDeclarationId = default;
                attribute.AttrClr = default;
            }
            if (node is BirConstructorDefinition { ConstructorDeclarationId.HasValue: true } token)
            {
                if (token.Owner.OrDefault() is not TypeNode.Fqn { Args: null, DeclarationAssembly: null } tokenOwner
                    || !definitions.TryGetValue(tokenOwner.Name, out var definition))
                    throw new InvalidOperationException("bir2cir: projected constructor token lacks a local declaration owner");
                token.LocalCtorIndex = SelectedLocalConstructorIndex(definition, token.ConstructorDeclarationId.Value, token.LocalCtorIndex).Value;
                token.ConstructorDeclarationId = default;
            }
            if (node is BirConstructorDefinition { PendingCallableTarget.HasValue: true } constructorToken
                && constructorToken.PendingCallableTarget.Value is { Kind.Value: "kotlinConstructor" } target
                && CallableReferenceLowering.DeclaringOwner(target) is TypeNode.Fqn { DeclarationAssembly: null } declarationOwner
                && definitions.TryGetValue(declarationOwner.Name, out var selected))
            {
                constructorToken.Owner = new TypeNode.Fqn(selected.Name.Value);
                constructorToken.LocalCtorIndex = SelectedLocalConstructorIndex(selected, target.DeclarationId.Value);
                constructorToken.PendingCallableTarget = default;
            }
        }
        foreach (var root in roots) Walk(root);
    }
}
