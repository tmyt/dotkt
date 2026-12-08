using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class RoundtripMetadata
{
    internal static void SourceTypeAliasSelfTest()
    {
        var expanded = new SourceType.ClassType(new SourceClassifier("kotlin", Array.Empty<string>(), "String"),
            true, false, false, Array.Empty<SourceTypeArgument>(), Array.Empty<SourceAnnotation>());
        var aliases = new[] {
            new SourceTypeAlias("sample", Array.Empty<string>(), "Text", "public", Array.Empty<SourceTypeParameter>(),
                expanded, expanded, Array.Empty<SourceAnnotation>()),
            new SourceTypeAlias("sample", new[] { "Owner" }, "NestedText", "internal", Array.Empty<SourceTypeParameter>(),
                expanded, expanded, Array.Empty<SourceAnnotation>()),
        };
        var preceding = new BirAttribute { Attr = new TypeNode.Fqn("Example.Attribute") };
        var file = new BirFileDeclaration { FileClass = "AliasFile", TypeAliases = aliases, AssemblyAttrs = new[] { preceding } };
        FreezeSourceDeclarations(file);
        if (file.TypeAliases.IsPresent || file.FileClass.Value != "AliasFile" || file.AssemblyAttrs.Value.Length != 3
            || !ReferenceEquals(file.AssemblyAttrs.Value[0], preceding))
            throw new InvalidOperationException("Alias freeze changed its owner, prior attributes, order or source-fact lifetime");
        for (var index = 0; index < aliases.Length; index++)
        {
            var attribute = file.AssemblyAttrs.Value[index + 1];
            if (attribute.Attr.Value is not TypeNode.Fqn { Name: AKTypeAlias }
                || attribute.ArgTypes.Value is not [TypeNode.Fqn { Name: "System.String" }, TypeNode.Array { Elem: TypeNode.Fqn { Name: "System.Byte" } }]
                || attribute.Args.Value is not [BirAttributeLiteral { Value.Value: BirLiteral.TextLiteral { Value: BirCarrier.MessagePackV1 } }, BirOpaqueBytes bytes])
                throw new InvalidOperationException("Alias freeze changed its carrier constructor or envelope");
            var expected = BirCarrier.EncodeBody(BirCarrier.MessagePackV1, aliases[index], SourceMetadataJson.Write, SourceMetadataMessagePack.Write);
            var decoded = BirCarrier.DecodeBody(BirCarrier.MessagePackV1, bytes.Bytes.Value, SourceMetadataJson.Read, SourceMetadataMessagePack.Read);
            if (!bytes.Bytes.Value.SequenceEqual(expected) || !SourceMetadataDataEquality.Equal(decoded, aliases[index]))
                throw new InvalidOperationException("Alias freeze changed source facts or the existing shared payload encoding");
        }
        var frozen = file.AssemblyAttrs.Value;
        FreezeSourceDeclarations(file);
        if (!ReferenceEquals(file.AssemblyAttrs.Value, frozen))
            throw new InvalidOperationException("Consumed aliases were frozen a second time");
        foreach (var presence in new[] { default(OptionalField<BirAttribute[]>), OptionalField<BirAttribute[]>.Null,
            OptionalField<BirAttribute[]>.Of(Array.Empty<BirAttribute>()) })
        {
            var empty = new BirFileDeclaration { TypeAliases = Array.Empty<SourceTypeAlias>(), AssemblyAttrs = presence };
            FreezeSourceDeclarations(empty);
            if (empty.TypeAliases.IsPresent || empty.AssemblyAttrs.IsPresent != presence.IsPresent
                || empty.AssemblyAttrs.IsNull != presence.IsNull
                || presence.HasValue && !ReferenceEquals(empty.AssemblyAttrs.Value, presence.Value))
                throw new InvalidOperationException("Empty aliases changed assembly attribute presence");
        }
        var rawImport = new SourceAnnotation(new("System.Runtime.InteropServices", [], "DllImportAttribute"), []);
        var unrelated = new SourceAnnotation(new("sample", [], "DllImportAttribute"), []);
        var parameterMarker = new SourceAnnotation(new("sample", [], "ParameterMarker"), []);
        SourceDeclarationAnnotations Annotations(string id, params SourceAnnotation[] apps) =>
            new([new SourceAnnotationSite("declaration", apps)], DeclarationId: id);
        var native = new BirFileDeclaration {
            SourceCallables = new[] { new SourceCallable("import-with-sibling", "imported", 0,
                [], [], [], [new SourceValueParameter("source", 0, expanded)], expanded) },
            DeclarationAnnotations = new[] {
                Annotations("import-only", rawImport),
                new([new("declaration", [rawImport, unrelated]), new("valueParameter", [parameterMarker], Index: 0)],
                    DeclarationId: "import-with-sibling"),
                Annotations("different-declaration", rawImport),
            },
        };
        FreezeSourceDeclarations(native, new HashSet<string> { "import-only", "import-with-sibling" });
        var callableAttribute = native.AssemblyAttrs.Value.Single(attribute => AttributeName(attribute) == AKSourceCallable);
        var projected = BirCarrier.DecodeBody(BirCarrier.MessagePackV1,
            ((BirOpaqueBytes)callableAttribute.Args.Value[1]).Bytes.Value,
            SourceMetadataJson.ReadCallable, SourceMetadataMessagePack.ReadCallable);
        if (projected.DeclarationId != "import-with-sibling" || projected.ValueParameters.Single().Name != "source")
            throw new InvalidOperationException("Pre-plugin import metadata must retain the source signature");
        var remaining = native.AssemblyAttrs.Value.Where(attribute => AttributeName(attribute) == AKSourceAnnotations).Select(attribute =>
            BirCarrier.DecodeBody(BirCarrier.MessagePackV1,
                ((BirOpaqueBytes)attribute.Args.Value[1]).Bytes.Value,
                SourceMetadataJson.ReadDeclarationAnnotations, SourceMetadataMessagePack.ReadDeclarationAnnotations)).ToArray();
        if (native.DeclarationAnnotations.IsPresent || remaining.Length != 2
            || remaining[0].DeclarationId != "import-with-sibling"
            || !SourceMetadataDataEquality.Equal(remaining[0].Sites.Single(site => site.Site == "declaration").Annotations.Single(), unrelated)
            || !SourceMetadataDataEquality.Equal(remaining[0].Sites.Single(site => site.Site == "valueParameter").Annotations.Single(), parameterMarker)
            || remaining[1].DeclarationId != "different-declaration"
            || remaining[1].Sites.Single().Annotations.Single().Classifier.PackageName != "System.Runtime.InteropServices")
            throw new InvalidOperationException("Native import must replace the source annotation only on the exact imported declaration");
        NativeTypeAnnotationSelfTest();
        Console.WriteLine("[typed source metadata freeze] self-test OK (carrier bytes, native annotation sites, declaration order and source consumption)");
    }

    private static void NativeTypeAnnotationSelfTest()
    {
        const string assembly = "AnnotationProducer";
        var parameterType = new TypeNode.Fqn("System.String");
        var authored = new TypeMetadata(KotlinTypeRole.Authored);
        var classifier = new SourceClassifier("sample", [], "Label", assembly);
        var label = new BirClassDefinition {
            Name = "sample.Label", Base = new TypeNode.Fqn("System.Attribute"), RoundtripTypeFacts = authored,
            Ctors = new[] { new BirConstructor { Params = new[] { new BirParameter { Name = "value", Type = parameterType } } } },
        };
        BirClassDefinition Owner(string name) => new() {
            Name = "sample." + name, RoundtripTypeFacts = authored, Attrs = new[] { new BirAttribute {
                Attr = new TypeNode.Fqn("sample.Label"), ArgTypes = new TypeNode[] { parameterType },
                Args = new IBirAttributeValue[] { new BirAttributeLiteral {
                    Type = parameterType, Value = new BirLiteral.TextLiteral("emitted"),
                } },
            } },
        };
        SourceDeclarationAnnotations Recorded(string owner, string value, string authority = assembly) => new(
            [new SourceAnnotationSite("declaration", [new(classifier with { DeclaringAssembly = authority },
                [new("value", new SourceAnnotationValue.StringValue(false, value))])])],
            Classifier: new("sample", [], owner));
        var updated = Recorded("Changed", "before plugin");
        var foreign = Recorded("Foreign", "emitted", "OtherProducer");
        var file = new BirFileDeclaration {
            DeclarationAssembly = assembly,
            Types = new IBirTypeDeclaration[] { label, Owner("Same"), Owner("Changed"), Owner("Injected"), Owner("Foreign") },
            DeclarationAnnotations = new[] { Recorded("Same", "emitted"), updated, foreign },
        };
        PreferNativeAnnotations(new[] { file });
        if (file.DeclarationAssembly.IsPresent ||
            file.DeclarationAnnotations.Value is not [var kept, var keptForeign,
                { Classifier.Name: "Injected", Sites: [{ Site: "declaration", Annotations.Length: 0 }] }]
            || !SourceMetadataDataEquality.Equal(kept, updated)
            || !SourceMetadataDataEquality.Equal(keptForeign, foreign))
            throw new InvalidOperationException("Native annotation elision changed pre-plugin source semantics");

        var frame = new NullableRepresentationFrame(2, [0], [0, 2, 1]);
        var shuffled = new BirClassDefinition {
            Name = "sample.Shuffled", RoundtripTypeFacts = authored with { Hierarchy = new(NullableFrame: frame) },
            TypeParams = new[] {
                new BirTypeParameter { Name = "T" },
                new BirTypeParameter { Name = "Auxiliary" },
                new BirTypeParameter { Name = "U", Attrs = Owner("Template").Attrs },
            },
        };
        var source = Recorded("Shuffled", "emitted");
        file.DeclarationAssembly = assembly;
        file.Types = new IBirTypeDeclaration[] { label, shuffled };
        file.DeclarationAnnotations = new[] { source with {
            Sites = new[] { new SourceAnnotationSite("typeParameter", source.Sites[0].Annotations, Index: 1) },
        } };
        PreferNativeAnnotations(new[] { file });
        if (file.DeclarationAnnotations.Value[0].Sites is not [{ NativeOrder: [0], Annotations.Length: 0 }])
            throw new InvalidOperationException("Native generic parameter annotation must follow the declared physical frame");
    }
}
