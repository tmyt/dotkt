using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

internal sealed record LocalRuntimeStaticSlot(TypeNode.Fqn Owner, string Name, TypeNode[] Parameters, TypeNode Return);

static partial class LocalRuntimeStaticCalls
{
    internal static BirCallStatic Call(string declaringType, string name, TypeNode result, TypeNode[] signature,
        bool external, params IBirExpression[] operands)
    {
        var owner = new TypeNode.Fqn(declaringType);
        var call = new BirCallStatic { Owner = owner, Method = name, Sig = signature, Ret = result, Args = operands };
        if (external)
            call.MemberRef = new BirMemberReference { Assembly = "DotKt.Stdlib", Kind = "method", DeclaringType = owner,
                Name = name, GenericArity = 0, CallingConvention = "static", ParameterTypes = signature, ReturnType = result };
        else
            call.RuntimeStaticSlot = new(owner, name, signature.ToArray(), result);
        return call;
    }

    // This is the initial binding of an explicit open runtime signature on its
    // stated file class, not overload resolution on an unlinked call operand.
    internal static void Bind(IEnumerable<BirFileDeclaration> roots, IReadOnlyList<BirCallStatic> calls,
        ReferenceMetadataIndex references, Action<string, BirFunctionDeclaration, MethodDefinitionIdentity> admit)
    {
        var files = roots.Where(file => file.FileClass.HasValue)
            .ToLookup(file => file.FileClass.Value, StringComparer.Ordinal);
        var targets = new Dictionary<(string Owner, string Name, TypeNode.Fn Signature), MethodDefinitionIdentity>();
        TypeNode Key(TypeNode type) => ClrMemberResolution.SelectedPhysicalSlotKey(type, references);
        foreach (var call in calls)
        {
            var slot = call.RuntimeStaticSlot;
            if (call.MemberRef.IsPresent || call.LocalMethodDefinition != null || call.DeclarationId.IsPresent ||
                call.TypeArgs.OrEmpty().Length != 0 || call.Owner.OrDefault() != slot.Owner)
                throw new InvalidOperationException($"bir2cir: conflicting authority for runtime method '{slot.Owner.Name}.{slot.Name}'");

            var key = (slot.Owner.Name, slot.Name, new TypeNode.Fn(false, slot.Return, slot.Parameters));
            if (!targets.TryGetValue(key, out var definition))
            {
                var parameters = slot.Parameters.Select(Key).ToArray();
                var result = Key(slot.Return);
                var matches = files[slot.Owner.Name].SelectMany(file => file.Methods.OrEmpty())
                    .Where(method => method.Name.OrDefault() == slot.Name && method.Static.OrDefault()
                        && method.TypeParams.OrEmpty().Length == 0 && method.Ret.HasValue && Key(method.Ret.Value) == result
                        && method.Params.OrEmpty().Select(p => Key(FunctionSignatureIdentity.SignatureType(p)))
                            .SequenceEqual(parameters)).ToArray();
                if (matches.Length != 1)
                    throw new InvalidOperationException($"bir2cir: runtime slot '{slot.Owner.Name}.{slot.Name}' resolves to {matches.Length} declarations");
                definition = RuntimeMethodDefinitions.LocalDefinition(matches[0]);
                admit(slot.Owner.Name, matches[0], definition);
                targets.Add(key, definition);
            }
            call.LocalMethodDefinition = definition;
            call.RuntimeStaticSlot = null;
        }
    }
}
