#nullable enable
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;
using DotKt.Bir;
using MessagePack;

static class SlotSignatureReaderTests
{
    internal static void Run()
    {
        // The CLI sequence is one, but source occurrence one means the
        // second logical argument. A sibling's identity is never a fallback.
        foreach (var (kind, error) in new[] {
            ("valid", ""),
            ("missing", "owning MethodDef has no trusted source signature"),
            ("outside", "invalid source parameter index"),
            ("hidden", "signature reference on a hidden parameter"),
            ("wrong-frame", "outside the declaring type frame"),
        })
        {
            using var bytes = new MemoryStream(BuildImage(kind));
            using var image = new PEReader(bytes);
            var reader = image.GetMetadataReader();
            var attributes = new MetadataAttributes(reader);
            var parameter = reader.MethodDefinitions.Select(reader.GetMethodDefinition)
                .Single(method => reader.StringComparer.Equals(method.Name, "Read")).GetParameters().Single();
            try
            {
                var value = attributes.Slot(parameter);
                if (error.Length != 0 || value?.Exact is not TypeNode.Fqn { Name: "kotlin.String" })
                    throw new InvalidOperationException($"Incorrect signature selection for '{kind}'");
            }
            catch (InvalidDataException e) when (error.Length != 0 && e.Message.Contains(error, StringComparison.Ordinal)) { }
        }
    }

    private static byte[] BuildImage(string kind)
    {
        var assembly = new PersistedAssemblyBuilder(new AssemblyName("SlotOwners"), typeof(object).Assembly);
        assembly.SetCustomAttribute(new(typeof(AssemblyMetadataAttribute).GetConstructor([typeof(string), typeof(string)])!,
            [ReferenceMetadataReader.DotKtAssemblyMarkerKey, ReferenceMetadataReader.DotKtAssemblyMarkerValue]));
        var module = assembly.DefineDynamicModule("SlotOwners.dll");
        var slot = Carrier(SlotMetadataCodec.AttributeName);
        var identity = Carrier(DeclarationIdentityCodec.AttributeName);
        var owner = module.DefineType("Owner", TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed);
        const MethodAttributes flags = MethodAttributes.Public | MethodAttributes.Static;
        var read = owner.DefineMethod("Read", flags, typeof(void), [typeof(object), typeof(object)]);
        read.GetILGenerator().Emit(OpCodes.Ret);
        var sibling = owner.DefineMethod("Sibling", flags, typeof(void), [typeof(object), typeof(object)]);
        sibling.GetILGenerator().Emit(OpCodes.Ret);
        var hidden = kind == "hidden";
        if (hidden) read.DefineGenericParameters("T");
        var signature = new DeclarationIdentitySignature(hidden ? [new TypeNode.Fqn("kotlin.Int")] :
            [new TypeNode.Fqn("kotlin.Int"), kind == "wrong-frame" ? new TypeNode.Tv("type", 1) : new TypeNode.Fqn("kotlin.String")],
            new TypeNode.Fqn("kotlin.Unit"));
        var payload = DeclarationIdentityCodec.Encode(new("source", Signature: signature, NullableWitness: hidden ? [0] : null));
        (kind == "missing" ? sibling : read).SetCustomAttribute(new(identity, [TypeNodeCarrier.Codec, payload]));
        var param = read.DefineParameter(hidden ? 2 : 1, ParameterAttributes.None, "argument");
        var shared = BirCarrier.EncodeMetadata(kind == "outside" ? 2 : hidden ? 0 : 1,
            static (ref MessagePackWriter writer, int index) =>
            {
                writer.WriteMapHeader(1);
                writer.Write(2); writer.WriteArrayHeader(2); writer.Write("param"); writer.Write(index);
            });
        param.SetCustomAttribute(new(slot, [TypeNodeCarrier.Codec, shared]));
        owner.CreateType();
        using var output = new MemoryStream();
        assembly.Save(output);
        return output.ToArray();

        ConstructorInfo Carrier(string name)
        {
            var type = module.DefineType(name, TypeAttributes.Public | TypeAttributes.Sealed, typeof(Attribute));
            type.SetCustomAttribute(new(typeof(CompilerGeneratedAttribute).GetConstructor([])!, []));
            var ctor = type.DefineConstructor(MethodAttributes.Public, CallingConventions.Standard, [typeof(string), typeof(byte[])]);
            var code = ctor.GetILGenerator();
            code.Emit(OpCodes.Ldarg_0);
            code.Emit(OpCodes.Call, typeof(Attribute).GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic, [])!);
            code.Emit(OpCodes.Ret);
            type.CreateType();
            return ctor;
        }
    }
}
