using System;
using System.Linq;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static class InlineBirStashTests
{
    internal static void SelfTest()
    {
        const string facade = "kotlin.StashFixture";
        var integer = new TypeNode.Fqn("kotlin.Int");
        var text = new TypeNode.Fqn("kotlin.String");
        BirSourcePoint Point() => new() { Span = new BirSourceSpan { F = "producer.kt", L = 7 } };
        BirNewDelegate Delegate(string id, string spelling = null, TypeNode.Fqn owner = null) => new() {
            Method = spelling ?? id, DeclarationId = id, CalleeOwner = owner ?? new TypeNode.Fqn(facade),
            FuncType = new TypeNode.Fn(false, integer, Array.Empty<TypeNode>()),
        };
        BirCallStatic Invoke(string id, TypeNode owner) => new() {
            Method = "old-spelling", DeclarationId = id, Owner = owner, OwnerType = owner, CalleeOwner = owner,
        };
        BirExpressionStatement Run(IBirExpression target) => new() { Expr = OptionalField<IBirExpression>.Of(target) };
        BirFunctionDeclaration Generated(string name, params IBirStatement[] body) => new() {
            Name = name, DeclarationId = name, Static = true, Generated = true, PayloadLift = true, Params = Array.Empty<BirParameter>(), Ret = integer,
            Body = body,
        };
        var sourceOwner = new TypeNode.Fqn("kotlin.Member");
        var first = Generated("first", Point(), Run(Invoke("second", new TypeNode.Fqn("Box$Static"))));
        first.SignatureOverrideDeclarations = new[] { "captured-slot" };
        var second = Generated("second", Run(Delegate("first")));
        var third = Generated("third", Point());
        var user = Generated("user", Point()); user.Generated = false; user.PayloadLift = default;
        var assemblyHelper = Generated("assembly", Point()); assemblyHelper.PayloadLift = default;
        var foreignOwner = new TypeNode.Fqn(facade) { KotlinAssembly = "ForeignProducer" };
        var defaultBody = new BirValueBlock { Stmts = new IBirStatement[] { Point() },
            Result = new BirConstant { Type = integer, Value = new BirLiteral.IntegerLiteral(1) } };
        var parameter = new BirParameter { Name = "value", Type = integer,
            NominalParameterSignatureIdentity = integer, GenericParameterSignatureBounds = new TypeNode[] { integer },
            Attrs = new[] { DefaultBirCarrier.Create(0, defaultBody) } };
        var method = new BirFunctionDeclaration {
            Name = "pick", DeclarationId = "pick-int", Static = true, Mods = new BirModifiers { Inline = true },
            TypeParams = Array.Empty<BirTypeParameter>(), Params = new[] { parameter }, Ret = integer,
            Body = new IBirStatement[] { Point(), Run(Delegate("first", "third", sourceOwner)), Run(Delegate("first")),
                Run(Delegate("user")), Run(Delegate("third", owner: foreignOwner)), Run(Delegate("unrelated", "third")),
                Run(Delegate("first", owner: foreignOwner)), Run(Invoke("assembly", new TypeNode.Fqn(facade))) },
        };
        var overload = new BirFunctionDeclaration {
            Name = "pick", DeclarationId = "pick-string", Static = true, Mods = new BirModifiers { Inline = true },
            Params = new[] { new BirParameter { Name = "value", Type = text } }, Ret = text,
            Body = new IBirStatement[] { new BirReturn { Value = new BirLocal { Name = "value", Sty = text } } },
        };
        var extension = new BirFunctionDeclaration {
            Name = "extend", DeclarationId = "extension", Static = false, Mods = new BirModifiers { Inline = true }, Ret = integer,
            Params = new[] { new BirParameter { Name = "receiver", Type = integer, Mods = new BirModifiers { ExtensionReceiver = true } } },
            Body = Array.Empty<IBirStatement>(),
        };
        var dispatch = new BirFunctionDeclaration { Name = "dispatch", DeclarationId = "dispatch", Mods = new BirModifiers { Inline = true },
            Params = Array.Empty<BirParameter>(), Ret = integer, Body = Array.Empty<IBirStatement>() };
        var carrier = new BirClassDefinition { Name = "Box$Static", Kind = "class", StaticCarrier = new BirStaticCarrier { Owner = "Box" },
            Methods = new[] { extension, second } };
        var root = new BirFileDeclaration { FileClass = facade, Methods = new[] { method, overload, first, third, user, assemblyHelper },
            Types = new IBirTypeDeclaration[] { new BirClassDefinition { Name = "kotlin.Member", Kind = "class", Methods = new[] { dispatch } } } };
        var sibling = new BirFileDeclaration { FileClass = "CompanionSibling", Types = new IBirTypeDeclaration[] { carrier } };
        var sourceMethods = root.Methods.Value;
        var sourceBody = method.Body.Value;
        var sourceParameter = method.Params.Value[0];
        var index = new InlineBirIndex();
        index.Stash([root, sibling]);
        var local = index.Declaration("pick-int");
        var outgoing = ExecutableBirCodec.ReadInline(ExecutableBirCodec.Codec, method.InlineBir.Value);
        if (!ReferenceEquals(root.Methods.Value, sourceMethods) || !ReferenceEquals(method.Body.Value, sourceBody)
            || !ReferenceEquals(method.Params.Value[0], sourceParameter)
            || !parameter.GenericParameterSignatureBounds.HasValue || !first.SignatureOverrideDeclarations.HasValue
            || second.PayloadLift.IsPresent
            || local.Lifted.Value.Length != 2 || local.Lifted.Value[0].Name.Value != "first" || local.Lifted.Value[1].Name.Value != "second"
            || outgoing.Lifted.Value.Length != 2
            || local.Lifted.Value[0].SignatureOverrideDeclarations.IsPresent
            || local.Params.Value[0].NominalParameterSignatureIdentity.IsPresent
            || local.Params.Value[0].GenericParameterSignatureBounds.IsPresent
            || local.Body.Value[0] is not BirSourcePoint { Span.HasValue: true }
            || outgoing.Body.Value[0] is not BirSourcePoint { Span.IsPresent: false }
            || outgoing.Lifted.Value[0].Body.Value[0] is not BirSourcePoint { Span.IsPresent: false }
            || DefaultBirCarrier.OfParameter(outgoing.Params.Value[0]) is not BirValueBlock { Stmts.Value: [BirSourcePoint { Span.IsPresent: false }] }
            || DefaultBirCarrier.OfParameter(local.Params.Value[0]) is not BirValueBlock { Stmts.Value: [BirSourcePoint { Span.HasValue: true }] })
            throw new InvalidOperationException("Executable stash changed live declarations, transitive target closure, signature facts or source-span ownership");

        var member = index.Declaration("extension");
        if (member.Owner.Value != "Box$Static" || member.Recv.Value != "extensionParam" || member.Static.Value
            || index.Declaration("dispatch")?.Recv.Value != "dispatch")
            throw new InvalidOperationException("Executable stash lost physical/semantic owner association or receiver eligibility");

        BirCallInline Call(string identity = null) => new() {
            Owner = new TypeNode.Fqn(facade), Callee = new TypeNode.Fqn(facade + ".pick"),
            Pc = 1, Ga = 0, DeclarationId = identity == null ? default : identity,
        };
        var exact = InlineSplice.ResolvePayload(Call("pick-int"), index, null);
        var selected = InlineSplice.ResolvePayload(Call("pick-string"), index, null);
        var ownerlessCall = Call("pick-int"); ownerlessCall.Owner = default;
        var selectedOwnerless = InlineSplice.ResolvePayload(ownerlessCall, index, null);
        if (!exact.SameModule || exact.Payload?.DeclarationId.OrDefault() != "pick-int"
            || !selected.SameModule || selected.Payload?.DeclarationId.OrDefault() != "pick-string"
            || !selectedOwnerless.SameModule || selectedOwnerless.Payload?.DeclarationId.OrDefault() != "pick-int"
            || InlineSplice.ResolvePayload(Call(), index, null).Payload != null
            || InlineSplice.ResolvePayload(Call("wrong-id"), index, null).Payload != null)
            throw new InvalidOperationException("An inline payload must come from the selected declaration, not an overload matching its spelling");
        ((BirSourcePoint)exact.Payload.Body.Value[0]).Span = OptionalField<BirSourceSpan>.Null;
        if (local.Body.Value[0] is not BirSourcePoint { Span.HasValue: true }
            || InlineSplice.ResolvePayload(Call("pick-int"), index, null).Payload.Body.Value[0] is not BirSourcePoint { Span.HasValue: true })
            throw new InvalidOperationException("Executable splice materializations share mutable stash nodes");

        // Exercise the publication/import boundary before re-hoisting: the
        // original lexical class is not a scope for the carried callable use.
        using var refs = ReferenceMetadataIndex.Build(Array.Empty<string>());
        OpaqueCarrierTypeBinding.ApplyAll([root], refs);
        var imported = ExecutableBirCodec.ReadInline(ExecutableBirCodec.Codec, method.InlineBir.Value);
        OpaqueCarrierTypeBinding.BindImportedExecutablePayload(imported, "Producer");
        var block = new BirValueBlock { Stmts = imported.Body };
        var liftNumber = 0;
        LexicalDeclarationIds.RelocateLifts(block, imported.Lifted.Value, "Consumer", () => "relocated-" + liftNumber++);
        BirNewDelegate Use(int indexInBody) => (BirNewDelegate)((BirExpressionStatement)block.Stmts.Value[indexInBody]).Expr.Value;
        var actual = Use(1);
        var moved = imported.Lifted.Value[0];
        var secondMoved = imported.Lifted.Value[1];
        var innerCall = (BirCallStatic)((BirExpressionStatement)moved.Body.Value[1]).Expr.Value;
        var assemblyCall = (BirCallStatic)((BirExpressionStatement)block.Stmts.Value[7]).Expr.Value;
        var destination = new TypeNode.Fqn("Consumer");
        if (actual.Method.Value != moved.Name.Value || actual.DeclarationId.Value != moved.DeclarationId.Value
            || actual.DeclarationId.Value == "first" || actual.CalleeOwner.Value is not TypeNode.Fqn { Name: "Consumer", DeclarationAssembly: null }
            || Use(4).CalleeOwner.Value != foreignOwner || Use(4).DeclarationId.Value != "third" || Use(4).Method.Value != "third"
            || Use(5).DeclarationId.Value != "unrelated" || Use(5).Method.Value != "third"
            || Use(6).CalleeOwner.Value != foreignOwner || Use(6).DeclarationId.Value != "first" || Use(6).Method.Value != "first"
            || innerCall.Method.Value != secondMoved.Name.Value || innerCall.DeclarationId.Value != secondMoved.DeclarationId.Value
            || innerCall.Owner.Value != destination || innerCall.OwnerType.Value != destination || innerCall.CalleeOwner.Value != destination
            || assemblyCall.DeclarationId.Value != "assembly" || assemblyCall.Method.Value != "old-spelling")
            throw new InvalidOperationException("Inline carrier changed a foreign or unrelated lift identity");

        var defaultCarrier = new BirDefaultCarrier {
            Expr = new BirValueBlock { Stmts = new IBirStatement[] { Run(Delegate("first", owner: foreignOwner)), Run(Delegate("foreign", "first")) },
                Result = Delegate("first", "other-spelling", sourceOwner) },
            Lifted = new[] { Generated("first", Point()) },
        };
        var defaultOwner = new BirFunctionDeclaration { Attrs = new[] { DefaultBirCarrier.Create(0, defaultCarrier) } };
        OpaqueCarrierTypeBinding.ApplyAll([new BirFileDeclaration { Methods = new[] { defaultOwner }, Types = root.Types }], refs);
        var importedDefault = DefaultBirCarrier.Decode(defaultOwner.Attrs.Value[0]);
        OpaqueCarrierTypeBinding.BindImportedExecutablePayload((BirGraphValue)importedDefault, "Producer");
        var hoisted = new System.Collections.Generic.List<BirFunctionDeclaration>();
        var materialized = (BirValueBlock)DefaultArgSplice.MaterializeDefault(importedDefault, hoisted, new BirFileDeclaration { FileClass = "Consumer" });
        if (materialized.Result.Value is not BirNewDelegate defaultUse || defaultUse.Method.Value != hoisted.Single().Name.Value
            || defaultUse.DeclarationId.Value != hoisted.Single().DeclarationId.Value
            || defaultUse.CalleeOwner.Value is not TypeNode.Fqn { Name: "Consumer", DeclarationAssembly: null }
            || !((BirGraphValue)((BirExpressionStatement)materialized.Stmts.Value[0]).Expr.Value).StructurallyEquals(Delegate("first", owner: foreignOwner))
            || !((BirGraphValue)((BirExpressionStatement)materialized.Stmts.Value[1]).Expr.Value).StructurallyEquals(Delegate("foreign", "first")))
            throw new InvalidOperationException("Default carrier changed a foreign or unrelated lift identity");

        // Defaults prepared inside a published inline body have a newly
        // allocated local declaration that must itself travel with that body.
        var take = new BirFunctionDeclaration {
            Name = "take", DeclarationId = "take-default-lift", Static = true, Mods = new BirModifiers { Inline = true },
            Params = new[] { new BirParameter { Name = "callback", Type = defaultUse.FuncType,
                Attrs = new[] { DefaultBirCarrier.Create(0, (BirGraphValue)importedDefault) } } },
            Ret = integer, Body = Array.Empty<IBirStatement>(),
        };
        var forwardCall = new BirCallInline {
            Owner = new TypeNode.Fqn("Relay"), Callee = new TypeNode.Fqn("Relay.take"),
            DeclarationId = take.DeclarationId, Pc = 1, Ga = 0, Args = new IBirExpression[] { null },
            SemanticOwner = "Relay", RetType = integer,
        };
        var forward = new BirFunctionDeclaration {
            Name = "forward", DeclarationId = "forward-default-lift", Static = true, Mods = new BirModifiers { Inline = true },
            Params = Array.Empty<BirParameter>(), Ret = integer, Body = new IBirStatement[] { Run(forwardCall) },
        };
        var relay = new BirFileDeclaration { FileClass = "Relay", Methods = new[] { take, forward } };
        DefaultArgSplice.PrepareInlineDefaults([relay], refs)();
        new InlineBirIndex().Stash([relay]);
        var forwarded = ExecutableBirCodec.ReadInline(ExecutableBirCodec.Codec, forward.InlineBir.Value);
        var prepared = (BirValueBlock)((BirCallInline)((BirExpressionStatement)forwarded.Body.Value.Single()).Expr.Value)
            .PreparedDefaults.Value.Single();
        var selectedLift = (BirNewDelegate)prepared.Result.Value;
        var currentLift = relay.Methods.Value.Single(candidate => candidate.DeclarationId.OrDefault() == selectedLift.DeclarationId.Value);
        if (forwarded.Lifted.Value is not [var carried] || carried.DeclarationId.Value != currentLift.DeclarationId.Value
            || currentLift.PayloadLift.IsPresent || carried.PayloadLift.IsPresent)
            throw new InvalidOperationException("Inline publication lost the exact declaration from a prepared default");
        Console.WriteLine("[typed executable inline stash] self-test OK (transitive lifted, receivers, selection, source spans, independent materialization)");
    }
}
