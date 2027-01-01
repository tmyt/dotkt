using System.Reflection;
using System.Reflection.Emit;
using System.Text.RegularExpressions;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class FBoundStarProjectionErasure
{
    static CarrierRealizationContext SourceSynthesisTestContext(BirFileDeclaration root, ReferenceMetadataIndex references)
    {
        var overloads = new PublishedCallableShapes();
        overloads.Capture(new[] { root });
        var values = GenericRepresentationPolicy.CreateSource(new[] { root }, new Dictionary<string, string>(), references);
        var bindings = PrepareCurrentDeclarations(new[] { root }, values, out var preparation);
        var proofs = PrepareNativeProofs(bindings, references, values);
        var surface = PrepareCarrierSurface(preparation, proofs, references, values);
        return new(surface, CarrierProjectionContext.ForSource(surface.Demand, references), references) { Overloads = overloads };
    }

    internal static void ScopedSynthesisBoundsSelfTest(ReferenceMetadataIndex refs, TypeNode.Fqn classNamesake)
    {
        var actualRoot = ReferenceMetadataIndex.ClrDefinitionType(typeof(object));
        var constraintRows = new[] { actualRoot, classNamesake }.Select((bound, i) =>
            new BirTypeParameter { Name = "Bound" + i, Constraints = new TypeNode[] { bound } }).ToArray();
        var captured = new TypeNode.Tv("type", 0);
        var method = new BirFunctionDeclaration { Name = "accept", DeclarationId = "scoped-accept",
            Ret = new TypeNode.Fqn("kotlin.Unit"), Params = Array.Empty<BirParameter>(), TypeParams = constraintRows };
        var outer = new BirClassDefinition { Name = "OuterBounds", Kind = "class",
            TypeParams = new[] { new BirTypeParameter { Name = "T" } }, Methods = new[] { method } };
        var ctor = new BirConstructor { DeclarationId = "scoped-inner", Params = new[] {
            new BirParameter { Name = "outer", Outer = true, Type = new TypeNode.Fqn("OuterBounds", [captured]) },
            new BirParameter { Name = "value", Type = new TypeNode.Tv("type", 2) },
        }, Body = Array.Empty<IBirStatement>() };
        var inner = new BirClassDefinition { Name = "OuterBounds.Inner", Kind = "class", SemanticOwner = "OuterBounds",
            Mods = new BirModifiers { Inner = true }, OuterTypeParamCount = 1, Ctors = new[] { ctor },
            TypeParams = new[] { new BirTypeParameter { Name = "T" } }
                .Concat(constraintRows.Select(row => (BirTypeParameter)row.DeepClone())).ToArray() };
        var context = SourceSynthesisTestContext(new BirFileDeclaration { FileClass = "BoundsTest",
            Types = new IBirTypeDeclaration[] { outer, inner } }, refs);
        var slot = InterfaceSlotSource(method, null, outer.Name.Value, context);
        var factory = InnerConstructorFactorySource(context.Owners[outer.Name.Value], context.Owners[inner.Name.Value],
            ctor, context);
        bool RetainsConstraint(BirFunctionDeclaration declaration) =>
            declaration.TypeParams.Value[0].Constraints.OrEmpty().Length == 0
            && declaration.TypeParams.Value[1].Constraints.OrEmpty().SequenceEqual(new TypeNode[] { classNamesake });
        if (!RetainsConstraint(slot) || !RetainsConstraint(factory.Slot) || !RetainsConstraint(factory.Bridge))
            throw new InvalidOperationException($"Synthesis altered selected class constraints (method={RetainsConstraint(slot)}, factory={RetainsConstraint(factory.Slot)})");
    }

    internal static void SynthesisSourceSelfTest()
    {
        SynthesisReferencedBaseContractsSelfTest();
        static void Require(bool value, string message)
        { if (!value) throw new InvalidOperationException("Owning carrier synthesis: " + message); }
        static void Reject(Action action)
        {
            try { action(); } catch (InvalidOperationException) { return; }
            throw new InvalidOperationException("Owning carrier synthesis admitted a non-owning proposal");
        }
        var references = ReferenceMetadataIndex.Build(new[] { typeof(object).Assembly.Location });
        try
        {
            var variable = new TypeNode.Tv("type", 0);
            var use = new TypeNode.Fqn("System.Collections.Generic.List", new TypeNode[] { variable });
            var text = new TypeNode.Fqn("kotlin.String");
            var parent = new BirClassDefinition { Name = "Parent", Kind = "class",
                TypeParams = new[] { new BirTypeParameter { Name = "T" } } };
            var child = new BirClassDefinition { Name = "Child", Kind = "class",
                TypeParams = new[] { new BirTypeParameter { Name = "T" } },
                Base = new TypeNode.Fqn("Parent", [variable]) { KotlinAssembly = "Foreign" } };
            var demand = SourceSynthesisTestContext(new BirFileDeclaration { FileClass = "ScopedAncestors",
                Types = new IBirTypeDeclaration[] { parent, child } }, references).Demand;
            Require(!SourceAncestors(demand.Owners["Child"], demand.Owners).Any()
                && ProjectSourceOwnerArguments(demand.Owners["Child"], [text], "Parent", demand) == null,
                "a foreign base supplied the declaration or arguments of a local namesake");

            var inheritedFunction = new BirFunctionDeclaration { Name = "get_item", FakeOverride = true, Ret = variable };
            var inheritedGetter = inheritedFunction with { Name = "item", PropertyName = "item", PropertyAccessor = "get" };
            var inheritedViews = new PublishedCallableShapes();
            inheritedViews.Capture([new BirFileDeclaration { Types = new IBirTypeDeclaration[] {
                new BirInterfaceDefinition { Methods = new[] { inheritedFunction, inheritedGetter } },
            } }]);
            // Accessor allocation is allowed to choose the same physical spelling.
            var allocated = inheritedGetter with { Name = inheritedFunction.Name };
            var getterShape = inheritedViews.Method(allocated);
            var functionShape = inheritedViews.Method(inheritedFunction);
            Require(getterShape.LinkageStem == functionShape.LinkageStem
                && getterShape.Suffix("slot", "Child") != functionShape.Suffix("slot", "Child"),
                "inherited accessor and method with the same physical spelling lost their selected roles");

            var plain = new BirClassDefinition { Name = "Plain", Kind = "class", Methods = new[] {
                new BirFunctionDeclaration { Name = "read", DeclarationId = "plain-read",
                    Ret = text, TypeParams = new[] { new BirTypeParameter { Name = "R" } },
                    Params = new[] { new BirParameter { Name = "argument", Type = new TypeNode.Tv("method", 0) } },
                    Body = new IBirStatement[] { new BirReturn { Value = new BirConstant { Type = text, Value = new BirLiteral.TextLiteral("plain") } } },
                } } };
            var foreignChild = child with { Name = "ForeignChild", Base = new TypeNode.Fqn("Plain") { KotlinAssembly = "Foreign" } };
            var localChild = child with { Name = "LocalChild", Base = new TypeNode.Fqn("Plain"),
                Methods = Array.Empty<BirFunctionDeclaration>() };
            var plainRoot = new BirFileDeclaration { FileClass = "PlainAncestors",
                Types = new IBirTypeDeclaration[] { plain, foreignChild, localChild } };
            var plainContext = SourceSynthesisTestContext(plainRoot, references);
            var plainDemand = plainContext.Demand;
            var localCarrier = plainDemand.Owners["LocalChild"];
            Require(!InheritedConcreteBaseMethodsSource(plainDemand.Owners["ForeignChild"], plainDemand).Any()
                && InheritedConcreteBaseMethodsSource(localCarrier, plainDemand).Single().Method == plain.Methods.Value[0],
                "inherited synthesis selected a foreign base's nongeneric local namesake");
            Require(FindInheritedSourceBaseMember(localCarrier, 1, 1, "plain-read", plainDemand, plainContext.Declarations) == null,
                "an eligible source declaration is not evidence that a carrier slot was emitted");
            // A physical rename after capture must not affect published linkage.
            plain.Methods.Value[0].Name = "allocated_read";
            SynthesizeSource(localCarrier, plainContext);
            var published = FindInheritedSourceBaseMember(localCarrier, 1, 1, "plain-read", plainDemand, plainContext.Declarations);
            var inheritedDefinition = plainRoot.Types.Value.Single(type => type.Name.Value == localCarrier.ErasedName);
            var emitted = inheritedDefinition.Methods.Value.Single();
            // Independent v1 vector: base Plain.read<R>(!!0): kotlin.String.
            Require(emitted.Name.Value == "$star$base$read$78ADF84A97338621860FC3A9BBD468D9",
                "published v1 inherited-slot discriminator changed");
            Require(published is { } selectedBase && ReferenceEquals(selectedBase.Slot.Source, plain.Methods.Value[0])
                && ReferenceEquals(selectedBase.Slot.Emitted, emitted)
                && ReferenceEquals(plainContext.Bindings.GetCapturedSource(emitted).Source, emitted)
                && FindInheritedSourceBaseMember(localCarrier, 1, 1, "read", plainDemand, plainContext.Declarations) == null,
                "inherited dispatch must resolve the actual emitted row by source identity");
            var state = new SourceRewriteState(plainContext, (_, _) => null);
            var view = new TypeNode.Fqn("LocalChild", [new TypeNode.Star()]);
            TypeNode[] signature = [new TypeNode.Tv("method", 0)];
            var directInvocation = new BirCallInstance { Target = BirInstanceTarget.Kotlin(view, "plain-read"), Method = "read",
                Recv = new BirLocal { Binding = new BirLocalBinding(), Sty = view }, Sig = signature, TypeArgs = new TypeNode[] { text }, Ret = text };
            var reference = new BirNewBoundDelegate { OwnerType = view, Method = "read", DeclarationId = "plain-read",
                Recv = new BirLocal { Binding = new BirLocalBinding(), Sty = view }, Sig = signature, TypeArgs = new TypeNode[] { text } };
            foreach (var inheritedUse in new BirGraphValue[] { directInvocation, reference })
            {
                BindInheritedStarMemberSource(inheritedUse, state, alignResult: false);
                var bound = new SourceMemberUse(inheritedUse);
                Require(ReferenceEquals(inheritedUse.LocalMethodDefinition, RuntimeMethodDefinitions.IdentityOf(emitted))
                    && bound.Owner == new TypeNode.Fqn(localCarrier.ErasedName) && bound.Name == emitted.Name.Value
                    && bound.Signature.Value.SequenceEqual(emitted.Params.Value.Select(parameter => parameter.Type.Value))
                    && bound.Arguments.SequenceEqual(new[] { text }),
                    "direct call and bound reference must use the emitted generic slot and preserve method arguments");
            }
            Require(directInvocation.Ret.Value == SubstituteMethodTypeArguments(emitted.Ret.Value, [text]),
                "inherited call must use the selected slot's physical return");

            var defaultCarrier = DefaultBirCarrier.Create(1, new BirConstant {
                Type = text, Value = new BirLiteral.TextLiteral("opaque") });
            var bytes = ((BirOpaqueBytes)defaultCarrier.Args.Value[2]).Bytes.Value;
            var savedBytes = bytes.ToArray();
            var value = new BirParameter { Name = "value", Type = use };
            var method = new BirFunctionDeclaration { Name = "apply", KotlinSourceMember = "authoredApply", DeclarationId = "apply", Ret = use,
                Vis = "private", Params = new[] { value,
                    new BirParameter { Name = "label", Type = text, Attrs = new[] { defaultCarrier } } },
                Body = new IBirStatement[] { new BirReturn { Value = OptionalField<IBirExpression>.Of(new BirLocal { Binding = value.Binding }) } },
                Mods = new BirModifiers { Suspend = true }, SuspendRet = use,
            };
            var body = method.Body.Value;
            var sourceParameters = method.Params.Value;
            var owner = new BirClassDefinition { Name = "Box", Kind = "class", Vis = "public",
                TypeParams = new[] { new BirTypeParameter { Name = "T" } },
                Methods = new[] { method }, Interfaces = Array.Empty<TypeNode>() };
            var root = new BirFileDeclaration { FileClass = "CarrierTest", Types = new IBirTypeDeclaration[] { owner } };
            var context = SourceSynthesisTestContext(root, references);
            var selected = context.Owners["Box"];
            var prototype = InterfaceSlotSource(method, "$proposal", "Box", context);
            Reject(() => context.Bindings.GetCapturedSource(prototype));
            var inherited = (BirFunctionDeclaration)method.DeepClone();
            inherited.DeclarationId = default;
            inherited.Overrides = new[] { new BirOverride { DeclarationId = "selected-base" } };
            var inheritedSlot = InterfaceSlotSource(inherited, null, "Box", context);
            var inheritedId = DeclarationIdentityBinding.InheritedProjectionId("Box", new[] { "selected-base" });
            Require(!inheritedSlot.DeclarationId.HasValue
                && inheritedSlot.RoundtripDeclarationIdentity.Value.DeclarationId.Value == ExistentialSlotIdentity(inheritedId, "Box")
                && inheritedSlot.RoundtripMemberOrigin.Value.SourceDeclaration.Value == inheritedId,
                "unrenamed inherited carrier lost its physical ID or selected source association");
            SynthesizeSource(selected, context);
            var row = context.Declarations.Slots(selected).Values.Single();
            var carrier = root.Types.Value.OfType<BirInterfaceDefinition>().Single(t => t.Name.Value == row.PrivateOwner?.Name);
            Require(carrier.Vis.Value == "internal" && root.Types.Value.Single(t => t.Name.Value == selected.ErasedName)
                    .Methods.OrEmpty().Length == 0,
                "an implementation-only operation leaked into the public carrier");
            var slot = carrier.Methods.Value.Single();
            var bridge = owner.Methods.Value[1];
            Require(ReferenceEquals(owner.Methods.Value[0], method) && ReferenceEquals(method.Body.Value, body)
                && ReferenceEquals(method.Params.Value, sourceParameters) && ReferenceEquals(row.Declaration, method)
                && ReferenceEquals(row.Original, context.Bindings.GetCapturedSource(method))
                && ReferenceEquals(row.Slot, slot) && ReferenceEquals(row.EmittedSlot, slot), "original occurrences or emitted row changed");
            Require(Regex.IsMatch(slot.Name.Value, @"\A\$star\$apply\$[0-9A-F]{32}\z") && slot.Abstract.Value && slot.Virtual.Value
                && slot.Vis.Value == "public" && !slot.Static.Value && !slot.Override.Value
                && slot.Body.Value.Length == 0 && slot.Attrs.OrEmpty().Length == 0 && !slot.Generated.IsPresent
                && slot.DeclarationId.Value == ExistentialSlotIdentity("apply", "Box")
                && context.Declarations.PhysicalDeclarationSources[slot.DeclarationId.Value] == "apply"
                && slot.SuspendRet.Value is TypeNode.Fqn { Name: "kotlin.Any" } && slot.Mods.Value.Suspend.Value,
                "slot identity, presence, result facts or separate naming domain changed");
            Require(slot.RoundtripMemberOrigin.OrDefault() is { Name.Value: "authoredApply", SourceDeclaration.Value: "apply" },
                "renamed slot lost the selected source name or declaration");
            Require(slot.DeclarationSourceName.Value == "authoredApply"
                && slot.ExistentialSourceMember.Value == "authoredApply"
                && FindDeclaringSourceOwner(selected, 2, 0, "apply", null, context.Demand, context.Declarations)?.Slot == row
                && FindDeclaringSourceOwner(selected, 2, 0, "authoredApply", null, context.Demand, context.Declarations) == null,
                "carrier selection must consume the selected declaration, never the retained Kotlin name");
            var imported = new TypeNode.Fqn("Imported", new TypeNode[] { variable }) { Assembly = "Native" };
            method.Overrides = new[] { new BirOverride { Owner = imported, NativeMethodKey = "selected-native" } };
            Require(FindDeclaringSourceOwner(selected, 2, 0, null, null, context.Demand, context.Declarations, "selected-native")?.Slot == row
                    && FindDeclaringSourceOwner(selected, 2, 0, null, null, context.Demand, context.Declarations, "namesake-native") == null,
                "native carrier slot must be chosen by its exact override edge, not the source name");
            method.Overrides = new[] { method.Overrides.Value[0],
                new BirOverride { Owner = imported with { Args = new[] { text } }, NativeMethodKey = "selected-native" } };
            Require(FindDeclaringSourceOwner(selected, 2, 0, null, null, context.Demand, context.Declarations, "selected-native") == null,
                "an open MethodDef key does not distinguish two constructed override applications");
            method.Overrides = default;
            var call = (BirCallInstance)((BirReturn)bridge.Body.Value.Single()).Value.Value;
            var implementation = bridge.ClrInterfaceImpls.Value.Single();
            Require(bridge.Generated.Value && bridge.PhysicalSlotBridge.Value && bridge.Vis.Value == "private"
                && implementation.Owner.Value == row.PrivateOwner && implementation.Member.Value == slot.Name.Value
                && ReferenceEquals(implementation.LocalMethodDefinition, RuntimeMethodDefinitions.IdentityOf(slot))
                && call.DeclarationId.Value == "apply" && call._exactExistentialBridgeOwnerCall.Value && call.ClrOwnerResolved.Value
                && call.LocalMethodDefinition != null && ReferenceEquals(call.LocalMethodDefinition, method.LocalMethodDefinition)
                && call.Args.Value[0] is BirCast { _exactBridgeCast.Value: true, E.Value: BirLocal }
                && call.Sig.Value[0] == use && row.FrozenSignature[0] == use && call.SuspendCall.Value
                && !ReferenceEquals(((TypeNode.Fqn)row.FrozenSignature[0]).Args, use.Args)
                && ReferenceEquals(((BirOpaqueBytes)defaultCarrier.Args.Value[2]).Bytes.Value, bytes)
                && bytes.AsSpan().SequenceEqual(savedBytes)
                && !ReferenceEquals(((BirOpaqueBytes)slot.Params.Value[1].Attrs.Value[0].Args.Value[2]).Bytes.Value, bytes),
                "bridge target, exact casts or independent frozen source signature changed");
            var count = root.Types.Value.Length;
            SynthesizeSource(selected, context);
            Require(root.Types.Value.Length == count && owner.Methods.Value.Length == 2, "synthesis was not idempotent for an attached carrier");
            var custody = new SourceDeclarationProjection(new[] { root }, context.Bindings);
            custody.SealSourceContinuations();
            custody.RequireOccurrence(method);
            Require(ReferenceEquals(row.Original.Source, method), "source synthesis lost the original binding");
            context.Bindings.CompleteSourceCustody(custody);
            custody.Release();
            context.Declarations.ReleaseSourceRows();
        }
        finally { OwnerConstrainedMethodLowering.Reset(references); }

        try
        {
            var t = new TypeNode.Tv("type", 0);
            var outer = new BirClassDefinition { Name = "Outer", Kind = "class", Vis = "public",
                TypeParams = new[] { new BirTypeParameter { Name = "T" } }, Methods = Array.Empty<BirFunctionDeclaration>() };
            var constructor = new BirConstructor { DeclarationId = "inner-constructor", Params = new[] {
                new BirParameter { Name = "outer", Outer = true, Type = new TypeNode.Fqn("Outer", new TypeNode[] { t }) },
                new BirParameter { Name = "value", Type = new TypeNode.Tv("type", 1) },
            }, Body = Array.Empty<IBirStatement>() };
            var inner = new BirClassDefinition { Name = "Outer.Inner", Kind = "class", SemanticOwner = "Outer", Vis = "public",
                Mods = new BirModifiers { Inner = true }, OuterTypeParamCount = 1,
                TypeParams = new[] { new BirTypeParameter { Name = "T" },
                    new BirTypeParameter { Name = "R", Constraints = new TypeNode[] { t } } },
                Methods = Array.Empty<BirFunctionDeclaration>(), Ctors = new[] { constructor } };
            var root = new BirFileDeclaration { FileClass = "InnerTest", Types = new IBirTypeDeclaration[] { outer, inner } };
            var context = SourceSynthesisTestContext(root, references);
            SynthesizeSource(context.Owners["Outer"], context);
            var row = context.Declarations.InnerFactories(context.Owners["Outer"]).Values.Single();
            var construction = (BirNew)((BirReturn)row.Bridge.Body.Value.Single()).Value.Value;
            Require(ReferenceEquals(row.Constructor, context.Bindings.GetCapturedSource(constructor))
                && ReferenceEquals(context.Bindings.GetCapturedSource(row.Slot).Source, row.Slot)
                && ReferenceEquals(context.Bindings.GetCapturedSource(row.Bridge).Source, row.Bridge)
                && row.TypeArgs.SequenceEqual(new[] { InnerFactoryBottomTypeArgument }) && !row.Slot.TypeParams.IsPresent
                && row.Slot.ExistentialInnerConstructorFactory.Value.Declaration.Value == "inner-constructor"
                && construction.ConstructorDeclarationId.Value == "inner-constructor"
                && construction.MemberSignature.Value[1] is TypeNode.Tv { Scope: "type", I: 1 }
                && ((TypeNode.Fqn)construction.Type.Value).Args[1] is TypeNode.Fqn { Name: "kotlin.Nothing" }
                && construction.Args.Value[0] is BirThis && row.Bridge.ClrInterfaceImpls.Value.Single().Arity.Value == 0,
                "inner factory lost its original constructor binding, bottom map or open declaration signature");
        }
        finally { OwnerConstrainedMethodLowering.Reset(references); }
        Console.WriteLine("[owning carrier synthesis] self-test OK (source occurrences, proposals/emission, bridge identity, copies and inner factory frame)");
    }

    static void SynthesisReferencedBaseContractsSelfTest()
    {
        var temp = Directory.CreateTempSubdirectory("dotkt-carrier-base-");
        try
        {
            const string scope = "CarrierBaseProbe";
            var assembly = new PersistedAssemblyBuilder(new AssemblyName(scope), typeof(object).Assembly);
            var module = assembly.DefineDynamicModule(scope);
            const TypeAttributes face = TypeAttributes.Interface | TypeAttributes.Abstract;
            var hidden = module.DefineType("HiddenContract", face).CreateType();
            var hiddenArgument = module.DefineType("HiddenArgument", TypeAttributes.NotPublic).CreateType();
            var visible = module.DefineType("VisibleContract`1", face | TypeAttributes.Public);
            visible.DefineGenericParameters("T");
            var contract = visible.CreateType();
            var baseType = module.DefineType("ForeignBase", TypeAttributes.Public | TypeAttributes.Abstract);
            baseType.AddInterfaceImplementation(hidden);
            baseType.AddInterfaceImplementation(contract.MakeGenericType(hiddenArgument));
            baseType.AddInterfaceImplementation(contract.MakeGenericType(typeof(string)));
            baseType.CreateType();
            var path = Path.Combine(temp.FullName, scope + ".dll");
            assembly.Save(path);
            using var references = ReferenceMetadataIndex.Build([typeof(object).Assembly.Location, path]);
            var local = new BirInterfaceDefinition { Name = "LocalContract", Kind = "interface", Vis = "internal" };
            var direct = new BirInterfaceDefinition { Name = "DirectContract", Kind = "interface", Vis = "internal" };
            var parent = new BirClassDefinition { Name = "LocalBase", Kind = "class",
                Base = new TypeNode.Fqn("ForeignBase") { Assembly = scope },
                Interfaces = new TypeNode[] { new TypeNode.Fqn("LocalContract") } };
            var child = new BirClassDefinition { Name = "CarrierChild", Kind = "class", Vis = "public",
                Base = new TypeNode.Fqn("LocalBase"), Interfaces = new TypeNode[] { new TypeNode.Fqn("DirectContract") },
                TypeParams = new[] { new BirTypeParameter { Name = "T" } } };
            var root = new BirFileDeclaration { FileClass = "BaseContracts", Types = new IBirTypeDeclaration[] { local, direct, parent, child } };
            var context = SourceSynthesisTestContext(root, references);
            var owner = context.Owners["CarrierChild"];
            SynthesizeSource(owner, context);
            var inherited = root.Types.Value.Single(t => t.Name.Value == owner.ErasedName).Interfaces.Value.OfType<TypeNode.Fqn>().ToArray();
            if (!inherited.Any(t => t is { Name: "VisibleContract`1", Args: [TypeNode.Fqn { Name: "System.String" }] })
                || inherited.Count(t => t.Name == "VisibleContract`1") != 1 || inherited.Any(t => t.Name == "HiddenContract")
                || !inherited.Any(t => t.Name == "DirectContract") || !inherited.Any(t => t.Name == "LocalContract"))
                throw new InvalidOperationException("Carrier synthesis copied a non-public reference contract or lost an accessible interface");
        }
        finally { temp.Delete(recursive: true); }
    }
}
