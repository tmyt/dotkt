using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class CovariantInterfaceReturnBridge
{
    internal static void SourceSelfTest()
    {
        static void Require(bool value, string message)
        { if (!value) throw new InvalidOperationException("Owning covariant interface bridge: " + message); }
        var refs = ReferenceMetadataIndex.Build(new[] { typeof(object).Assembly.Location });
        ValueTypeOracle isValue = _ => false;
        var broad = new TypeNode.Fqn("CovariantBase");
        var narrow = new TypeNode.Fqn("CovariantDerived");
        TypeNode Box(TypeNode argument) => new TypeNode.Fqn("CovariantBox", new[] { argument });
        var methodVariable = new TypeNode.Tv("method", 0);
        var ownerVariable = new TypeNode.Tv("type", 0);
        BirTypeParameter[] MethodFrame() => new[] { new BirTypeParameter { Name = "M",
            Constraints = new TypeNode[] { new TypeNode.Fqn("System.IComparable", new TypeNode[] { ownerVariable }) } } };
        var slot = new BirFunctionDeclaration { Name = "map", DeclarationId = "generic-slot", Ret = Box(broad),
            Params = new[] { new BirParameter { Name = "value", Type = methodVariable } }, TypeParams = MethodFrame(), Abstract = true };
        var implementation = new BirFunctionDeclaration { Name = "placedMap", DeclarationId = "generic-body", Ret = Box(narrow),
            Params = new[] { new BirParameter { Name = "input", Type = methodVariable } }, TypeParams = MethodFrame(),
            Body = Array.Empty<IBirStatement>(), Overrides = new[] { new BirOverride {
                Owner = new TypeNode.Fqn("GenericContract", new TypeNode[] { ownerVariable }),
                Member = "map", Kind = "method", DeclarationId = slot.DeclarationId,
            } } };
        var contract = new BirInterfaceDefinition { Kind = "interface", Name = "GenericContract",
            TypeParams = new[] { new BirTypeParameter { Name = "T" } }, Methods = new[] { slot } };
        var owner = new BirClassDefinition { Kind = "class", Name = "GenericOwner",
            TypeParams = new[] { new BirTypeParameter { Name = "T" } }, Methods = new[] { implementation },
            Interfaces = new TypeNode[] { new TypeNode.Fqn("GenericContract", new TypeNode[] { ownerVariable }) } };
        var file = new BirFileDeclaration { FileClass = "CovariantMethods", Types = new IBirTypeDeclaration[] { owner, contract } };
        var roots = new[] { file };
        var pending = KotlinOverrideSlotBridge.CaptureSourceParameters(roots);
        var originalParameters = pending.ReadSourceParameters();
        var bindings = new CurrentDeclarationBindings(roots);
        var originalTypes = file.Types.Value;
        var originalParameterVector = implementation.Params.Value;
        var originalFrame = implementation.TypeParams.Value;
        var originalSnapshot = implementation.DeepClone();
        var callbacks = 0;
        var bridged = ApplyAll(roots, refs, isValue, GenericRepresentationPolicy.CreateSource(roots, refs.Vocabulary.Aliases, refs),
            originalParameters, out _, (actualFile, actualOwner, bridge) => {
                Require(ReferenceEquals(actualFile, file) && ReferenceEquals(actualOwner, owner)
                    && ReferenceEquals(actualOwner.Methods.Value.Last(), bridge) && bridge.ClrInterfaceImpls.Value.Length == 0,
                    "materialization callback lost append identity or moved after descriptor publication");
                Require(pending.AdmitMaterializedMethods(actualOwner, new[] { bridge }, bindings), "exact bridge append did not continue the frozen source view");
                callbacks++;
            });
        var generated = owner.Methods.Value.Single(method => method.PhysicalSlotBridge.OrDefault());
        var call = (BirCallInstance)((BirReturn)generated.Body.Value.Single()).Value.Value;
        Require(callbacks == 1 && ReferenceEquals(file.Types.Value, originalTypes)
            && ReferenceEquals(owner.Methods.Value[0], implementation) && implementation.StructurallyEquals(originalSnapshot)
            && ReferenceEquals(implementation.Params.Value, originalParameterVector) && ReferenceEquals(implementation.TypeParams.Value, originalFrame),
            "narrow source declaration, frame or owning type inventory changed");
        Require(generated.Name.Value == "dotkt$covar$map$0" && generated.Vis.Value == "private" && generated.Virtual.Value
            && generated.Generated.Value && !generated.Static.Value && !generated.Override.Value && !generated.Abstract.Value
            && generated.PhysicalSlotBridge.Value && !generated.ClrInterfaceSlotBridge.IsPresent
            && generated.Params.Value.Single().Type.Value == methodVariable && generated.Ret.Value == Box(broad)
            && !ReferenceEquals(generated.TypeParams.Value, originalFrame) && !ReferenceEquals(generated.TypeParams.Value[0], originalFrame[0]),
            "exact private bridge shape or independent generic declaration frame changed");
        Require(call.Virtual.Value && call.ClrOwnerResolved.Value && call.OwnerType.Value == new TypeNode.Fqn("GenericOwner", new TypeNode[] { ownerVariable })
            && call.Method.Value == "placedMap" && call.DeclarationId.Value == "generic-body"
            && call.LocalMethodDefinition != null && ReferenceEquals(call.LocalMethodDefinition, implementation.LocalMethodDefinition)
            && call.Recv.Value is BirThis && call.Sig.Value.Single() == methodVariable
            && call.TypeArgs.Value.Single() == methodVariable && call.Args.Value.Single() is BirLocal input
            && input.Binding.Value == generated.Params.Value[0].Binding.Value
            && call.Ret.Value == Box(narrow) && call.DynRet.Value == Box(narrow) && !call.Sty.IsPresent,
            "forwarder lost narrow virtual dispatch, open signature or explicit method arguments");
        var descriptor = generated.ClrInterfaceImpls.Value.Single();
        Require(descriptor.Owner.Value == owner.Interfaces.Value.Single() && descriptor.Member.Value == "map"
            && descriptor.Arity.Value == 1 && descriptor.Params.Value.Single() == methodVariable && descriptor.Ret.Value == Box(broad)
            && descriptor.TypeParams.Value[0].Constraints.Value.Single() == slot.TypeParams.Value[0].Constraints.Value.Single(),
            "descriptor lost exact owner/method frames or slot return");
        Require(bridged.Count == 1 && ReferenceEquals(bridged.Single().Implementation, implementation)
            && !bridged.Contains(new((BirFunctionDeclaration)implementation.DeepClone(), bridged.Single().Descriptor)),
            "bridged-slot identity matched a copied implementation rather than its actual occurrence");
        var sourceBinding = bindings.GetCapturedSource(implementation);
        var descriptorBinding = bindings.GetSource(descriptor);
        pending.Complete();
        var ledger = new SourceDeclarationProjection(roots, bindings);
        ledger.SealSourceContinuations();
        ledger.RequireOccurrence(implementation); ledger.RequireOccurrence(descriptor);
        Require(ReferenceEquals(sourceBinding.Source, owner.Methods.Value[0])
            && ReferenceEquals(descriptorBinding.Source, generated.ClrInterfaceImpls.Value[0])
            && originalParameters[implementation].Single() == methodVariable,
            "terminal custody lost exact original rows or the actual implementation/descriptor occurrence");
        bindings.CompleteSourceCustody(ledger);
        var released = false;
        try { _ = sourceBinding.Source; } catch (InvalidOperationException) { released = true; }
        Require(released && ReferenceEquals(bridged.Single().Implementation, implementation),
            "custody retained its source capability or changed the actual bridged-slot handle");
        ledger.Release();

        var wrongApplication = (BirFunctionDeclaration)originalSnapshot.DeepClone();
        wrongApplication.Name = slot.Name;
        wrongApplication.Overrides.Value[0].Owner = new TypeNode.Fqn("GenericContract", new[] { broad });
        var wrongPhysicalSlot = (BirFunctionDeclaration)originalSnapshot.DeepClone();
        wrongPhysicalSlot.Name = slot.Name;
        wrongPhysicalSlot.Overrides.Value[0].PhysicalDeclarationId = "other-slot";
        foreach (var unselected in new[] { wrongApplication, wrongPhysicalSlot })
        {
            owner.Methods = new[] { unselected };
            ApplyAll(roots, refs, isValue, GenericRepresentationPolicy.CreateSource(roots, refs.Vocabulary.Aliases, refs),
                new Dictionary<BirFunctionDeclaration, TypeNode[]>(), out _);
            Require(owner.Methods.Value.Length == 1, "a sibling TypeSpec or a different physical slot supplied an override");
        }

        // The slots have identical value signatures here, but their own MethodDefs can
        // receive different generic signature modifiers later. They must not share an adapter.
        var otherSlot = RuntimeMethodDefinitions.CloneForNewDefinitions(slot);
        otherSlot.DeclarationId = "other-generic-slot";
        var other = new BirInterfaceDefinition { Kind = "interface", Name = "OtherContract",
            TypeParams = new[] { new BirTypeParameter { Name = "T" } }, Methods = new[] { otherSlot } };
        var otherApplication = new TypeNode.Fqn(other.Name.Value, new TypeNode[] { ownerVariable });
        var multi = (BirFunctionDeclaration)originalSnapshot.DeepClone();
        multi.Overrides = multi.Overrides.Value.Append(new BirOverride { Owner = otherApplication,
            Member = otherSlot.Name, Kind = "method", DeclarationId = otherSlot.DeclarationId }).ToArray();
        owner.Interfaces = owner.Interfaces.Value.Append(otherApplication).ToArray();
        owner.Methods = new[] { multi };
        file.Types = file.Types.Value.Append(other).ToArray();
        var distinct = ApplyAll(roots, refs, isValue,
            GenericRepresentationPolicy.CreateSource(roots, refs.Vocabulary.Aliases, refs),
            new Dictionary<BirFunctionDeclaration, TypeNode[]>(), out _);
        Require(distinct.Count == 2 && owner.Methods.Value.Skip(1).Select(method => method.ClrInterfaceImpls.Value.Single().LocalOverrideTarget)
            .ToHashSet().SetEquals(new[] { slot.DeclarationId.Value, otherSlot.DeclarationId.Value }),
            "equal value signatures merged independent selected MethodDefs before signature allocation");

        PropertyAndInterfaceSourceSelfTest(refs, isValue, broad, narrow);
        ReferencedAndSuspendSourceSelfTest(refs, isValue, broad, narrow);
        ListGetSourceSelfTest();
        Console.WriteLine("[owning covariant interface bridge] self-test OK (exact source identity, frames, virtual forwarding, property/DIM, referenced slots, suspend and terminal custody)");
    }

    static void PropertyAndInterfaceSourceSelfTest(ReferenceMetadataIndex refs, ValueTypeOracle isValue, TypeNode broad, TypeNode narrow)
    {
        static void Require(bool value, string message)
        { if (!value) throw new InvalidOperationException("Owning covariant property bridge: " + message); }
        TypeNode Box(TypeNode value) => new TypeNode.Fqn("CovariantBox", new[] { value });
        BirFunctionDeclaration Getter(string name, TypeNode result, bool abstractMember = false) => new() {
            Name = name, DeclarationId = name, Params = Array.Empty<BirParameter>(), TypeParams = Array.Empty<BirTypeParameter>(), Ret = result,
            Abstract = abstractMember, PropertyName = "value", PropertyAccessor = "get", PropertyAssociation = "source-value",
        };
        BirOverride Edge(string owner, string id) => new() { Owner = new TypeNode.Fqn(owner), Member = "value", Kind = "getter", DeclarationId = id };
        var first = new BirInterfaceDefinition { Kind = "interface", Name = "FirstContract", Methods = new[] { Getter("first-read", Box(broad), true) } };
        var second = new BirInterfaceDefinition { Kind = "interface", Name = "SecondContract", Methods = new[] { Getter("second-read", Box(broad), true) } };
        var implementation = Getter("narrow-read", Box(narrow));
        implementation.Overrides = new[] { Edge("FirstContract", "first-read"), Edge("SecondContract", "second-read") };
        var owner = new BirClassDefinition { Kind = "class", Name = "PropertyOwner", Methods = new[] { implementation },
            Interfaces = new TypeNode[] { new TypeNode.Fqn("FirstContract"), new TypeNode.Fqn("SecondContract") } };
        var file = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { first, second, owner } };
        var roots = new[] { file };
        var slots = ApplyAll(roots, refs, isValue, GenericRepresentationPolicy.CreateSource(roots, refs.Vocabulary.Aliases, refs),
            new Dictionary<BirFunctionDeclaration, TypeNode[]>(), out _);
        var bridge = owner.Methods.Value.Single(method => method.PhysicalSlotBridge.OrDefault());
        Require(slots.Count == 2 && bridge.ClrInterfaceImpls.Value.Length == 2 && owner.Properties.Value.Length == 1
            && bridge.PropertyName.Value == "value" && bridge.PropertyAccessor.Value == "get"
            && bridge.KotlinPropertyAccessorCarrier.Value.SourceAssociation.Value == "source-value"
            && owner.Properties.Value[0].KotlinAccessors.Value.SequenceEqual(new[] { "get" })
            && owner.Properties.Value[0].Type.Value == Box(broad), "equivalent slots did not share one body/property with exact source roles");
        var property = owner.Properties.Value[0];
        var setter = new BirFunctionDeclaration { Name = "broad-write" };
        owner.Methods = owner.Methods.Value.Append(setter).ToArray();
        KotlinPropertyAccessors.AssociateBridgeProperty(owner, setter, "value", "set", "source-value", new[] { Box(broad) }, new TypeNode.Fqn("kotlin.Unit"));
        Require(ReferenceEquals(owner.Properties.Value[0], property) && property.KotlinAccessors.Value.SequenceEqual(new[] { "get", "set" }),
            "exact getter/setter association replaced the property occurrence");

        var baseGetter = Getter("base-read", Box(broad), true);
        var dimGetter = Getter("dim-read", Box(narrow));
        dimGetter.Overrides = new[] { Edge("BaseProperty", "base-read") };
        var baseInterface = new BirInterfaceDefinition { Kind = "interface", Name = "BaseProperty", Methods = new[] { baseGetter } };
        var derivedInterface = new BirInterfaceDefinition { Kind = "interface", Name = "DerivedProperty", Methods = new[] { dimGetter },
            Interfaces = new TypeNode[] { new TypeNode.Fqn("BaseProperty") } };
        var body = Getter("class-read", Box(narrow));
        body.Overrides = new[] { Edge("DerivedProperty", "dim-read"), Edge("BaseProperty", "base-read") };
        var implementing = new BirClassDefinition { Kind = "class", Name = "DimOwner", Methods = new[] { body },
            Interfaces = new TypeNode[] { new TypeNode.Fqn("DerivedProperty") } };
        var dimFile = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { derivedInterface, baseInterface, implementing } };
        var dimRoots = new[] { dimFile };
        ApplyAll(dimRoots, refs, isValue, GenericRepresentationPolicy.CreateSource(dimRoots, refs.Vocabulary.Aliases, refs), new Dictionary<BirFunctionDeclaration, TypeNode[]>(), out _);
        var dimBridge = derivedInterface.Methods.Value.Single(method => method.PhysicalSlotBridge.OrDefault());
        var classBridge = implementing.Methods.Value.Single(method => method.PhysicalSlotBridge.OrDefault());
        Require(dimBridge.ClrInterfaceSlotBridge.Value && !derivedInterface.Properties.IsPresent
            && dimBridge.PropertyAssociation.Value.EndsWith("|exact-interface", StringComparison.Ordinal)
            && classBridge.ClrInterfaceImpls.Value.Length == 1
            && classBridge.ClrInterfaceImpls.Value[0].Owner.Value == new TypeNode.Fqn("BaseProperty"),
            "DIM bridge was treated as another inherited declaration or emitted a duplicate interface Property row");

        // Ambiguity and object-erasure are deliberately owned elsewhere.
        var ambiguous = new BirClassDefinition { Kind = "class", Name = "AmbiguousProperty", Interfaces = owner.Interfaces,
            Methods = new[] { (BirFunctionDeclaration)implementation.DeepClone(), (BirFunctionDeclaration)implementation.DeepClone() } };
        var erasedSlot = new BirFunctionDeclaration { Name = "read", DeclarationId = "erased-slot",
            Params = Array.Empty<BirParameter>(), Ret = new TypeNode.Fqn("object") };
        var erasedBody = new BirFunctionDeclaration { Name = "read", DeclarationId = "erased-body", Params = Array.Empty<BirParameter>(), Ret = narrow,
            Overrides = new[] { new BirOverride { Owner = new TypeNode.Fqn("ErasedContract"), Member = "read", Kind = "method",
                DeclarationId = "erased-slot" } } };
        var erased = new BirClassDefinition { Kind = "class", Name = "ErasedOwner", Interfaces = new TypeNode[] { new TypeNode.Fqn("ErasedContract") }, Methods = new[] { erasedBody } };
        var excludedFile = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { first, second, ambiguous,
            new BirInterfaceDefinition { Kind = "interface", Name = "ErasedContract", Methods = new[] { erasedSlot } }, erased } };
        ApplyAll(new[] { excludedFile }, refs, isValue, GenericRepresentationPolicy.CreateSource(new[] { excludedFile }, refs.Vocabulary.Aliases, refs), new Dictionary<BirFunctionDeclaration, TypeNode[]>(), out _);
        Require(ambiguous.Methods.Value.Length == 2 && erased.Methods.Value.Length == 1,
            "ambiguous source member or object-erased slot was claimed as covariance");
    }

    static void ReferencedAndSuspendSourceSelfTest(ReferenceMetadataIndex refs, ValueTypeOracle isValue, TypeNode broad, TypeNode narrow)
    {
        static void Require(bool value, string message)
        { if (!value) throw new InvalidOperationException("Owning covariant external/suspend bridge: " + message); }
        // A CLR interface edge names its selected MethodDef. This pass never re-selects it by shape; the final slot
        // pass closes that exact declaration in the reached CLR frame, including its covariant return.
        var exception = new TypeNode.Fqn("System.Exception");
        var invalid = new TypeNode.Fqn("System.InvalidOperationException");
        var enumerable = typeof(System.Collections.Generic.IEnumerable<>);
        using var corelib = new System.Reflection.PortableExecutable.PEReader(System.IO.File.OpenRead(enumerable.Assembly.Location));
        var getEnumerator = enumerable.GetMethod("GetEnumerator")!;
        var implementation = new BirFunctionDeclaration { Name = "GetEnumerator", Params = Array.Empty<BirParameter>(),
            Ret = new TypeNode.Fqn("System.Collections.Generic.IEnumerator", new TypeNode[] { invalid }),
            Overrides = new[] { new BirOverride {
                Owner = new TypeNode.Fqn("System.Collections.Generic.IEnumerable", new TypeNode[] { exception }) {
                    Assembly = enumerable.Assembly.GetName().Name },
                Member = "GetEnumerator", Kind = "method",
                NativeMethodKey = DotKt.Toolchain.RawSignatureTypeProvider<object>.MethodKey(
                    System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(corelib),
                    (System.Reflection.Metadata.MethodDefinitionHandle)System.Reflection.Metadata.Ecma335.MetadataTokens.Handle(getEnumerator.MetadataToken)) } } };
        var owner = new BirClassDefinition { Kind = "class", Name = "ReferencedCovariant", Methods = new[] { implementation },
            Interfaces = new TypeNode[] { implementation.Overrides.Value[0].Owner.Value } };
        var file = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { owner } };
        var roots = new[] { file };
        var slots = ApplyAll(roots, refs, isValue, GenericRepresentationPolicy.CreateSource(roots, refs.Vocabulary.Aliases, refs), new Dictionary<BirFunctionDeclaration, TypeNode[]>(), out _);
        Require(slots.Count == 0 && owner.Methods.Value.Length == 1 && !implementation.ClrInterfaceImpls.HasValue,
            "a native interface edge must be left to the final slot pass, not re-selected by shape");

        TypeNode Box(TypeNode value) => new TypeNode.Fqn("CovariantBox", new[] { value });
        var slot = new BirFunctionDeclaration { Name = "read", DeclarationId = "suspend-slot", Params = Array.Empty<BirParameter>(), Ret = Box(broad),
            Mods = new BirModifiers { Suspend = true }, SuspendRet = Box(broad), SuspendResult = new TypeNode.Nullable(broad) };
        var body = new BirFunctionDeclaration { Name = "read", DeclarationId = "suspend-body", Params = Array.Empty<BirParameter>(), Ret = Box(narrow),
            Mods = new BirModifiers { Suspend = true }, SuspendRet = Box(narrow), SuspendResult = narrow,
            Overrides = new[] { new BirOverride { Owner = new TypeNode.Fqn("SuspendContract"), Member = "read", Kind = "method",
                DeclarationId = "suspend-slot" } } };
        var suspended = new BirClassDefinition { Kind = "class", Name = "SuspendOwner", Methods = new[] { body },
            Interfaces = new TypeNode[] { new TypeNode.Fqn("SuspendContract") } };
        var suspendedFile = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { suspended,
            new BirInterfaceDefinition { Kind = "interface", Name = "SuspendContract", Methods = new[] { slot } } } };
        var suspendedRoots = new[] { suspendedFile };
        ApplyAll(suspendedRoots, refs, isValue, GenericRepresentationPolicy.CreateSource(suspendedRoots, refs.Vocabulary.Aliases, refs), new Dictionary<BirFunctionDeclaration, TypeNode[]>(), out _);
        var bridge = suspended.Methods.Value.Single(method => method.PhysicalSlotBridge.OrDefault());
        var call = (BirCallInstance)((BirReturn)bridge.Body.Value.Single()).Value.Value;
        Require(bridge.Mods.Value.Suspend.Value && bridge.SuspendRet.Value == Box(broad)
            && bridge.SuspendResult.Value == new TypeNode.Nullable(broad) && call.SuspendCall.Value && call.Virtual.Value
            && !bridge.TypeParams.IsPresent && !call.TypeArgs.IsPresent,
            "suspend logical slot result, absent generic vectors or narrow virtual forwarding changed");
    }
}
