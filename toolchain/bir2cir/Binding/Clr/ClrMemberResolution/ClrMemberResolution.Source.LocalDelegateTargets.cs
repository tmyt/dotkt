using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using static SelectedLocalStaticCallable;

static partial class ClrMemberResolution
{
    static Dictionary<string, List<BirFunctionDeclaration>> SourceLocalDelegateOwners(IReadOnlyList<BirFileDeclaration> roots)
    {
        var owners = new Dictionary<string, List<BirFunctionDeclaration>>(StringComparer.Ordinal);
        void Add(string owner, BirFunctionDeclaration[] methods)
        {
            if (!owners.TryGetValue(owner, out var declarations)) owners[owner] = declarations = new();
            declarations.AddRange(methods);
        }
        foreach (var root in roots)
        {
            if (root.FileClass.HasValue && root.Methods.HasValue) Add(root.FileClass.Value, root.Methods.Value);
            foreach (var type in root.Types.OrEmpty())
                if (type.Name.HasValue && type.Methods.HasValue) Add(type.Name.Value, type.Methods.Value);
        }
        return owners;
    }

    internal static void ResolveLocalDelegateTargetsSource(IReadOnlyList<BirFileDeclaration> roots,
        ReferenceMetadataIndex references)
    {
        references = references ?? throw new ArgumentNullException(nameof(references));
        var owners = SourceLocalDelegateOwners(roots);
        var localTypes = owners.Keys.ToHashSet(StringComparer.Ordinal);
        var declarations = owners.SelectMany(entry => entry.Value.Select(method => (Owner: entry.Key, Method: method))).ToArray();
        var byOccurrence = declarations.Where(entry => entry.Method.LocalMethodDefinition != null)
            .ToLookup(entry => (entry.Owner, entry.Method.LocalMethodDefinition!), entry => entry.Method);
        var byId = declarations.Where(entry => entry.Method.DeclarationId.HasValue)
            .ToLookup(entry => (entry.Owner, entry.Method.DeclarationId.Value), entry => entry.Method);
        void Walk(BirGraphValue node)
        {
            if (node is IBirExecutablePayload) return;
            node.VisitOwnChildSlots((_, role, slot) => {
                if (role != BirGenericFrameRole.FrozenSourceFact) Walk(slot.Value);
            });
            var view = SourceLocalTarget(node);
            if (view == null || view.Owner is not TypeNode.Fqn owner || view.MethodArguments.Any(type => type == null)) return;
            var declaration = node.LocalMethodDefinition is { } occurrence
                ? byOccurrence[(owner.Name, occurrence)].SingleOrDefault()
                : node.DeclarationIdentityFact.OrDefault() is { } id
                    ? byId[(owner.Name, id)].SingleOrDefault() : null;
            if (declaration == null || !declaration.Params.HasValue
                || declaration.TypeParams.OrEmpty().Length != view.MethodArguments.Length) return;
            var parameters = declaration.Params.Value.Select(parameter => parameter.Type.OrDefault()).ToArray();
            if (parameters.Any(type => type == null)) return;
            var ownerArguments = owner.Args ?? Array.Empty<TypeNode>();
            if (declaration.Params.Value.Any(parameter => parameter.FunctionSignatureType.HasValue))
                WriteSourceCalleeParameters(node, declaration.Params.Value.Select(FunctionSignatureIdentity.SignatureType).ToArray());
            // Only ldftn constructors name the method declaration itself.
            // Ordinary calls keep their caller-frame parameter descriptor.
            if (node is BirNewDelegate direct) direct.Sig = parameters.Select(BirGraphValue.CopyType).ToArray();
            else if (node is BirNewBoundDelegate bound) bound.Sig = parameters.Select(BirGraphValue.CopyType).ToArray();
            if (view.Arguments != null && parameters.Length == view.Arguments.Length)
                for (var index = 0; index < parameters.Length; index++)
                    MarkDelegateSlot((BirGraphValue)view.Arguments[index], CloseDelegateArgumentSlot(parameters[index],
                        ownerArguments, view.MethodArguments), references, localTypes);
        }
        foreach (var root in roots) Walk(root);
    }

    sealed record SourceLocalTargetView(TypeNode Owner, TypeNode[] MethodArguments, IBirExpression[] Arguments);

    // The inventory groups current local MethodDefs by physical owner name.
    // Establish that the use belongs to this module before consulting it.
    static SourceLocalTargetView SourceLocalTarget(BirGraphValue node) => node switch {
        BirNewDelegate call when !call.MemberRef.HasValue && IsLocalOwner(call.CalleeOwner.OrDefault())
            => new(call.CalleeOwner.OrDefault(), call.TypeArgs.OrEmpty(), null),
        BirNewBoundDelegate call when !call.MemberRef.HasValue
            && IsLocalOwner(call.CalleeOwner.OrDefault()) && IsLocalOwner(call.OwnerType.OrDefault())
            => new(call.CalleeOwner.OrDefault() ?? call.OwnerType.OrDefault(), call.TypeArgs.OrEmpty(), null),
        BirCallStatic call when !call.MemberRef.HasValue && !call.ExternalMember.HasValue && !call.NativeMethodKey.HasValue
            && IsLocalOwner(call.CalleeOwner.OrDefault()) && IsLocalOwner(call.Owner.OrDefault()) && IsLocalOwner(call.OwnerType.OrDefault())
            => new(call.CalleeOwner.OrDefault() ?? call.Owner.OrDefault() ?? call.OwnerType.OrDefault(), call.TypeArgs.OrEmpty(), call.Args.OrDefault()),
        BirCallInstance call when !call.MemberRef.HasValue && !call.ExternalMember.HasValue && !call.NativeMethodKey.HasValue
            && IsLocalOwner(call.OwnerType.OrDefault())
            => new(call.OwnerType.OrDefault(), call.TypeArgs.OrEmpty(), call.Args.OrDefault()),
        BirConstrainedCall call when (call.Target.SelectsKotlin || call.Target.LocalDefinition != null)
            && IsLocalOwner(call.Iface.OrDefault())
            => new(call.Iface.OrDefault(), call.TypeArgs.OrEmpty(), call.Args.OrDefault()),
        // Initial binding deliberately excludes newClosure; physical delegate
        // adaptation runs later, after Unit/void and native slots are final.
        _ => null,
    };

    static void WriteSourceCalleeParameters(BirGraphValue node, TypeNode[] signature)
    {
        switch (node) {
            case BirNewDelegate value: value.CalleeParams = signature; break;
            case BirNewBoundDelegate value: value.CalleeParams = signature; break;
            case BirCallStatic value: value.CalleeParams = signature; break;
            case BirCallInstance value: value.CalleeParams = signature; break;
            case BirConstrainedCall value: value.CalleeParams = signature; break;
        }
    }
}
