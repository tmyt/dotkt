using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class InheritedMemberOwnerBinding
{
    // This is a current physical lookup, not the captured source-selection
    // catalog. Duplicate type names are last-wins; declaration IDs must be unique.
    sealed class PhysicalTypeDef : TypeShape
    {
        public IBirTypeDeclaration Declaration;
        public BirFunctionDeclaration[] Methods => Declaration.Methods.OrDefault();
    }

    readonly record struct PhysicalDeclaration(string Owner, BirFunctionDeclaration Method);

    // A call-specific view of existing facts. Writers only replace owned scalar
    // type facts; receiver, argument and registered descendant records never move.
    sealed record PhysicalUse(TypeNode.Fqn Owner, IBirExpression Receiver, bool Super,
        string DeclarationId, bool HasInstanceArguments, Action<TypeNode.Fqn> SetOwner,
        Action<TypeNode[]> SetSignature = null, Action<bool> SetVirtual = null);

    internal static void ApplyAll(IReadOnlyList<BirFileDeclaration> roots, ReferenceMetadataIndex refs)
    {
        var types = new Dictionary<string, PhysicalTypeDef>(StringComparer.Ordinal);
        foreach (var root in roots)
        foreach (var declaration in root.Types.OrEmpty())
        {
            var shape = SourceShape(declaration);
            if (shape?.Name == null) continue;
            types[shape.Name] = new PhysicalTypeDef { Name = shape.Name, Kind = shape.Kind,
                TypeParamCount = shape.TypeParamCount, Base = shape.Base, Interfaces = shape.Interfaces,
                Declaration = declaration };
        }
        var candidates = new Dictionary<string, List<PhysicalDeclaration>>(StringComparer.Ordinal);
        foreach (var type in types.Values)
        foreach (var method in type.Methods ?? Array.Empty<BirFunctionDeclaration>())
        {
            if (!method.DeclarationId.HasValue) continue;
            var id = method.DeclarationId.Value;
            if (!candidates.TryGetValue(id, out var rows)) candidates[id] = rows = new();
            rows.Add(new(type.Name, method));
        }
        var declarations = candidates.ToDictionary(pair => pair.Key,
            pair => pair.Value is [var unique] ? (PhysicalDeclaration?)unique : null, StringComparer.Ordinal);
        foreach (var root in roots) Walk(root, null);

        void Walk(BirGraphValue node, TypeNode.Fqn enclosing)
        {
            if (node is null or IBirExecutablePayload) return;
            if (node is IBirTypeDeclaration definition && SourceShape(definition)?.Name is string name
                && definition.Methods.HasValue && types.TryGetValue(name, out var type)
                && ReferenceEquals(type.Methods, definition.Methods.Value))
                enclosing = new(name, type.TypeParamCount == 0 ? null : Enumerable.Range(0, type.TypeParamCount)
                    .Select(index => (TypeNode)new TypeNode.Tv("type", index)).ToArray());
            if (node.LocalMethodDefinition == null && !HasSelectedPhysicalOwner(node) && PhysicalCall(node) is { } call)
            {
                BindPhysical(node, call, types, declarations, refs, enclosing);
                if (call.Owner != PhysicalCall(node)?.Owner)
                    ConstructedMemberReturnSubstitution.ApplyCall(node);
            }
            // The existing owner is preorder: enclosing declarations and a
            // receiver's original stamp are read before walking that receiver.
            node.VisitChildren(child => Walk(child, enclosing));
        }
    }

    static TypeNode[] CopyPhysicalSignature(IEnumerable<TypeNode> types) => types.Select(type => BirGraphValue.CopyType(type)).ToArray();

    static PhysicalUse PhysicalCall(BirGraphValue node)
    {
        switch (node)
        {
            case BirCallInstance call:
                return new(call.OwnerType.OrDefault() as TypeNode.Fqn, call.Recv.OrDefault(), call.Super.OrDefault(),
                    call.DeclarationId.OrDefault(), call.Args.HasValue,
                    owner => call.Target = call.Target.WithOwnerType(BirGraphValue.CopyType(owner)), sig => call.Sig = CopyPhysicalSignature(sig),
                    value => call.Virtual = value);
            case BirNewBoundDelegate call:
                return new(call.OwnerType.OrDefault() as TypeNode.Fqn, call.Recv.OrDefault(), false,
                    call.DeclarationId.OrDefault(), false,
                    owner => { call.OwnerType = BirGraphValue.CopyType(owner); call.CalleeOwner = BirGraphValue.CopyType(owner); },
                    sig => call.Sig = CopyPhysicalSignature(sig));
            case BirNativeInstance call:
                return Clr(call.Type.OrDefault(), call.Recv.OrDefault(), call.Super.OrDefault(), owner => call.Type = BirGraphValue.CopyType(owner));
            case BirBoundClrDelegate call:
                return Clr(call.ClrType.OrDefault(), call.Recv.OrDefault(), false, owner => call.ClrType = BirGraphValue.CopyType(owner));
            case BirPropertyGet call:
                return Clr(call.Type.OrDefault(), call.Recv.OrDefault(), call.Super.OrDefault(), owner => call.Type = BirGraphValue.CopyType(owner));
            case BirPropertySet call:
                return Clr(call.Type.OrDefault(), call.Recv.OrDefault(), call.Super.OrDefault(), owner => call.Type = BirGraphValue.CopyType(owner));
            case BirEventAdd call:
                return Clr(call.Type.OrDefault(), call.Recv.OrDefault(), false, owner => call.Type = BirGraphValue.CopyType(owner));
            case BirEventRemove call:
                return Clr(call.Type.OrDefault(), call.Recv.OrDefault(), false, owner => call.Type = BirGraphValue.CopyType(owner));
            default: return null;
        }
        static PhysicalUse Clr(TypeNode owner, IBirExpression receiver, bool super, Action<TypeNode.Fqn> setOwner)
            => new(owner as TypeNode.Fqn, receiver, super, null, false, setOwner);
    }

    static TypeNode.Fqn PhysicalReceiverStamp(IBirExpression receiver)
    {
        TypeNode stamp = null;
        if (receiver is BirGraphValue node)
            node.VisitOwnTypeFields((field, type) => { if (field == "sty") stamp = type; });
        return stamp as TypeNode.Fqn;
    }

    static void BindPhysical(BirGraphValue node, PhysicalUse call, Dictionary<string, PhysicalTypeDef> types,
        IReadOnlyDictionary<string, PhysicalDeclaration?> declarations, ReferenceMetadataIndex refs, TypeNode.Fqn enclosing)
    {
        if (call.Owner is not { } owner) return;
        if (ProjectUseOwner(owner, PhysicalReceiverStamp(call.Receiver), call.Receiver is BirThis, call.Super,
                enclosing, types, refs, sourceFrames: false) is { } projected)
        { owner = projected; call.SetOwner(owner); }
        if (call.SetSignature == null || call.DeclarationId is not { } id) return;

        // The receiver supplies its constructed application, not a second
        // declaration selection. Ambiguous, absent or unreachable IDs never
        // authorize a search for a similarly shaped member in the hierarchy.
        TypeNode.Fqn declaringOwner;
        BirFunctionDeclaration method = null;
        if (declarations.TryGetValue(id, out var selected))
        {
            if (selected is not { } local || local.Method.FakeOverride.OrDefault()) return;
            declaringOwner = new(local.Owner);
            method = local.Method;
        }
        else if (refs.SelectedReferenceMemberOwner(id) is { } referenced) declaringOwner = referenced;
        else return;

        if (ConstructedOwners(owner, declaringOwner, types, refs) is not [var constructed]) return;
        call.SetOwner(constructed);
        if (method != null)
        {
            node.LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(method);
            if (method.Params.HasValue)
                call.SetSignature(method.Params.Value.Select(parameter => parameter.Type.OrDefault()
                    ?? throw new InvalidOperationException($"Local declaration '{method.Name.OrDefault()}' has an untyped parameter")).ToArray());
        }
        if (call.Super) call.SetVirtual(false);
        else if (call.HasInstanceArguments && ((method == null ? refs.SelectedReferenceMethod(id)?.IsVirtual : method.Virtual.OrDefault()) == true
            || IsInterface(constructed, types, refs))) call.SetVirtual(true);
    }
}
