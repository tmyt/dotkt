using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ReadOnlyCollectionStorageSynthesis
{
    internal static void ApplyAll(IReadOnlyList<BirFileDeclaration> roots,
        ReferenceMetadataIndex refs, Func<TypeNode, TypeNode> projectReferencedValueType,
        Action<BirFileDeclaration, IBirTypeDeclaration, IReadOnlyList<BirFunctionDeclaration>> publishMethods,
        CurrentDeclarationBindings currentDeclarations)
    {
        var definitions = SupertypeGraph.CollectSource(roots);
        foreach (var file in roots)
        foreach (var owner in file.Types.OrEmpty().OfType<BirClassDefinition>())
        {
            if (!owner.Name.HasValue || !definitions.TryGetValue(owner.Name.Value, out var definition)) continue;
            var reached = SupertypeGraph.Reachable(definition, definitions, refs, linkedDefinitions: true)
                .Select(edge => edge.spec).ToArray();
            var appended = new List<BirFunctionDeclaration>();
            foreach (var face in StorageFaces(reached, definitions, refs).Distinct())
            {
                var element = face.Args[0];
                appended.AddRange(face.Name == CollectionViewFaces.IList
                    ? ListMethods(refs, projectReferencedValueType, element)
                    : CollectionMethods(refs, projectReferencedValueType, element));
            }
            if (appended.Count == 0) continue;
            var names = owner.Methods.OrEmpty().Select(method => method.Name.OrDefault()).ToHashSet(StringComparer.Ordinal);
            foreach (var method in appended)
            {
                while (!names.Add(method.Name.Value)) method.Name = method.Name.Value + "$";
                currentDeclarations.LinkAuthoredStdlibCalls(method, refs.OwnsStdlibRuntimeDeclaration);
            }
            owner.Methods = owner.Methods.OrEmpty().Concat(appended).ToArray();
            publishMethods(file, owner, appended);
        }
    }

    static TypeNode SourceType(TypeNode type) => BirGraphValue.CopyType(type);
    static BirLocal SourceLocal(string name) => new() { Name = name };
    static BirReturn SourceReturn(IBirExpression value) => new() { Value = OptionalField<IBirExpression>.Of(value) };
    static BirParameter SourceParameter(string name, TypeNode type) => new() { Name = name, Type = SourceType(type) };
    static BirFunctionDeclaration SourceMethod(ReferenceMetadataIndex refs, TypeNode.Fqn face, string slot,
        TypeNode result, BirParameter[] parameters, IBirStatement[] body) => new() {
        Name = "dotkt$storage$" + slot, Static = false, Virtual = true,
        Abstract = false, Override = false, Vis = "private", ClrFinal = true, Generated = true, ClrInterfaceSlotBridge = true,
        Params = parameters, Ret = SourceType(result), Body = body,
        ClrInterfaceImpls = new[] { ClrMemberResolution.CompilerCoreInterfaceSlot(refs, face, slot,
            parameters.Select(parameter => SourceType(parameter.Type.Value)).ToArray(), SourceType(result)) },
    };
    static IBirStatement[] UnsupportedSource(ReferenceMetadataIndex refs) => new IBirStatement[] { new BirThrow {
        Value = ClrMemberResolution.CoreConstruction(refs, "System.NotSupportedException", Array.Empty<TypeNode>(), Array.Empty<IBirExpression>()),
    } };
    static TypeNode.Fqn CoreFace(ReferenceMetadataIndex refs, string name, TypeNode element) =>
        ClrMemberResolution.CompilerCoreInterfaceOwner(refs, Face(name, SourceType(element)));
    static BirCast ReadOnlySelfSource(TypeNode.Fqn face) => new() {
        Type = SourceType(face), E = new BirThis(),
    };
    static BirCallStatic StorageHelperSource(ReferenceMetadataIndex refs, Func<TypeNode, TypeNode> projectReferencedValueType,
        string name, string sourceCollection, TypeNode element,
        TypeNode result, IBirExpression receiver)
    {
        var plan = PlanStorageHelper(refs, name, sourceCollection, element, projectReferencedValueType);
        return new() { Owner = new TypeNode.Fqn("kotlin.collections.ClrCollectionDefaultsKt"), Method = name,
            DeclarationId = plan.DeclarationId, TypeArgs = plan.TypeArguments.Select(SourceType).ToArray(),
            Sig = plan.Signature.Select(SourceType).ToArray(), Ret = SourceType(result),
            Args = new IBirExpression[] { receiver, SourceLocal("element") } };
    }

    static BirFunctionDeclaration[] CollectionMethods(ReferenceMetadataIndex refs, Func<TypeNode, TypeNode> projectReferencedValueType, TypeNode element)
    {
        var face = CoreFace(refs, CollectionViewFaces.ICollection, element);
        var readOnly = CoreFace(refs, CollectionViewFaces.IReadOnlyCollection, element);
        BirFunctionDeclaration Slot(string name, TypeNode result, BirParameter[] parameters, IBirStatement[] body) =>
            SourceMethod(refs, face, name, result, parameters, body);
        return new[] {
            Slot("get_Count", Int, [], [SourceReturn(ClrMemberResolution.CompilerCoreInstanceCall(refs,
                readOnly, "get_Count", ReadOnlySelfSource(readOnly), [], []))]),
            Slot("get_IsReadOnly", Bool, Array.Empty<BirParameter>(), new IBirStatement[] { SourceReturn(new BirConstant {
                Type = SourceType(Bool), Value = new BirLiteral.BooleanLiteral(true),
            }) }),
            Slot("Contains", Bool, new[] { SourceParameter("element", element) }, new IBirStatement[] {
                SourceReturn(StorageHelperSource(refs, projectReferencedValueType, "clrCollStorageContains", "kotlin.collections.Collection", element, Bool, ReadOnlySelfSource(readOnly))) }),
            Slot("CopyTo", Void, CollectionBclSlotSynthesis.CopyToParameters(element),
                CollectionBclSlotSynthesis.CopyToBody(refs, element)),
            Slot("Add", Void, new[] { SourceParameter("element", element) }, UnsupportedSource(refs)),
            Slot("Remove", Bool, new[] { SourceParameter("element", element) }, UnsupportedSource(refs)),
            Slot("Clear", Void, Array.Empty<BirParameter>(), UnsupportedSource(refs)),
        };
    }

    static BirFunctionDeclaration[] ListMethods(ReferenceMetadataIndex refs, Func<TypeNode, TypeNode> projectReferencedValueType, TypeNode element)
    {
        var face = CoreFace(refs, CollectionViewFaces.IList, element);
        var readOnly = CoreFace(refs, CollectionViewFaces.IReadOnlyList, element);
        BirFunctionDeclaration Slot(string name, TypeNode result, BirParameter[] parameters, IBirStatement[] body) =>
            SourceMethod(refs, face, name, result, parameters, body);
        return new[] {
            Slot("get_Item", element, [SourceParameter("index", Int)], [SourceReturn(
                ClrMemberResolution.CompilerCoreInstanceCall(refs, readOnly,
                    "get_Item", ReadOnlySelfSource(readOnly), [refs.CoreType("System.Int32")], [SourceLocal("index")]))]),
            Slot("IndexOf", Int, new[] { SourceParameter("element", element) }, new IBirStatement[] {
                SourceReturn(StorageHelperSource(refs, projectReferencedValueType, "clrListStorageIndexOf", "kotlin.collections.List", element, Int, ReadOnlySelfSource(readOnly))) }),
            Slot("set_Item", Void, new[] { SourceParameter("index", Int), SourceParameter("value", element) }, UnsupportedSource(refs)),
            Slot("Insert", Void, new[] { SourceParameter("index", Int), SourceParameter("element", element) }, UnsupportedSource(refs)),
            Slot("RemoveAt", Void, new[] { SourceParameter("index", Int) }, UnsupportedSource(refs)),
        };
    }
}
