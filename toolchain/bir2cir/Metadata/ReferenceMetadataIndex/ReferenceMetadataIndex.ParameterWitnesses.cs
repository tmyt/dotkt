using System.Text.Json.Nodes;
using DotKt.Bir;

sealed partial class ReferenceMetadataIndex
{
    internal ValueRepresentationBinding SelectedValueRepresentation(TypeNode.Fqn owner)
    {
        if (owner.Assembly != null || owner.ProducerRelative == true) return null;
        if (owner.KotlinAssembly != null) return ScopedValueRepresentation(owner);
        if (_compilerSourceRepresentations?.GetValueOrDefault(owner.Name) is { } local) return local;
        return TrySelectStdlibType(owner) is { } selected ? ScopedValueRepresentation(selected) : null;
    }

    internal TypeNode.Fqn SelectedRepresentationReflectionToken(TypeNode.Fqn owner) =>
        SelectedValueRepresentation(owner) is { ReflectionToken.Length: > 0 } binding
            ? new TypeNode.Fqn(binding.ReflectionToken) { Assembly = binding.MarkerAssembly } : null;

    internal ValueRepresentationBinding ScopedValueRepresentation(TypeNode.Fqn owner)
    {
        if (owner.KotlinAssembly is not { } scope || ScopedOwnerMetadata(scope) is not { } producer
            || KotlinMetadataName(producer, owner) is not { } exact) return null;
        var binding = producer.ValueRepresentations.GetValueOrDefault(ReferenceMetadataReader.StripGenericArity(owner.Name))
            ?? producer.ValueRepresentations.GetValueOrDefault(ReferenceMetadataReader.StripGenericArity(exact));
        return binding?.SourceTypeDef == exact ? binding with { MarkerAssembly = LinkAssemblyName(scope) } : null;
    }

    internal TypeNode.Fqn LinkCaptureMarker(string marker, string declaringAssembly, TypeNode[] arguments)
    {
        var name = HasExactOwnerPunctuation(marker) ? marker : $"{marker}`{arguments.Length}";
        var application = new TypeNode.Fqn(name, arguments) { Assembly = declaringAssembly };
        if (ResolvePhysicalMemberOwner(application, declaringAssembly) is not { } definition
            || definition.GetGenericArguments().Length != arguments.Length)
            throw new InvalidOperationException($"bir2cir: selected capture marker '{name}' is not declared in '{declaringAssembly}'");
        return application;
    }

    bool IsExistentialValueParameter(TypeNode type) => type switch {
        TypeNode.Nullable nullable => IsExistentialValueParameter(nullable.Of),
        TypeNode.Oblivious oblivious => IsExistentialValueParameter(oblivious.Of),
        TypeNode.Fqn named => IsExistentialPhysicalOwner(named),
        _ => false,
    };

    NullableRepresentationTypes CaptureParameterTypes(MemberBinding binding,
        IReadOnlyDictionary<string, NullableRepresentationFrame> frames)
    {
        var policy = new GenericRepresentationPolicy(Vocabulary.Aliases, this);
        return new NullableRepresentationTypes(SourceHierarchyFrame(binding), binding.NullableFrame,
            frames, IsValueType, policy: policy, nativeOwnerSlots: policy.UsesNativeOwnerSlots(BindingOwner(binding)),
            retainPhysicalOrder: true);
    }

    // Value slots may be nominal carriers while a captured method still needs its source constructor's frame.
    // Consume the producer's type representation, not the carrier name or a method body.
    internal (TypeNode Construction, bool StorageOnly)[] CapturedParameterWitnesses(string identity, IReadOnlyList<TypeNode> physical,
        Func<TypeNode, TypeNode.Fqn> captureConstruction = null)
    {
        if (identity == null || !TryReadSourceMethod(identity, out var binding)) return physical.Select(t => (t, false)).ToArray();
        var frames = new InnerApplicationFrames(Array.Empty<JsonNode>(), this)
            .Project(Vocabulary.NullableFrames, retainPhysicalOrder: true);
        var types = CaptureParameterTypes(binding, frames);
        TypeNode Core(TypeNode type) => type switch {
            TypeNode.Nullable nullable => Core(nullable.Of),
            TypeNode.Oblivious oblivious => Core(oblivious.Of),
            _ => type,
        };
        return physical.Select((type, index) =>
        {
            var source = binding.KotlinParameterTypes?.ElementAtOrDefault(index);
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
