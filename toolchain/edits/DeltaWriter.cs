using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;

namespace DotKt.Build;

internal sealed record DeltaState(int Generation, Guid EncId, int Strings, int Blobs, int UserStrings, int Guids)
{
    internal static DeltaState Initial(MetadataReader baseline) => new(0, Guid.Empty,
        baseline.GetHeapSize(HeapIndex.String), baseline.GetHeapSize(HeapIndex.Blob),
        baseline.GetHeapSize(HeapIndex.UserString), baseline.GetHeapSize(HeapIndex.Guid));
}

internal sealed record DeltaBytes(byte[] Metadata, byte[] IL, DeltaState Next);

internal static class DeltaWriter
{
    // Callbacks encode complete bodies in the live token space. The writer
    // owns all metadata rows and commits the entire generation at once.
    internal static DeltaBytes Write(MetadataReader baseline, DefinitionLedger committed, DeltaState previous,
        IReadOnlyDictionary<MethodDefinitionHandle, Func<MetadataBuilder, byte[]>> methods,
        IReadOnlyList<AttributeUpdate> attributes, ModuleSnapshot candidate)
    {
        if (methods.Count == 0 && attributes.Count == 0)
            throw new ArgumentException("The delta has no changes.");
        if (previous.Generation >= ushort.MaxValue)
            throw new ImageFormatLimitationException("The CLR metadata generation limit has been reached.");

        int generation = previous.Generation + 1;
        var id = Guid.NewGuid();
        var module = baseline.GetModuleDefinition();
        var metadata = new MetadataBuilder(previous.UserStrings, previous.Strings, previous.Blobs, previous.Guids);
        metadata.AddModule(generation, metadata.GetOrAddString(baseline.GetString(module.Name)),
            metadata.GetOrAddGuid(baseline.GetGuid(module.Mvid)), metadata.GetOrAddGuid(id),
            metadata.GetOrAddGuid(previous.EncId));

        var il = new BlobBuilder();
        var references = candidate.References;
        var reader = candidate.Reader;
        var definitions = candidate.Definitions;
        var rows = references.Append(metadata).ToList();
        il.WriteInt32(0); // RVA 0 means no method body.
        foreach (var (handle, encodeBody) in methods.Where(p => !definitions.IsNew(p.Key))
                     .OrderBy(p => MetadataTokens.GetRowNumber(references.Translate(p.Key))))
        {
            var method = reader.GetMethodDefinition(handle);
            if (method.RelativeVirtualAddress == 0)
                throw new ArgumentException("The delta must target a method with a baseline body.", nameof(methods));

            byte[] body = encodeBody(metadata);
            if (body.Length == 0)
                throw new ArgumentException("An updated method body cannot be empty.", nameof(methods));
            il.Align(4);
            metadata.AddMethodDefinition(method.Attributes, method.ImplAttributes,
                metadata.GetOrAddString(definitions.MethodName(reader, handle)),
                metadata.GetOrAddBlob(references.Signature(method.Signature)), il.Count,
                parameterList: default); // The existing parameter list is not part of the delta.
            rows.Add(references.Translate(handle));
            il.WriteBytes(body);
        }

        foreach (var edit in attributes.OrderBy(a => MetadataTokens.GetRowNumber(references.Translate(a.Handle))))
        {
            var row = reader.GetCustomAttribute(edit.Handle);
            metadata.AddCustomAttribute(references.Translate(row.Parent), references.Translate(row.Constructor),
                metadata.GetOrAddBlob(edit.Payload));
            rows.Add(references.Translate(edit.Handle));
        }

        var log = rows.OrderBy(h => MetadataTokens.GetToken(h))
            .Select(h => (h, EditAndContinueOperation.Default)).ToList();
        new AddedDefinitions(reader, generation, definitions.Added, references.Selected, references.NewSignature,
            committed.Count, baseline, definitions.RememberName, definitions.AddedCaches, definitions.PropertyMap)
            .Append(metadata, il, h => methods[h](metadata), rows, log);
        foreach (var handle in rows.OrderBy(h => MetadataTokens.GetToken(h))) metadata.AddEncMapEntry(handle);
        foreach (var (handle, operation) in log) metadata.AddEncLogEntry(handle, operation);

        var root = new MetadataRootBuilder(metadata);
        var sizes = root.Sizes;
        // CoreCLR appends #Strings without padding and #Blob/#US with padding.
        // The serialized #GUID heap is already padded through the prior generations.
        var next = new DeltaState(generation, id,
            checked(previous.Strings + sizes.HeapSizes[(int)HeapIndex.String]),
            checked(previous.Blobs + sizes.GetAlignedHeapSize(HeapIndex.Blob)),
            checked(previous.UserStrings + sizes.GetAlignedHeapSize(HeapIndex.UserString)),
            sizes.HeapSizes[(int)HeapIndex.Guid]);
        var blob = new BlobBuilder();
        root.Serialize(blob, methodBodyStreamRva: 0, mappedFieldDataStreamRva: 0);
        return new DeltaBytes(blob.ToArray(), il.ToArray(), next);
    }
}
