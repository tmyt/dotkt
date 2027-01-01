using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class LocalRuntimeStaticCalls
{
    internal static void SelfTest()
    {
        var value = new TypeNode.Fqn("System.Object");
        var count = new TypeNode.Fqn("System.Int32");
        BirFunctionDeclaration Helper(TypeNode returns) => new() {
            Name = "convert", Static = true, Ret = returns,
            Params = new[] { new BirParameter { Name = "arg", Type = value } },
        };
        var expected = Helper(count) with { DeclarationId = "selected" };
        var sameName = Helper(value);
        var otherOwner = Helper(count);
        var picked = Call("Runtime", "convert", count, [value], false, new BirLocal { Binding = new BirLocalBinding() });
        var external = new BirCallStatic {
            Method = "convert", Args = new[] { new BirLocal { Binding = new BirLocalBinding() } },
            Target = BirStaticTarget.Lowered(new TypeNode.Fqn("Runtime")).Bound(new BirMemberReference {
                Assembly = "DotKt.Stdlib", Kind = "method", DeclaringType = new TypeNode.Fqn("Runtime"),
                Name = "convert", GenericArity = 0, CallingConvention = "static",
                ParameterTypes = new[] { value }, ReturnType = count }),
        };
        var ordinary = picked with { RuntimeStaticSlot = null };
        var caller = new BirFunctionDeclaration { Name = "caller", Body = new[] { picked, external, ordinary }
            .Select(x => (IBirStatement)new BirExpressionStatement { Expr = x }).ToArray() };
        var host = new BirFileDeclaration { FileClass = "Runtime", Methods = new[] { sameName, expected, caller } };
        var namesake = new BirFileDeclaration { FileClass = "DifferentOwner", Methods = new[] { otherOwner } };

        RuntimeMethodDefinitions.BindLocalSlots([namesake, host]);
        if (picked.RuntimeStaticSlot != null || !picked.LocalMethodDefinitionSlot.HasValue ||
            !ReferenceEquals(expected.LocalMethodDefinition, picked.LocalMethodDefinition) ||
            sameName.LocalMethodDefinition != null || otherOwner.LocalMethodDefinition != null ||
            external.LocalMethodDefinition != null || !external.MemberRef.HasValue ||
            ordinary.LocalMethodDefinition != null || ordinary.MemberRef.IsPresent)
            throw new InvalidOperationException("Runtime ABI binding did not preserve the authored authority");

        var deferred = Call("Runtime", "convert", count, [value], null, new BirLocal { Binding = new BirLocalBinding() });
        var payload = new BirInlinePayload { Fqn = "Inline.call", Owner = "Inline", FileClass = "Inline",
            Recv = "static", Static = true, Ret = count, Params = Array.Empty<BirParameter>(), TypeParams = Array.Empty<BirTypeParameter>(),
            Body = new[] { new BirReturn { Value = deferred } } };
        var outgoing = (BirInlinePayload)payload.DeepClone();
        PublishReferences(outgoing, new SourceHelperBinder([namesake, host], null));
        var restored = ExecutableBirCodec.ReadInline(ExecutableBirCodec.EncodeInline(outgoing));
        if (deferred.RuntimeStaticSlot == null || deferred.MemberRef.IsPresent ||
            ((BirReturn)restored.Body.Value.Single()).Value.Value is not BirCallStatic {
                Target.Kind.Value: "kotlin", DeclarationId.Value: "selected", LocalMethodDefinitionSlot.IsPresent: false })
            throw new InvalidOperationException("Published runtime use lost its exact authority or changed the live payload");

        caller.Body = new[] { new BirExpressionStatement { Expr = deferred } };
        using var app = ReferenceMetadataIndex.Build([]);
        app.SetLocalEmittedTypes(new HashSet<string> { "Runtime" });
        try
        {
            RuntimeMethodDefinitions.BindLocalSlots([namesake, host], app);
            throw new InvalidOperationException("Missing runtime image supplied an external method");
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("has no declaration", StringComparison.Ordinal)) { }
        if (deferred.MemberRef.IsPresent || deferred.LocalMethodDefinition != null)
            throw new InvalidOperationException("An application file class took ownership of a compiler runtime declaration");

        var outcome = new TypeNode.Fqn("Runtime.Outcome");
        var runtimeRelative = outcome with { ProducerRelative = true };
        var supplied = outcome with { Assembly = "Other" };
        var ownArray = new TypeNode.Array(outcome);
        var consume = new BirFunctionDeclaration { Name = "consume", Static = true, Ret = outcome,
            Params = new[] { new BirParameter { Name = "own", Type = ownArray }, new BirParameter { Name = "other", Type = supplied } } };
        var shape = new TypeNode[] { new TypeNode.Array(runtimeRelative), supplied };
        var localScoped = Call("Runtime", "consume", runtimeRelative, shape, false);
        var externalScoped = Call("Runtime", "consume", runtimeRelative, shape, true);
        var scopedSignature = (TypeNode.Fn)BindSignatureScope(externalScoped.RuntimeStaticSlot.Signature(false), "DotKt.Stdlib");
        host.Methods = new[] { consume, caller };
        caller.Body = new[] { new BirExpressionStatement { Expr = localScoped } };
        RuntimeMethodDefinitions.BindLocalSlots([host]);
        if (!ReferenceEquals(consume.LocalMethodDefinition, localScoped.LocalMethodDefinition) ||
            scopedSignature.Ret != (outcome with { Assembly = "DotKt.Stdlib" }) ||
            scopedSignature.Params[0] != new TypeNode.Array(outcome with { Assembly = "DotKt.Stdlib" }) ||
            scopedSignature.Params[1] != supplied)
            throw new InvalidOperationException("A runtime-owned signature leaf did not bind relative to its declaration");

        var parameter = new TypeNode.Tv("method", 0);
        var open = new TypeNode.Fn(false, parameter, []);
        BirCallStatic Convert(TypeNode argument) =>
            KotlinGenericCall("Runtime", "create", open, open, [argument], argument);
        var generic = new BirFunctionDeclaration { Name = "create", Static = true, Ret = parameter,
            TypeParams = new[] { new BirTypeParameter { Name = "T" } }, Params = Array.Empty<BirParameter>() };
        var closedNamesake = new BirFunctionDeclaration { Name = "create", Static = true, Ret = count, Params = Array.Empty<BirParameter>() };
        var integerUse = Convert(count);
        var objectUse = Convert(value);
        var externalGeneric = Convert(count);
        host.Methods = new[] { closedNamesake, generic, caller };
        caller.Body = new[] { new BirExpressionStatement { Expr = integerUse }, new BirExpressionStatement { Expr = objectUse } };
        using var stdlib = ReferenceMetadataIndex.Build([], runtimeStdlibBuild: true);
        stdlib.SetLocalEmittedTypes(new HashSet<string> { "Runtime" });
        RuntimeMethodDefinitions.BindLocalSlots([host], stdlib);
        if (!integerUse.LocalMethodDefinitionSlot.HasValue || !objectUse.LocalMethodDefinitionSlot.HasValue ||
            integerUse.LocalMethodDefinitionSlot.Value != objectUse.LocalMethodDefinitionSlot.Value ||
            !ReferenceEquals(generic.LocalMethodDefinition, integerUse.LocalMethodDefinition) || closedNamesake.LocalMethodDefinition != null)
            throw new InvalidOperationException("Two local generic runtime applications did not select the same open definition");
        if (externalGeneric.RuntimeStaticSlot.GenericArity != 1
            || !TypeNodeDataEquality.Equal(externalGeneric.RuntimeStaticSlot.Signature(false).Ret, parameter))
            throw new InvalidOperationException("A generic runtime operation did not retain its open declaration signature");
        if (!TypeNodeDataEquality.Equal(externalGeneric.TypeArgs.Value.Single(), count)
            || !TypeNodeDataEquality.Equal(externalGeneric.Ret.Value, count))
            throw new InvalidOperationException("An external generic runtime use did not retain its application");

        caller.Body = new[] { new BirExpressionStatement {
            Expr = Call("Runtime", "convert", count, [value], false, new BirLocal { Binding = new BirLocalBinding() }),
        } };
        host.Methods = new[] { sameName, caller };
        try { RuntimeMethodDefinitions.BindLocalSlots([namesake, host]); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("resolves to 0 declarations", StringComparison.Ordinal))
        { return; }
        throw new InvalidOperationException("Missing runtime declaration was replaced by a namesake");
    }
}
