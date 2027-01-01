using System.Globalization;
using System.Reflection;
using DotKt.Bir;
using DotKt.Cir;

// Imports belong to the snapshot, not the cache of decoded producer metadata.
internal sealed record DefinitionImports(StdlibDefinitionScope Stdlib, PublishedMemberResolver Members)
{
    internal static string Resolve(DefinitionOperand operand, DefinitionImports imports) =>
        operand.MemberReference is { } member
            ? imports.Members.Resolve(member.Image, member.Token)
            : operand.StdlibKey is { } key
                ? (imports?.Stdlib ?? throw new InvalidDataException("No private stdlib selected for a portable operand")).Resolve(key)
                : operand.Identity!;
}

// The publication plan belongs to ONE module. It is shared by lineage, inline
// bodies and defaults (including nested defaults); each blob owns its fixups.
internal sealed class DefinitionPublication(ReferenceMetadataIndex refs)
{
    readonly Dictionary<string, CirDefinitionReference> references = new(StringComparer.Ordinal);
    internal IReadOnlyCollection<CirDefinitionReference> References => references.Values;

    internal static DefinitionOperands PublicationOperands(IReadOnlyDictionary<string, string> definitions, DefinitionPublication publication) =>
        publication == null ? new(definitions) : publication.CreateOperands(definitions);

    DefinitionOperands CreateOperands(IReadOnlyDictionary<string, string> definitions) =>
        new(definitions, refs.DefinitionImports?.Stdlib is { } stdlib ? stdlib.SelectedKey : null, ExternalKey);

    string ExternalKey(string id)
    {
        if (references.TryGetValue(id, out var existing)) return existing.DefinitionKey;
        if (id.Length != 41 || id[32] != ':' || !Guid.TryParseExact(id.AsSpan(0, 32), "N", out var module))
            return null; // lexical identity, not a selected metadata row
        var token = int.Parse(id.AsSpan(33), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        var reference = new CirDefinitionReference { DefinitionKey = id, MemberRef = refs.OpenPublishedReference(module, token) };
        references.Add(id, reference);
        return reference.DefinitionKey;
    }
}

sealed partial class ReferenceMetadataIndex
{
    internal MemberRefNode OpenPublishedReference(Guid id, int token)
    {
        var module = _snapshot.Universe.SelectedModule(id);
        var member = ReadSelectedMember(module, MemberTypes.All, token);
        var type = member.DeclaringType!;
        var owner = ClrDefinitionType(type) with {
            Assembly = null,
            Args = type.IsGenericType
                ? type.GetGenericArguments().Select(t => (TypeNode)new TypeNode.Tv("type", t.GenericParameterPosition)).ToArray()
                : null,
        };
        return member is FieldInfo field ? ClrMemberReferences.MetadataDeclaration(this, field, owner)
            : ClrMemberReferences.MetadataDeclaration(this, (MethodBase)member, owner);
    }
}
