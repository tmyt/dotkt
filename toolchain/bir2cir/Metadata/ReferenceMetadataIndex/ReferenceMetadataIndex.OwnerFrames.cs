using System.Reflection;
using DotKt.Bir;
using DotKt.Bir.Lowering;

sealed partial class ReferenceMetadataIndex
{
    // Retain the producer's catalog. The unscoped maps supply only names
    // with a unique owner; their entries cannot satisfy a selected scope.
    static void AddUnscopedFrame(Dictionary<string, NullableRepresentationFrame> unscoped,
        HashSet<string> ambiguous, KeyValuePair<string, NullableRepresentationFrame> entry)
    {
        if (ambiguous.Contains(entry.Key) || unscoped.TryAdd(entry.Key, entry.Value)) return;
        unscoped.Remove(entry.Key);
        ambiguous.Add(entry.Key);
    }

    ReferenceDotKtMetadata ScopedOwnerMetadata(string assembly)
    {
        if (_assembliesByName.TryGetValue(assembly, out var reference)) return reference.DotKt;
        // The reference reader may have the compiler stdlib's reference twin.
        return _compileRefs.TryGet(new AssemblyName { Name = assembly }, out var selected)
            && _assembliesByName.TryGetValue(selected.Identity.Name, out reference) ? reference.DotKt : null;
    }

    internal NullableRepresentationFrame OwnerRepresentationFrame(TypeNode.Fqn owner, bool constructor = false)
    {
        if (owner.KotlinAssembly is { } scope)
        {
            var metadata = ScopedOwnerMetadata(scope);
            var frames = constructor ? metadata?.KotlinConstructorOwnerFrames : metadata?.NullableFrames;
            return frames?.GetValueOrDefault(owner.Name);
        }
        // An already-physical CLR head does not acquire a Kotlin frame from a
        // namesake declaration. That head already has its physical arguments.
        if (owner.Assembly != null) return null;
        return (constructor ? _kotlinConstructorOwnerFrames : _ownerNullableFrames).GetValueOrDefault(owner.Name);
    }

    internal NullableRepresentationFrame ScopedApplicationFrame(TypeNode.Fqn owner, bool retainPhysicalOrder = false,
        bool constructor = false)
    {
        if (owner.KotlinAssembly is not { } scope || ScopedOwnerMetadata(scope) is not { } metadata) return null;
        var declarations = constructor ? metadata.KotlinConstructorOwnerFrames : metadata.NullableFrames;
        if (!declarations.TryGetValue(owner.Name, out var frame)) return null;
        var key = ReferenceMetadataReader.StripGenericArity(ReferenceMetadataReader.DottedFqn(owner.Name));
        if (!metadata.InnerSemanticOwner.ContainsKey(key)) return frame;
        return new InnerApplicationFrames(Array.Empty<BirFileDeclaration>(), this)
            .Project(declarations, retainPhysicalOrder, owner.Name, metadata)[owner.Name];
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
