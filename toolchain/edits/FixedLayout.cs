using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;

namespace DotKt.Build;

internal sealed record AttributeUpdate(CustomAttributeHandle Handle, MethodDefinitionHandle Owner, byte[] Payload);

// Existing-definition admission. Compare declaration facts, not offsets into
// a candidate's heaps. This never selects a method for update.
internal static class FixedLayout
{
    internal static List<AttributeUpdate> RequireSame(ModuleSnapshot previous, ModuleSnapshot candidate, EditCorrespondence match)
    {
        var a = previous.Reader;
        var b = candidate.Reader;
        var oldRefs = previous.References;
        var newRefs = candidate.References;
        var left = previous.PE.GetMetadata().GetContent().AsSpan();
        var right = candidate.PE.GetMetadata().GetContent().AsSpan();
        var changes = new List<AttributeUpdate>();
        bool Text(StringHandle x, StringHandle y) => a.GetString(x) == b.GetString(y);
        bool Blob(BlobHandle x, BlobHandle y) => a.GetBlobContent(x).AsSpan().SequenceEqual(b.GetBlobContent(y).AsSpan());
        bool Sig(BlobHandle x, BlobHandle y) => oldRefs.Signature(x).AsSpan().SequenceEqual(newRefs.Signature(y));
        bool Target(EntityHandle x, EntityHandle y) => oldRefs.Translate(x) == newRefs.Translate(y);

        foreach (var table in Enum.GetValues<TableIndex>())
        {
            if (ReferenceMap.Tables.Contains(table)) continue;
            int count = a.GetTableRowCount(table);
            if (count != b.GetTableRowCount(table)) throw Changed(table);
            if (count == 0) continue;
            if (table is TableIndex.ClassLayout or TableIndex.FieldLayout or TableIndex.EventMap or
                TableIndex.PropertyMap or TableIndex.MethodSemantics or TableIndex.NestedClass)
            {
                // Only scalars and indices into fixed definition tables.
                int size = a.GetTableRowSize(table);
                if (size != b.GetTableRowSize(table) ||
                    !left.Slice(a.GetTableMetadataOffset(table), size * count).SequenceEqual(
                       right.Slice(b.GetTableMetadataOffset(table), size * count))) throw Changed(table);
                continue;
            }
            for (int i = 1; i <= count; i++)
                if (!Equivalent(table, i)) throw Changed(table);
        }
        CheckModule(previous, candidate);
        return changes;

        bool Equivalent(TableIndex table, int row)
        {
            switch (table)
            {
                case TableIndex.Module:
                    return Text(a.GetModuleDefinition().Name, b.GetModuleDefinition().Name);
                case TableIndex.Assembly:
                {
                    var x = a.GetAssemblyDefinition(); var y = b.GetAssemblyDefinition();
                    return x.Flags == y.Flags && x.HashAlgorithm == y.HashAlgorithm && x.Version == y.Version &&
                        Text(x.Name, y.Name) && Text(x.Culture, y.Culture) && Blob(x.PublicKey, y.PublicKey);
                }
                case TableIndex.TypeDef:
                {
                    var h = MetadataTokens.TypeDefinitionHandle(row);
                    var x = a.GetTypeDefinition(h); var y = b.GetTypeDefinition(h);
                    return x.Attributes == y.Attributes && Text(x.Name, y.Name) && Text(x.Namespace, y.Namespace)
                        && Target(x.BaseType, y.BaseType) && x.GetFields().SequenceEqual(y.GetFields())
                        && x.GetMethods().SequenceEqual(y.GetMethods()) && x.GetInterfaceImplementations().SequenceEqual(y.GetInterfaceImplementations());
                }
                case TableIndex.Field:
                {
                    var h = MetadataTokens.FieldDefinitionHandle(row);
                    var x = a.GetFieldDefinition(h); var y = b.GetFieldDefinition(h);
                    return x.Attributes == y.Attributes && Text(x.Name, y.Name) && Sig(x.Signature, y.Signature)
                        && Blob(x.GetMarshallingDescriptor(), y.GetMarshallingDescriptor());
                }
                case TableIndex.MethodDef:
                {
                    var h = MetadataTokens.MethodDefinitionHandle(row);
                    var x = a.GetMethodDefinition(h); var y = b.GetMethodDefinition(h);
                    var p = x.GetImport(); var q = y.GetImport();
                    return x.Attributes == y.Attributes && x.ImplAttributes == y.ImplAttributes &&
                        Text(x.Name, y.Name) && Sig(x.Signature, y.Signature) && x.GetParameters().SequenceEqual(y.GetParameters()) &&
                        p.Attributes == q.Attributes && Text(p.Name, q.Name) && Target(p.Module, q.Module);
                }
                case TableIndex.Param:
                {
                    var h = MetadataTokens.ParameterHandle(row);
                    var x = a.GetParameter(h); var y = b.GetParameter(h);
                    return x.Attributes == y.Attributes && x.SequenceNumber == y.SequenceNumber && Text(x.Name, y.Name)
                        && Blob(x.GetMarshallingDescriptor(), y.GetMarshallingDescriptor());
                }
                case TableIndex.Property:
                {
                    var h = MetadataTokens.PropertyDefinitionHandle(row);
                    var x = a.GetPropertyDefinition(h); var y = b.GetPropertyDefinition(h);
                    return x.Attributes == y.Attributes && Text(x.Name, y.Name) && Sig(x.Signature, y.Signature);
                }
                case TableIndex.Event:
                {
                    var h = MetadataTokens.EventDefinitionHandle(row);
                    var x = a.GetEventDefinition(h); var y = b.GetEventDefinition(h);
                    return x.Attributes == y.Attributes && Text(x.Name, y.Name) && Target(x.Type, y.Type);
                }
                case TableIndex.InterfaceImpl:
                {
                    var h = MetadataTokens.InterfaceImplementationHandle(row);
                    return Target(a.GetInterfaceImplementation(h).Interface, b.GetInterfaceImplementation(h).Interface);
                }
                case TableIndex.MethodImpl:
                {
                    var h = MetadataTokens.MethodImplementationHandle(row);
                    var x = a.GetMethodImplementation(h); var y = b.GetMethodImplementation(h);
                    return x.Type == y.Type && Target(x.MethodBody, y.MethodBody) && Target(x.MethodDeclaration, y.MethodDeclaration);
                }
                case TableIndex.GenericParam:
                {
                    var h = MetadataTokens.GenericParameterHandle(row);
                    var x = a.GetGenericParameter(h); var y = b.GetGenericParameter(h);
                    return x.Attributes == y.Attributes && x.Parent == y.Parent && x.Index == y.Index && Text(x.Name, y.Name);
                }
                case TableIndex.GenericParamConstraint:
                {
                    var h = MetadataTokens.GenericParameterConstraintHandle(row);
                    var x = a.GetGenericParameterConstraint(h); var y = b.GetGenericParameterConstraint(h);
                    return x.Parameter == y.Parameter && Target(x.Type, y.Type);
                }
                case TableIndex.Constant:
                {
                    var h = MetadataTokens.ConstantHandle(row);
                    var x = a.GetConstant(h); var y = b.GetConstant(h);
                    return x.Parent == y.Parent && x.TypeCode == y.TypeCode && Blob(x.Value, y.Value);
                }
                case TableIndex.ImplMap: // Checked by the importing method.
                case TableIndex.FieldMarshal: // Checked by its field or parameter.
                    return true;
                case TableIndex.File:
                {
                    var h = MetadataTokens.AssemblyFileHandle(row);
                    var x = a.GetAssemblyFile(h); var y = b.GetAssemblyFile(h);
                    return x.ContainsMetadata == y.ContainsMetadata && Text(x.Name, y.Name) && Blob(x.HashValue, y.HashValue);
                }
                case TableIndex.ManifestResource:
                {
                    var h = MetadataTokens.ManifestResourceHandle(row);
                    var x = a.GetManifestResource(h); var y = b.GetManifestResource(h);
                    return x.Attributes == y.Attributes && x.Offset == y.Offset && Text(x.Name, y.Name) &&
                        Target(x.Implementation, y.Implementation);
                }
                case TableIndex.CustomAttribute:
                {
                    var h = MetadataTokens.CustomAttributeHandle(row);
                    var x = a.GetCustomAttribute(h); var y = b.GetCustomAttribute(h);
                    if (!Target(x.Parent, y.Parent) || !Target(x.Constructor, y.Constructor)) return false;
                    if (Blob(x.Value, y.Value)) return true;
                    // A plugin may encode source positions. Publish the new payload
                    // only for an unambiguous attribute on a matched method.
                    if (y.Parent.Kind != HandleKind.MethodDefinition ||
                        !match.CandidateToPrevious.TryGetValue(MetadataTokens.GetToken(y.Parent), out int live) ||
                        live != MetadataTokens.GetToken(y.Parent) ||
                        b.GetCustomAttributes(y.Parent).Count(handle =>
                            Target(x.Constructor, b.GetCustomAttribute(handle).Constructor)) != 1) return false;
                    changes.Add(new(h, (MethodDefinitionHandle)y.Parent, b.GetBlobBytes(y.Value)));
                    return true;
                }
                default:
                    throw new UnsupportedEdit($"Live editing does not support metadata table {table}.");
            }
        }
    }

    static void CheckModule(ModuleSnapshot previous, ModuleSnapshot candidate)
    {
        var a = previous.Reader;
        var b = candidate.Reader;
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
