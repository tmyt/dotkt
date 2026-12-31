using DotKt.Bir;
using DotKt.Bir.Lowering;

sealed partial class ProjectedCallableEntries
{
    internal static void ScopedReferenceBoundsSelfTest(ReferenceMetadataIndex refs, string assembly)
    {
        var policy = new GenericRepresentationPolicy(refs.Vocabulary.Aliases, refs);
        var entries = new ProjectedCallableEntries([], refs, false, null, null, policy);
        var ordinary = new TypeNode.Tv("type", 0);
        var frame = new NullableRepresentationFrame(1, [0]);
        var nullable = frame.NullableVariable(ordinary);
        var application = new TypeNode.Fqn("VarianceScope.Dependent`2", [ordinary, nullable]) { Assembly = assembly };
        var narrowed = application with { Args = [nullable, nullable] };
        foreach (var core in new[] { typeof(object), typeof(ValueType), typeof(Enum) })
        {
            var bound = ReferenceMetadataIndex.ClrDefinitionType(core);
            var row = new BirTypeParameter { Name = "T", Constraints = new TypeNode[] { bound } };
            var scope = new CallableWitnessScope([row, new BirTypeParameter { Name = "Nullable" }], [], frame);
            if (entries.CloseDependentOwner(application, scope, default) != application)
                throw new InvalidOperationException("A CLR root incorrectly proves a nullable reference-only argument: " + core);
            row.Constraints = new TypeNode[] { bound with { Assembly = assembly } };
            if (entries.CloseDependentOwner(application, scope, default) != narrowed || !entries.Nominal(row))
                throw new InvalidOperationException("A selected reference class namesake lost its argument proof: " + core);
        }
        var classNamesake = ReferenceMetadataIndex.ClrDefinitionType(typeof(object)) with { Assembly = assembly };
        var iface = ReferenceMetadataIndex.ClrDefinitionType(typeof(IDisposable));
        ProjectedClassStorageFrame Project(params TypeNode[] bounds) =>
            entries.Frame([new BirTypeParameter { Name = "T", Constraints = bounds }]);
        if (Project(iface) != null || Project(ReferenceMetadataIndex.ClrDefinitionType(typeof(object)), iface) != null
            || Project(classNamesake, iface)?.Interfaces.Single().Bound != iface)
            throw new InvalidOperationException("Projected callable frames did not distinguish the selected class from the CLR root");
        var closedNative = ReferenceMetadataIndex.ClrDefinitionType(typeof(IEquatable<>)) with {
            Args = [ReferenceMetadataIndex.ClrDefinitionType(typeof(int))],
        };
        if (!policy.NeedsOpenMethodStorage([iface]) || policy.NeedsOpenMethodStorage([closedNative]) ||
            policy.NeedsOpenMethodStorage([ReferenceMetadataIndex.ClrDefinitionType(typeof(object))]) ||
            policy.NeedsOpenMethodStorage([]))
            throw new InvalidOperationException("An interface material contract must distinguish storage proofs from exact CLR bounds");
        ScopedNullableRecovery(refs, classNamesake);
        ScopedMaterialRecovery(refs, classNamesake);
    }

    static void ScopedNullableRecovery(ReferenceMetadataIndex refs, TypeNode.Fqn classNamesake)
    {
        var argument = new TypeNode.Tv("type", 0);
        var nullable = new TypeNode.Tv("type", 1);
        var coreObject = ReferenceMetadataIndex.ClrDefinitionType(typeof(object));
        var interfaceBound = ReferenceMetadataIndex.ClrDefinitionType(typeof(IDisposable));
        void Check(TypeNode.Fqn constraint, TypeNode.Fqn callerBound, IBirTypeDeclaration shadow, bool needsRecovery)
        {
            var declared = new BirFunctionDeclaration { Name = "select", Static = true, DeclarationId = "selected-nullable",
                Params = Array.Empty<BirParameter>(), Ret = callerBound == null ? (TypeNode)coreObject : new TypeNode.Tv("method", 0),
                TypeParams = new[] { new BirTypeParameter { Name = "S", Constraints = constraint == null
                    ? new TypeNode[] { argument } : new TypeNode[] { argument, constraint } } } };
            var owner = new BirClassDefinition { Name = "Gate", Kind = "class", Methods = new[] { declared },
                TypeParams = new[] { new BirTypeParameter { Name = "Parent" } } };
            var files = new[] { new BirFileDeclaration { FileClass = "Witness", Types = shadow == null
                ? new IBirTypeDeclaration[] { owner } : new IBirTypeDeclaration[] { owner, shadow } } };
            var target = RuntimeMethodDefinitions.IdentityOf(declared);
            var prepared = CapturedGenericInvocation.BindPhysicalDeclarations(CapturedGenericInvocation.PrepareLocalDeclarations(files, false), files);
            var policy = new GenericRepresentationPolicy(refs.Vocabulary.Aliases, refs);
            policy.RegisterCurrentPhysicalOwners(files[0].Types.Value.Select(t => t.Name.Value), new Dictionary<string, string>());
            var entries = new ProjectedCallableEntries(files, refs, false, prepared, null, policy);
            var call = new BirCallStatic {
                Target = BirStaticTarget.Lowered(new TypeNode.Fqn("Gate", [nullable])),
                Method = "select",
                LocalMethodDefinition = target, TypeArgs = new TypeNode[] { argument } };
            var caller = new CallableWitnessScope([new BirTypeParameter { Name = "T", Constraints = callerBound == null
                ? Array.Empty<TypeNode>() : new TypeNode[] { callerBound } }, new BirTypeParameter { Name = "Nullable" }],
                [], CapturedNullable: new Dictionary<int, TypeNode.Tv> { [0] = nullable });
            if (prepared.NeedsNullableRecovery(call, caller, default, refs, entries.ProvesReference) != needsRecovery
                || call.TypeArgs.Value.Single() != (needsRecovery ? argument : nullable))
                throw new InvalidOperationException($"Nullable recovery ignored the selected constraint '{constraint}' or caller bound '{callerBound}'");
        }

        Check(coreObject, null, null, needsRecovery: false);
        Check(classNamesake, null, null, needsRecovery: true);
        Check(null, coreObject, null, needsRecovery: true);
        Check(null, classNamesake, null, needsRecovery: false);
        Check(null, classNamesake, new BirInterfaceDefinition { Name = classNamesake.Name, Kind = "interface" }, needsRecovery: false);
        Check(null, interfaceBound, null, needsRecovery: true);
        Check(null, interfaceBound, new BirClassDefinition { Name = interfaceBound.Name, Kind = "class" }, needsRecovery: true);
    }

    static void ScopedMaterialRecovery(ReferenceMetadataIndex refs, TypeNode.Fqn classNamesake)
    {
        var source = new TypeNode.Tv("type", 0);
        var material = new TypeNode.Tv("type", 1);
        var coreObject = ReferenceMetadataIndex.ClrDefinitionType(typeof(object));
        var native = ReferenceMetadataIndex.ClrDefinitionType(typeof(List<>)) with { Args = [new TypeNode.Tv("method", 0)] };
        foreach (var (bound, known, reopen) in new[] { (coreObject, false, false), (classNamesake, false, true), (classNamesake, true, false) })
        {
            var declared = new BirFunctionDeclaration { Name = "select", Static = true, DeclarationId = "selected-material",
                Params = new[] { new BirParameter { Name = "list", Type = native } }, Ret = coreObject,
                TypeParams = new[] { new BirTypeParameter { Name = "S", Constraints = new TypeNode[] { bound } } } };
            var files = new[] { new BirFileDeclaration { FileClass = "Gate", Methods = new[] { declared } } };
            var target = RuntimeMethodDefinitions.IdentityOf(declared);
            var prepared = CapturedGenericInvocation.BindPhysicalDeclarations(CapturedGenericInvocation.PrepareLocalDeclarations(files, false), files);
            var call = new BirCallStatic { Target = BirStaticTarget.Lowered(new TypeNode.Fqn("Gate")), Method = "select",
                LocalMethodDefinition = target, TypeArgs = new TypeNode[] { source } };
            var formal = new BirTypeParameter { Name = "Material", Constraints = known ? new TypeNode[] { bound } : Array.Empty<TypeNode>() };
            var caller = new CallableWitnessScope([], [], CapturedNative: new Dictionary<int, CallableWitnessScope.MaterialWitness> {
                [0] = new(material, formal) });
            if (prepared.BindMaterialArguments(call, caller, default, refs) != reopen || call.TypeArgs.Value.Single() != material)
                throw new InvalidOperationException($"Material recovery ignored selected bound '{bound}' (proven: {known})");
        }
    }
}
