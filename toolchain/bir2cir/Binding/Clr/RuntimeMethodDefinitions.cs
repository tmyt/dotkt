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
    {
        var declaring = (TypeNode.Fqn)reference.DeclaringType;
        var frame = declaring.Args?.Select((_, index) => (TypeNode)new TypeNode.Tv("type", index)).ToArray();
        return new BirMethodDefinition {
            MemberRef = reference with { DeclaringType = declaring with { Args = frame } },
            FromHandleRef = FromHandle(refs),
        };
    }

    internal static BirMethodDefinition SelectLocal(BirFunctionDeclaration method, ReferenceMetadataIndex refs)
        => new() {
            LocalMethodDefinition = method.LocalMethodDefinition ??= new MethodDefinitionIdentity(),
            FromHandleRef = FromHandle(refs),
        };

    static MemberRefNode FromHandle(ReferenceMetadataIndex refs)
    {
        TypeNode[] parameters = [new TypeNode.Fqn("System.RuntimeMethodHandle"), new TypeNode.Fqn("System.RuntimeTypeHandle")];
        if (!refs.TryResolveStaticMemberSignature(new TypeNode.Fqn("System.Reflection.MethodBase"), "GetMethodFromHandle",
                0, true, parameters, out var fromHandle, out var owner))
            throw new InvalidOperationException("bir2cir: missing MethodBase.GetMethodFromHandle(RuntimeMethodHandle, RuntimeTypeHandle)");
        return ClrMemberReferences.MemberRefOf(refs, null, fromHandle, MemberRefNode.Kinds.Method, owner, null);
    }

    internal static void BindLocalSlots(IEnumerable<BirFileDeclaration> roots)
    {
        var declarations = new Dictionary<MethodDefinitionIdentity, BirFunctionDeclaration>();
        var operands = new List<BirMethodDefinition>();
        foreach (var root in roots) Walk(root);

        var slots = new Dictionary<MethodDefinitionIdentity, int>();
        foreach (var operand in operands)
        {
            var selection = operand.LocalMethodDefinition;
            if (!declarations.TryGetValue(selection, out var method))
                throw new InvalidOperationException("bir2cir: selected local method definition is not emitted");
            if (!slots.TryGetValue(selection, out var slot))
            {
                slot = slots.Count;
                slots.Add(selection, slot);
                method.LocalMethodDefinitionSlot = slot;
            }
            operand.LocalMethodDefinitionSlot = slot;
        }

        void Walk(BirGraphValue node)
        {
            if (node.LocalMethodDefinition is { } selection)
            {
                if (node is BirMethodDefinition operand) operands.Add(operand);
                if (node is BirFunctionDeclaration method && !declarations.TryAdd(selection, method))
                    throw new InvalidOperationException("bir2cir: selected local method definition is emitted more than once");
            }
            node.VisitChildren(Walk);
        }
    }
}
