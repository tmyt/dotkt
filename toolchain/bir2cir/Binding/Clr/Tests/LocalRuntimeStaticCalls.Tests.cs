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
        var expected = Helper(count);
        var sameName = Helper(value);
        var otherOwner = Helper(count);
        var picked = Call("Runtime", "convert", count, [value], false, new BirLocal { Name = "arg" });
        var external = Call("Runtime", "convert", count, [value], true, new BirLocal { Name = "arg" });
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

        var deferred = Call("Runtime", "convert", count, [value], null, new BirLocal { Name = "arg" });
        var payload = new BirInlinePayload { V = 1, Fqn = "Inline.call", Owner = "Inline", FileClass = "Inline",
            Recv = "static", Static = true, Ret = count, Params = Array.Empty<BirParameter>(), TypeParams = Array.Empty<BirTypeParameter>(),
            Body = new[] { new BirReturn { Value = deferred } } };
        var outgoing = (BirInlinePayload)payload.DeepClone();
        PublishReferences(outgoing);
        var restored = ExecutableBirCodec.ReadInline(ExecutableBirCodec.Codec, ExecutableBirCodec.EncodeInline(ExecutableBirCodec.Codec, outgoing));
        if (deferred.RuntimeStaticSlot == null || deferred.MemberRef.IsPresent ||
            ((BirReturn)restored.Body.Value.Single()).Value.Value is not BirCallStatic {
                MemberRef.Value.Assembly.Value: "DotKt.Stdlib", LocalMethodDefinitionSlot.IsPresent: false })
            throw new InvalidOperationException("Published runtime use lost its exact authority or changed the live payload");

        caller.Body = new[] { new BirExpressionStatement { Expr = deferred } };
        using var app = ReferenceMetadataIndex.Build([]);
        app.SetLocalEmittedTypes(new HashSet<string> { "Runtime" });
        RuntimeMethodDefinitions.BindLocalSlots([namesake, host], app);
        if (deferred.MemberRef.OrDefault()?.Assembly.OrDefault() != "DotKt.Stdlib" || deferred.LocalMethodDefinition != null)
            throw new InvalidOperationException("An application file class took ownership of a compiler runtime declaration");

        caller.Body = new[] { new BirExpressionStatement {
            Expr = Call("Runtime", "convert", count, [value], false, new BirLocal { Name = "arg" }),
        } };
        host.Methods = new[] { sameName, caller };
        try { RuntimeMethodDefinitions.BindLocalSlots([namesake, host]); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("resolves to 0 declarations", StringComparison.Ordinal))
        { return; }
        throw new InvalidOperationException("Missing runtime declaration was replaced by a namesake");
    }
}
