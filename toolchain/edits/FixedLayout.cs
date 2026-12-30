using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;

namespace DotKt.Build;

internal sealed record AttributeUpdate(CustomAttributeHandle Handle, TypeDefinitionHandle Owner, byte[] Payload);

// Existing-definition admission. Compare declaration facts, not offsets into
// a candidate's heaps. This never selects a method for update.
internal static class FixedLayout
{
    internal static List<AttributeUpdate> RequireSame(ModuleSnapshot previous, ModuleSnapshot candidate)
    {
        var a = previous.Reader;
        var b = candidate.Reader;
        var oldRefs = previous.References;
        var newRefs = candidate.References;
        var ledger = candidate.Definitions;
        // Generated implementation types have a producer-owned identity.
        // Their freshly allocated spelling is not the name of the live row.
        // Never extend this exception to a user declaration or an unlinked row.
        var generatedTypes = candidate.Origins.Definitions.Where(p =>
                p.Key.Kind is BirDefinitionOriginKind.ClosureType or BirDefinitionOriginKind.MaterializedClosureType ||
                p.Key is { Kind: BirDefinitionOriginKind.DelegateAdapter or BirDefinitionOriginKind.SharedCell, GeneratedRole: "type" })
            .Select(p => p.Value).ToHashSet();
        var liftedMethods = candidate.Origins.Definitions.Where(p => p.Key.Role is "lifted" or "callable-reference" &&
            p.Key.Kind == BirDefinitionOriginKind.Declaration).Select(p => p.Value).ToHashSet();
        var changes = new List<AttributeUpdate>();
        bool Text(StringHandle x, StringHandle y) => a.GetString(x) == b.GetString(y);
        bool Blob(BlobHandle x, BlobHandle y) => a.GetBlobContent(x).AsSpan().SequenceEqual(b.GetBlobContent(y).AsSpan());
        bool Sig(BlobHandle x, BlobHandle y) => oldRefs.Signature(x).AsSpan().SequenceEqual(newRefs.Signature(y));
        bool Target(EntityHandle x, EntityHandle y) => oldRefs.Translate(x) == newRefs.Translate(y);

        foreach (var table in Enum.GetValues<TableIndex>())
        {
            if (ReferenceMap.Tables.Contains(table)) continue;
            if (DefinitionLedger.Tables.Contains(table))
            {
                for (int i = 1; i <= b.GetTableRowCount(table); i++)
                    if (!ledger.IsNew(MetadataTokens.EntityHandle(table, i)) && !Equivalent(table, i)) throw Changed(table);
                continue;
            }
            // The ledger checks each property-map owner and its retained property range.
            if (table is TableIndex.NestedClass or TableIndex.PropertyMap) continue;
            int count = a.GetTableRowCount(table);
            if (table == TableIndex.MethodSemantics)
            {
                // Accessor associations are checked on the owning property or event.
                if (count - ledger.RetiredProperties + ledger.AddedCaches.Count != b.GetTableRowCount(table)) throw Changed(table);
                continue;
            }
            if (count != b.GetTableRowCount(table)) throw Changed(table);
            if (count == 0) continue;
            // These rows belong to definitions whose physical RIDs can move.
            // The equal table counts plus complete matching prevent a layout
            // from moving between an added and a retired definition.
            switch (table)
            {
                case TableIndex.ClassLayout:
                    if (b.TypeDefinitions.Count(RetainsClassLayout) != count) throw Changed(table);
                    continue;
                case TableIndex.FieldLayout:
                    if (b.FieldDefinitions.Count(RetainsFieldLayout) != count) throw Changed(table);
                    continue;
                case TableIndex.EventMap:
                    if (!RetainsEventMap(count)) throw Changed(table);
                    continue;
            }
            for (int i = 1; i <= count; i++)
                if (!Equivalent(table, i)) throw Changed(table);
        }
        CheckModule(previous, candidate);
        return changes;

        bool RetainsClassLayout(TypeDefinitionHandle handle)
        {
            var layout = b.GetTypeDefinition(handle).GetLayout();
            // SRM also returns the default for an explicit zero/zero row.
            // Such a row cannot establish coverage of a known owner.
            if (layout.IsDefault || ledger.IsNew(handle)) return false;
            var earlier = a.GetTypeDefinition((TypeDefinitionHandle)ledger.Previous(handle)).GetLayout();
            return layout.Size == earlier.Size && layout.PackingSize == earlier.PackingSize;
        }

        bool RetainsFieldLayout(FieldDefinitionHandle handle)
        {
            int offset = b.GetFieldDefinition(handle).GetOffset();
            return offset >= 0 && !ledger.IsNew(handle) &&
                offset == a.GetFieldDefinition((FieldDefinitionHandle)ledger.Previous(handle)).GetOffset();
        }

        bool RetainsEventMap(int count)
        {
            int owners = 0, events = 0;
            foreach (var handle in b.TypeDefinitions)
            {
                var current = b.GetTypeDefinition(handle).GetEvents();
                if (current.Count == 0) continue;
                if (ledger.IsNew(handle) ||
                    !a.GetTypeDefinition((TypeDefinitionHandle)ledger.Previous(handle)).GetEvents().SequenceEqual(current))
                    return false;
                owners++;
                events += current.Count;
            }
            return owners == count && events == b.GetTableRowCount(TableIndex.Event);
        }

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
                    var x = a.GetTypeDefinition((TypeDefinitionHandle)ledger.Previous(h)); var y = b.GetTypeDefinition(h);
                    return x.Attributes == y.Attributes && Text(x.Namespace, y.Namespace)
                        && (Text(x.Name, y.Name) || ledger.IsSelected(h) && generatedTypes.Contains(MetadataTokens.GetToken(h)))
                        && Target(x.BaseType, y.BaseType) && Target(x.GetDeclaringType(), y.GetDeclaringType());
                }
                case TableIndex.Field:
                {
                    var h = MetadataTokens.FieldDefinitionHandle(row);
                    var x = a.GetFieldDefinition((FieldDefinitionHandle)ledger.Previous(h)); var y = b.GetFieldDefinition(h);
                    return x.Attributes == y.Attributes && Target(x.GetDeclaringType(), y.GetDeclaringType()) && Text(x.Name, y.Name) && Sig(x.Signature, y.Signature)
                        && Blob(x.GetMarshallingDescriptor(), y.GetMarshallingDescriptor());
                }
                case TableIndex.MethodDef:
                {
                    var h = MetadataTokens.MethodDefinitionHandle(row);
                    var x = a.GetMethodDefinition((MethodDefinitionHandle)ledger.Previous(h)); var y = b.GetMethodDefinition(h);
                    var p = x.GetImport(); var q = y.GetImport();
                    if (!Text(x.Name, y.Name))
                    {
                        if (!ledger.IsSelected(h) || !liftedMethods.Contains(MetadataTokens.GetToken(h))) return false;
                        ledger.RememberName(h, previous.Definitions.MethodName(a, (MethodDefinitionHandle)ledger.Previous(h)));
                    }
                    return x.Attributes == y.Attributes && x.ImplAttributes == y.ImplAttributes &&
                        Sig(x.Signature, y.Signature) && Target(x.GetDeclaringType(), y.GetDeclaringType()) &&
                        p.Attributes == q.Attributes && Text(p.Name, q.Name) && Target(p.Module, q.Module);
                }
                case TableIndex.Param:
                {
                    var h = MetadataTokens.ParameterHandle(row);
                    var x = a.GetParameter((ParameterHandle)ledger.Previous(h)); var y = b.GetParameter(h);
                    return x.Attributes == y.Attributes && x.SequenceNumber == y.SequenceNumber && Text(x.Name, y.Name)
                        && Blob(x.GetMarshallingDescriptor(), y.GetMarshallingDescriptor());
                }
                case TableIndex.Property:
                {
                    var h = MetadataTokens.PropertyDefinitionHandle(row);
                    var x = a.GetPropertyDefinition((PropertyDefinitionHandle)ledger.Previous(h)); var y = b.GetPropertyDefinition(h);
                    var p = x.GetAccessors(); var q = y.GetAccessors();
                    return x.Attributes == y.Attributes && Text(x.Name, y.Name) && Sig(x.Signature, y.Signature) &&
                        Target(x.GetDefaultValue(), y.GetDefaultValue())
                        && Target(p.Getter, q.Getter) && Target(p.Setter, q.Setter)
                        && p.Others.Length == q.Others.Length && p.Others.Zip(q.Others).All(pair => Target(pair.First, pair.Second));
                }
                case TableIndex.Event:
                {
                    var h = MetadataTokens.EventDefinitionHandle(row);
                    var x = a.GetEventDefinition(h); var y = b.GetEventDefinition(h);
                    var p = x.GetAccessors(); var q = y.GetAccessors();
                    return x.Attributes == y.Attributes && Text(x.Name, y.Name) && Target(x.Type, y.Type)
                        && Target(p.Adder, q.Adder) && Target(p.Remover, q.Remover) && Target(p.Raiser, q.Raiser)
                        && p.Others.Length == q.Others.Length && p.Others.Zip(q.Others).All(pair => Target(pair.First, pair.Second));
                }
                case TableIndex.InterfaceImpl:
                {
                    var h = MetadataTokens.InterfaceImplementationHandle(row);
                    var before = (InterfaceImplementationHandle)ledger.Previous(h);
                    return Target(a.GetInterfaceImplementation(before).Interface, b.GetInterfaceImplementation(h).Interface);
                }
                case TableIndex.MethodImpl:
                {
                    var h = MetadataTokens.MethodImplementationHandle(row);
                    var x = a.GetMethodImplementation(h); var y = b.GetMethodImplementation(h);
                    return Target(x.Type, y.Type) && Target(x.MethodBody, y.MethodBody) && Target(x.MethodDeclaration, y.MethodDeclaration);
                }
                case TableIndex.GenericParam:
                {
                    var h = MetadataTokens.GenericParameterHandle(row);
                    var x = a.GetGenericParameter((GenericParameterHandle)ledger.Previous(h)); var y = b.GetGenericParameter(h);
                    return x.Attributes == y.Attributes && Target(x.Parent, y.Parent) && x.Index == y.Index && Text(x.Name, y.Name);
                }
                case TableIndex.GenericParamConstraint:
                {
                    var h = MetadataTokens.GenericParameterConstraintHandle(row);
                    var x = a.GetGenericParameterConstraint((GenericParameterConstraintHandle)ledger.Previous(h));
                    var y = b.GetGenericParameterConstraint(h);
                    return Target(x.Parameter, y.Parameter) && Target(x.Type, y.Type);
                }
                case TableIndex.Constant:
                {
                    var h = MetadataTokens.ConstantHandle(row);
                    var x = a.GetConstant(h); var y = b.GetConstant(h);
                    return Target(x.Parent, y.Parent) && x.TypeCode == y.TypeCode && Blob(x.Value, y.Value);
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
                    if (x.Attributes != y.Attributes || !Text(x.Name, y.Name) ||
                        !Target(x.Implementation, y.Implementation)) return false;
                    if (!x.Implementation.IsNil) return x.Offset == y.Offset;
                    // This reserved compiler input describes the independently
                    // rebuilt DLL (including that image's link tokens). Live
                    // users retain the baseline; no compiler imports a delta.
                    if (a.StringComparer.Equals(x.Name, DotKt.Bir.CompilerResources.KotlinMetadata)) return true;
                    return Resource(previous, x).SequenceEqual(Resource(candidate, y));
                }
                case TableIndex.CustomAttribute:
                {
                    var h = MetadataTokens.CustomAttributeHandle(row);
                    var x = a.GetCustomAttribute((CustomAttributeHandle)ledger.Previous(h)); var y = b.GetCustomAttribute(h);
                    if (!Target(x.Parent, y.Parent) || !Target(x.Constructor, y.Constructor)) return false;
                    if (Blob(x.Value, y.Value)) return true;
                    // A plugin may encode source positions. Publish the new payload
                    // only for an unambiguous attribute on a matched declaration.
                    if (y.Parent.Kind is not (HandleKind.MethodDefinition or HandleKind.TypeDefinition) ||
                        !ledger.IsSelected(y.Parent) ||
                        b.GetCustomAttributes(y.Parent).Count(handle =>
                            Target(x.Constructor, b.GetCustomAttribute(handle).Constructor)) != 1) return false;
                    var owner = y.Parent.Kind == HandleKind.MethodDefinition
                        ? b.GetMethodDefinition((MethodDefinitionHandle)y.Parent).GetDeclaringType()
                        : (TypeDefinitionHandle)y.Parent;
                    changes.Add(new(h, owner, b.GetBlobBytes(y.Value)));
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
        if (previous.References.Token(oldHeader.EntryPointTokenOrRelativeVirtualAddress) !=
            candidate.References.Token(newHeader.EntryPointTokenOrRelativeVirtualAddress) ||
            oldHeader.Flags != newHeader.Flags)
            throw new UnsupportedEdit("The module contract changed.");
    }

    static ReadOnlySpan<byte> Resource(ModuleSnapshot image, ManifestResource resource)
    {
        var data = image.PE.PEHeaders.CorHeader!.ResourcesDirectory;
        var bytes = image.PE.GetSectionData(data.RelativeVirtualAddress).GetContent().AsSpan()[(int)resource.Offset..];
        return bytes.Slice(sizeof(int), System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(bytes));
    }

    static UnsupportedEdit Changed(TableIndex table) => new($"The {table} declaration layout changed.");
}
