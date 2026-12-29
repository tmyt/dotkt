using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;

namespace DotKt.Build;

// Physical reference rows, never declaration candidates. The operand was
// already selected in this compilation. Intern its complete relocated row
// in the live module or append it to this generation.
internal sealed class ReferenceMap
{
    internal static readonly TableIndex[] Tables =
    [
        TableIndex.AssemblyRef, TableIndex.ModuleRef, TableIndex.TypeRef, TableIndex.TypeSpec,
        TableIndex.MemberRef, TableIndex.MethodSpec, TableIndex.StandAloneSig
    ];

    readonly MetadataReader reader;
    readonly Dictionary<EntityHandle, EntityHandle> handles = [];
    readonly HashSet<EntityHandle> verifiedOperands = [];
    readonly ImmutableDictionary<Row, EntityHandle>.Builder catalog;
    readonly Dictionary<TableIndex, int> counts;
    readonly List<(EntityHandle Target, Row Value)> added = [];

    readonly DefinitionLedger definitions;
    internal int LiveRowCount(TableIndex table, int other) => counts.GetValueOrDefault(table, other);
    internal ReferenceMap(MetadataReader source, ReferenceMap? previous, DefinitionLedger definitions)
    {
        this.definitions = definitions;
        reader = source;
        catalog = previous?.catalog.ToImmutable().ToBuilder()
            ?? ImmutableDictionary.CreateBuilder<Row, EntityHandle>();
        counts = previous == null ? Tables.ToDictionary(t => t, reader.GetTableRowCount) : new(previous.counts);
        foreach (var table in Tables)
            for (int i = 1; i <= reader.GetTableRowCount(table); i++)
                Import(MetadataTokens.EntityHandle(table, i));

        EntityHandle Import(EntityHandle from)
        {
            if (from.IsNil || !MetadataTokens.TryGetTableIndex(from.Kind, out var table) ||
                !counts.ContainsKey(table)) return definitions.Translate(from);
            if (handles.TryGetValue(from, out var existing)) return existing;
            var row = Read(from, Import);
            if (!catalog.TryGetValue(row, out var target))
            {
                target = previous == null ? from : MetadataTokens.EntityHandle(table, ++counts[table]);
                catalog.Add(row, target);
                if (previous != null) added.Add((target, row));
            }
            handles.Add(from, target);
            return target;
        }
    }

    internal EntityHandle Translate(EntityHandle handle) => handles.GetValueOrDefault(handle, definitions.Translate(handle));

    // Equal table layouts let us compare two unchanged bodies. They do not
    // authorize a replacement to refer to an arbitrary local declaration.
    // Check every path into local definitions, including nested signatures.
    internal void RequireOperand(EntityHandle handle)
    {
        if (handle.IsNil || !verifiedOperands.Add(handle)) return;
        if (handle.Kind is HandleKind.MethodDefinition or HandleKind.FieldDefinition or HandleKind.TypeDefinition)
        {
            int token = MetadataTokens.GetToken(handle);
            if (!definitions.IsSelected(handle))
                throw new UnsupportedEdit($"No stable declaration for operand 0x{token:x8}.");
        }
        else if (handles.ContainsKey(handle))
            Read(handle, Selected);
    }
    internal EntityHandle Selected(EntityHandle handle)
    {
        RequireOperand(handle);
        return Translate(handle);
    }
    internal byte[] NewSignature(BlobHandle blob) => new SignatureRelocation(reader.GetBlobReader(blob), Selected).Rewrite(false);
    internal int Token(int token) => MetadataTokens.GetToken(Translate(MetadataTokens.EntityHandle(token)));
    internal byte[] Signature(BlobHandle blob) => new SignatureRelocation(reader.GetBlobReader(blob), Translate).Rewrite(false);

    internal IReadOnlyList<EntityHandle> Append(MetadataBuilder writer)
    {
        var rows = new List<EntityHandle>(added.Count);
        foreach (var (handle, row) in added.OrderBy(e => MetadataTokens.GetToken(e.Target)))
        {
            row.Emit(writer);
            rows.Add(handle);
        }
        return rows;
    }

    Row Read(EntityHandle from, Func<EntityHandle, EntityHandle> translate)
    {
        string Text(StringHandle h) => reader.GetString(h);
        Bytes Signature(BlobHandle h) => new(new SignatureRelocation(reader.GetBlobReader(h), translate)
            .Rewrite(from.Kind == HandleKind.TypeSpecification));
        switch (from.Kind)
        {
            case HandleKind.AssemblyReference:
                var assembly = reader.GetAssemblyReference((AssemblyReferenceHandle)from);
                if (!assembly.HashValue.IsNil) throw new UnsupportedEdit("Hashed assembly references cannot be added.");
                return new(from.Kind, default, Text(assembly.Name), Text(assembly.Culture),
                    new(reader.GetBlobBytes(assembly.PublicKeyOrToken)), assembly.Version, assembly.Flags);
            case HandleKind.ModuleReference:
                return new(from.Kind, Name: Text(reader.GetModuleReference((ModuleReferenceHandle)from).Name));
            case HandleKind.TypeReference:
                var t = reader.GetTypeReference((TypeReferenceHandle)from);
                return new(from.Kind, translate(t.ResolutionScope), Text(t.Name), Text(t.Namespace));
            case HandleKind.TypeSpecification:
                return new(from.Kind, Data: Signature(reader.GetTypeSpecification((TypeSpecificationHandle)from).Signature));
            case HandleKind.MemberReference:
                var m = reader.GetMemberReference((MemberReferenceHandle)from);
                return new(from.Kind, translate(m.Parent), Text(m.Name), Data: Signature(m.Signature));
            case HandleKind.MethodSpecification:
                var s = reader.GetMethodSpecification((MethodSpecificationHandle)from);
                return new(from.Kind, translate(s.Method), Data: Signature(s.Signature));
            case HandleKind.StandaloneSignature:
                return new(from.Kind, Data: Signature(reader.GetStandaloneSignature((StandaloneSignatureHandle)from).Signature));
            default:
                throw new InvalidOperationException();
        }
    }

    readonly record struct Bytes(byte[]? Array)
    {
        public bool Equals(Bytes other) => Array.AsSpan().SequenceEqual(other.Array);
        public override int GetHashCode()
        {
            var hash = new HashCode();
            hash.AddBytes(Array);
            return hash.ToHashCode();
        }
    }

    sealed record Row(HandleKind Kind, EntityHandle Parent = default, string Name = "", string Scope = "",
        Bytes Data = default, Version? Version = null, AssemblyFlags Flags = 0)
    {
        internal EntityHandle Emit(MetadataBuilder builder)
        {
            var name = builder.GetOrAddString(Name);
            var scope = builder.GetOrAddString(Scope);
            var blob = Data.Array is { Length: > 0 } bytes ? builder.GetOrAddBlob(bytes) : default;
            return Kind switch
            {
                HandleKind.AssemblyReference => builder.AddAssemblyReference(name, Version!, scope, blob, Flags, default),
                HandleKind.ModuleReference => builder.AddModuleReference(name),
                HandleKind.TypeReference => builder.AddTypeReference(Parent, scope, name),
                HandleKind.TypeSpecification => builder.AddTypeSpecification(blob),
                HandleKind.MemberReference => builder.AddMemberReference(Parent, name, blob),
                HandleKind.MethodSpecification => builder.AddMethodSpecification(Parent, blob),
                HandleKind.StandaloneSignature => builder.AddStandaloneSignature(blob),
                _ => throw new InvalidOperationException()
            };
        }
    }
}
