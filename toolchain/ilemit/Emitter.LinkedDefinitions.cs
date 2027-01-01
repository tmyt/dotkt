using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using DotKt.Bir;
using DotKt.Cir;

sealed partial class Emitter
{
    // Linked metadata needs the open declaration, never a call operand or a
    // TypeSpec for one constructed receiver. Each image assigns its own rows.
    void WriteLinkedDefinitionReferences(MetadataBuilder metadata, IEnumerable<CirDefinitionReference> references,
        Dictionary<string, int> rows)
    {
        var definitions = new Dictionary<string, MemberRefNode>(StringComparer.Ordinal);
        foreach (var entry in references)
        {
            if (string.IsNullOrEmpty(entry.DefinitionKey) || rows.ContainsKey(entry.DefinitionKey))
                throw new InvalidOperationException($"ilemit: invalid or conflicting linked definition key '{entry.DefinitionKey}'");
            if (!definitions.TryAdd(entry.DefinitionKey, entry.MemberRef) && !definitions[entry.DefinitionKey].Equals(entry.MemberRef))
                throw new InvalidOperationException($"ilemit: conflicting external definitions for linked key '{entry.DefinitionKey}'");
        }

        var handles = new Dictionary<(EntityHandle Parent, StringHandle Name, BlobHandle Signature), MemberReferenceHandle>();
        foreach (var (key, reference) in definitions)
        {
            reference.Validate();
            // The selected open signature is already complete. No reflection
            // member is needed to encode it, nor any other overload's types.
            var owner = OpenOwnerOf(reference);
            var arguments = ((TypeNode.Fqn)reference.DeclaringType).Args ?? [];
            if (arguments.Length != owner.GetGenericArguments().Length ||
                arguments.Where((argument, index) => argument is not TypeNode.Tv { Scope: "type", DefinitelyNotNull: null } variable
                    || variable.I != index).Any())
                throw new InvalidOperationException($"ilemit: linked definition '{key}' must use its open declaring type");
            var parent = TypeToken(owner);
            if (parent.Kind != HandleKind.TypeReference)
                throw new InvalidOperationException($"ilemit: linked definition '{key}' requires an external TypeRef parent");

            BlobBuilder signature;
            if (reference.Kind != MemberRefNode.Kinds.Field)
                signature = EncodeSignature(metadata, reference.GenericArity,
                    reference.CallingConvention is MemberRefNode.VarargStatic or MemberRefNode.VarargInstance
                        ? CallingConventions.VarArgs : CallingConventions.Standard,
                    reference.CallingConvention is MemberRefNode.Static or MemberRefNode.VarargStatic,
                    new(reference.ReturnType, reference.ParameterTypes ?? []), ExternalSignatureTypeDefinition);
            else
            {
                signature = new BlobBuilder();
                signature.WriteByte((byte)SignatureKind.Field);
                EncodeType(metadata, signature, reference.ReturnType, ExternalSignatureTypeDefinition);
            }
            var operand = (parent, metadata.GetOrAddString(reference.Name), metadata.GetOrAddBlob(signature));
            if (!handles.TryGetValue(operand, out var handle))
                handles[operand] = handle = metadata.AddMemberReference(operand.Item1, operand.Item2, operand.Item3);
            rows.Add(key, MetadataTokens.GetToken(handle));
        }
    }
}
