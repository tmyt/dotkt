using System.Text.Json.Nodes;
using DotKt.Bir;

sealed partial class ReferenceMetadataIndex
{
    bool IsExistentialValueParameter(TypeNode type) => type switch {
        TypeNode.Nullable nullable => IsExistentialValueParameter(nullable.Of),
        TypeNode.Oblivious oblivious => IsExistentialValueParameter(oblivious.Of),
        TypeNode.Fqn named => IsExistentialPhysicalOwner(named),
        _ => false,
    };

    // Value slots may be nominal carriers while a captured method still needs its source constructor's frame.
    // Consume the producer's type representation, not the carrier name or a method body.
    internal (TypeNode Construction, bool StorageOnly)[] CapturedParameterWitnesses(string identity, IReadOnlyList<TypeNode> physical,
        Func<TypeNode, TypeNode.Fqn> captureConstruction = null)
    {
        if (identity == null || !_declarationById.TryGetValue(identity, out var binding)) return physical.Select(t => (t, false)).ToArray();
        var frames = new InnerApplicationFrames(Array.Empty<JsonNode>(), this)
            .Project(_ownerNullableFrames, retainPhysicalOrder: true);
        foreach (var (semantic, named) in _physicalTypeBySemanticName)
            if (frames.TryGetValue(named, out var frame)) frames[semantic] = frame;
        var policy = new GenericRepresentationPolicy(_ownerAlias, this);
        var types = new NullableRepresentationTypes(SourceHierarchyFrame(binding), binding.NullableFrame,
            frames, IsValueType, policy: policy, nativeOwnerSlots: policy.UsesNativeOwnerSlots(BindingOwner(binding)));
        TypeNode.Fqn ProducerClassifier(TypeNode.Fqn classifier)
        {
            if (classifier.DeclarationAssembly != null || binding.DeclaringReference is not { } producer) return classifier;
            // The MethodDef's logical signature leaves its own classifiers
            // relative to the producing module. Do not use the consumer's
            // local types, other references, or the carrier to choose a scope.
            var relative = classifier with { KotlinAssembly = producer.AssemblyName };
            return FindSelectedType(relative) != null ? relative : classifier;
        }
        TypeNode Core(TypeNode type) => type switch {
            TypeNode.Nullable nullable => Core(nullable.Of),
            TypeNode.Oblivious oblivious => Core(oblivious.Of),
            _ => type,
        };
        return physical.Select((type, index) =>
        {
            var source = binding.KotlinParameterTypes?.ElementAtOrDefault(index) is { } signature
                ? SourceDeclarationSignature.RewriteType(signature, ProducerClassifier) : null;
            if (captureConstruction?.Invoke(source) is { } marker)
                return (BirTypeLowering.LowerPhysicalType(types.Slot(marker),
                    new BirTypeLowering.PhysicalTypeContext(this, includeFrames: false),
                    typeArg: false), false);
            if (Core(type) is not TypeNode.Fqn actual || Core(source) is not TypeNode.Fqn logical) return (type, false);
            if (logical.DeclarationAssembly == null) return (type, false);
            var carrierValue = IsReferenceExistentialCarrierOf(logical, actual);
            // Opaque transport does not erase the producer's declared alias construction.
            var opaqueAliasValue = FBoundStarProjectionErasure.IsReferenceRoot(actual, this, physicalTypes: true)
                && AliasVarianceRepresentation.RequiresErasure(logical, this);
            if (!carrierValue && !opaqueAliasValue) return (type, false);
            return (BirTypeLowering.LowerPhysicalType(types.Slot(source),
                new BirTypeLowering.PhysicalTypeContext(this, nullableFrames: opaqueAliasValue ? frames : null, includeFrames: false),
                typeArg: false),
                opaqueAliasValue && !carrierValue);
        }).ToArray();
    }
}
