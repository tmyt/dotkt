using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using Signature = DotKt.Toolchain.RawSignatureTypeProvider<object>;
using DotKt.Toolchain;

// A published MemberRef is already a CLR selection. Recover only the open
// declaration in the selected compile set; its table row is local to that set.
sealed class PublishedMemberResolver(ReferenceMetadataUniverse universe)
{
    readonly Dictionary<(Guid Module, int Token), string> resolved = new();

    internal string NativeKey(string selected)
    {
        var module = universe.SelectedModule(Guid.ParseExact(selected.AsSpan(0, 32), "N"));
        var token = int.Parse(selected.AsSpan(33), System.Globalization.NumberStyles.HexNumber);
        var handle = MetadataTokens.EntityHandle(token);
        return handle.Kind == HandleKind.FieldDefinition ? "@" + selected
            : Signature.EventAccessorReference(universe.ModuleMetadata(module), (MethodDefinitionHandle)handle);
    }

    internal string Resolve(Guid publishingModule, int memberRefToken)
    {
        var request = (publishingModule, memberRefToken);
        if (resolved.TryGetValue(request, out var id)) return id;

        var reader = universe.ModuleMetadata(universe.SelectedModule(publishingModule));
        var handle = MetadataTokens.EntityHandle(memberRefToken);
        if (handle.Kind != HandleKind.MemberReference || handle.IsNil)
            throw new InvalidDataException($"Expected a published MemberRef at {publishingModule:N}:{memberRefToken:X8}");
        var reference = reader.GetMemberReference((MemberReferenceHandle)handle);
        if (reference.Parent.Kind != HandleKind.TypeReference)
            throw new InvalidDataException("Expected a published MemberRef with an open TypeRef owner");
        var owner = Signature.NominalLeaf(reader, reference.Parent);
        var name = reader.GetString(reference.Name);
        try
        {
            return resolved[request] = ResolveDeclaration(reader, handle, reference, owner, name);
        }
        catch (FileNotFoundException missing)
        {
            throw new FileNotFoundException(
                $"Published member '{owner.Name}.{name}' in '{owner.Scope}' requires an unavailable dependency: {missing.Message}",
                missing.FileName ?? owner.Scope, missing);
        }
    }

    string ResolveDeclaration(MetadataReader reader, EntityHandle handle, MemberReference reference,
        (string Scope, string Name) owner, string name)
    {
        var selected = universe.PublishedMemberOwner(owner.Scope, owner.Name)
            ?? throw new InvalidDataException($"No selected owner '{owner.Name}' in '{owner.Scope}' for published member '{name}'");
        var target = universe.ModuleMetadata(selected.Module);
        var definition = target.GetTypeDefinition((TypeDefinitionHandle)MetadataTokens.EntityHandle(selected.MetadataToken));
        bool Same(string wanted, string candidate) =>
            Signature.SameDeclaration(wanted, candidate, universe.SameDefinition);

        IEnumerable<EntityHandle> Matches()
        {
            if (reference.GetKind() == MemberReferenceKind.Field)
            {
                var wanted = Signature.FieldKey(reader, handle, owner);
                var declaring = Signature.NominalLeaf(target, MetadataTokens.EntityHandle(selected.MetadataToken));
                foreach (var field in definition.GetFields())
                    if (target.StringComparer.Equals(target.GetFieldDefinition(field).Name, name)
                        && Same(wanted, Signature.FieldKey(target, field, declaring))) yield return field;
            }
            else
            {
                var wanted = Signature.MethodKey(reader, handle, owner);
                foreach (var method in definition.GetMethods())
                    if (target.StringComparer.Equals(target.GetMethodDefinition(method).Name, name)
                        && Same(wanted, Signature.MethodKey(target, method))) yield return method;
            }
        }

        if (Matches().Take(2).ToArray() is not [var match])
            throw new InvalidDataException(
                $"Published MemberRef {Signature.DefinitionReference(reader, handle)} " +
                $"does not identify one declaration of '{owner.Name}.{name}' in '{owner.Scope}'");
        return Signature.DefinitionReference(target, match);
    }
}

sealed partial class ReferenceMetadataUniverse
{
    ILookup<Guid, int> publishedModules;

    internal Module SelectedModule(Guid id)
    {
        var supplied = Assemblies;
        publishedModules ??= Enumerable.Range(0, supplied.Count).ToLookup(i => supplied[i].ManifestModule.ModuleVersionId);
        return publishedModules[id].Select(i => supplied[i].ManifestModule).SingleOrDefault()
            ?? throw new InvalidDataException($"Module '{id:N}' is not in the selected reference set");
    }

    internal Type PublishedMemberOwner(string scope, string name)
    {
        var requested = new AssemblyName(scope);
        if (!catalog.TryGet(requested, out _))
            throw new FileNotFoundException($"No selected reference for '{scope}'", scope);
        var selected = ResolveTypeIn(name, requested.Name);
        // ResolveTypeIn handles the exact TypeDef spelling and CLR
        // forwarding. Check the full scope too, not just the short name.
        return selected != null && SameDefinition(name, scope, selected.Assembly.FullName) ? selected : null;
    }
}
