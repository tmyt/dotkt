using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class GenericStaticOwnerBinding
{
    internal static void SelfTestPlacement()
    {
        var semanticOwner = new TypeNode.Fqn("Generic");
        var outerVariable = new TypeNode.Tv("type", 0);
        var create = new BirNewDelegate { Method = "renamed",
            CalleeOwner = new TypeNode.Fqn("Generic", new TypeNode[] { outerVariable }), DeclarationId = "helper-id" };
        var repeated = create with { Method = "other-spelling" };
        var siblingUse = create with { Method = "sibling-spelling" };
        var nestedUse = create with { DeclarationId = "nested-id" };
        var unselectedUse = create with { DeclarationId = "unselected-id" };
        var foreign = create with { Method = "lifted", CalleeOwner = semanticOwner with { KotlinAssembly = "Producer" } };
        var producerRelative = create with { Method = "lifted", CalleeOwner = semanticOwner with { ProducerRelative = true } };
        var linked = create with { Method = "lifted", CalleeOwner = semanticOwner,
            MemberRef = new BirMemberReference { Assembly = "Producer" } };
        var sourceUse = create with { DeclarationId = "source-id" };
        var foreignBefore = foreign.DeepClone();
        var producerRelativeBefore = producerRelative.DeepClone();
        var unselectedBefore = unselectedUse.DeepClone();
        var linkedBefore = linked.DeepClone();
        var field = new BirFieldDeclaration {
            Name = "callback", Type = new TypeNode.Fqn("kotlin.Any"), Static = true, KotlinStatic = true,
            Init = OptionalField<IBirExpression>.Of(create), Vis = "private",
        };
        var argument = new BirConstant { Type = new TypeNode.Fqn("kotlin.Int"), Value = new BirLiteral.IntegerLiteral(7) };
        var read = new BirEventGet { Type = new TypeNode.Fqn("Generic"), Name = "Changed", Static = true };
        var raise = new BirEventRaise { Type = new TypeNode.Fqn("Generic"), Event = "Changed", Static = true,
            Args = new IBirExpression[] { argument } };
        // The target owner's F-bound is declaration metadata, not a capture of this member's lexical frame.
        var access = new BirCallStatic {
            Target = BirStaticTarget.Lowered(ownerType: new TypeNode.Fqn("Generic")),
            Method = "source",
            MemberOwnerTypeParams = new[] { new BirTypeParameter { Name = "T", Constraints = new TypeNode[] {
                new TypeNode.Fqn("Comparable", new TypeNode[] { new TypeNode.Tv("type", 0) }) } } } };
        if (ContainsOwnerTypeVariable(access) || !ContainsOwnerTypeVariable(new BirFunctionDeclaration {
            TypeParams = new[] { new BirTypeParameter { Name = "M", Constraints = new TypeNode[] { new TypeNode.Tv("type", 0) } } },
        })) throw new InvalidOperationException("Generic static capture check confused a declaration descriptor with lexical bounds");
        var text = new TypeNode.Fqn("kotlin.String");
        var construction = new BirNew {
            Type = new TypeNode.Fqn("Target", new TypeNode[] { text }), ArgTypes = new TypeNode[] { text },
            Args = new IBirExpression[] { new BirConstant { Type = text, Value = new BirLiteral.TextLiteral("closed") } },
            MemberOwnerTypeParams = access.MemberOwnerTypeParams.Value.Select(parameter => (BirTypeParameter)parameter.DeepClone()).ToArray(),
            MemberMethodTypeParams = new[] { new BirTypeParameter { Name = "M", Constraints = new TypeNode[] { outerVariable } } },
            MemberSignature = new TypeNode[] { outerVariable },
            MemberReturnType = new TypeNode.Fqn("Target", new TypeNode[] { outerVariable }),
        };
        var constructionSnapshot = construction.DeepClone();
        if (ContainsOwnerTypeVariable(construction) || !construction.StructurallyEquals(constructionSnapshot))
            throw new InvalidOperationException("Generic static capture check read target constructor descriptors in the enclosing frame");
        var targetCall = new BirCallStatic {
            Target = BirStaticTarget.Lowered(ownerType: new TypeNode.Fqn("Target", new TypeNode[] { text })),
            Method = "read", TypeArgs = new TypeNode[] { text }, ArgTypes = new TypeNode[] { outerVariable },
            Sig = new TypeNode[] { outerVariable }, Args = Array.Empty<IBirExpression>() };
        if (ContainsOwnerTypeVariable(targetCall))
            throw new InvalidOperationException("Generic static capture check read target call signatures in the enclosing frame");
        foreach (var lexicalUse in new BirGraphValue[] {
            construction with { Type = new TypeNode.Fqn("Target", new TypeNode[] { outerVariable }) },
            construction with { ArgTypes = new TypeNode[] { outerVariable } },
            construction with { Args = new IBirExpression[] { new BirLocal { Binding = new BirLocalBinding(), Sty = outerVariable } } },
            targetCall with { Target = targetCall.Target.WithOwnerType(new TypeNode.Fqn("Target", new TypeNode[] { outerVariable })) },
            targetCall with { TypeArgs = new TypeNode[] { outerVariable } },
            new BirInlineCapture { SharedCellTypeParams = new[] {
                new BirTypeParameter { Name = "Captured", Constraints = new TypeNode[] { outerVariable } } } },
        })
            if (!ContainsOwnerTypeVariable(lexicalUse))
                throw new InvalidOperationException("Generic static capture check ignored a live owner-frame use or capture bound");
        var source = new BirFunctionDeclaration { Name = "source", Static = true, KotlinStatic = true, DeclarationId = "source-id",
            Body = new IBirStatement[] { Expr(read), Expr(raise), Expr(access), Expr(construction), Expr(repeated), Expr(foreign),
                Expr(producerRelative), Expr(linked), Expr(sourceUse) } };
        var helper = new BirFunctionDeclaration { Name = "lifted", Static = true, Generated = true, SemanticOwner = "Generic", DeclarationId = "helper-id",
            TypeParams = new[] { new BirTypeParameter { Name = "M" } }, Ret = new TypeNode.Tv("method", 0), Body = new[] { Expr(nestedUse) } };
        var nested = new BirFunctionDeclaration { Name = "nested-lifted", Static = true, Generated = true, SemanticOwner = "Generic",
            DeclarationId = "nested-id" };
        var unselected = helper with { DeclarationId = "unselected-id", Body = default };
        var property = new BirPropertyDeclaration { Name = "Property", KotlinStatic = true };
        var @event = new BirClrEventBacking { Name = "Changed", Static = true };
        var owner = new BirClassDefinition { Kind = "class", Name = "Generic", TypeParams = new[] { new BirTypeParameter { Name = "T" } },
            Fields = new[] { field }, Methods = new[] { source }, Properties = new[] { property }, ClrEvents = new[] { @event } };
        var privateNested = new BirClassDefinition { Kind = "class", Name = "Generic.Private", SemanticOwner = "Generic", Vis = "private" };
        var protectedNested = new BirClassDefinition { Kind = "class", Name = "Generic.Protected", SemanticOwner = "Generic", Vis = "protected" };
        var implementation = new BirClassDefinition { Kind = "class", Name = "Implementation", Generated = true,
            SemanticOwner = "Generic", StaticSemanticOwner = "Generic" };
        var root = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { owner, privateNested, protectedNested } };
        var siblingCaller = new BirFunctionDeclaration { Name = "siblingCaller", Body = new IBirStatement[] { Expr(siblingUse), Expr(unselectedUse) } };
        var sibling = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { implementation },
            Methods = new[] { helper, nested, unselected, siblingCaller } };
        var roots = new[] { root, sibling };
        Materialize(roots);
        var carrier = root.Types.Value.Single(type => type.StaticCarrier.HasValue);
        var carrierName = "Generic" + Marker;
        if (carrier.Name.OrDefault() != carrierName || carrier.StaticCarrier.Value.Owner.OrDefault() != "Generic"
            || carrier.StaticCarrier.Value.OwnerDefinition.Value != owner.DefinitionKey.Value
            || protectedNested.RoundtripTypeFacts?.Visibility != "protected"
            || TypeParameterFrame.Count(carrier) != 0 || carrier.Fields.Value.Length != 2
            || !ReferenceEquals(carrier.Fields.Value[0], field) || field.Vis.OrDefault() != "private"
            || carrier.Fields.Value[1].Name.OrDefault() != CarrierInitMarker
            || !carrier.Methods.Value.SequenceEqual(new[] { source, helper, nested }, ReferenceEqualityComparer.Instance)
            || !ReferenceEquals(carrier.Properties.Value.Single(), property) || !ReferenceEquals(carrier.ClrEvents.Value.Single(), @event)
            || source.DeclarationId.OrDefault() != "source-id" || helper.DeclarationId.OrDefault() != "helper-id"
            || source.KotlinStatic.IsPresent || helper.KotlinStatic.IsPresent || field.KotlinStatic.IsPresent || property.KotlinStatic.IsPresent
            || !sibling.Methods.Value.SequenceEqual(new[] { unselected, siblingCaller }, ReferenceEqualityComparer.Instance)
            || helper.SemanticOwner.IsPresent || nested.SemanticOwner.IsPresent || unselected.SemanticOwner.OrDefault() != "Generic"
            || create.CalleeOwner.Value != new TypeNode.Fqn(carrierName) || create.DeclarationId.OrDefault() != "helper-id" || create.Method.Value != "lifted"
            || repeated.CalleeOwner.Value != create.CalleeOwner.Value || repeated.Method.Value != create.Method.Value
            || siblingUse.CalleeOwner.Value != create.CalleeOwner.Value || siblingUse.Method.Value != create.Method.Value
            || sourceUse.CalleeOwner.Value != create.CalleeOwner.Value || sourceUse.Method.Value != "source"
            || nestedUse.CalleeOwner.Value != create.CalleeOwner.Value || nestedUse.Method.Value != "nested-lifted"
            || !unselectedUse.StructurallyEquals(unselectedBefore) || !foreign.StructurallyEquals(foreignBefore)
            || !producerRelative.StructurallyEquals(producerRelativeBefore) || !linked.StructurallyEquals(linkedBefore)
            || owner.Methods.Value.Length != 0 || owner.Properties.Value.Length != 0 || owner.ClrEvents.Value.Length != 0
            || owner.Fields.Value.Single().Name.OrDefault() != OwnerInitTrigger
            || owner.Fields.Value.Single().Init.Value is not BirStaticFieldGet { OwnerType.Value: TypeNode.Fqn { Name: var sentinelOwner } } || sentinelOwner != carrierName
            || privateNested.Vis.OrDefault() != "internal" || privateNested.NestedIn.OrDefault() != carrierName
            || protectedNested.Vis.OrDefault() != "public" || protectedNested.NestedIn.OrDefault() != carrierName
            || implementation.SemanticOwner.OrDefault() != carrierName || implementation.StaticSemanticOwner.IsPresent)
            throw new InvalidOperationException("Generic static placement lost declaration identity, source frames, or initialization ownership");
        var engine = new InlineExpansion(new InlinePassContext {
            File = root, References = null, Bodies = null, CompanionExtensions = null,
            NextSpliceIdentity = () => 1, AppLocalMethodIds = InlineSplice.CollectAppLocalMethodIds(roots),
        });
        var inner = new TypeNode.Fn(false, text, Array.Empty<TypeNode>());
        var lambda = new BirInlineLambda { Result = create with { FuncType = inner, TypeArgs = new TypeNode[] { text } } };
        foreach (var suspending in new[] { false, true })
            if (!engine.MaterializeCarrier(lambda, new TypeNode.Fn(suspending, inner, Array.Empty<TypeNode>()), [], carrierName).Succeeded)
                throw new InvalidOperationException("Inline materialization lost the local delegate's selected identity after static placement");
        ApplyEventOwnersAll(roots, null);
        if (read.Type.Value != new TypeNode.Fqn(carrierName) || raise.Type.Value != new TypeNode.Fqn(carrierName)
            || !ReferenceEquals(raise.Args.Value.Single(), argument) || !ReferenceEquals(((BirExpressionStatement)source.Body.Value[0]).Expr.Value, read))
            throw new InvalidOperationException("Generic static event binding changed expression identity or arguments");

        BirFunctionDeclaration CollisionHelper(string id) => new() {
            Name = "same-name", Generated = true, Static = true, SemanticOwner = "Generic", DeclarationId = id,
        };
        var collisionOwner = new BirClassDefinition { Name = "Generic", TypeParams = new[] { new BirTypeParameter { Name = "T" } },
            Methods = new[] { new BirFunctionDeclaration { Name = "use", Static = true, KotlinStatic = true, Body = new IBirStatement[] {
                Expr(new BirNewDelegate { Method = "same-name", CalleeOwner = semanticOwner, DeclarationId = "one" }),
                Expr(new BirNewDelegate { Method = "same-name", CalleeOwner = semanticOwner, DeclarationId = "two" }),
            } } } };
        var collision = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { collisionOwner },
            Methods = new[] { CollisionHelper("one"), CollisionHelper("two") } };
        try { Materialize([collision]); }
        catch (InvalidOperationException error) when (error.Message.Contains("same-name' collides with a different declaration", StringComparison.Ordinal)) { return; }
        throw new InvalidOperationException("Generic static placement accepted two different selected declarations with one physical name");

        static BirExpressionStatement Expr(IBirExpression value) => new() { Expr = OptionalField<IBirExpression>.Of(value) };
    }
}
