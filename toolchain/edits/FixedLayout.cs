using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;

namespace DotKt.Build;

// Admission for the first, body-only edit kind. Not a correspondence algorithm:
// an unchanged physical table is never permission to select a method for update.
internal static class FixedLayout
{
    internal static void RequireSame(ModuleSnapshot previous, ModuleSnapshot candidate)
    {
        var a = previous.Reader;
        var b = candidate.Reader;
        var left = previous.PE.GetMetadata().GetContent().AsSpan();
        var right = candidate.PE.GetMetadata().GetContent().AsSpan();
        foreach (var table in Enum.GetValues<TableIndex>())
        {
            int count = a.GetTableRowCount(table);
            if (count != b.GetTableRowCount(table)) throw Changed(table);
            if (count == 0) continue;
            if (table == TableIndex.FieldRva)
                throw new UnsupportedEdit("Updates to modules with mapped field data are unsupported.");
            int size = a.GetTableRowSize(table);
            if (size != b.GetTableRowSize(table)) throw Changed(table);
            var x = left.Slice(a.GetTableMetadataOffset(table), size * count);
            var y = right.Slice(b.GetTableMetadataOffset(table), size * count);
            if (table == TableIndex.MethodDef)
            {
                // RVAs may move when an instruction or body header changes size.
                for (int i = 0; i < count; i++)
                    if (!x.Slice(i * size + 4, size - 4).SequenceEqual(y.Slice(i * size + 4, size - 4)))
                        throw Changed(table);
            }
            else if (!x.SequenceEqual(y)) throw Changed(table);
        }
        foreach (var heap in new[] { HeapIndex.String, HeapIndex.Blob })
        {
            if (!left.Slice(a.GetHeapMetadataOffset(heap), a.GetHeapSize(heap)).SequenceEqual(
                 right.Slice(b.GetHeapMetadataOffset(heap), b.GetHeapSize(heap))))
                throw new UnsupportedEdit($"The {heap} metadata heap changed.");
        }

        // The module's only GUID is its build-specific MVID. User strings are
        // addressed by instruction operands, not by the metadata tables.
        if (a.GetHeapSize(HeapIndex.Guid) != 16 || b.GetHeapSize(HeapIndex.Guid) != 16)
            throw new UnsupportedEdit("Unexpected module GUID layout.");
        var oldHeader = previous.PE.PEHeaders.CorHeader!;
        var newHeader = candidate.PE.PEHeaders.CorHeader!;
        if (oldHeader.EntryPointTokenOrRelativeVirtualAddress != newHeader.EntryPointTokenOrRelativeVirtualAddress ||
            oldHeader.Flags != newHeader.Flags)
            throw new UnsupportedEdit("The module contract changed.");
        var oldData = oldHeader.ResourcesDirectory;
        var newData = newHeader.ResourcesDirectory;
        if (oldData.Size != newData.Size || oldData.Size != 0 &&
            !previous.PE.GetSectionData(oldData.RelativeVirtualAddress).GetContent(0, oldData.Size).AsSpan().SequenceEqual(
                candidate.PE.GetSectionData(newData.RelativeVirtualAddress).GetContent(0, newData.Size).AsSpan()))
            throw new UnsupportedEdit("Managed resources changed.");
    }

    static UnsupportedEdit Changed(TableIndex table) => new($"The {table} declaration layout changed.");
}
