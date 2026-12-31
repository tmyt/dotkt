using System.Reflection.Metadata;

internal sealed partial class AssemblyScanner
{
    private bool AllowsRepeatedAttributeApplications(TypeDefinitionHandle owner)
    {
        var reader = _md;
        var path = _definitionPath;
        var seen = new HashSet<(MetadataReader, TypeDefinitionHandle)>();
        while (seen.Add((reader, owner)))
        {
            var metadata = reader == _md ? _attrs : SignatureDecoderSeeds.Attributes(reader);
            foreach (var usage in metadata.Applications(owner, "System.AttributeUsageAttribute"))
            {
                if (!IsSystemType(reader, usage.Type, "System", "AttributeUsageAttribute")) continue;
                var blob = reader.GetBlobReader(usage.Value);
                if (blob.ReadUInt16() != 1) throw new BadImageFormatException("Invalid AttributeUsageAttribute prolog");
                _ = blob.ReadInt32(); // AttributeTargets
                var namedCount = blob.ReadUInt16();
                var allowMultiple = false;
                for (var i = 0; i < namedCount; i++)
                {
                    if (blob.ReadByte() != (byte)CustomAttributeNamedArgumentKind.Property ||
                        blob.ReadSerializationTypeCode() != SerializationTypeCode.Boolean)
                        throw new BadImageFormatException("Invalid AttributeUsageAttribute named operand");
                    var name = blob.ReadSerializedString();
                    var value = blob.ReadBoolean();
                    if (name == "AllowMultiple") allowMultiple = value;
                }
                if (blob.RemainingBytes != 0) throw new BadImageFormatException("Invalid AttributeUsageAttribute arguments");
                return allowMultiple;
            }

            // The nearest usage governs an attribute class. The usage's
            // Inherited flag concerns the target of an application, not this walk.
            var parent = reader.GetTypeDefinition(owner).BaseType;
            if (parent.IsNil || IsSystemType(reader, parent, "System", "Attribute") ||
                !_publicTypeCatalog.TryResolveDefinition(reader, parent, out var resolved, path, exactAssemblyIdentity: true))
                break;
            (reader, owner, path) = (resolved.Reader, resolved.Handle, resolved.DefinitionPath);
        }
        return false;
    }
}
