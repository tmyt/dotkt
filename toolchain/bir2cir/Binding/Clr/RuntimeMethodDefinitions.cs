using System.Reflection;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Identity of a selected declaration in the lowering graph, not a source ID
// or an eventual metadata table row number.
internal sealed class MethodDefinitionIdentity;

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

    internal static BirMethodDefinition SelectLocal(BirFunctionDeclaration method, ReferenceMetadataIndex refs)
        => new() {
            LocalMethodDefinition = LocalDefinition(method),
            FromHandleRef = FromHandle(refs),
        };

    internal static MethodDefinitionIdentity LocalDefinition(BirFunctionDeclaration method)
        => method.LocalMethodDefinition ??= new MethodDefinitionIdentity();

    // A probe of an explicit slot is another use of the same interface
    // declaration. Keep the selection if the slot binder already made it.
    internal static OptionalField<BirMemberReference> SelectedInterfaceDelegateTarget(BirMethodImpl slot,
        IReadOnlySet<string> localTypes, ReferenceMetadataIndex refs)
        => slot.MemberRef.HasValue ? (BirMemberReference)slot.MemberRef.Value.DeepClone()
            : slot.SelectedNativeInterface is { } selected
                ? BirMemberReference.FromPhysical(ClrMemberResolution.NativeInterfaceDeclarationReference(
                    refs, localTypes, selected, (TypeNode.Fqn)slot.Owner.Value, metadataBuild: false))
                : default(OptionalField<BirMemberReference>);

    // A graph replacement keeps the identity; an additional emitted MethodDef does not.
    internal static BirFunctionDeclaration CloneForNewDefinition(BirFunctionDeclaration original)
    {
        var copy = (BirFunctionDeclaration)original.DeepClone();
        copy.LocalMethodDefinition = null;
        copy.LocalMethodDefinitionSlot = default;
        return copy;
    }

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

    internal static int BindLocalSlots(IReadOnlyList<BirFileDeclaration> roots, ReferenceMetadataIndex references = null)
    {
        var declarations = new Dictionary<MethodDefinitionIdentity, (string Owner, BirFunctionDeclaration Method)>();
        var operands = new List<BirGraphValue>();
        var ranges = new List<BirForRange>();
        var runtimeCalls = new List<BirCallStatic>();
        foreach (var root in roots) Walk(root, root.FileClass.OrDefault());
        if (runtimeCalls.Count != 0)
        {
            LocalRuntimeStaticCalls.Bind(roots, runtimeCalls, references, (owner, method, selection) => {
                if (!declarations.TryAdd(selection, (owner, method)) &&
                    !ReferenceEquals(declarations[selection].Method, method))
                    throw new InvalidOperationException("bir2cir: a runtime method shares a different MethodDef's identity");
            });
            operands.AddRange(runtimeCalls.Where(call => call.LocalMethodDefinition != null));
        }

        var slots = new Dictionary<MethodDefinitionIdentity, int>();
        int SlotOf(MethodDefinitionIdentity selection)
        {
            if (!declarations.TryGetValue(selection, out var target))
                throw new InvalidOperationException("bir2cir: selected local method definition is not emitted");
            if (!slots.TryGetValue(selection, out var slot))
            {
                slot = slots.Count;
                slots.Add(selection, slot);
                target.Method.LocalMethodDefinitionSlot = slot;
            }
            return slot;
        }
        foreach (var operand in operands)
        {
            var slot = SlotOf(operand.LocalMethodDefinition!);
            switch (operand)
            {
                case BirMethodDefinition definition: definition.LocalMethodDefinitionSlot = slot; break;
                case BirCallStatic call: call.LocalMethodDefinitionSlot = slot; break;
                case BirCallInstance call: call.LocalMethodDefinitionSlot = slot; break;
                case BirConstrainedCall call: call.LocalMethodDefinitionSlot = slot; break;
                case BirNewDelegate direct: direct.LocalMethodDefinitionSlot = slot; break;
                case BirNewBoundDelegate bound: bound.LocalMethodDefinitionSlot = slot; break;
            }
        }
        foreach (var range in ranges)
        {
            var selection = range.SelectedRangeAccessors
                ?? throw new InvalidOperationException("bir2cir: materialized range has no selected accessors");
            range.FirstSlot = SlotOf(selection.First);
            range.LastSlot = SlotOf(selection.Last);
            range.StepSlot = SlotOf(selection.Step);
        }

        return slots.Count;

        void Walk(BirGraphValue node, string owner)
        {
            if (node is BirForRange { AccessOwner.HasValue: true } range) ranges.Add(range);
            if (node is BirCallStatic { RuntimeStaticSlot: not null } runtimeCall) runtimeCalls.Add(runtimeCall);
            if (node is IBirTypeDeclaration type) owner = type.Name.OrDefault() ?? owner;
            if (node.LocalMethodDefinition is { } selection)
            {
                if (node is BirMethodDefinition or BirCallStatic or BirCallInstance or BirConstrainedCall or BirNewDelegate or BirNewBoundDelegate) operands.Add(node);
                if (node is BirFunctionDeclaration method && !declarations.TryAdd(selection, (owner, method)))
                {
                    var prior = declarations[selection];
                    throw new InvalidOperationException("bir2cir: selected local method definition is emitted more than once: "
                        + $"'{prior.Owner}.{prior.Method.Name.OrDefault()}' and '{owner}.{method.Name.OrDefault()}'");
                }
            }
            node.VisitChildren(child => Walk(child, owner));
        }
    }
}
