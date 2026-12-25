using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ReadOnlyCollectionStorageSynthesis
{
    internal static IReadOnlyList<string> ApplyAll(IReadOnlyList<BirFileDeclaration> roots,
        ReferenceMetadataIndex refs, Func<TypeNode, TypeNode> projectReferencedValueType,
        Action<BirFileDeclaration, IBirTypeDeclaration, IReadOnlyList<BirFunctionDeclaration>> publishMethods,
        Action<BirFileDeclaration, IReadOnlyList<IBirTypeDeclaration>> publishTypes,
        CurrentDeclarationBindings currentDeclarations)
    {
        var definitions = SupertypeGraph.CollectSource(roots);
        bool used = false, listUsed = false;
        foreach (var file in roots)
        foreach (var owner in file.Types.OrEmpty().OfType<BirClassDefinition>())
        {
            if (!owner.Name.HasValue || !definitions.TryGetValue(owner.Name.Value, out var definition)) continue;
            var reached = SupertypeGraph.Reachable(definition, definitions, refs, linkedDefinitions: true)
                .Select(edge => edge.spec).ToArray();
            var appended = new List<BirFunctionDeclaration>();
            var faces = StorageFaces(reached, definitions, refs).Distinct().ToArray();
            // The frozen graph does not yet include local storage carriers. Account
            // for the base's obligations in this exact construction, independently
            // of file order, just as for an already emitted base.
            if (faces.Length != 0 && definition.Base is { DeclarationAssembly: null } parent
                && definitions.ContainsKey(parent.Name))
            {
                var inherited = SupertypeGraph.Reachable(new SupertypeGraph.Def { Base = parent },
                    definitions, refs, linkedDefinitions: true).Select(edge => edge.spec).ToArray();
                faces = faces.Except(StorageFaces(inherited, definitions, refs)).ToArray();
            }
            foreach (var face in faces)
            {
                var element = face.Args[0];
                bool list = face.Name == CollectionViewFaces.IList;
                used = true;
                listUsed |= list;
                if (list || !faces.Any(other => other.Name == CollectionViewFaces.IList && other.Args[0] == element))
                    owner.Interfaces = owner.Interfaces.OrEmpty().Append<TypeNode>(
                        Face(list ? ListCarrierName : CarrierName, SourceType(element))).ToArray();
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
        if (!used) return [];
        // Keep storage edges behind internal interfaces. Direct IList/ICollection
        // edges advertise Kotlin mutability to consumers of the assembly.
        BirInterfaceDefinition Carrier(string name, params TypeNode[] parents) => new() {
            Name = name, Kind = "interface", Vis = "internal", Generated = true,
            TypeParams = new[] { new BirTypeParameter { Name = "T" } }, Base = OptionalField<TypeNode>.Null,
            Fields = Array.Empty<BirFieldDeclaration>(), Ctors = Array.Empty<BirConstructor>(),
            Interfaces = parents, Methods = Array.Empty<BirFunctionDeclaration>(),
        };
        var carriers = new List<IBirTypeDeclaration> {
            Carrier(CarrierName, CoreFace(refs, CollectionViewFaces.ICollection, Element),
                CoreFace(refs, CollectionViewFaces.IReadOnlyCollection, Element)),
        };
        if (listUsed) carriers.Add(Carrier(ListCarrierName, Face(CarrierName, SourceType(Element)),
            CoreFace(refs, CollectionViewFaces.IList, Element), CoreFace(refs, CollectionViewFaces.IReadOnlyList, Element)));
        var host = roots.First();
        host.Types = host.Types.OrEmpty().Concat(carriers).ToArray();
        publishTypes(host, carriers);
        return carriers.Select(type => type.Name.Value).ToArray();
    }

    static TypeNode SourceType(TypeNode type) => BirGraphValue.CopyType(type);
    static BirLocal SourceLocal(BirParameter parameter) => new() { Binding = parameter.Binding };
    static BirReturn SourceReturn(IBirExpression value) => new() { Value = OptionalField<IBirExpression>.Of(value) };
    static BirParameter SourceParameter(string name, TypeNode type) => new() { Name = name, Type = SourceType(type) };
    static BirFunctionDeclaration SourceMethod(ReferenceMetadataIndex refs, TypeNode.Fqn face, string slot,
        TypeNode result, BirParameter[] parameters, IBirStatement[] body) => new() {
        Name = "dotkt$storage$" + slot, Static = false, Virtual = true,
        Abstract = false, Override = false, Vis = "private", ClrFinal = true,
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
        TypeNode result, IBirExpression receiver, BirParameter input)
    {
        var plan = PlanStorageHelper(refs, name, sourceCollection, element, projectReferencedValueType);
        return new() { Target = BirStaticTarget.Kotlin(plan.DeclarationId, owner: new TypeNode.Fqn("kotlin.collections.ClrCollectionDefaultsKt")),
        Method = name,
            TypeArgs = plan.TypeArguments.Select(SourceType).ToArray(),
            Sig = plan.Signature.Select(SourceType).ToArray(), Ret = SourceType(result),
            Args = new IBirExpression[] { receiver, SourceLocal(input) } };
    }

    static BirFunctionDeclaration[] CollectionMethods(ReferenceMetadataIndex refs, Func<TypeNode, TypeNode> projectReferencedValueType, TypeNode element)
    {
        var face = CoreFace(refs, CollectionViewFaces.ICollection, element);
        var readOnly = CoreFace(refs, CollectionViewFaces.IReadOnlyCollection, element);
        var input = SourceParameter("element", element);
        var copyParameters = CollectionBclSlotSynthesis.CopyToParameters(element);
        BirFunctionDeclaration Slot(string name, TypeNode result, BirParameter[] parameters, IBirStatement[] body) =>
            SourceMethod(refs, face, name, result, parameters, body);
        return new[] {
            Slot("get_Count", Int, [], [SourceReturn(ClrMemberResolution.CompilerCoreInstanceCall(refs,
                readOnly, "get_Count", ReadOnlySelfSource(readOnly), [], []))]),
            Slot("get_IsReadOnly", Bool, Array.Empty<BirParameter>(), new IBirStatement[] { SourceReturn(new BirConstant {
                Type = SourceType(Bool), Value = new BirLiteral.BooleanLiteral(true),
            }) }),
            Slot("Contains", Bool, new[] { input }, new IBirStatement[] {
                SourceReturn(StorageHelperSource(refs, projectReferencedValueType, "clrCollStorageContains", "kotlin.collections.Collection", element, Bool, ReadOnlySelfSource(readOnly), input)) }),
            Slot("CopyTo", Void, copyParameters,
                CollectionBclSlotSynthesis.CopyToBody(refs, element, copyParameters)),
            Slot("Add", Void, new[] { SourceParameter("element", element) }, UnsupportedSource(refs)),
            Slot("Remove", Bool, new[] { SourceParameter("element", element) }, UnsupportedSource(refs)),
            Slot("Clear", Void, Array.Empty<BirParameter>(), UnsupportedSource(refs)),
        };
    }

    static BirFunctionDeclaration[] ListMethods(ReferenceMetadataIndex refs, Func<TypeNode, TypeNode> projectReferencedValueType, TypeNode element)
    {
        var face = CoreFace(refs, CollectionViewFaces.IList, element);
        var readOnly = CoreFace(refs, CollectionViewFaces.IReadOnlyList, element);
        var index = SourceParameter("index", Int);
        var input = SourceParameter("element", element);
        BirFunctionDeclaration Slot(string name, TypeNode result, BirParameter[] parameters, IBirStatement[] body) =>
            SourceMethod(refs, face, name, result, parameters, body);
        return new[] {
            Slot("get_Item", element, [index], [SourceReturn(
                ClrMemberResolution.CompilerCoreInstanceCall(refs, readOnly,
                    "get_Item", ReadOnlySelfSource(readOnly), [refs.CoreType("System.Int32")], [SourceLocal(index)]))]),
            Slot("IndexOf", Int, new[] { input }, new IBirStatement[] {
                SourceReturn(StorageHelperSource(refs, projectReferencedValueType, "clrListStorageIndexOf", "kotlin.collections.List", element, Int, ReadOnlySelfSource(readOnly), input)) }),
            Slot("set_Item", Void, new[] { SourceParameter("index", Int), SourceParameter("value", element) }, UnsupportedSource(refs)),
            Slot("Insert", Void, new[] { SourceParameter("index", Int), SourceParameter("element", element) }, UnsupportedSource(refs)),
            Slot("RemoveAt", Void, new[] { SourceParameter("index", Int) }, UnsupportedSource(refs)),
        };
    }
}
