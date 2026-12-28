using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static class CompanionRepresentationLoweringTests
{
    const string Semantic = "Probe.Owner.<companion:Named>";
    const string Physical = "Probe.Owner.$Named";

    public static void SelfTest()
    {
        var owner = new BirClassDefinition { Kind = "class", Name = "Probe.Owner" };
        var companion = new BirClassDefinition { Kind = "class", Name = Semantic,
            Ctors = new[] { new BirConstructor { DeclarationId = "other", Params = Array.Empty<BirParameter>() },
                PrimaryConstructor("named-primary") },
            KotlinCompanion = new BirKotlinCompanion { Owner = "Probe.Owner", Name = "Named", Visibility = "public" } };
        var generic = new BirClassDefinition { Kind = "class", Name = "Probe.Generic",
            TypeParams = new[] { new BirTypeParameter { Name = "T" } } };
        var genericCompanion = new BirClassDefinition { Kind = "class", Name = "Probe.Generic.<companion:Named>",
            Ctors = new[] { PrimaryConstructor("generic-primary") },
            KotlinCompanion = new BirKotlinCompanion { Owner = "Probe.Generic", Name = "Named", Visibility = "internal" } };
        var child = new BirClassDefinition { Kind = "class", Name = "Probe.Child", SemanticOwner = Semantic, Vis = "private" };
        BirCompanionValue Companion() => new() { CompanionType = new TypeNode.Fqn(Semantic) };
        var call = new BirCallInstance { Target = BirInstanceTarget.Kotlin(new TypeNode.Fqn(Semantic), "selected-id"), Recv = Companion(),
            Method = "selected", Sig = new TypeNode[] { new TypeNode.Fqn("Probe.Parameter") } };
        var bound = new BirNewBoundDelegate { OwnerType = new TypeNode.Fqn(Semantic), CalleeOwner = new TypeNode.Fqn("Probe.Sentinel"), Recv = Companion() };
        var inherited = new BirNewBoundDelegate { OwnerType = new TypeNode.Fqn("Probe.SelectedOwner"), CalleeOwner = new TypeNode.Fqn("Probe.SelectedOwner"), Recv = Companion() };
        var ordinary = new BirNewBoundDelegate { OwnerType = new TypeNode.Fqn(Semantic), CalleeOwner = new TypeNode.Fqn(Semantic), Recv = new BirLocal { Binding = new BirLocalBinding() } };
        var field = new BirFieldDeclaration { Name = "slot", Type = new TypeNode.Nullable(new TypeNode.Fqn(Semantic)) };
        var root = new BirFileDeclaration { FileClass = "Probe.File",
            Types = new IBirTypeDeclaration[] { owner, companion, generic, genericCompanion, child },
            Fields = new[] { field }, Methods = new[] { new BirFunctionDeclaration { Name = "use",
                Body = new IBirStatement[] { new BirExpressionStatement { Expr = call },
                    new BirExpressionStatement { Expr = bound }, new BirExpressionStatement { Expr = inherited },
                    new BirExpressionStatement { Expr = ordinary } },
            } } };
        using var platform = ReferenceMetadataIndex.Build([typeof(object).Assembly.Location]);
        var local = CompanionRepresentationLowering.Apply(new[] { root }, platform);
        var selectedStorage = companion.Fields.Value[0].LocalFieldDefinition;
        if (!ReferenceEquals(root.Types.Value[1], companion) || companion.Name.Value != Physical
            || companion.NestedIn.Value != "Probe.Owner" || genericCompanion.NestedIn.IsPresent
            || genericCompanion.Name.Value != "Probe.Generic$companion$Named"
            || companion.Fields.Value[0].Name.Value != "$INSTANCE"
            || companion.Fields.Value[0].Init.Value is not BirNew { ConstructorDeclarationId: { HasValue: true, Value: "named-primary" } }
            || genericCompanion.Fields.Value[0].Init.Value is not BirNew { ConstructorDeclarationId: { HasValue: true, Value: "generic-primary" } }
            || selectedStorage == null
            || !ReferenceEquals(selectedStorage, ((BirGraphValue)call.Recv.Value).LocalFieldDefinition)
            || !ReferenceEquals(selectedStorage, ((BirGraphValue)owner.Fields.Value.Single().Init.Value).LocalFieldDefinition)
            || owner.Fields.Value.Single().Name.Value != "Named"
            || genericCompanion.CompanionCarrier.Value.Owner.Value != "Probe.Generic"
            || child.SemanticOwner.Value != Physical || child.Vis.Value != "internal"
            || field.Type.Value != new TypeNode.Nullable(new TypeNode.Fqn(Physical))
            || call.OwnerType.Value != new TypeNode.Fqn(Physical) || call.DeclarationId.Value != "selected-id"
            || call.Sig.Value.Single() != new TypeNode.Fqn("Probe.Parameter")
            || call.Recv.Value is not BirStaticFieldGet { Name.Value: "$INSTANCE", Sty.Value: TypeNode.Fqn { Name: Physical } }
            || bound.CalleeOwner.Value != new TypeNode.Fqn(Physical)
            || inherited.OwnerType.Value != new TypeNode.Fqn("Probe.SelectedOwner")
            || ordinary.OwnerType.Value != new TypeNode.Fqn(Physical) || ordinary.CalleeOwner.Value != new TypeNode.Fqn(Physical))
            throw new InvalidOperationException("Typed companion placement lost exact declaration/use/visibility facts");

        ClrMemberResolution.ResolveLocalConstructors(new HashSet<string>(), ReferenceMetadataIndex.CompanionUseTestIndex(), new[] { root });
        if (companion.Fields.Value[0].Init.Value is not BirNew { LocalCtorIndex.Value: 1, ConstructorDeclarationId.IsPresent: false }
            || genericCompanion.Fields.Value[0].Init.Value is not BirNew { LocalCtorIndex.Value: 0, ConstructorDeclarationId.IsPresent: false })
            throw new InvalidOperationException("Companion initialization did not keep the primary constructor through local binding");

        // Spliced payloads bind through the same local associations after initial declaration placement.
        SplicedUses(local);
        ExternalUses();
        NestedPlacementOrder();
        HoistedPlacementAccessScope(platform);
        ScopedAliasOwners();
        Console.WriteLine("[companion representation] self-test OK (uses, selected owners, independent nodes, placement order)");
    }

    static void ScopedAliasOwners()
    {
        var runtimeType = typeof(System.Text.RegularExpressions.Regex);
        var provider = runtimeType.Assembly.GetName().Name;
        BirClassDefinition Alias(string name) => new() {
            Name = name, Kind = "class", Vis = "public",
            Attrs = new[] { new BirAttribute {
                Attr = new TypeNode.Fqn("kotlin.clr.ClrTypeAlias"),
                Args = new IBirAttributeValue[] {
                    new BirConstant { Value = new BirLiteral.TextLiteral(runtimeType.FullName) },
                    new BirConstant { Value = new BirLiteral.TextLiteral(provider) },
                },
            } },
        };
        foreach (var duplicate in new[] { false, true })
        {
            var owner = Alias("Probe.Alias");
            var companion = new BirClassDefinition {
                Kind = "class", Name = "Probe.Alias.<companion:Named>",
                Ctors = new[] { PrimaryConstructor("alias-primary") },
                KotlinCompanion = new BirKotlinCompanion { Owner = owner.Name.Value, Name = "Named", Visibility = "public" },
            };
            IBirTypeDeclaration[] declarations = duplicate ? [owner, companion, Alias("Probe.AliasTwin")] : [owner, companion];
            var root = new BirFileDeclaration { Types = declarations };
            using var refs = ReferenceMetadataIndex.Build([typeof(object).Assembly.Location, runtimeType.Assembly.Location])
                .WithFixtureLocalAliases(declarations);
            CompanionRepresentationLowering.Apply([root], refs, publishRuntimeAliases: true);
            if (duplicate)
            {
                if (root.AssemblyAttrs.OrEmpty().Length != 0)
                    throw new InvalidOperationException("Two Kotlin aliases of the same CLR TypeDef must not publish one companion");
            }
            else if (root.AssemblyAttrs.OrEmpty() is not [var attribute]
                || attribute.Attr.Value != new TypeNode.Fqn(RoundtripMetadata.RuntimeAliasedCompanionAttribute)
                || attribute.Args.Value is not [BirClassReference native, BirClassReference local]
                || TypedCirProjection.ProjectAttributeArgument(native) is not AttributeArgument.TypeValue { Type: var nativeType }
                || nativeType != new TypeNode.Fqn(runtimeType.FullName) { Assembly = provider }
                || TypedCirProjection.ProjectAttributeArgument(local) is not AttributeArgument.TypeValue { Type: var localType }
                || localType != new TypeNode.Fqn("Probe.Alias.$Named"))
                throw new InvalidOperationException("Aliased companion metadata did not keep its selected native TypeDef and local carrier");
        }
    }

    static BirConstructor PrimaryConstructor(string id) => new() {
        Primary = true, DeclarationId = id, Params = Array.Empty<BirParameter>(),
    };

    static BirCompanionValue Value(string semantic = Semantic) => new() { CompanionType = new TypeNode.Fqn(semantic) };
    static void SplicedUses(CompanionRepresentationLowering.LocalIndex local)
    {
        var field = new BirFieldDeclaration { Name = "slot", Type = new TypeNode.Nullable(new TypeNode.Fqn(Semantic)) };
        var child = new BirClassDefinition { Name = "Probe.Child", SemanticOwner = Semantic };
        var call = new BirCallInstance { Target = BirInstanceTarget.Kotlin(new TypeNode.Fqn(Semantic), "selected-declaration"), Recv = Value(), Method = "selectedMethod",
            Sig = new TypeNode[] { new TypeNode.Fqn("Probe.Parameter") },
            TypeArgs = new TypeNode[] { new TypeNode.Fqn("Probe.Argument") } };
        var get = new BirFieldGet { OwnerType = new TypeNode.Fqn(Semantic), Recv = Value(), Name = "selectedField" };
        var stored = new BirLocal { Binding = new BirLocalBinding(), Sty = new TypeNode.Fqn("Probe.Unrelated") };
        var set = new BirSetField { OwnerType = new TypeNode.Fqn(Semantic), Recv = Value(), Name = "selectedField", Value = stored };
        var setExpr = new BirFieldSetExpression { OwnerType = new TypeNode.Fqn(Semantic), Recv = Value(), Name = "selectedField", Value = new BirLocal { Binding = new BirLocalBinding() } };
        var late = new BirLateinitGet { OwnerType = new TypeNode.Fqn(Semantic), Recv = Value(), Name = "selectedField" };
        BirNewBoundDelegate Bound(string owner) => new() { OwnerType = new TypeNode.Fqn(owner), Recv = Value(),
            CalleeOwner = new TypeNode.Fqn("Probe.SelectedOwner"), Method = "selectedMethod", DeclarationId = "selected-delegate" };
        var bound = Bound(Semantic);
        var alreadyPhysical = Bound(Physical);
        var inherited = Bound("Probe.SelectedOwner");
        var ordinary = Bound(Semantic);
        ordinary.Recv = new BirLocal { Binding = new BirLocalBinding() };
        ordinary.CalleeOwner = new TypeNode.Fqn(Semantic);
        var unknown = Value("Probe.Unknown.<companion:Named>");
        // An imported physical capture is left untouched in a reference build, except for the transient marker.
        var imported = new BirNew { Type = new TypeNode.Fqn("Imported.Carrier"), CompanionCaptureOwner = new TypeNode.Fqn("Imported.Carrier") };
        var descriptor = new BirCaptureDescriptor { Name = "companion", Type = new TypeNode.Nullable(new TypeNode.Fqn(Semantic)),
            KotlinType = new TypeNode.Fqn(Semantic) };
        var capturedValue = new BirLocal { Binding = new BirLocalBinding(), Sty = new TypeNode.Fqn(Semantic) };
        var suspend = new BirNewSuspendLambda { CompanionCaptureOwner = new TypeNode.Fqn(Semantic),
            Captures = new[] { descriptor }, CapValues = new IBirExpression[] { capturedValue } };
        var markedClass = new BirClassDefinition { Name = "Probe.Synth", CompanionCaptureOwner = new TypeNode.Fqn(Semantic),
            Fields = new[] { new BirFieldDeclaration { Name = "capture", Type = new TypeNode.Fqn(Semantic) } } };
        var markedNew = new BirNew { Type = new TypeNode.Fqn("Probe.Synth"), CompanionCaptureOwner = new TypeNode.Fqn(Semantic),
            ArgTypes = new TypeNode[] { new TypeNode.Fqn(Semantic) }, Args = new IBirExpression[] { Value() } };
        var expressions = new IBirExpression[] { Value(), Value("Probe.Generic.<companion:Named>"), call, get, setExpr,
            late, bound, alreadyPhysical, inherited, ordinary, unknown, imported, suspend, markedNew };
        var statements = expressions.Select(expr => (IBirStatement)new BirExpressionStatement { Expr = OptionalField<IBirExpression>.Of(expr) })
            .Append(set).ToArray();
        var method = new BirFunctionDeclaration { Name = "spliced", Body = statements };
        var root = new BirFileDeclaration { FileClass = "Spliced", Fields = new[] { field },
            Types = new IBirTypeDeclaration[] { child, markedClass }, Methods = new[] { method } };
        CompanionRepresentationLowering.BindUses(root, local, null, bindExternal: false);
        bool Singleton(IBirExpression expression, string name = Physical) => expression is BirStaticFieldGet load
            && load.Name.OrDefault() == "$INSTANCE" && load.OwnerType.OrDefault() == new TypeNode.Fqn(name)
            && load.Sty.OrDefault() == new TypeNode.Fqn(name);
        if (!ReferenceEquals(root.Methods.Value[0], method) || !ReferenceEquals(method.Body.Value, statements)
            || !ReferenceEquals(root.Types.Value[0], child) || child.SemanticOwner.Value != Physical
            || field.Type.Value != new TypeNode.Nullable(new TypeNode.Fqn(Physical))
            || !Singleton(((BirExpressionStatement)statements[0]).Expr.Value)
            || !Singleton(((BirExpressionStatement)statements[1]).Expr.Value, "Probe.Generic$companion$Named")
            || call.OwnerType.Value != new TypeNode.Fqn(Physical) || !Singleton(call.Recv.Value)
            || call.DeclarationId.Value != "selected-declaration" || call.Sig.Value[0] != new TypeNode.Fqn("Probe.Parameter")
            || call.TypeArgs.Value[0] != new TypeNode.Fqn("Probe.Argument")
            || get.OwnerType.Value != new TypeNode.Fqn(Physical) || !Singleton(get.Recv.Value)
            || set.OwnerType.Value != new TypeNode.Fqn(Physical) || !Singleton(set.Recv.Value) || !ReferenceEquals(set.Value.Value, stored)
            || setExpr.OwnerType.Value != new TypeNode.Fqn(Physical) || !Singleton(setExpr.Recv.Value)
            || late.OwnerType.Value != new TypeNode.Fqn(Physical) || !Singleton(late.Recv.Value)
            || bound.CalleeOwner.Value != new TypeNode.Fqn(Physical) || !Singleton(bound.Recv.Value)
            || alreadyPhysical.CalleeOwner.Value != new TypeNode.Fqn(Physical) || !Singleton(alreadyPhysical.Recv.Value)
            || inherited.OwnerType.Value != new TypeNode.Fqn("Probe.SelectedOwner")
            || inherited.CalleeOwner.Value != new TypeNode.Fqn("Probe.SelectedOwner") || !Singleton(inherited.Recv.Value)
            || ordinary.OwnerType.Value != new TypeNode.Fqn(Physical) || ordinary.CalleeOwner.Value != new TypeNode.Fqn(Physical)
            || !ReferenceEquals(((BirExpressionStatement)statements[10]).Expr.Value, unknown)
            || imported.CompanionCaptureOwner.IsPresent || imported.Type.Value != new TypeNode.Fqn("Imported.Carrier")
            || suspend.CompanionCaptureOwner.IsPresent || markedClass.CompanionCaptureOwner.IsPresent || markedNew.CompanionCaptureOwner.IsPresent
            || descriptor.Type.Value != new TypeNode.Nullable(new TypeNode.Fqn(Physical))
            || descriptor.KotlinType.Value != new TypeNode.Fqn(Semantic) // Opaque saved source facts are not rewritten.
            || capturedValue.Sty.Value != new TypeNode.Fqn(Physical)
            || markedClass.Fields.Value[0].Type.Value != new TypeNode.Fqn(Physical)
            || markedNew.ArgTypes.Value[0] != new TypeNode.Fqn(Physical) || !Singleton(markedNew.Args.Value[0]))
            throw new InvalidOperationException("Typed companion use binding lost selected owners, capture slots, stores or owning identities");
        var stable = root.DeepClone();
        CompanionRepresentationLowering.BindUses(root, local, null, bindExternal: false);
        if (!root.StructurallyEquals(stable))
            throw new InvalidOperationException("Companion use binding changed an already-bound payload");
    }

    static void ExternalUses()
    {
        const string semantic = "Ref.Owner.Named";
        const string physical = "Ref.Owner+$Named";
        var refs = ReferenceMetadataIndex.CompanionUseTestIndex();
        // Every referenced declaration carries the assembly its selection read.
        static TypeNode.Fqn Ref(string name, params TypeNode[] args) => new(name, args.Length == 0 ? null : args) { KotlinAssembly = "companion" };
        static BirCompanionValue RefValue() => new() { CompanionType = Ref(semantic) };
        var local = new CompanionRepresentationLowering.LocalIndex(Array.Empty<CompanionRepresentationLowering.Association>());
        var selectedField = new BirStaticFieldGet {
            OwnerType = Ref("Ref.Owner", new TypeNode.Fqn("Ref.Argument")),
            Name = "Named", NativeFieldKey = "selected-static-field",
        };
        var accessor = new BirExpressionStatement { Expr = selectedField };
        var receiver = new BirLocalBinding();
        var call = new BirCallInstance { Target = BirInstanceTarget.Kotlin(Ref(semantic), "ref-selected"), Method = "selected",
            Recv = new BirLocal { Binding = receiver } };
        var bound = new BirNewBoundDelegate { OwnerType = Ref(semantic), CalleeOwner = Ref("Ref.Sentinel"),
            Recv = new BirLocal { Binding = receiver } };
        var direct = new BirLateinitIsInitialized { OwnerType = Ref("Ref.Owner.$Named"),
            Recv = RefValue(), LateinitDeclarationId = "selected" };
        var forwarder = new BirClrEventForwarder { OwnerType = Ref("Ref.Owner.$Named"), Recv = RefValue() };
        var descriptor = new BirCaptureDescriptor { Name = "companion", Type = Ref(semantic) };
        var captured = new BirLocal { Binding = new BirLocalBinding(), Sty = Ref(semantic) };
        // An imported companion capture carries its scoped classifier; the capture marker is a local association key.
        var suspend = new BirNewSuspendLambda {
            Captures = new[] { descriptor, new BirCaptureDescriptor { Name = "singleton", Type = Ref(semantic) } },
            CapValues = new IBirExpression[] { captured, RefValue() } };
        var sourceType = Ref(semantic, new TypeNode.Fqn("Ref.Argument"));
        var field = new BirFieldDeclaration { Name = "slot", Type = new TypeNode.Nullable(sourceType) };
        var nullField = new BirFieldDeclaration { Name = "null", Type = OptionalField<TypeNode>.Null };
        var absentField = new BirFieldDeclaration { Name = "absent" };
        var root = new BirFileDeclaration { FileClass = "External", Fields = new[] { field, nullField, absentField },
            Types = new IBirTypeDeclaration[] { new BirClassDefinition { Name = "Ref.Forwarder", ClrEventForwarders = new[] { forwarder } } },
            Methods = new[] { new BirFunctionDeclaration { Name = "use", Body = new IBirStatement[] { accessor,
                new BirExpressionStatement { Expr = call }, new BirExpressionStatement { Expr = bound },
                new BirExpressionStatement { Expr = direct }, new BirExpressionStatement { Expr = suspend } } } } };
        CompanionRepresentationLowering.BindUses(root, local, refs, bindExternal: true);
        var selectedCarrier = new TypeNode.Fqn(physical) { KotlinAssembly = "companion" };
        bool Singleton(IBirExpression expression) => expression is BirStaticFieldGet load
            && load.OwnerType.OrDefault() == selectedCarrier && load.Sty.OrDefault() == selectedCarrier
            && load.ObjectValue.OrDefault() && !load.Name.IsPresent;
        if (!ReferenceEquals(accessor.Expr.Value, selectedField) || !selectedField.NativeFieldKey.HasValue
            || call.OwnerType.Value != selectedCarrier
            || !call.CompanionCall.Value || call.DeclarationId.Value != "ref-selected"
            || call.Recv.Value is not BirLocal preserved || preserved.Binding.Value != receiver
            || bound.OwnerType.Value != selectedCarrier || bound.CalleeOwner.Value != selectedCarrier
            || !bound.CompanionCall.Value || !Singleton(direct.Recv.Value) || direct.OwnerType.Value != selectedCarrier
            || !Singleton(forwarder.Recv.Value) || forwarder.OwnerType.Value != selectedCarrier
            || suspend.CompanionCaptureOwner.IsPresent || descriptor.Type.Value != selectedCarrier
            || captured.Sty.Value != selectedCarrier || !Singleton(suspend.CapValues.Value[1]!)
            || !nullField.Type.IsNull || absentField.Type.IsPresent
            || field.Type.Value is not TypeNode.Nullable { Of: TypeNode.Fqn { Name: physical, KotlinAssembly: "companion", Args.Length: 1 } rewritten }
            || rewritten.Args[0] != new TypeNode.Fqn("Ref.Argument"))
            throw new InvalidOperationException("Typed external companion binding lost exact reference associations or capture/value facts");
        var stable = root.DeepClone();
        CompanionRepresentationLowering.BindUses(root, local, refs, bindExternal: true);
        if (!root.StructurallyEquals(stable))
            throw new InvalidOperationException("External companion binding changed an already-bound payload");
        // A capture marker names a companion of this module. A spelling of a referenced companion is not
        // re-resolved against the references; it fails as an unknown local association.
        var foreignMarker = new BirFileDeclaration { FileClass = "Foreign", Methods = new[] { new BirFunctionDeclaration {
            Name = "use", Body = new IBirStatement[] { new BirExpressionStatement { Expr = new BirNewSuspendLambda {
                CompanionCaptureOwner = new TypeNode.Fqn("Ref.Owner.$Named"), Captures = Array.Empty<BirCaptureDescriptor>(),
                CapValues = Array.Empty<IBirExpression>() } } } } } };
        try
        {
            CompanionRepresentationLowering.BindUses(foreignMarker, local, refs, bindExternal: true);
            throw new InvalidOperationException("A referenced companion spelling bound as a local capture association");
        }
        catch (InvalidOperationException error) when (error.Message.Contains("unknown companion capture association")) { }
    }

    static void NestedPlacementOrder()
    {
        // The inner association appears first in source, but its enclosing generic companion must be placed first.
        var inner = new BirClassDefinition { Kind = "class", Name = "Outer.<companion:Named>.Child.<companion:Named>",
            Ctors = new[] { PrimaryConstructor("inner-primary") },
            KotlinCompanion = new BirKotlinCompanion { Owner = "Outer.Named.Child", Name = "Named", Visibility = "public" } };
        var child = new BirClassDefinition { Kind = "class", Name = "Outer.<companion:Named>.Child", SemanticOwner = "Outer.<companion:Named>" };
        var outerCompanion = new BirClassDefinition { Kind = "class", Name = "Outer.<companion:Named>",
            Ctors = new[] { PrimaryConstructor("outer-primary") },
            KotlinCompanion = new BirKotlinCompanion { Owner = "Outer", Name = "Named", Visibility = "public" } };
        var outer = new BirClassDefinition { Kind = "class", Name = "Outer", TypeParams = new[] { new BirTypeParameter { Name = "T" } } };
        var value = new BirExpressionStatement { Expr = new BirCompanionValue { CompanionType = new TypeNode.Fqn(inner.Name.Value) } };
        var root = new BirFileDeclaration { FileClass = "Nested", Types = new IBirTypeDeclaration[] { inner, child, outerCompanion, outer },
            Methods = new[] { new BirFunctionDeclaration { Name = "use", Body = new IBirStatement[] { value } } } };
        using var platform = ReferenceMetadataIndex.Build([typeof(object).Assembly.Location]);
        var local = CompanionRepresentationLowering.Apply(new[] { root }, platform);
        if (!local.Associations.Select(a => a.SemanticName).SequenceEqual(new[] {
                "Outer.<companion:Named>", "Outer.<companion:Named>.Child.<companion:Named>" })
            || inner.NestedIn.OrDefault() != child.Name.Value
            || !child.Attrs.OrEmpty().Any(attribute =>
                attribute.Attr.OrDefault() is TypeNode.Fqn { Name: RoundtripMetadata.RuntimeCompanionAttribute } &&
                attribute.Args.OrEmpty() is [BirClassReference { DefinitionToken.Value: true, Type.Value: TypeNode.Fqn target }] &&
                target.Name == inner.Name.Value)
            || child.SemanticOwner.Value != "Outer$companion$Named"
            || value.Expr.Value is not BirStaticFieldGet { OwnerType.Value: TypeNode.Fqn { Name: "Outer.<companion:Named>.Child.$Named" } })
            throw new InvalidOperationException("Nested companion binding lost association order or exact physical ownership");
    }

    static void HoistedPlacementAccessScope(ReferenceMetadataIndex platform)
    {
        var enclosing = new BirClassDefinition { Kind = "class", Name = "Parent", Vis = "public" };
        var restricted = new BirClassDefinition { Kind = "class", Name = "Parent.Secret", SemanticOwner = "Parent", Vis = "private" };
        var hidden = Generic("Parent.Secret.Box", restricted.Name.Value);
        var accessible = Generic("Parent.Open", enclosing.Name.Value);
        var hiddenCompanion = Companion(hidden);
        var accessibleCompanion = Companion(accessible);
        var use = new BirExpressionStatement { Expr = Value(hiddenCompanion.Name.Value) };
        var root = new BirFileDeclaration { Types = new IBirTypeDeclaration[] {
            enclosing, restricted, hidden, hiddenCompanion, accessible, accessibleCompanion,
        }, Methods = new[] { new BirFunctionDeclaration { Name = "use", Body = new IBirStatement[] { use } } } };

        var local = CompanionRepresentationLowering.Apply([root], platform);
        var carrier = local.Associations.Single(association => association.OwnerName == hidden.Name.Value);
        if (carrier.PhysicalParent != enclosing.Name.Value || hiddenCompanion.NestedIn.Value != carrier.PhysicalParent
            || carrier.PhysicalName != "Parent.Secret$Box$companion$Named" || TypeParameterFrame.Count(hiddenCompanion) != 0
            || restricted.Vis.Value != "private" || hidden.SemanticOwner.Value != restricted.Name.Value
            || accessibleCompanion.Name.Value != "Parent$Open$companion$Named" || accessibleCompanion.NestedIn.IsPresent
            || use.Expr.Value is not BirStaticFieldGet load || !ReferenceEquals(load.LocalFieldDefinition, carrier.Singleton.LocalFieldDefinition)
            || load.OwnerType.Value != new TypeNode.Fqn(carrier.PhysicalName)
            || hidden.Attrs.OrEmpty().Single(attr => attr.Attr.OrDefault() is TypeNode.Fqn {
                Name: RoundtripMetadata.RuntimeCompanionAttribute,
            }).Args.OrEmpty() is not [BirClassReference { Type.Value: TypeNode.Fqn selected }] || selected.Name != carrier.PhysicalName)
            throw new InvalidOperationException("Hoisted companion lost its CLR access scope, singleton or type link");

        static BirClassDefinition Generic(string name, string parent) => new() {
            Kind = "class", Name = name, SemanticOwner = parent, Vis = "public",
            TypeParams = new[] { new BirTypeParameter { Name = "T" } },
        };
        static BirClassDefinition Companion(BirClassDefinition owner) => new() {
            Kind = "class", Name = owner.Name.Value + ".<companion:Named>",
            Ctors = new[] { PrimaryConstructor(owner.Name.Value + "-primary") },
            KotlinCompanion = new BirKotlinCompanion { Owner = owner.Name.Value, Name = "Named", Visibility = "public" },
        };
    }
}

// This is the same metadata/catalog construction used by ReferenceMetadataIndex.SelfTest, not a production mode.
sealed partial class ReferenceMetadataIndex
{
    internal static ReferenceMetadataIndex CompanionUseTestIndex()
    {
        var metadata = new ReferenceDotKtMetadata();
        metadata.CompanionPhysicalOwnerBySemanticType["Ref.Owner.Named"] = "Ref.Owner+$Named";
        metadata.CompanionCarrierByPhysicalOwner["Ref.Owner"] = "Ref.Owner+$Named";
        return new ReferenceMetadataIndex(new List<ReferenceAssembly> { new("companion.dll", "companion", "1", metadata) },
            Build(Array.Empty<string>())._snapshot.CompileRefs);
    }
}
