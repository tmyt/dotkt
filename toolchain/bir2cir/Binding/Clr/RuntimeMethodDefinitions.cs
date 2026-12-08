using System.Reflection;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Identity of a selected declaration in the lowering graph, not a source ID
// or an eventual metadata table row number.
internal sealed class MethodDefinitionIdentity;
internal sealed record LocalEventAccessors(MethodDefinitionIdentity Add, MethodDefinitionIdentity Remove, MethodDefinitionIdentity Raise);
internal sealed record LocalPropertyAccessors(MethodDefinitionIdentity Get, MethodDefinitionIdentity Set);

static class RuntimeMethodDefinitions
{
    internal static TypeNode.Fqn ExternalOwner(BirMemberReference reference)
    {
        var owner = (TypeNode.Fqn)reference.DeclaringType.Value;
        return new TypeNode.Fqn(owner.Name, owner.Args) { Assembly = reference.Assembly.Value };
    }

    internal static BirMethodDefinition SelectExternal(MethodInfo method, ReferenceMetadataIndex refs)
    {
        if (method.IsConstructedGenericMethod) method = method.GetGenericMethodDefinition();
        method = ClrMemberReferences.OpenDeclarationOf(method);
        var declaring = method.DeclaringType;
        if (declaring.IsConstructedGenericType)
            throw new InvalidOperationException("bir2cir: selected method does not have an open declaring definition");
        var frame = declaring.GetGenericArguments().Select(parameter => (TypeNode)new TypeNode.Tv(
            "type", parameter.GenericParameterPosition)).ToArray();
        return new BirMethodDefinition {
            MemberRef = ClrMemberReferences.MemberRefOf(refs, null, method, MemberRefNode.Kinds.Method,
                declaring, frame, exactSignature: true),
            FromHandleRef = FromHandle(refs),
        };
    }

    internal static BirMethodDefinition SelectExternal(MemberRefNode reference, ReferenceMetadataIndex refs)
        => new() { MemberRef = OpenDefinition(reference), FromHandleRef = FromHandle(refs) };

    internal static BirConstructedMethodInfo SelectConstructedExternal(MemberRefNode reference,
        TypeNode[] typeArguments, MethodInfo declaration, ReferenceMetadataIndex refs) => new() {
            MemberRef = reference,
            TypeArgs = typeArguments,
            FromHandleRef = FromHandle(refs),
            _resolvedMethodTypeParams = ClrMemberResolution.NativeResolvedMethodTypeParameters(declaration, typeArguments.Length),
        };

    internal static BirFieldInfo SelectExternalField(MemberRefNode reference, bool applied, ReferenceMetadataIndex refs)
        => new() {
            MemberRef = applied ? reference : OpenDefinition(reference),
            FieldType = applied ? SupertypeGraph.SubstOwnerTvs(SignatureValueTypes.Of(reference.ReturnType),
                ((TypeNode.Fqn)reference.DeclaringType).Args ?? []) : default(OptionalField<TypeNode>),
            FromHandleRef = HandleConversion(refs, "System.Reflection.FieldInfo", "GetFieldFromHandle", "System.RuntimeFieldHandle"),
        };

    static MemberRefNode OpenDefinition(MemberRefNode reference)
    {
        var declaring = (TypeNode.Fqn)reference.DeclaringType;
        var frame = declaring.Args?.Select((_, index) => (TypeNode)new TypeNode.Tv("type", index)).ToArray();
        return reference with { DeclaringType = declaring with { Args = frame } };
    }

    internal static MethodDefinitionIdentity IdentityOf(BirFunctionDeclaration method) =>
        method.LocalMethodDefinition ??= new MethodDefinitionIdentity();

    // A new declaration owns a fresh MethodDef. Copied operands still refer
    // to their selected targets unless the producing transformation retargets them.
    internal static T CloneForNewDefinitions<T>(T source) where T : BirGraphValue
    {
        var result = (T)source.DeepClone();
        var owned = new Dictionary<MethodDefinitionIdentity, BirFunctionDeclaration>();
        var events = new List<BirClrEventBacking>();
        var properties = new List<BirPropertyDeclaration>();
        result.Visit(node => {
            if (node is BirClrEventBacking { SelectedEventAccessors: not null } declaration) events.Add(declaration);
            if (node is BirPropertyDeclaration { SelectedPropertyAccessors: not null } property) properties.Add(property);
            if (node is not BirFunctionDeclaration method) return;
            if (method.LocalMethodDefinition is { } identity) owned.Add(identity, method);
            method.LocalMethodDefinition = null;
            method.LocalMethodDefinitionSlot = default;
        });
        // An EventDef or PropertyDef in the new type owns the accessors emitted with that
        // type, unlike a copied body that still calls its original targets.
        foreach (var declaration in events)
        {
            var accessors = declaration.SelectedEventAccessors;
            declaration.SelectedEventAccessors = new(Map(accessors.Add), Map(accessors.Remove), Map(accessors.Raise));
        }
        foreach (var property in properties)
        {
            var accessors = property.SelectedPropertyAccessors;
            property.SelectedPropertyAccessors = new(Map(accessors.Get), Map(accessors.Set));
        }
        return result;

        MethodDefinitionIdentity Map(MethodDefinitionIdentity identity) => identity == null ? null
            : owned.TryGetValue(identity, out var selected) ? IdentityOf(selected)
                : throw new InvalidOperationException("bir2cir: a copied metadata declaration lost its owned accessor");
    }

    internal static BirMethodDefinition SelectLocal(BirFunctionDeclaration method, ReferenceMetadataIndex refs)
        => new() {
            LocalMethodDefinition = IdentityOf(method),
            FromHandleRef = FromHandle(refs),
        };

    static MemberRefNode FromHandle(ReferenceMetadataIndex refs)
        => HandleConversion(refs, "System.Reflection.MethodBase", "GetMethodFromHandle", "System.RuntimeMethodHandle");

    static MemberRefNode HandleConversion(ReferenceMetadataIndex refs, string declaring, string method, string handle)
    {
        TypeNode[] parameters = [new TypeNode.Fqn(handle), new TypeNode.Fqn("System.RuntimeTypeHandle")];
        if (!refs.TryResolveStaticMemberSignature(new TypeNode.Fqn(declaring), method,
                0, true, parameters, out var fromHandle, out var owner))
            throw new InvalidOperationException($"bir2cir: missing {declaring}.{method}({handle}, System.RuntimeTypeHandle)");
        return ClrMemberReferences.MemberRefOf(refs, null, fromHandle, MemberRefNode.Kinds.Method, owner, null);
    }

    internal static void BindLocalSlots(IEnumerable<BirFileDeclaration> roots, int firstSlot = 0)
    {
        var declarations = new Dictionary<MethodDefinitionIdentity, BirFunctionDeclaration>();
        var operands = new List<BirGraphValue>();
        var events = new List<BirClrEventBacking>();
        var properties = new List<BirPropertyDeclaration>();
        foreach (var root in roots) Walk(root);

        var slots = new Dictionary<MethodDefinitionIdentity, int>();
        int SlotFor(MethodDefinitionIdentity selection)
        {
            if (!declarations.TryGetValue(selection, out var method))
                throw new InvalidOperationException("bir2cir: selected local method definition is not emitted");
            if (!slots.TryGetValue(selection, out var slot))
            {
                slot = firstSlot + slots.Count;
                slots.Add(selection, slot);
                method.LocalMethodDefinitionSlot = slot;
            }
            return slot;
        }
        foreach (var operand in operands)
        {
            var slot = SlotFor(operand.LocalMethodDefinition);
            if (operand is BirMethodDefinition reflected) reflected.LocalMethodDefinitionSlot = slot;
            else ((BirMethodImpl)operand).LocalMethodDefinitionSlot = slot;
        }
        foreach (var declaration in events)
        {
            var accessors = declaration.SelectedEventAccessors
                ?? throw new InvalidOperationException("bir2cir: emitted event has no selected accessors");
            declaration.AddSlot = SlotFor(accessors.Add);
            declaration.RemoveSlot = SlotFor(accessors.Remove);
            if (accessors.Raise != null) declaration.RaiseSlot = SlotFor(accessors.Raise);
        }
        foreach (var property in properties)
        {
            var accessors = property.SelectedPropertyAccessors;
            if (accessors == null || (accessors.Get == null && accessors.Set == null))
                throw new InvalidOperationException($"bir2cir: emitted property '{property.Name.OrDefault()}' has no selected accessors");
            if (accessors.Get != null) property.GetSlot = SlotFor(accessors.Get);
            if (accessors.Set != null) property.SetSlot = SlotFor(accessors.Set);
            property.IndexParameters = default;
        }

        void Walk(BirGraphValue node)
        {
            if (node is BirClrEventBacking { K.HasValue: true, K.Value: "clrEventDecl" } declaration) events.Add(declaration);
            if (node is BirPropertyDeclaration property) properties.Add(property);
            if (node.LocalMethodDefinition is { } selection)
            {
                if (node is BirMethodDefinition or BirMethodImpl) operands.Add(node);
                if (node is BirFunctionDeclaration method && !declarations.TryAdd(selection, method))
                    throw new InvalidOperationException($"bir2cir: local MethodDef selection is shared by '{declarations[selection].Name.OrDefault()}' and '{method.Name.OrDefault()}'");
            }
            node.VisitChildren(Walk);
        }
    }
}
