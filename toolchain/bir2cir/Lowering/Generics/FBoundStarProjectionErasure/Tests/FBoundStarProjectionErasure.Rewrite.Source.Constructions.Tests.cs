using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class FBoundStarProjectionErasure
{
    internal static void ConstructionSourceSelfTest()
    {
        static void Require(bool value, string message)
        { if (!value) throw new InvalidOperationException("Owning carrier constructions: " + message); }
        var references = ReferenceMetadataIndex.Build(new[] { typeof(object).Assembly.Location });
        var unit = new TypeNode.Fqn("kotlin.Unit");
        var text = new TypeNode.Fqn("kotlin.String");
        BirFunctionDeclaration Nested(string name) => new() { Name = name, DeclarationId = name,
            Params = Array.Empty<BirParameter>(), Ret = unit, Body = Array.Empty<IBirStatement>() };
        BirValueBlock Operand(BirFunctionDeclaration nested) => new() { Type = text,
            Stmts = new IBirStatement[] { new BirLocalFunction { Id = nested.Name.Value, Decl = nested } },
            Result = OptionalField<IBirExpression>.Of(new BirConstant { Type = text, Value = new BirLiteral.TextLiteral("value") }) };
        try
        {
            var t = new TypeNode.Tv("type", 0);
            var outer = new BirClassDefinition { Name = "ConstructOuter", Kind = "class", Vis = "public",
                TypeParams = new[] { new BirTypeParameter { Name = "T" } }, Methods = Array.Empty<BirFunctionDeclaration>() };
            var outerApplication = new TypeNode.Fqn("ConstructOuter", new TypeNode[] { new TypeNode.Star() });
            var constructor = new BirConstructor { DeclarationId = "construct-inner", Params = new[] {
                new BirParameter { Name = "outer", Outer = true, Type = new TypeNode.Fqn("ConstructOuter", new TypeNode[] { t }) },
                new BirParameter { Name = "value", Type = new TypeNode.Tv("type", 1) },
            }, Body = Array.Empty<IBirStatement>() };
            var inner = new BirClassDefinition { Name = "ConstructOuter.Inner", Kind = "class", Vis = "public",
                SemanticOwner = "ConstructOuter", Mods = new BirModifiers { Inner = true }, OuterTypeParamCount = 1,
                TypeParams = new[] { new BirTypeParameter { Name = "T" }, new BirTypeParameter { Name = "R" } },
                Ctors = new[] { constructor }, Methods = Array.Empty<BirFunctionDeclaration>() };
            var plain = new BirClassDefinition { Name = "ConstructionPlain", Kind = "class", Methods = Array.Empty<BirFunctionDeclaration>(),
                Ctors = new[] { new BirConstructor { DeclarationId = "plain-constructor", Params = new[] {
                    new BirParameter { Name = "outerValue", Type = outerApplication }, new BirParameter { Name = "value", Type = text },
                }, Body = Array.Empty<IBirStatement>() } } };
            var nested = Nested("innerOperandLocal");
            var operand = Operand(nested);
            var receiverParameter = new BirParameter { Name = "outer", Type = outerApplication };
            var receiver = new BirLocal { Binding = receiverParameter.Binding, Sty = outerApplication };
            var signature = constructor.Params.Value.Select(parameter => BirGraphValue.CopyType(parameter.Type.Value)).ToArray();
            var construction = new BirNew {
                Type = new TypeNode.Fqn(inner.Name.Value, new TypeNode[] { new TypeNode.Star(), text }),
                ConstructorDeclarationId = constructor.DeclarationId, MemberSignature = signature,
                ArgTypes = new TypeNode[] { new TypeNode.Fqn("System.Object"), text },
                Args = new IBirExpression[] { receiver, operand },
            };
            var caller = new BirFunctionDeclaration { Name = "construct", DeclarationId = "construct", Ret = unit,
                Params = new[] { receiverParameter },
                Body = new IBirStatement[] { new BirExpressionStatement { Expr = OptionalField<IBirExpression>.Of(construction) } } };
            var root = new BirFileDeclaration { FileClass = "ConstructionCalls", Types = new IBirTypeDeclaration[] { outer, inner, plain },
                Methods = new[] { caller } };
            var context = SourceSynthesisTestContext(root, references);
            var nestedBinding = context.Bindings.GetCapturedSource(nested);
            SynthesizeSource(context.Owners[outer.Name.Value], context);
            var state = new SourceRewriteState(context, (_, _) => null);
            // A selected generic instance slot with both an owner and a method variable.
            var integer = new TypeNode.Fqn("System.Int32");
            var list = ClrMemberResolution.ResolveOwnerType(new TypeNode.Fqn("System.Collections.Generic.List", [integer]), references);
            var convert = list.GetMethods().Single(m => m.Name == "ConvertAll" && m.IsGenericMethodDefinition);
            var selectedList = new TypeNode.Fqn(list.FullName, [integer]) { Assembly = list.Assembly.GetName().Name };
            var function = new TypeNode.Fn(false, new TypeNode.Tv("method", 0), [new TypeNode.Tv("type", 0)]);
            var callback = new BirNewDelegate();
            var binding = new MemberBinding(list.FullName, convert.Name, 1, null, false, false,
                ParamTypeNodes: [function], MetadataToken: convert.MetadataToken) { DeclaringReference = DeclaringReference.Of(list) };
            var imported = (BirCallInstance)InnerFactoryCall(new ProjectedInnerEntry.Imported(selectedList, binding),
                [new BirLocal { Binding = new BirLocalBinding(), Sty = selectedList }, callback], [integer], null, state, projected: true);
            Require(imported._resolvedMethodTypeParams.OrEmpty().Length == 1
                && imported.MemberRef.Value.Assembly.Value == selectedList.Assembly
                && imported.SelectedFunctionParameters?.Single() == function
                && imported.TypeArgs.Value.Single() == integer
                && callback.DotktDelegateSlot.OrDefault() is TypeNode.Fqn { Args: [var input, var output] }
                && input == integer && output == integer, "selected imported factory lost its generic declaration or delegate frame");
            var factory = context.Declarations.InnerFactories(context.Owners[outer.Name.Value]).Values.Single();
            var baseline = (BirCallInstance)BindStarInnerConstructionSource(construction, null, null, state);
            Require(baseline.Sig.Value.Single() is TypeNode.Tv { Scope: "method", I: 0 }
                && baseline.CalleeParams.Value.SequenceEqual(factory.Slot.Params.Value.Select(FunctionSignatureIdentity.SignatureType)),
                "an unmodified inner factory lost its selected method-frame signature");
            var scoped = (BirNew)construction.DeepClone();
            scoped.Type = ((TypeNode.Fqn)construction.Type.Value) with { KotlinAssembly = "OtherProducer" };
            Require(ReferenceEquals(BindStarInnerConstructionSource(scoped, null, null, state), scoped),
                "a selected external inner constructor must not use an identically named local factory");
            var selectedSignature = new TypeNode.Fqn("System.Collections.Generic.List`1",
                new TypeNode[] { new TypeNode.Tv("method", 0) });
            factory.Slot.Params.Value[0].Type = new TypeNode.Fqn("System.Object");
            factory.Slot.Params.Value[0].FunctionSignatureType = selectedSignature;
            var expectedSignature = new TypeNode.Mod(false, selectedSignature, new TypeNode.Fqn("System.Object"));
            var replacement = BindStarInnerConstructionSource(construction, null, null, state);
            ((BirExpressionStatement)caller.Body.Value[0]).Expr = OptionalField<IBirExpression>.Of((IBirExpression)replacement);
            Require(replacement is BirCallInstance call && call.Method.Value == factory.Slot.Name.Value
                && call.LocalMethodDefinition != null && ReferenceEquals(call.LocalMethodDefinition, factory.Slot.LocalMethodDefinition)
                && !call.MemberRef.IsPresent
                && call.OwnerType.Value == new TypeNode.Fqn(context.Owners[outer.Name.Value].ErasedName)
                && ReferenceEquals(call.Recv.Value, receiver) && ReferenceEquals(call.Args.Value.Single(), operand)
                && call.TypeArgs.Value is [TypeNode.Fqn { Name: "kotlin.String" }] && call._innerFactoryArguments.Value
                && call.Sig.Value.Single() == new TypeNode.Fqn("System.Object")
                && call.CalleeParams.Value.Single() == expectedSignature
                && !ReferenceEquals(((TypeNode.Fqn)((TypeNode.Mod)call.CalleeParams.Value[0]).M).Args, selectedSignature.Args)
                && ReferenceEquals(((BirLocalFunction)operand.Stmts.Value[0]).Decl.Value, nested),
                "inner factory lost selected binding/signature/frame, actual receiver or nested operand declaration");
            selectedSignature.Args[0] = text;
            Require(((TypeNode.Fqn)((TypeNode.Mod)((BirCallInstance)replacement).CalleeParams.Value[0]).M).Args[0]
                is TypeNode.Tv { Scope: "method", I: 0 },
                "binding captured an early factory signature or retained its live mutable argument vector");
            var noSignature = new BirNew { Type = construction.Type, ConstructorDeclarationId = constructor.DeclarationId,
                Args = new IBirExpression[] { new BirLocal { Binding = receiverParameter.Binding, Sty = outerApplication }, new BirConstant {
                    Type = text, Value = new BirLiteral.TextLiteral("value") } },
                MemberSignature = Array.Empty<TypeNode>(), ArgTypes = signature };
            Require(ReferenceEquals(BindStarInnerConstructionSource(noSignature, null, null, state), noSignature),
                "an explicitly empty declaration signature fell back to argument types");
            var ordinary = new BirNew { Type = new TypeNode.Fqn(plain.Name.Value), ConstructorDeclarationId = "plain-constructor",
                MemberSignature = new TypeNode[] { outerApplication, text },
                Args = new IBirExpression[] { new BirLocal { Binding = receiverParameter.Binding, Sty = outerApplication }, new BirConstant {
                    Type = text, Value = new BirLiteral.TextLiteral("value") } } };
            Require(ReferenceEquals(BindStarInnerConstructionSource(ordinary, null, null, state), ordinary),
                "a first ordinary source argument was treated as a hidden inner receiver");
            var custody = new SourceDeclarationProjection(new[] { root }, context.Bindings);
            custody.SealSourceContinuations();
            custody.RequireOccurrence(nested);
            Require(ReferenceEquals(nestedBinding.Source, nested),
                "inner construction replaced a registered nested declaration instead of moving its operand");
            context.Bindings.CompleteSourceCustody(custody);
            custody.Release();
            context.Declarations.ReleaseSourceRows();
        }
        finally { OwnerConstrainedMethodLowering.Reset(references); }

        try
        {
            var t = new TypeNode.Tv("type", 0);
            var input = new BirClassDefinition { Name = "ConstructionInput", Kind = "class", Vis = "public",
                TypeParams = new[] { new BirTypeParameter { Name = "T" } }, Methods = Array.Empty<BirFunctionDeclaration>() };
            var holder = new BirClassDefinition { Name = "ConstructionHolder", Kind = "class", Vis = "public",
                TypeParams = new[] { new BirTypeParameter { Name = "T" }, new BirTypeParameter { Name = "F" } },
                Methods = Array.Empty<BirFunctionDeclaration>(),
                Ctors = new[] { new BirConstructor { DeclarationId = "holder-other", Params = Array.Empty<BirParameter>(),
                    Body = Array.Empty<IBirStatement>() }, new BirConstructor { DeclarationId = "holder-constructor", Params = new[] {
                    new BirParameter { Name = "value", Type = new TypeNode.Fqn(input.Name.Value, new TypeNode[] { t }) },
                }, Body = Array.Empty<IBirStatement>() } } };
            var nested = Nested("projectedOperandLocal");
            var projectedInput = new TypeNode.Fqn(input.Name.Value, new TypeNode[] { new TypeNode.Star() });
            var operand = Operand(nested);
            operand.Type = projectedInput;
            var inputParameter = new BirParameter { Name = "input", Type = projectedInput };
            operand.Result = OptionalField<IBirExpression>.Of(new BirLocal { Binding = inputParameter.Binding, Sty = projectedInput });
            var callback = new TypeNode.Fn(false, text, new TypeNode[] { text });
            var construction = new BirNew { Type = new TypeNode.Fqn(holder.Name.Value, new TypeNode[] { new TypeNode.Star(), callback }),
                ConstructorDeclarationId = "holder-constructor",
                MemberSignature = new TypeNode[] { new TypeNode.Fqn(input.Name.Value, new TypeNode[] { t }) },
                Args = new IBirExpression[] { operand } };
            var caller = new BirFunctionDeclaration { Name = "captureConstruction", DeclarationId = "capture-construction", Ret = unit,
                Params = new[] { inputParameter },
                Body = new IBirStatement[] { new BirExpressionStatement { Expr = OptionalField<IBirExpression>.Of(construction) } } };
            var root = new BirFileDeclaration { FileClass = "ProjectedConstructionCalls", Types = new IBirTypeDeclaration[] { input, holder },
                Methods = new[] { caller } };
            var context = SourceSynthesisTestContext(root, references);
            var nestedBinding = context.Bindings.GetCapturedSource(nested);
            foreach (var owner in context.Owners.Values.Where(owner => owner.Needed)) SynthesizeSource(owner, context);
            var state = new SourceRewriteState(context, (_, _) => null);
            foreach (var unsupported in new TypeNode[] {
                new TypeNode.ByRef(text), new TypeNode.Ptr(text), new TypeNode.FnPtr(0, 0, 0, unit, []),
                new TypeNode.Fqn(BirTypeLowering.PointerIntrinsicFqn, [text]),
                new TypeNode.Fqn(FunctionPointerVocabulary.Pointer),
            })
            {
                var refused = false;
                try { _ = LowerProjectedConstructionSource(construction with { MemberSignature = new[] { unsupported } }, state); }
                catch (NotSupportedException error) when (error.Message.Contains("object[] reflection ABI", StringComparison.Ordinal))
                { refused = true; }
                Require(refused, "projected constructor reflection accepted an unboxable argument");
            }
            var replacement = LowerProjectedConstructionSource(construction, state);
            ((BirExpressionStatement)caller.Body.Value[0]).Expr = OptionalField<IBirExpression>.Of((IBirExpression)replacement);
            var invocation = replacement is BirCast cast ? (BirCallStatic)cast.E.Value : (BirCallStatic)replacement;
            Require(invocation.Owner.Value == new TypeNode.Fqn("DotKt.Runtime.CompilerServices.StarProjectionRuntimeKt")
                && invocation.Method.Value == "starProjectionConstruct" && invocation.Args.Value.Length == 3
                && invocation.Args.Value[0] is BirConstructorDefinition { ConstructorDeclarationId.Value: "holder-constructor" }
                && invocation.Args.Value[1] is BirNewArray {
                    Elems.Value: [BirClassReference, BirClassReference { Type.Value: TypeNode.Fn { Clr: "System.Func" } }],
                }
                && invocation.Args.Value[2] is BirNewArray runtime && ReferenceEquals(runtime.Elems.Value.Single(), operand)
                && ReferenceEquals(((BirLocalFunction)operand.Stmts.Value[0]).Decl.Value, nested)
                && ForeignStarProjectionBinding.UsedRuntimeFallback,
                "projected construction lost selected declaration, fallback types or actual runtime operands");
            var token = (BirConstructorDefinition)invocation.Args.Value[0];
            var prematureProjection = new TypedCirProjection(new HashSet<string>(), new BirTypeLowering.PhysicalTypeContext(null, refBuild: true));
            var refusedUnbound = false;
            try { _ = prematureProjection.ProjectCirConstructorDefinition(token); }
            catch (InvalidOperationException error) when (error.Message.Contains("Unconsumed lowering fact", StringComparison.Ordinal))
            { refusedUnbound = true; }
            Require(refusedUnbound, "CIR projection discarded an unresolved constructor declaration identity");
            ClrMemberResolution.ResolveLocalConstructors(new HashSet<string> { holder.Name.Value }, references, new[] { root });
            Require(!token.ConstructorDeclarationId.IsPresent && token.LocalCtorIndex.Value == 1,
                "projected construction did not bind to the selected local constructor ordinal");
            var custody = new SourceDeclarationProjection(new[] { root }, context.Bindings);
            custody.SealSourceContinuations();
            custody.RequireOccurrence(nested);
            Require(ReferenceEquals(nestedBinding.Source, nested),
                "reflection construction cloned a registered nested declaration");
            context.Bindings.CompleteSourceCustody(custody);
            custody.Release();
            context.Declarations.ReleaseSourceRows();
        }
        finally { OwnerConstrainedMethodLowering.Reset(references); }
        Console.WriteLine("[owning carrier constructions] self-test OK (selected factory frames, signature presence and registered operand moves across one frontier)");
    }
}
