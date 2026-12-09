using System.Buffers.Binary;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

// PAB allocates the selected MethodDef and MemberRef rows and still writes the PE.
// Only the associated signature blob index is updated, and only on that row.
sealed class OrderedSignatureBlobs
{
    readonly List<(BlobHandle Signature, Func<PEReader, MetadataReader, int> Token)> _uses = [];

    internal void Add(BlobHandle signature, Func<PEReader, MetadataReader, int> token) => _uses.Add((signature, token));

    internal Action<byte[]> Prepare() => _uses.Count == 0 ? null : Patch;

    void Patch(byte[] image)
    {
        using var pe = new PEReader(new MemoryStream(image, writable: false));
        var reader = pe.GetMetadataReader();
        // A StandAloneSig row is exactly one Blob index. The size of the
        // stream, unlike the index width, includes up to three padding bytes.
        var blobWidth = reader.GetTableRowSize(TableIndex.StandAloneSig);
        var paramWidth = reader.GetTableRowCount(TableIndex.Param) > ushort.MaxValue ? 4 : 2;
        var patched = new Dictionary<EntityHandle, BlobHandle>();
        foreach (var (ordered, getToken) in _uses)
        {
            var token = MetadataTokens.EntityHandle(getToken(pe, reader));
            var member = token.Kind == HandleKind.MethodSpecification
                ? reader.GetMethodSpecification((MethodSpecificationHandle)token).Method : token;
            if (patched.TryGetValue(member, out var priorOrder))
            {
                if (priorOrder != ordered) throw new InvalidOperationException("ilemit: different ordered signatures share a CLR token");
                continue;
            }
            patched.Add(member, ordered);
            var (table, prior) = member.Kind switch {
                HandleKind.MethodDefinition => (TableIndex.MethodDef, reader.GetMethodDefinition((MethodDefinitionHandle)member).Signature),
                HandleKind.MemberReference => (TableIndex.MemberRef, reader.GetMemberReference((MemberReferenceHandle)member).Signature),
                _ => throw new InvalidOperationException("ilemit: ordered modifiers require a MethodDef or MemberRef token"),
            };
            if (prior == ordered) continue;
            var trailing = table == TableIndex.MethodDef ? paramWidth : 0;
            var row = MetadataTokens.GetRowNumber(member);
            var offset = checked(pe.PEHeaders.MetadataStartOffset + reader.GetTableMetadataOffset(table)
                + reader.GetTableRowSize(table) * row - trailing - blobWidth);
            var field = image.AsSpan(offset, blobWidth);
            var previous = blobWidth == 2 ? BinaryPrimitives.ReadUInt16LittleEndian(field) : BinaryPrimitives.ReadInt32LittleEndian(field);
            if (previous != MetadataTokens.GetHeapOffset(prior))
                throw new InvalidOperationException("ilemit: ordered modifier signature moved after allocation");
            var replacement = MetadataTokens.GetHeapOffset(ordered);
            if (blobWidth == 2) BinaryPrimitives.WriteUInt16LittleEndian(field, checked((ushort)replacement));
            else BinaryPrimitives.WriteInt32LittleEndian(field, replacement);
        }
    }
}
