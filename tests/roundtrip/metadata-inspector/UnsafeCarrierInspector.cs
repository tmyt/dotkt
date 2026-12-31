using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using DotKt.Bir;

// Default evaluators must not widen source members. Independently, a private
// lateinit query is still reachable through its metadata-selected value slot.
static class UnsafeCarrierInspector
{
    internal static MethodDefinitionHandle SelectStateQuery(string edge) =>
        (MethodDefinitionHandle)MetadataTokens.EntityHandle(Convert.ToInt32(edge.Split(':')[1], 16));

    public static void Verify(string producerPath)
    {
        using var producerStream = File.OpenRead(producerPath);
        using var producerPe = new PEReader(producerStream);
        var producer = MetadataAttributes.ReadImage(producerPe);
        var producerAttributes = new MetadataAttributes(producer);

        TypeDefinitionHandle Source(string name) => producer.TypeDefinitions.Single(handle =>
            Strip(Name(producer, handle)).Replace('+', '.') == name);

        void VerifyPrivateSource(string ownerName, MethodDefinitionHandle originalHandle)
        {
            var original = producer.GetMethodDefinition(originalHandle);
            Require(original.GetDeclaringType() == Source(ownerName)
                && (original.Attributes & MethodAttributes.MemberAccessMask) == MethodAttributes.Private,
                ownerName + ": original member is not private");
            Require(producerAttributes.Member(originalHandle)?.Visibility is null,
                ownerName + ": native private access was duplicated");
        }

        void VerifyStatePath(string ownerName, MethodDefinitionHandle originalHandle,
            Func<MethodDefinitionHandle, bool> selectsSlot)
        {
            var source = Source(ownerName);
            var original = producer.GetMethodDefinition(originalHandle);
            VerifyPrivateSource(ownerName, originalHandle);
            // The projection edge selects the slot, not a carrier name. The
            // private state query must not impose a public implementation duty.
            var slotHandle = producer.GetTypeDefinition(source).GetInterfaceImplementations()
                .Select(handle => producer.GetInterfaceImplementation(handle).Interface)
                .Where(handle => handle.Kind == HandleKind.TypeDefinition)
                .SelectMany(handle => producer.GetTypeDefinition((TypeDefinitionHandle)handle).GetMethods())
                .Single(selectsSlot);
            var slot = producer.GetMethodDefinition(slotHandle);
            var carrier = slot.GetDeclaringType();
            Require((producer.GetTypeDefinition(carrier).Attributes & TypeAttributes.VisibilityMask) == TypeAttributes.NotPublic,
                ownerName + ": private state query was published on an externally visible interface");
            Require((slot.Attributes & MethodAttributes.MemberAccessMask) == MethodAttributes.Public
                && (slot.Attributes & MethodAttributes.Abstract) != 0,
                ownerName + ": value slot is not a public abstract interface member");
            VerifyStateSignature(producer, slot.Signature);
            var slotName = producer.GetString(slot.Name);
            var bridgeRow = producer.GetTypeDefinition(source).GetMethodImplementations()
                .Select(producer.GetMethodImplementation).Single(row =>
                    row.MethodDeclaration == slotHandle || row.MethodDeclaration.Kind == HandleKind.MemberReference
                    && Member(producer, (MemberReferenceHandle)row.MethodDeclaration, Name(producer, carrier), slotName));
            Require(bridgeRow.MethodBody.Kind == HandleKind.MethodDefinition, ownerName + ": no physical bridge body");
            var bridgeHandle = (MethodDefinitionHandle)bridgeRow.MethodBody;
            var bridge = producer.GetMethodDefinition(bridgeHandle);
            Require((bridge.Attributes & MethodAttributes.MemberAccessMask) == MethodAttributes.Private
                && bridge.RelativeVirtualAddress != 0 && bridge.GetGenericParameters().Count == 0,
                ownerName + ": physical bridge visibility/body/frame changed");
            VerifyStateSignature(producer, bridge.Signature);
            var originalName = producer.GetString(original.Name);
            Require(Calls(producerPe, producer, bridge).Any(target =>
            {
                if (target.Kind == HandleKind.MethodDefinition) return target == originalHandle;
                if (target.Kind != HandleKind.MemberReference) return false;
                return Member(producer, (MemberReferenceHandle)target, Name(producer, source), originalName);
            }), ownerName + ": carrier MethodImpl does not forward to the private source member");
            // The owning default no longer sends this query to its caller.
            // The ordinary erased-receiver read still exercises the carrier.
            var uses = producer.GetTypeDefinition(source).GetMethods().SelectMany(handle =>
                    Calls(producerPe, producer, producer.GetMethodDefinition(handle)))
                .Where(handle => handle == slotHandle || handle.Kind == HandleKind.MemberReference &&
                    Member(producer, (MemberReferenceHandle)handle, Name(producer, carrier), slotName)).ToArray();
            Require(uses.Length != 0, ownerName + ": erased receiver never uses its metadata-selected state slot");
            foreach (var use in uses.Where(handle => handle.Kind == HandleKind.MemberReference))
                VerifyStateSignature(producer, producer.GetMemberReference((MemberReferenceHandle)use).Signature);
            Require(producer.GetTypeDefinition(source).GetGenericParameters().Count == 2,
                ownerName + ": original owner frame changed");
        }

        foreach (var owner in new[] { "GenericPrivateDefaultOwner", "ConstrainedPrivateDefaultOwner",
                     "GenericPrivateMethodDefaultOwner", "NestedGenericPrivateDefaultOwner.Entry" })
        {
            var name = "roundtrip.nc." + owner;
            var property = producer.GetTypeDefinition(Source(name)).GetProperties()
                .Select(producer.GetPropertyDefinition).Single(p => producer.GetString(p.Name) == "secret");
            var getter = property.GetAccessors().Getter;
            Require(!getter.IsNil, name + ": private source property lost its MethodSemantics getter");
            VerifyPrivateSource(name, getter);
        }
        foreach (var (owner, member) in new[] {
                     ("GenericPrivateMethodDefaultOwner", "identity"),
                     ("GenericPrivateCallableDefaultOwner", "secretValue") })
        {
            var name = "roundtrip.nc." + owner;
            var original = producer.GetTypeDefinition(Source(name)).GetMethods()
                .Single(handle => producer.GetString(producer.GetMethodDefinition(handle).Name) == member);
            VerifyPrivateSource(name, original);
        }
        foreach (var name in new[] { "ConstrainedPrivateDefaultOwner", "GenericPrivateCallableDefaultOwner" })
            Require(producer.GetTypeDefinition(Source("roundtrip.nc." + name)).GetGenericParameters()
                .Any(handle => producer.GetGenericParameter(handle).GetConstraints().Any(constraint =>
                    Name(producer, producer.GetGenericParameterConstraint(constraint).Type) == "roundtrip.nc.PrivateDefaultBound")),
                name + ": original exact owner constraint lost");

        const string lateinit = "roundtrip.lateinitstorage.LateinitBox";
        var valueGetter = producer.GetTypeDefinition(Source(lateinit)).GetProperties()
            .Select(producer.GetPropertyDefinition).Single(p => producer.GetString(p.Name) == "value").GetAccessors().Getter;
        var edge = producerAttributes.Member(valueGetter)?.LateinitState;
        Require(edge != null, "lateinit getter lost its exact state edge");
        var query = SelectStateQuery(edge!);
        var definition = producer.GetMethodDefinition(query);
        Require((definition.Attributes & MethodAttributes.Static) == 0, "lateinit state query is not an instance method");
        VerifyStatePath(lateinit, query, handle =>
            producerAttributes.Member(handle)?.Origin?.SourceDeclaration == producerAttributes.MethodReference(query));
    }

    static void VerifyStateSignature(MetadataReader md, BlobHandle handle)
    {
        var blob = md.GetBlobReader(handle);
        var header = blob.ReadSignatureHeader();
        Require(header.IsInstance && !header.IsGeneric,
            "carrier member has the wrong instance/generic frame");
        Require(blob.ReadCompressedInteger() == 0, "carrier parameter count changed");
        Require(blob.ReadSignatureTypeCode() == SignatureTypeCode.Boolean, "carrier result is not Boolean");
        Require(blob.RemainingBytes == 0, "carrier signature has unaccounted physical slots");
    }

    static bool Member(MetadataReader md, MemberReferenceHandle handle, string owner, string name)
    {
        var member = md.GetMemberReference(handle);
        return member.GetKind() == MemberReferenceKind.Method && md.GetString(member.Name) == name && Name(md, member.Parent) == owner;
    }

    static string Name(MetadataReader md, EntityHandle handle)
    {
        if (handle.Kind == HandleKind.TypeSpecification)
        {
            var blob = md.GetBlobReader(md.GetTypeSpecification((TypeSpecificationHandle)handle).Signature);
            Require(blob.ReadSignatureTypeCode() == SignatureTypeCode.GenericTypeInstance
                && blob.ReadSignatureTypeCode() == SignatureTypeCode.TypeHandle, "unexpected constructed owner");
            return Name(md, blob.ReadTypeHandle());
        }
        if (handle.Kind == HandleKind.TypeDefinition)
        {
            var type = md.GetTypeDefinition((TypeDefinitionHandle)handle);
            return type.GetDeclaringType().IsNil ? Join(md.GetString(type.Namespace), md.GetString(type.Name))
                : Name(md, type.GetDeclaringType()) + "+" + md.GetString(type.Name);
        }
        if (handle.Kind == HandleKind.TypeReference)
        {
            var type = md.GetTypeReference((TypeReferenceHandle)handle);
            return type.ResolutionScope.Kind != HandleKind.TypeReference ? Join(md.GetString(type.Namespace), md.GetString(type.Name))
                : Name(md, type.ResolutionScope) + "+" + md.GetString(type.Name);
        }
        return "";
    }

    static IEnumerable<EntityHandle> Calls(PEReader pe, MetadataReader md, MethodDefinition method)
    {
        if (method.RelativeVirtualAddress == 0) yield break;
        var il = pe.GetMethodBody(method.RelativeVirtualAddress).GetILBytes()!;
        var codes = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.FieldType == typeof(OpCode)).Select(field => (OpCode)field.GetValue(null)!)
            .ToDictionary(op => unchecked((ushort)op.Value));
        for (var index = 0; index < il.Length;)
        {
            var first = il[index++];
            var op = codes[first == 0xfe ? (ushort)(0xfe00 | il[index++]) : first];
            var size = op.OperandType switch {
                OperandType.InlineNone => 0, OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                OperandType.InlineVar => 2, OperandType.InlineI8 or OperandType.InlineR => 8,
                OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(il, index), _ => 4 };
            if (op == OpCodes.Call || op == OpCodes.Callvirt)
            {
                var target = MetadataTokens.EntityHandle(BitConverter.ToInt32(il, index));
                if (target.Kind == HandleKind.MethodSpecification) target = md.GetMethodSpecification((MethodSpecificationHandle)target).Method;
                yield return target;
            }
            index += size;
        }
    }

    static string Join(string ns, string name) => string.IsNullOrEmpty(ns) ? name : ns + "." + name;
    static string Strip(string name) => string.Join('+', name.Split('+').Select(part => part.Split('`')[0]));
    static void Require(bool ok, string message) { if (!ok) throw new InvalidDataException(message); }
}
