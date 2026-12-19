using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class OpaqueCarrierTypeBinding
{
    readonly record struct PhysicalDeclaration(string Name, string NestedIn, int OwnArity);

    // Both owning readers supply selected placement facts. There is no second
    // nesting resolver or inference from a synthetic declaration's spelling.
    static IReadOnlyDictionary<string, string> PlanPhysicalNames(IEnumerable<PhysicalDeclaration> occurrences,
        IReadOnlySet<string> fileClasses)
    {
        var declarations = new Dictionary<string, PhysicalDeclaration>(StringComparer.Ordinal);
        foreach (var declaration in occurrences)
            if (!declarations.TryAdd(declaration.Name, declaration)
                && declarations[declaration.Name] != declaration)
                throw new InvalidOperationException(
                    $"conflicting Kotlin type declaration identity '{declaration.Name}' in opaque carrier binding");
        var physical = new Dictionary<string, string>(StringComparer.Ordinal);
        var active = new HashSet<string>(StringComparer.Ordinal);
        string Physical(string name)
        {
            if (fileClasses.Contains(name)) return name;
            if (physical.TryGetValue(name, out var cached)) return cached;
            if (!declarations.TryGetValue(name, out var declaration)) return name;
            if (!active.Add(name)) throw new InvalidOperationException($"cyclic Kotlin semantic type ownership at '{name}'");
            try
            {
                if (declaration.NestedIn is not string owner)
                    return physical[name] = declaration.OwnArity > 0 && !name.Contains('`') ? name + "`" + declaration.OwnArity : name;
                // NestedIn selects the actual parent; only the TypeDef's leaf
                // name comes from its last dotted segment, exactly as in ilemit.
                var simple = name.Contains('.') ? name.Substring(name.LastIndexOf('.') + 1) : name;
                if (declaration.OwnArity > 0 && !simple.Contains('`')) simple += "`" + declaration.OwnArity;
                return physical[name] = Physical(owner) + "+" + simple;
            }
            finally { active.Remove(name); }
        }
        foreach (var declaration in declarations.Values) _ = Physical(declaration.Name);
        return physical;
    }

    internal static void ApplyAll(IReadOnlyList<BirFileDeclaration> roots, ReferenceMetadataIndex refs,
        SourceDeclarationSignatures semanticSignatures = null, IReadOnlySet<string> externalCanonicalTypes = null,
        IReadOnlyDictionary<string, string> sourceAliases = null,
        IReadOnlyList<CompanionRepresentationLowering.Association> localCompanions = null,
        Action<BirGraphValue> publishField = null, LocalClassifierNames classifiers = null, bool appBuild = false)
    {
        string Published(string name) => name == null ? null : classifiers?.Source(name) ?? name;
        var facades = roots.Where(root => root.FileClass.HasValue).Select(root => root.FileClass.Value)
            .ToHashSet(StringComparer.Ordinal);
        var declarations = roots.SelectMany(root => root.Types.OrEmpty())
            .Where(type => type.Name.HasValue)
            .Select(type => new PhysicalDeclaration(type.Name.Value, type.NestedIn.OrDefault(), type.TypeParams.OrEmpty().Length)).ToArray();
        var placement = PlanPhysicalNames(declarations.Select(d => d with {
            Name = Published(d.Name), NestedIn = Published(d.NestedIn),
        }), facades);
        var physical = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var declaration in declarations)
        {
            var name = Published(declaration.Name);
            if (declaration.NestedIn != null || name != declaration.Name)
                physical[declaration.Name] = placement[name];
        }
        // An alias normally needs only its CLR representation. An enum with a producer-authored value map also
        // needs its semantic declaration: the alias target's fields and values are not that map. The compiler's
        // reference assembly retains the enum TypeDef even if the runtime assembly substitutes a CLR type.
        var enumDeclarations = roots.SelectMany(root => root.Types.OrEmpty()).OfType<BirEnumDefinition>()
            .Where(type => type.BasicEnum.HasValue).Select(type => Published(type.Name.Value)).ToHashSet(StringComparer.Ordinal);
        var payloadTypes = placement.Where(pair => (enumDeclarations.Contains(pair.Key)
                || !refs.TryResolveClrOwner(pair.Key, out _, out _) && sourceAliases?.ContainsKey(pair.Key) != true)
                && externalCanonicalTypes?.Contains(pair.Key) != true)
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        foreach (var facade in facades) payloadTypes[facade] = facade;
        // Opaque bodies still name the source companion even after its emitted
        // declaration moved. Use the association that performed that move.
        foreach (var companion in localCompanions ?? Array.Empty<CompanionRepresentationLowering.Association>())
            if (payloadTypes.TryGetValue(companion.PhysicalName, out var carrier))
                payloadTypes.Add(companion.SemanticName, carrier);
        TypeNode Source(TypeNode type) => SourceDeclarationSignature.RewriteType(type,
            classifier => BindSourceClassifier(classifier, physical, refs));
        // Preserve local ownership at placement: after a nested TypeDef is
        // renamed, the declaration inventory no longer uses its new spelling.
        TypeNode Local(TypeNode type) => SourceDeclarationSignature.RewriteType(type, classifier =>
            classifier.DeclarationAssembly == null && physical.TryGetValue(classifier.Name, out var exact)
                ? classifier with { Name = exact, ProducerRelative = appBuild && payloadTypes.ContainsKey(Published(classifier.Name))
                    ? true : classifier.ProducerRelative }
                : classifier);

        void Walk(BirGraphValue node)
        {
            if (node is IBirExecutablePayload) return;
            if (node is BirFunctionDeclaration method)
            {
                if (payloadTypes.Count > 0 && method.InlineBir.HasValue && method.InlineBir.Value.Length > 0)
                {
                    var payload = ExecutableBirCodec.ReadInline(ExecutableBirCodec.Codec, method.InlineBir.Value);
                    classifiers?.Publish(payload);
                    BindExecutablePayload(payload, payloadTypes, publishField: publishField);
                    DeclarationSelectionCustody.Publish(payload, $"inline payload of {method.Name.OrDefault()}");
                    method.InlineBir = ExecutableBirCodec.EncodeInline(ExecutableBirCodec.Codec, payload);
                }
                if (physical.Count > 0) method.SuspendResult = Map(method.SuspendResult, Local);
            }
            if (node is BirAttribute attribute && attribute.Attr.OrDefault() is TypeNode.Fqn attributeType)
            {
                if (attributeType.Name == DefaultBirCarrier.AttributeName)
                    DefaultBirCarrier.Rewrite(attribute, expression => {
                        if (payloadTypes.Count > 0) BindExecutablePayload((BirGraphValue)expression, payloadTypes, publishField: publishField);
                        MaterializedBirPayload.HideSourceSpans((BirGraphValue)expression);
                        return expression;
                    });
                else if (attributeType.Name == ConstructorAdapterCarrier.AttributeName && payloadTypes.Count > 0)
                    ConstructorAdapterCarrier.Rewrite(attribute, payload => BindExecutablePayload(payload, payloadTypes, publishField: publishField));
            }
            RewriteSourceRecords(node, Source);
            node.VisitChildren(Walk);
        }
        foreach (var root in roots) Walk(root);
        semanticSignatures?.RewriteClassifiers(classifier => BindSourceClassifier(classifier, physical, refs));
    }

    static OptionalField<T> Map<T>(OptionalField<T> fact, Func<T, T> rewrite) => fact.HasValue
        ? OptionalField<T>.Of(rewrite(fact.Value)) : fact;

    // These exact frozen leaf properties are this phase's authored metadata
    // obligation. Ordinary Type/Ret/Sty and other semantic facts are not slots
    // of this rewrite, even when they contain the same classifier.
    static void RewriteSourceRecords(BirGraphValue node, Func<TypeNode, TypeNode> rewrite)
    {
        SourceTypeFacts Types(SourceTypeFacts value) => value.RewriteTypes(rewrite);
        SourceBoundsSnapshot Bounds(SourceBoundsSnapshot value) => value.RewriteTypes(rewrite);
        switch (node)
        {
            case BirClassDefinition value: value.KotlinSupertypesPre = Map(value.KotlinSupertypesPre, Types); break;
            case BirInterfaceDefinition value: value.KotlinSupertypesPre = Map(value.KotlinSupertypesPre, Types); break;
            case BirEnumDefinition value: value.KotlinSupertypesPre = Map(value.KotlinSupertypesPre, Types); break;
            case BirRefTypeDeclaration value:
                value.KotlinSupertypesPre = Map(value.KotlinSupertypesPre, Types);
                value.MethodTypeParameterBoundsPre = Map(value.MethodTypeParameterBoundsPre, Bounds); break;
            case BirInheritedImplementation value:
                value.KotlinSupertypesPre = Map(value.KotlinSupertypesPre, Types);
                value.MethodTypeParameterBoundsPre = Map(value.MethodTypeParameterBoundsPre, Bounds); break;
            case BirClosureDefinition value:
                value.KotlinSupertypesPre = Map(value.KotlinSupertypesPre, Types);
                value.MethodTypeParameterBoundsPre = Map(value.MethodTypeParameterBoundsPre, Bounds);
                value.NullableGenericRet = Map(value.NullableGenericRet, rewrite); break;
            case BirFunctionDeclaration value:
                value.MethodTypeParameterBoundsPre = Map(value.MethodTypeParameterBoundsPre, Bounds);
                value.NullableGenericRet = Map(value.NullableGenericRet, rewrite); break;
            case BirInheritedClassMethod value:
                value.MethodTypeParameterBoundsPre = Map(value.MethodTypeParameterBoundsPre, Bounds);
                value.NullableGenericRet = Map(value.NullableGenericRet, rewrite); break;
            case BirMethodImpl value: value.MethodTypeParameterBoundsPre = Map(value.MethodTypeParameterBoundsPre, Bounds); break;
            case BirInheritedDefaultMethod value: value.NullableGenericRet = Map(value.NullableGenericRet, rewrite); break;
            case BirInheritedDefaultAccessor value: value.NullableGenericRet = Map(value.NullableGenericRet, rewrite); break;
            case BirParameter value: value.NullableGeneric = Map(value.NullableGeneric, rewrite); break;
            case BirFieldDeclaration value: value.NullableGeneric = Map(value.NullableGeneric, rewrite); break;
            case BirPropertyDeclaration value: value.NullableGeneric = Map(value.NullableGeneric, rewrite); break;
            case BirCaptureDescriptor value: value.NullableGeneric = Map(value.NullableGeneric, rewrite); break;
            case BirLambdaParameter value: value.NullableGeneric = Map(value.NullableGeneric, rewrite); break;
        }
    }
}
