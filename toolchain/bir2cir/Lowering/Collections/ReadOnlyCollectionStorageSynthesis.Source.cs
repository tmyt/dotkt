using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ReadOnlyCollectionStorageSynthesis
{
    internal static IReadOnlyList<string> ApplyAll(IReadOnlyList<BirFileDeclaration> roots,
        ReferenceMetadataIndex refs, Func<TypeNode, TypeNode> projectReferencedValueType,
        Action<BirFileDeclaration, IReadOnlyList<IBirTypeDeclaration>> publishTypes, CurrentDeclarationBindings currentDeclarations)
    {
        ArgumentNullException.ThrowIfNull(publishTypes);
        ArgumentNullException.ThrowIfNull(projectReferencedValueType);
        var definitions = SupertypeGraph.CollectSource(roots);
        var declarations = new Dictionary<string, IBirTypeDeclaration>(StringComparer.Ordinal);
        foreach (var declaration in roots.SelectMany(root => root.Types.OrEmpty()))
            if (declaration.Name.OrDefault() is string name) declarations[name] = declaration;
        var used = false;
        var listUsed = false;
        foreach (var definition in definitions.Values)
        {
            if (definition.Kind != "class") continue;
            var reached = SupertypeGraph.Reachable(definition, definitions, refs, linkedDefinitions: true)
                .Select(edge => edge.spec).ToArray();
            foreach (var face in StorageFaces(reached, definitions, refs))
            {
                var actual = declarations[definition.Name];
                if (!actual.Interfaces.OrEmpty().Any(type => type == face))
                    actual.Interfaces = actual.Interfaces.OrEmpty().Append((TypeNode)BirGraphValue.CopyType(face)).ToArray();
                used = true;
                listUsed |= face.Name == ListCarrierName;
            }
        }
        if (!used) return Array.Empty<string>();
        var host = roots.First();
        IBirTypeDeclaration[] appended = listUsed
            ? new IBirTypeDeclaration[] { CarrierSource(refs, projectReferencedValueType), ListCarrierSource(refs, projectReferencedValueType) }
            : new IBirTypeDeclaration[] { CarrierSource(refs, projectReferencedValueType) };
        foreach (var declaration in appended)
            currentDeclarations.LinkAuthoredStdlibCalls((BirGraphValue)declaration, refs.OwnsStdlibRuntimeDeclaration);
        host.Types = host.Types.OrEmpty().Concat(appended).ToArray();
        publishTypes(host, appended);
        return listUsed ? new[] { CarrierName, ListCarrierName } : new[] { CarrierName };
    }

    static TypeNode SourceType(TypeNode type) => BirGraphValue.CopyType(type);
    static BirLocal SourceLocal(string name) => new() { Name = name };
    static BirReturn SourceReturn(IBirExpression value) => new() { Value = OptionalField<IBirExpression>.Of(value) };
    static BirParameter SourceParameter(string name, TypeNode type) => new() { Name = name, Type = SourceType(type) };
    static BirFunctionDeclaration SourceMethod(ReferenceMetadataIndex refs, TypeNode.Fqn face, string slot,
        TypeNode result, BirParameter[] parameters, IBirStatement[] body) => new() {
        Name = "dotkt$storage$" + slot, Static = false, Virtual = true,
        Abstract = false, Override = false, Vis = "private", Generated = true, ClrInterfaceSlotBridge = true,
        Params = parameters, Ret = SourceType(result), Body = body,
        ClrInterfaceImpls = new[] { ClrMemberResolution.CompilerCoreInterfaceSlot(refs, face, slot,
            parameters.Select(parameter => SourceType(parameter.Type.Value)).ToArray(), SourceType(result)) },
    };
    static IBirStatement[] UnsupportedSource(ReferenceMetadataIndex refs) => new IBirStatement[] { new BirThrow {
        Value = ClrMemberResolution.CoreConstruction(refs, "System.NotSupportedException", Array.Empty<TypeNode>(), Array.Empty<IBirExpression>()),
    } };
    static TypeNode.Fqn CoreFace(ReferenceMetadataIndex refs, string name) =>
        ClrMemberResolution.CompilerCoreInterfaceOwner(refs, Face(name, SourceType(Element)));
    static BirCast ReadOnlySelfSource(TypeNode.Fqn face) => new() {
        Type = SourceType(face), E = new BirThis(),
    };
    static BirCallStatic StorageHelperSource(ReferenceMetadataIndex refs, Func<TypeNode, TypeNode> projectReferencedValueType,
        string name, string sourceCollection,
        TypeNode result, IBirExpression receiver)
    {
        var plan = PlanStorageHelper(refs, name, sourceCollection, projectReferencedValueType);
        return new() { Owner = new TypeNode.Fqn("kotlin.collections.ClrCollectionDefaultsKt"), Method = name,
            DeclarationId = plan.DeclarationId, TypeArgs = plan.TypeArguments.Select(SourceType).ToArray(),
            Sig = plan.Signature.Select(SourceType).ToArray(), Ret = SourceType(result),
            Args = new IBirExpression[] { receiver, SourceLocal("element") } };
    }

    static BirInterfaceDefinition CarrierSource(ReferenceMetadataIndex refs, Func<TypeNode, TypeNode> projectReferencedValueType)
    {
        var face = CoreFace(refs, CollectionViewFaces.ICollection);
        var readOnly = CoreFace(refs, CollectionViewFaces.IReadOnlyCollection);
        BirFunctionDeclaration Slot(string name, TypeNode result, BirParameter[] parameters, IBirStatement[] body) =>
            SourceMethod(refs, face, name, result, parameters, body);
        var methods = new[] {
            Slot("get_Count", Int, [], [SourceReturn(ClrMemberResolution.CompilerCoreInstanceCall(refs,
                readOnly, "get_Count", ReadOnlySelfSource(readOnly), [], []))]),
            Slot("get_IsReadOnly", Bool, Array.Empty<BirParameter>(), new IBirStatement[] { SourceReturn(new BirConstant {
                Type = SourceType(Bool), Value = new BirLiteral.BooleanLiteral(true),
            }) }),
            Slot("Contains", Bool, new[] { SourceParameter("element", Element) }, new IBirStatement[] {
                SourceReturn(StorageHelperSource(refs, projectReferencedValueType, "clrCollStorageContains", "kotlin.collections.Collection", Bool, ReadOnlySelfSource(readOnly))) }),
            Slot("CopyTo", Void, CollectionBclSlotSynthesis.CopyToParameters(Element),
                CollectionBclSlotSynthesis.CopyToBody(refs, Element)),
            Slot("Add", Void, new[] { SourceParameter("element", Element) }, UnsupportedSource(refs)),
            Slot("Remove", Bool, new[] { SourceParameter("element", Element) }, UnsupportedSource(refs)),
            Slot("Clear", Void, Array.Empty<BirParameter>(), UnsupportedSource(refs)),
        };
        return new() { Name = CarrierName, Kind = "interface", Vis = "internal", Generated = true,
            TypeParams = new[] { new BirTypeParameter { Name = "T" } }, Base = OptionalField<TypeNode>.Null,
            Fields = Array.Empty<BirFieldDeclaration>(), Ctors = Array.Empty<BirConstructor>(),
            Interfaces = new TypeNode[] { face, readOnly }, Methods = methods };
    }

    static BirInterfaceDefinition ListCarrierSource(ReferenceMetadataIndex refs, Func<TypeNode, TypeNode> projectReferencedValueType)
    {
        var face = CoreFace(refs, CollectionViewFaces.IList);
        var readOnly = CoreFace(refs, CollectionViewFaces.IReadOnlyList);
        BirFunctionDeclaration Slot(string name, TypeNode result, BirParameter[] parameters, IBirStatement[] body) =>
            SourceMethod(refs, face, name, result, parameters, body);
        var methods = new[] {
            Slot("get_Item", Element, [SourceParameter("index", Int)], [SourceReturn(
                ClrMemberResolution.CompilerCoreInstanceCall(refs, readOnly,
                    "get_Item", ReadOnlySelfSource(readOnly), [refs.CoreType("System.Int32")], [SourceLocal("index")]))]),
            Slot("IndexOf", Int, new[] { SourceParameter("element", Element) }, new IBirStatement[] {
                SourceReturn(StorageHelperSource(refs, projectReferencedValueType, "clrListStorageIndexOf", "kotlin.collections.List", Int, ReadOnlySelfSource(readOnly))) }),
            Slot("set_Item", Void, new[] { SourceParameter("index", Int), SourceParameter("value", Element) }, UnsupportedSource(refs)),
            Slot("Insert", Void, new[] { SourceParameter("index", Int), SourceParameter("element", Element) }, UnsupportedSource(refs)),
            Slot("RemoveAt", Void, new[] { SourceParameter("index", Int) }, UnsupportedSource(refs)),
        };
        return new() { Name = ListCarrierName, Kind = "interface", Vis = "internal", Generated = true,
            TypeParams = new[] { new BirTypeParameter { Name = "T" } }, Base = OptionalField<TypeNode>.Null,
            Fields = Array.Empty<BirFieldDeclaration>(), Ctors = Array.Empty<BirConstructor>(),
            Interfaces = new TypeNode[] { Face(CarrierName, SourceType(Element)), face, readOnly },
            Methods = methods };
    }
}
