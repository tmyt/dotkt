using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ClrMemberResolution
{
    internal static void SourceLocalDelegateTargetsSelfTest()
    {
        static void Need(bool value, string reason)
        { if (!value) throw new InvalidOperationException("Source local delegate targets: " + reason); }
        var references = ReferenceMetadataIndex.Build(new[] { typeof(object).Assembly.Location });
        {
            var integer = new TypeNode.Fqn("System.Int32"); var text = new TypeNode.Fqn("System.String");
            var erased = new TypeNode.Fqn("System.Object"); var unit = new TypeNode.Fqn("void");
            var ownerVariable = new TypeNode.Tv("type", 0); var methodVariable = new TypeNode.Tv("method", 0);
            BirFunctionDeclaration Method(string name, string identity, TypeNode result, params TypeNode[] parameters) => new() {
                Name = name, DeclarationId = identity, Ret = result,
                Params = parameters.Select((type, index) => new BirParameter { Name = "p" + index, Type = type }).ToArray(),
            };
            BirExpressionStatement Evaluate(IBirExpression expression) => new() { Expr = OptionalField<IBirExpression>.Of(expression) };
            var generic = Method("physicalName", "selected-id", text, ownerVariable, methodVariable);
            generic.TypeParams = new[] { new BirTypeParameter { Name = "M" } };
            var owner = new BirClassDefinition { Kind = "class", Name = "Owner", TypeParams = new[] { new BirTypeParameter { Name = "T" } },
                Methods = new[] { generic, Method("bound", "bound-id", text, ownerVariable) } };
            var receiver = new BirLocal { Binding = new BirLocalBinding(), Sty = new TypeNode.Fqn("Owner", new TypeNode[] { text }) };
            var closedSignature = new TypeNode[] { text, integer };
            var ordinary = new BirCallInstance { Target = BirInstanceTarget.Kotlin(new TypeNode.Fqn("Owner", new TypeNode[] { text }), "selected-id"), Method = "previousName",
                TypeArgs = new TypeNode[] { integer }, Sig = closedSignature, Ret = text,
                Recv = OptionalField<IBirExpression>.Of(receiver), Args = new IBirExpression[] {
                    new BirLocal { Binding = new BirLocalBinding(), Sty = text }, new BirLocal { Binding = new BirLocalBinding(), Sty = integer } } };
            var bound = new BirNewBoundDelegate { OwnerType = new TypeNode.Fqn("Owner", new TypeNode[] { text }), Method = "old-name",
                DeclarationId = "bound-id", Sig = new TypeNode[] { text }, Recv = OptionalField<IBirExpression>.Of(new BirLocal { Binding = new BirLocalBinding() }),
                FuncType = new TypeNode.Fn(false, text, new TypeNode[] { text }) };
            var lift = Method("lift", "lift-id", methodVariable, methodVariable);
            lift.TypeParams = new[] { new BirTypeParameter { Name = "M" } };
            var direct = new BirNewDelegate { CalleeOwner = new TypeNode.Fqn("Functions"), Method = "lift", DeclarationId = "lift-id",
                TypeArgs = new TypeNode[] { text }, Sig = new TypeNode[] { text }, FuncType = new TypeNode.Fn(false, text, new TypeNode[] { text }) };
            var intFunction = new TypeNode.Fn(false, integer, new TypeNode[] { integer });
            var textFunction = new TypeNode.Fn(false, text, new TypeNode[] { text });
            var intOverload = Method("choose", "int-overload", unit, erased);
            intOverload.Params.Value[0].FunctionSignatureType = intFunction;
            var textOverload = Method("choose", "text-overload", unit, erased);
            textOverload.Params.Value[0].FunctionSignatureType = textFunction;
            var discriminator = new TypeNode[] { intFunction };
            var selected = new BirCallStatic {
                Target = BirStaticTarget.Lowered(new TypeNode.Fqn("Functions")),
                Method = "choose", Sig = new TypeNode[] { erased },
                LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(intOverload), FunctionCallSignature = discriminator, Args = new IBirExpression[] { new BirLocal { Binding = new BirLocalBinding(), Sty = erased } } };
            var ambiguous = new BirCallStatic {
                Target = BirStaticTarget.Lowered(new TypeNode.Fqn("Functions")),
                Method = "choose", Sig = new TypeNode[] { erased },
                FunctionCallSignature = discriminator, Args = new IBirExpression[] { new BirLocal { Binding = new BirLocalBinding(), Sty = erased } } };
            var byIdentity = new BirCallStatic {
                Target = BirStaticTarget.Kotlin("text-overload", owner: new TypeNode.Fqn("Functions")),
                Method = "old-selected-name",
                Sig = new TypeNode[] { integer }, Args = new IBirExpression[] { new BirLocal { Binding = new BirLocalBinding(), Sty = erased } } };
            var action = new TypeNode.Fqn("System.Action");
            var originalDelegateSlot = new TypeNode.Fqn("System.Func`1", new TypeNode[] { text });
            var callback = Method("callback", "callback-id", unit);
            var actualDelegate = new BirNewDelegate { CalleeOwner = new TypeNode.Fqn("Functions"), Method = "callback", DeclarationId = "callback-id",
                Sig = Array.Empty<TypeNode>(), FuncType = new TypeNode.Fn(false, unit, Array.Empty<TypeNode>()),
                DotktDelegateSlot = originalDelegateSlot };
            var accept = Method("accept", "accept-id", unit, action);
            var caller = new BirCallStatic {
                Target = BirStaticTarget.Kotlin("accept-id", calleeOwner: new TypeNode.Fqn("Functions"), owner: new TypeNode.Fqn("WrongOwner")),
                Method = "accept", Sig = new TypeNode[] { action }, Args = new IBirExpression[] { actualDelegate } };
            var unselectedDelegate = (BirNewDelegate)actualDelegate.DeepClone();
            var unselectedCaller = caller with { Target = caller.Target.ConsumeDeclaration(), Args = new IBirExpression[] { unselectedDelegate } };
            var closure = new BirNewClosure { ClosureType = new TypeNode.Fqn("Closure"), Method = "invoke",
                FuncType = new TypeNode.Fn(false, unit, new TypeNode[] { erased }), Captures = Array.Empty<IBirExpression>() };
            var closureMethod = Method("invoke", "invoke-id", unit, erased); closureMethod.Params.Value[0].FunctionSignatureType = intFunction;
            var ifaceMethod = Method("apply", "iface-id", unit, action);
            var iface = new BirInterfaceDefinition { Name = "Interface", Kind = "interface", Methods = new[] { ifaceMethod } };
            var constrainedDelegate = new BirNewDelegate { CalleeOwner = new TypeNode.Fqn("Functions"), Method = "callback", DeclarationId = "callback-id",
                Sig = Array.Empty<TypeNode>(), FuncType = new TypeNode.Fn(false, unit, Array.Empty<TypeNode>()) };
            var constrainedSignature = new TypeNode[] { action };
            var constrained = new BirConstrainedCall { Target = BirConstrainedTarget.Kotlin(new TypeNode.Fqn("Interface"), "iface-id"), RecvType = new TypeNode.Tv("method", 0),
                Method = "apply", Sig = constrainedSignature, Args = new IBirExpression[] { constrainedDelegate } };
            var body = new IBirStatement[] { Evaluate(ordinary), Evaluate(bound), Evaluate(direct), Evaluate(selected), Evaluate(ambiguous),
                Evaluate(byIdentity), Evaluate(caller), Evaluate(unselectedCaller), Evaluate(closure), Evaluate(constrained) };
            var use = Method("use", "use-id", unit); use.Body = body;
            use.TypeParams = new[] { new BirTypeParameter { Name = "Receiver", Constraints = new TypeNode[] { new TypeNode.Fqn("Interface") } } };
            var saved = new byte[] { 1, 3, 2 }; use.InlineBir = saved;
            var first = new BirFileDeclaration { FileClass = "Functions", Methods = new[] { lift, callback, accept, intOverload, use },
                Types = new IBirTypeDeclaration[] { owner, iface, new BirClassDefinition { Kind = "class", Name = "Closure", Methods = new[] { closureMethod } } } };
            // Facade membership merges; do not drop either same-physical-owner declaration vector.
            var second = new BirFileDeclaration { FileClass = "Functions", Methods = new[] { textOverload } };
            var sourceMethods = first.Methods.Value; var sourceOwnerMethods = owner.Methods.Value;
            ResolveLocalDelegateTargetsSource(new[] { first, second }, references);
            Need(ReferenceEquals(ordinary.Sig.Value, closedSignature) && ReferenceEquals(ordinary.Recv.Value, receiver)
                && direct.Sig.Value.SequenceEqual(new TypeNode[] { methodVariable })
                && bound.Sig.Value.SequenceEqual(new TypeNode[] { ownerVariable }) && bound.DeclarationId.Value == "bound-id",
                "open delegate declarations were confused with closed caller signatures/ID-selected current names");
            Need(selected.CalleeParams.Value.Single() == FunctionSignatureIdentity.SignatureType(intOverload.Params.Value[0])
                && byIdentity.CalleeParams.Value.Single() == FunctionSignatureIdentity.SignatureType(textOverload.Params.Value[0])
                && !ambiguous.CalleeParams.IsPresent && ReferenceEquals(selected.FunctionCallSignature.Value, discriminator)
                && selected.Sig.Value.Single() == erased && byIdentity.Sig.Value.Single() == integer,
                "function discriminator, facade merge, exact-ID priority or ambiguity changed");
            Need(ReferenceEquals(caller.Args.Value[0], actualDelegate) && actualDelegate.DotktDelegateSlot.Value == action
                && constrainedDelegate.DotktDelegateSlot.Value == action && ReferenceEquals(constrained.Sig.Value, constrainedSignature)
                && closure.LocalMethodDefinition == null && closure.FuncType.Value == new TypeNode.Fn(false, unit, new TypeNode[] { erased }),
                "selected slot last-writer, constrained owner or initial-vs-physical closure clock changed");
            Need(TypeNodeDataEquality.Equal(unselectedDelegate.DotktDelegateSlot.OrDefault(), originalDelegateSlot),
                "an unselected call descriptor changed the delegate argument's slot");
            Need(ReferenceEquals(first.Methods.Value, sourceMethods) && ReferenceEquals(owner.Methods.Value, sourceOwnerMethods)
                && ReferenceEquals(use.Body.Value, body) && ReferenceEquals(use.InlineBir.Value, saved),
                "target binding cloned declarations/operands or interpreted opaque metadata");
            var once = first.DeepClone(); ResolveLocalDelegateTargetsSource(new[] { first, second }, references);
            Need(first.StructurallyEquals(once), "initial local target binding is not stable on an already-open delegate signature");

            var externalReference = new BirMemberReference { Assembly = "Producer", DeclaringType = new TypeNode.Fqn("Functions") };
            var foreign = direct with { CalleeOwner = new TypeNode.Fqn("Functions") { KotlinAssembly = "Producer" },
                DeclarationId = "foreign-lift", Sig = new TypeNode[] { text } };
            var relative = bound with { CalleeOwner = receiver.Sty.Value,
                OwnerType = new TypeNode.Fqn("Owner", new TypeNode[] { text }) { ProducerRelative = true },
                Sig = new TypeNode[] { text } };
            var linked = foreign with { CalleeOwner = new TypeNode.Fqn("Functions"), MemberRef = externalReference };
            var scopedStatic = byIdentity with { Target = byIdentity.Target.WithOwner(new TypeNode.Fqn("Functions") { Assembly = "Producer" }).WithCalleeOwner(new TypeNode.Fqn("Functions")),
                CalleeParams = default };
            var nativeStatic = byIdentity with { Target = byIdentity.Target.WithNativeKey("native-method-key"), CalleeParams = default };
            var linkedInstance = new BirCallInstance { Target = BirInstanceTarget.Kotlin(new TypeNode.Fqn("Functions"), "int-overload"), Method = "choose",
                Sig = new TypeNode[] { erased }, MemberRef = externalReference };
            var linkedConstrained = new BirConstrainedCall { Target = BirConstrainedTarget.External(externalReference),
                Method = "choose", Sig = new TypeNode[] { erased } };
            IBirExpression[] externalUses = [foreign, relative, linked, scopedStatic, nativeStatic, linkedInstance, linkedConstrained];
            var externalCaller = Method("external", "external-id", unit);
            externalCaller.Body = externalUses.Select(Evaluate).Cast<IBirStatement>().ToArray();
            var externalRoot = new BirFileDeclaration { FileClass = "ExternalCaller", Methods = new[] { externalCaller } };
            var beforeExternal = externalRoot.DeepClone();
            ResolveLocalDelegateTargetsSource([first, second, externalRoot], references);
            Need(externalRoot.StructurallyEquals(beforeExternal),
                "a referenced or producer-relative target entered the local declaration inventory");

            var pointer = new TypeNode.FnPtr(0, 0, 1, ownerVariable, [methodVariable]);
            var pointerParameter = pointer with { Ret = methodVariable, Params = [integer] };
            Need(TypeNodeDataEquality.Equal(PhysicalReferencedDelegateSlot(pointer, [methodVariable], [integer]), pointerParameter),
                "a referenced delegate's selected open slot did not retain the caller frame");
            Console.WriteLine("[source local delegate targets] IDs, exact frames, function identity, slots and clock: OK");
        }
    }
}
