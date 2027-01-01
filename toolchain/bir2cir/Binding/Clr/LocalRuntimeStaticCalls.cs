using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

internal sealed record LocalRuntimeStaticSlot(TypeNode.Fqn Owner, string Name, TypeNode[] Parameters, TypeNode Return,
    bool? External, TypeNode.Fn ReferenceSignature = null, int GenericArity = 0)
{
    internal bool RequireLocal => External == false;
    internal TypeNode.Fn Signature(bool referenceView) => referenceView && ReferenceSignature is { } source
        ? source : new TypeNode.Fn(false, Return, Parameters);
}

static partial class LocalRuntimeStaticCalls
{
    internal static BirCallStatic Call(string declaringType, string name, TypeNode result, TypeNode[] signature,
        bool? external, params IBirExpression[] operands)
    {
        var owner = new TypeNode.Fqn(declaringType);
        var call = new BirCallStatic {
            Target = BirStaticTarget.Lowered(owner),
            Method = name, Sig = signature, Ret = result, Args = operands };
        call.RuntimeStaticSlot = new(owner, name, signature.ToArray(), result, external);
        return call;
    }

    // The reference stdlib can emit a Kotlin declaration shape that differs
    // from the shipped method's CLR signature. Both name the same helper role.
    internal static BirCallStatic KotlinCall(string declaringType, string name, TypeNode.Fn referenceSignature,
        TypeNode result, TypeNode[] signature, params IBirExpression[] operands)
    {
        var call = Call(declaringType, name, result, signature, null, operands);
        call.Sig = referenceSignature.Params;
        call.Ret = referenceSignature.Ret;
        call.RuntimeStaticSlot = call.RuntimeStaticSlot with { ReferenceSignature = referenceSignature };
        return call;
    }

    internal static BirCallStatic KotlinGenericCall(string declaringType, string name, TypeNode.Fn referenceSignature,
        TypeNode.Fn physicalSignature, TypeNode[] typeArguments, TypeNode result, params IBirExpression[] operands)
    {
        var call = KotlinCall(declaringType, name, referenceSignature, physicalSignature.Ret, physicalSignature.Params, operands);
        call.TypeArgs = typeArguments;
        call.Ret = result;
        call.RuntimeStaticSlot = call.RuntimeStaticSlot with { GenericArity = typeArguments.Length };
        return call;
    }

    static TypeNode BindSignatureScope(TypeNode type, string assembly) =>
        SourceDeclarationSignature.RewriteType(type, classifier => classifier.ProducerRelative == true
            ? classifier with { ProducerRelative = null, Assembly = assembly }
            : classifier);

    static LocalRuntimeStaticSlot RequireUnbound(BirCallStatic call)
    {
        var slot = call.RuntimeStaticSlot;
        if (call.MemberRef.IsPresent || call.LocalMethodDefinition != null || call.DeclarationId.IsPresent ||
            call.TypeArgs.OrEmpty().Length != slot.GenericArity || call.Owner.OrDefault() != slot.Owner || call.Method.OrDefault() != slot.Name)
            throw new InvalidOperationException($"bir2cir: conflicting authority for runtime method '{slot.Owner.Name}.{slot.Name}'");
        return slot;
    }

    // The compiler describes a runtime operation by its value parameters.
    // Optional declaration discriminators are not operands. Keep them on
    // the exact selected MethodDef/MemberRef; never drop required modifiers.
    static TypeNode OperationParameter(TypeNode type, TypeNode contract)
    {
        if (contract is TypeNode.Mod) return type;
        while (type is TypeNode.Mod { Req: false } optional) type = optional.Of;
        return type;
    }

    internal static void BindReferenceIfExternal(BirCallStatic call, ReferenceMetadataIndex references)
    {
        if (call.RuntimeStaticSlot is not { RequireLocal: false } slot
            || slot.External != true && references?.OwnsStdlibRuntimeDeclaration(slot.Owner.Name) == true) return;
        RequireUnbound(call);
        var owner = slot.Owner with { Assembly = "DotKt.Stdlib" };
        var signature = (TypeNode.Fn)BindSignatureScope(slot.Signature(false), owner.Assembly);
        var selected = ClrMemberResolution.BindGeneratedStatic(references, owner, slot.Name, slot.GenericArity, signature.Params);
        TypeNode Key(TypeNode type) => ClrMemberResolution.SelectedPhysicalSlotKey(type, references, linkedDefinition: true);
        if (Key(selected.ReturnType.Value) != Key(signature.Ret) ||
            !selected.ParameterTypes.Value.Select((type, i) => Key(OperationParameter(type, signature.Params[i]))).SequenceEqual(signature.Params.Select(Key)))
            throw new InvalidOperationException($"bir2cir: selected runtime helper '{owner.Name}.{slot.Name}' has a different physical signature");
        call.Target = call.Target.Bound(selected);
        call.RuntimeStaticSlot = null;
    }

    // A runtime operation specifies its value operands, not the full CLI
    // signature. Publish the actual reference or, when producing the stdlib
    // itself, the declaration link that will acquire its physical signature.
    internal static void PublishReferences(BirInlinePayload outgoing, SourceHelperBinder helpers) =>
        outgoing.Visit(node => {
            if (node is not BirCallStatic { RuntimeStaticSlot: not null } call) return;
            if (helpers.References != null) BindReferenceIfExternal(call, helpers.References);
            if (call.RuntimeStaticSlot == null) return;
            var slot = RequireUnbound(call);
            var signature = slot.Signature(referenceView: true);
            var selected = helpers.SelectLocal(slot.Owner.Name, slot.Name, slot.GenericArity, signature.Params,
                shape => ReferenceMetadataIndex.SourceDeclarationDescribesCall(shape.Result, signature.Ret));
            call.Target = call.Target.WithDeclarationId(selected.Identity);
            call.RuntimeStaticSlot = null;
        });

    // This is the initial binding of an explicit open runtime signature on its
    // stated file class, not overload resolution on an unlinked call operand.
    internal static void Bind(IEnumerable<BirFileDeclaration> roots, IReadOnlyList<BirCallStatic> calls,
        ReferenceMetadataIndex references, Action<string, BirFunctionDeclaration, MethodDefinitionIdentity> admit)
    {
        var files = roots.Where(file => file.FileClass.HasValue)
            .ToLookup(file => file.FileClass.Value, StringComparer.Ordinal);
        var targets = new Dictionary<(string Owner, string Name, int Arity, TypeNode.Fn Signature), MethodDefinitionIdentity>();
        TypeNode Key(TypeNode type) => ClrMemberResolution.SelectedPhysicalSlotKey(type, references);
        foreach (var call in calls)
        {
            var slot = RequireUnbound(call);
            BindReferenceIfExternal(call, references);
            if (call.MemberRef.HasValue) continue;
            if (references?.OwnsStdlibRuntimeDeclaration(slot.Owner.Name) == false)
                throw new InvalidOperationException($"bir2cir: local runtime method '{slot.Owner.Name}.{slot.Name}' is not owned by this build");

            var signature = slot.Signature(references?.EmitsReferenceStdlib == true);
            var binding = (TypeNode.Fn)BindSignatureScope(signature, null);
            var key = (slot.Owner.Name, slot.Name, slot.GenericArity, binding);
            if (!targets.TryGetValue(key, out var definition))
            {
                var parameters = binding.Params.Select(Key).ToArray();
                var result = Key(binding.Ret);
                var matches = files[slot.Owner.Name].SelectMany(file => file.Methods.OrEmpty())
                    .Where(method => method.Name.OrDefault() == slot.Name && method.Static.OrDefault()
                        && method.TypeParams.OrEmpty().Length == slot.GenericArity && method.Ret.HasValue && Key(method.Ret.Value) == result
                        && method.Params.OrEmpty().Length == parameters.Length
                        && method.Params.OrEmpty().Select((p, i) => Key(OperationParameter(FunctionSignatureIdentity.SignatureType(p), binding.Params[i])))
                            .SequenceEqual(parameters)).ToArray();
                if (matches.Length != 1)
                    throw new InvalidOperationException($"bir2cir: runtime slot '{slot.Owner.Name}.{slot.Name}' resolves to {matches.Length} declarations");
                definition = RuntimeMethodDefinitions.IdentityOf(matches[0]);
                admit(slot.Owner.Name, matches[0], definition);
                targets.Add(key, definition);
            }
            call.LocalMethodDefinition = definition;
            call.RuntimeStaticSlot = null;
        }
    }
}
