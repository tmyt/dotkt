using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class DeclarationIdentityBinding
{
    static void SelfTestSourceBinding()
    {
        static void Require(bool value, string message)
        { if (!value) throw new InvalidOperationException("Selected reference binding: " + message); }
        var integer = new TypeNode.Fqn("kotlin.Int");
        var metadata = new ReferenceDotKtMetadata();
        var producer = new DeclaringReference("ProducerLibrary", "PhysicalProducer", Guid.Empty);
        var namesake = producer with { AssemblyName = "OtherProducerLibrary" };
        metadata.Member("Producer", new MemberBinding("Producer", "physicalRead", 1, null, false, true,
            ParamTypeNodes: new TypeNode[] { integer }, DeclarationId: "ordinary", DeclarationSourceName: "read",
            DeclarationPhysicalOwner: "PhysicalProducer") { DeclaringReference = producer });
        metadata.Member("Producer", new MemberBinding("Producer", "intrinsic", 1, "System.Math.Abs", false, true,
            ParamTypeNodes: new TypeNode[] { integer }, DeclarationId: "intrinsic"));
        metadata.Member("Producer", new MemberBinding("Producer", "physicalFactory", 1, null, false, true,
            ParamTypeNodes: new TypeNode[] { integer }, DeclarationId: "factory", ArrayFactoryKind: "vararg") { DeclaringReference = namesake });
        metadata.Member("kotlin.Array", new MemberBinding("kotlin.Array", "physicalMember", 0, null, false, false,
            ParamTypeNodes: Array.Empty<TypeNode>(), DeclarationId: "alias"));
        var refs = ReferenceMetadataIndex.DefaultDemandTestIndex(metadata);
        var signature = new TypeNode[] { new TypeNode.Tv("method", 1) };
        var direct = new BirCallStatic { Method = "intrinsic", Target = BirStaticTarget.Kotlin("intrinsic"), Sig = signature };
        var outer = new BirCallStatic { Method = "read", Target = BirStaticTarget.Kotlin("ordinary"), Prop = "get",
            Args = new IBirExpression[] { direct } };
        var factory = new BirCallStatic { Method = "factory", Target = BirStaticTarget.Kotlin("factory"), DeclarationReferencedFactory = false };
        var intrinsic = new BirCallInstance { Method = "intrinsic", Target = BirInstanceTarget.Kotlin(default, "intrinsic") };
        var bound = new BirNewBoundDelegate { Method = "intrinsic", DeclarationId = "intrinsic" };
        var alias = new BirCallInstance { Method = "member", Target = BirInstanceTarget.Kotlin(default, "alias"), Prop = "get" };
        var local = new BirNewDelegate { Method = "local", DeclarationId = "ordinary" };
        var context = new BirCallStatic { Method = "coroutineContext", Prop = "get", Target = BirStaticTarget.Kotlin("context-unbound") };
        var unknown = new BirCallStatic { Method = "unknown", Target = BirStaticTarget.Kotlin("unknown") };
        IBirExpression[] expressions = { outer, factory, intrinsic, bound, alias, context, unknown };
        var statements = expressions.Select(expression => new BirExpressionStatement { Expr = OptionalField<IBirExpression>.Of(expression) }).ToArray();
        var method = new BirFunctionDeclaration { Name = "test", Body = statements.Cast<IBirStatement>().ToArray() };
        var root = new BirFileDeclaration { FileClass = "Consumer", Methods = new[] { method } };
        var importedOwner = new TypeNode.Fqn("Producer") { KotlinAssembly = "ProducerLibrary" };
        var selectedOwner = importedOwner with { Name = "BaseContract" };
        var imported = new BirCallInstance { Method = "unrelatedLabel", Target = BirInstanceTarget.Inherited(importedOwner, new[] { new BirOverride { Owner = selectedOwner, DeclarationId = "ordinary" } }),
 };
        DeclarationSelectionCustody.ValidateInput(imported, "test");
        imported.Overrides.Value[0].DeclarationId = default;
        bool MissingSelectionRejected(BirGraphValue input)
        {
            try { DeclarationSelectionCustody.ValidateInput(input, "test"); }
            catch (InvalidOperationException) { return true; }
            return false;
        }
        Require(MissingSelectionRejected(imported), "an unkeyed override cannot replace the selected Kotlin declaration");
        var getter = imported with { Prop = "get" };
        Require(MissingSelectionRejected(getter), "a scoped Kotlin property getter cannot replace its selected accessor with a label");
        getter.Target = getter.Target.WithOverrides(new[] { new BirOverride { Kind = "getter", Owner = selectedOwner, DeclarationId = "ordinary" } });
        DeclarationSelectionCustody.ValidateInput(getter, "test");
        Require(MissingSelectionRejected(getter with { Target = getter.Target.WithOverrides(new[] {
            new BirOverride { Kind = "getter", DeclarationId = "ordinary" },
        }) }), "an ownerless accessor edge cannot choose a declaring application");
        var importedStatic = new BirCallStatic { Method = "unrelatedLabel",
            Target = BirStaticTarget.Native("selected", ownerType: new TypeNode.Fqn("System.Math") { Assembly = "System.Runtime" }) };
        DeclarationSelectionCustody.ValidateInput(importedStatic, "test");
        importedStatic.Target = importedStatic.Target.ConsumeNativeKey();
        Require(MissingSelectionRejected(importedStatic), "a scoped static method still needs an exact declaration");
        importedStatic.Prop = "get";
        Require(MissingSelectionRejected(importedStatic), "a scoped CLR property getter cannot replace its selected accessor with a label");
        var nativeOwner = importedStatic.OwnerType.Value;
        var nativeStatic = new BirNativeStatic { Type = nativeOwner, Method = "staticLabel", NativeMethodKey = "selected" };
        DeclarationSelectionCustody.ValidateInput(nativeStatic, "test");
        nativeStatic.NativeMethodKey = default;
        foreach (var request in new BirGraphValue[] { nativeStatic,
            new BirNativeInstance { Type = nativeOwner }, new BirGenericStatic { Type = nativeOwner },
            new BirGenericInstance { Type = nativeOwner }, new BirConstrainedCall { Target = BirConstrainedTarget.Lowered(nativeOwner) } })
            Require(MissingSelectionRejected(request), $"scoped {((BirGraphNode)request).Tag} cannot enter with only a signature");
        var eventOwner = new TypeNode.Fqn("Local");
        var read = new BirEventGet { Type = eventOwner, Name = "DisplayOnly", EventDeclarationId = "local-event" };
        var forwarder = new BirClrEventForwarder { OwnerType = eventOwner, Name = "DisplayOnly", EventDeclarationId = "forwarding-event",
            TargetEventDeclarationId = "local-event" };
        DeclarationSelectionCustody.ValidateInput(read, "test");
        DeclarationSelectionCustody.ValidateInput(forwarder, "test");
        var eventSlot = new BirNativeEventBinding { AddKey = "add", RemoveKey = "remove" };
        Require(MissingSelectionRejected(read with { EventDeclarationId = default })
            && MissingSelectionRejected(forwarder with { TargetEventDeclarationId = default })
            && MissingSelectionRejected(read with { NativeEvent = eventSlot })
            && MissingSelectionRejected(forwarder with { NativeEvent = eventSlot })
            && MissingSelectionRejected(read with { Type = nativeOwner }),
            "every event read and forwarding target requires one selected declaration in the appropriate scope");
        var methods = root.Methods.Value;
        var body = method.Body.Value;
        BindReferenced(root, refs, new HashSet<string>(), deferUnknown: true);
        Require(ReferenceEquals(root.Methods.Value, methods) && ReferenceEquals(method.Body.Value, body)
            && ReferenceEquals(statements[0].Expr.Value, outer) && outer.Method.Value == "physicalRead"
            && outer.Owner.Value == new TypeNode.Fqn("PhysicalProducer") { KotlinAssembly = "ProducerLibrary" }
            && outer.CalleeOwner.Value == outer.Owner.Value
            && !outer.Prop.IsPresent && outer.DeclarationId.Value == "ordinary", "owning postorder/physical association/early ID retention changed");
        Require(ReferenceEquals(outer.Args.Value[0], direct) && direct.DeclarationReferencedIntrinsic.Value
            && ReferenceEquals(direct.Sig.Value, signature), "nested intrinsic call lost its selected signature");
        Require(factory.DeclarationReferencedFactory.Value && !factory.Owner.IsPresent && factory.Method.Value == "factory"
            && intrinsic.DeclarationReferencedIntrinsic.Value && intrinsic.Method.Value == "intrinsic"
            && bound.DeclarationReferencedIntrinsic.Value && alias.Method.Value == "member" && alias.Prop.Value == "get"
            && context.Method.Value == "coroutineContext" && context.DeclarationId.Value == "context-unbound"
            && unknown.DeclarationId.Value == "unknown", "factory/intrinsic/alias/context/deferred-unbound policies diverged");

        var localRoot = new BirFileDeclaration { Methods = new[] { new BirFunctionDeclaration { Body = new IBirStatement[] {
            new BirExpressionStatement { Expr = local } } } } };
        BindReferenced(localRoot, refs, new HashSet<string> { "ordinary" }, deferUnknown: true);
        Require(local.Method.Value == "local" && !local.CalleeOwner.IsPresent, "local selected identity was rebound externally");

        var late = new BirCallStatic { Method = "factory", Target = BirStaticTarget.Kotlin("factory"), DeclarationReferencedFactory = false };
        var lateRoot = new BirFileDeclaration { Methods = new[] { new BirFunctionDeclaration { Body = new IBirStatement[] {
            new BirExpressionStatement { Expr = late } } } } };
        BindReferenced(lateRoot, refs, new HashSet<string>());
        Require(late.Method.Value == "physicalFactory" && !late.DeclarationReferencedFactory.IsPresent && !late.DeclarationId.IsPresent
            && late.Owner.Value == new TypeNode.Fqn("PhysicalProducer") { KotlinAssembly = "OtherProducerLibrary" },
            "declined factory was re-marked or late physical binding kept the consumed identity");
        var preserve = new BirCallStatic { Method = "read", Target = BirStaticTarget.Kotlin("ordinary") };
        var preservedRoot = new BirFileDeclaration { Methods = new[] { new BirFunctionDeclaration { Body = new IBirStatement[] {
            new BirExpressionStatement { Expr = preserve } } } } };
        BindReferenced(preservedRoot, refs, new HashSet<string>(), preserveForScalarResolution: true);
        Require(preserve.DeclarationId.Value == "ordinary", "scalar-resolution identity was consumed too early");
        Console.WriteLine("[typed selected reference binding] self-test OK (shared plan, exact identity, owning postorder, intrinsic/factory/context and signatures)");
    }
}
