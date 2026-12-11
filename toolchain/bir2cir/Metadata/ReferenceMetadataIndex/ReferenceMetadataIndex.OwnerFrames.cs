using System.Reflection;
using DotKt.Bir;
using DotKt.Bir.Lowering;

sealed partial class ReferenceMetadataIndex
{
    // Retain the producer's catalog. The unscoped maps supply only names
    // with a unique owner; their entries cannot satisfy a selected scope.
    static bool AddUnscopedFrame(Dictionary<string, NullableRepresentationFrame> unscoped,
        HashSet<string> ambiguous, KeyValuePair<string, NullableRepresentationFrame> entry)
    {
        if (ambiguous.Contains(entry.Key)) return false;
        if (unscoped.TryAdd(entry.Key, entry.Value)) return true;
        unscoped.Remove(entry.Key);
        ambiguous.Add(entry.Key);
        return false;
    }

    readonly Dictionary<string, ReferenceDotKtMetadata> _unscopedInnerFrameCatalogs = new(StringComparer.Ordinal);

    internal ReferenceDotKtMetadata UnscopedInnerFrameCatalog(string name, NullableRepresentationFrame frame) =>
        _unscopedInnerFrameCatalogs.TryGetValue(name, out var catalog)
            && ReferenceEquals(frame, catalog.NullableFrames.GetValueOrDefault(name)) ? catalog : null;

    ReferenceDotKtMetadata ScopedOwnerMetadata(string assembly)
    {
        if (_assembliesByName.TryGetValue(assembly, out var reference)) return reference.DotKt;
        // The reference reader may have the compiler stdlib's reference twin.
        return _compileRefs.TryGet(new AssemblyName { Name = assembly }, out var selected)
            && _assembliesByName.TryGetValue(selected.Identity.Name, out reference) ? reference.DotKt : null;
    }

    internal readonly record struct SourceOwnerParameterFacts(IReadOnlyList<BirTypeParameter> Rows, NullableRepresentationFrame Frame);
    readonly Dictionary<(Type Definition, bool Kotlin), SourceOwnerParameterFacts> _selectedSourceOwnerParameters = new();

    internal SourceOwnerParameterFacts SourceOwnerParameters(TypeNode.Fqn owner)
    {
        if (owner.DeclarationAssembly == null)
            return new(OwnerTypeParametersInPhysicalFrame(owner.Name), OwnerRepresentationFrame(owner));
        var kotlin = owner.KotlinAssembly != null;
        // A source TypeDef owns Kotlin's parameter facts. A CLR type token
        // instead owns the actual emitted GenericParam rows, including for
        // the stdlib whose source surface lives in a different assembly.
        var definition = kotlin ? ResolveSelectedType(owner)
            : ResolvePhysicalMemberOwner(owner, owner.Assembly)
                ?? throw new InvalidOperationException($"Selected CLR type '{owner.Name}' has no definition in '{owner.Assembly}'");
        var key = (definition, kotlin);
        if (_selectedSourceOwnerParameters.TryGetValue(key, out var found)) return found;
        var metadata = kotlin ? ScopedOwnerMetadata(definition.Assembly.GetName().Name) : null;
        var exact = ReferenceMetadataReader.ExactPhysicalMetadataName(definition);
        var parameters = definition.GetGenericArguments();
        var sourceRows = metadata?.TypeParamDeclarationsByTypeDef.GetValueOrDefault(exact);
        // Kotlin variance comes from the source declaration. The constraint
        // on its emitted GenericParam still names a real CLR TypeDef: read it
        // from that row without stripping its own scope (or nested identity).
        var rows = kotlin ? parameters.Select((parameter, index) => {
            var row = ReferenceMetadataReader.GenericParamDeclaration(parameter, native: false,
                projectConstraint: type => ReferenceMetadataReader.SelectedDeclarationTypeNode(type, this));
            if (sourceRows != null) row.Variance = sourceRows[index].Variance;
            return row;
        }).ToArray() : parameters.Select(SelectedNativeTypeParameter).ToArray();
        return _selectedSourceOwnerParameters[key] = new(Array.AsReadOnly(rows), metadata?.NullableFrames.GetValueOrDefault(exact));
    }

    internal NullableRepresentationFrame OwnerRepresentationFrame(TypeNode.Fqn owner, bool constructor = false)
    {
        if (owner.KotlinAssembly is { } scope)
        {
            var metadata = ScopedOwnerMetadata(scope);
            var frames = constructor ? metadata?.KotlinConstructorOwnerFrames : metadata?.NullableFrames;
            return KotlinMetadataName(metadata, owner) is { } exact ? frames?.GetValueOrDefault(exact) : null;
        }
        // An already-physical CLR head does not acquire a Kotlin frame from a
        // namesake declaration. That head already has its physical arguments.
        if (owner.Assembly != null) return null;
        return (constructor ? _kotlinConstructorOwnerFrames : _ownerNullableFrames).GetValueOrDefault(owner.Name);
    }

    // The physical construction witness may come from a Kotlin producer.
    // Read its source-to-physical coordinates through that exact TypeDef.
    internal NullableRepresentationFrame CapturedWitnessOwnerFrame(TypeNode.Fqn owner) =>
        owner.Assembly is { } scope
            ? ScopedOwnerMetadata(scope)?.NullableFrames.GetValueOrDefault(owner.Name)
            : OwnerRepresentationFrame(owner);

    internal NullableRepresentationFrame ScopedApplicationFrame(TypeNode.Fqn owner, bool retainPhysicalOrder = false,
        bool constructor = false)
    {
        if (owner.KotlinAssembly is not { } scope || ScopedOwnerMetadata(scope) is not { } metadata) return null;
        var declarations = constructor ? metadata.KotlinConstructorOwnerFrames : metadata.NullableFrames;
        if (KotlinMetadataName(metadata, owner) is not { } exact || !declarations.TryGetValue(exact, out var frame)) return null;
        var key = ReferenceMetadataReader.StripGenericArity(ReferenceMetadataReader.DottedFqn(exact));
        if (!metadata.InnerSemanticOwner.ContainsKey(key)) return frame;
        return new InnerApplicationFrames(Array.Empty<BirFileDeclaration>(), this)
            .Project(declarations, retainPhysicalOrder, exact, metadata)[exact];
    }

    internal NullableRepresentationFrame SelectedOrdinaryOwnerFrame(TypeNode.Fqn owner) =>
        owner.KotlinAssembly is { } scope && ScopedOwnerMetadata(scope) is { } metadata
            && KotlinMetadataName(metadata, owner) is { } exact && metadata.PhysicalTypeShapes.TryGetValue(exact, out var shape)
            ? new NullableRepresentationFrame(shape.TypeParamCount, Array.Empty<int>()) : null;

    internal TypeNode[] SelectedNullableGenericConstructorSlots(TypeNode.Fqn owner, string identity)
    {
        var selected = SelectedReferenceConstructor(owner, identity);
        var physical = LinkMethodSignature(selected, required: true).Parameters;
        if (OwnerRepresentationFrame(owner) != null) return physical.Select(Canonical).ToArray();
        return selected.GetParameters().Select((parameter, index) =>
            DeclaredSlot(ReferenceMetadataReader.SlotFacts(parameter)?.Erased, physical[index]).Node).ToArray();
    }

    internal bool TryInnerCapturedOwner(TypeNode.Fqn owner, out int count, out TypeNode.Fqn enclosing)
    {
        count = 0;
        enclosing = null;
        if (owner.Assembly != null) return false; // an exact CLR TypeSpec is already in declaration order
        var name = ReferenceMetadataReader.StripGenericArity(ReferenceMetadataReader.DottedFqn(owner.Name));
        var scope = owner.KotlinAssembly;
        var catalog = scope == null ? null : ScopedOwnerMetadata(scope);
        var counts = scope == null ? _innerCapturedCount : catalog?.InnerCapturedCount;
        var parents = scope == null ? _innerSemanticOwner : catalog?.InnerSemanticOwner;
        if (counts?.TryGetValue(name, out count) != true) return false;
        if (parents?.TryGetValue(name, out var parent) != true)
            throw new InvalidOperationException($"Referenced Kotlin inner type '{owner.Name}' has no semantic owner fact");
        enclosing = new TypeNode.Fqn(parent) { KotlinAssembly = scope };
        return true;
    }

    NullableRepresentationFrame SourceHierarchyFrame(TypeNode.Fqn owner) =>
        owner.DeclarationAssembly == null ? SourceHierarchyFrame(owner.Name)
            : ScopedApplicationFrame(owner, retainPhysicalOrder: true)
                ?? ScopedApplicationFrame(owner, retainPhysicalOrder: true, constructor: true);

    NullableRepresentationFrame SourceHierarchyFrame(MemberBinding binding) =>
        binding.DeclaringReference is { } scope
            ? SourceHierarchyFrame(new TypeNode.Fqn(scope.MetadataName) { KotlinAssembly = scope.AssemblyName })
            : SourceHierarchyFrame(binding.Owner);
}
