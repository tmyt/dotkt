using System;
using System.IO;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

if (args.Length != 1) throw new ArgumentException("expected output DLL path");

var md = new MetadataBuilder();
md.AddModule(0, S("ForeignAttribute.dll"), md.GetOrAddGuid(Guid.NewGuid()), default, default);
md.AddAssembly(S("ForeignAttribute"), new Version(1, 0, 0, 0), default, default,
    (AssemblyFlags)0, AssemblyHashAlgorithm.None);
var runtime = md.AddAssemblyReference(S("System.Runtime"), new Version(10, 0, 0, 0), default,
    md.GetOrAddBlob(Convert.FromHexString("B03F5F7F11D50A3A")), (AssemblyFlags)0, default);
var objectType = md.AddTypeReference(runtime, S("System"), S("Object"));
var attributeType = md.AddTypeReference(runtime, S("System"), S("Attribute"));
var compilerGeneratedType = md.AddTypeReference(runtime, S("System.Runtime.CompilerServices"), S("CompilerGeneratedAttribute"));
var assemblyMetadataType = md.AddTypeReference(runtime, S("System.Reflection"), S("AssemblyMetadataAttribute"));

var noArgCtor = md.AddMemberReference(compilerGeneratedType, S(".ctor"), Sig(0x20, 0x00, 0x01));
var assemblyMetadataCtor = md.AddMemberReference(assemblyMetadataType, S(".ctor"), Sig(0x20, 0x02, 0x01, 0x0e, 0x0e));

var firstField = MetadataTokens.FieldDefinitionHandle(1);
var firstMethod = MetadataTokens.MethodDefinitionHandle(1);
md.AddTypeDefinition(TypeAttributes.NotPublic, default, S("<Module>"), default, firstField, firstMethod);
var fileAttr = md.AddTypeDefinition(TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit,
    S("DotKt.Runtime.CompilerServices"), S("KotlinDotKtAbiAttribute"),
    attributeType, firstField, firstMethod);
var payloadSignature = Sig(0x20, 0x02, 0x01, 0x0e, 0x1d, 0x05);
md.AddMethodDefinition(MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName,
    MethodImplAttributes.Runtime, S(".ctor"), payloadSignature, 0, MetadataTokens.ParameterHandle(1));
// The foreign attribute has the same name and constructor signature as the local compiler carrier.
var referenceOwner = md.AddTypeReference(runtime, S("DotKt.Runtime.CompilerServices"), S("KotlinDotKtAbiAttribute"));
var carrierCtor = md.AddMemberReference(referenceOwner, S(".ctor"), payloadSignature);
var afterConstructors = MetadataTokens.MethodDefinitionHandle(2);
var iface = md.AddTypeDefinition(TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract,
    S("Fixture"), S("I"), default, firstField, afterConstructors);
var implementation = md.AddTypeDefinition(TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit,
    S("Fixture"), S("Implementation"), objectType, firstField, afterConstructors);
var interfaceImpl = md.AddInterfaceImplementation(implementation, iface);

md.AddCustomAttribute(MetadataTokens.EntityHandle(TableIndex.Assembly, 1), assemblyMetadataCtor,
    Attr(blob => { SerString(blob, "DotKt.Compiler"); SerString(blob, "metadata-v1"); }));
md.AddCustomAttribute(MetadataTokens.EntityHandle(TableIndex.Assembly, 1), assemblyMetadataCtor,
    Attr(blob => { SerString(blob, "DotKt.Abi"); SerString(blob, "1"); }));
md.AddCustomAttribute(fileAttr, noArgCtor, Attr(_ => { }));
md.AddCustomAttribute(interfaceImpl, carrierCtor, Attr(blob => {
    SerString(blob, "dotkt-abi/1");
    byte[] payload = [0x81, 7, 0x81, 0xa5, .."owner"u8, 0xb6, .."Fixture.Implementation"u8];
    blob.WriteInt32(payload.Length);
    blob.WriteBytes(payload);
}));

var pe = new ManagedPEBuilder(
    new PEHeaderBuilder(imageCharacteristics: Characteristics.ExecutableImage | Characteristics.Dll),
    new MetadataRootBuilder(md), new BlobBuilder(), flags: CorFlags.ILOnly);
var output = new BlobBuilder();
pe.Serialize(output);
Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(args[0]))!);
File.WriteAllBytes(args[0], output.ToArray());

StringHandle S(string value) => md.GetOrAddString(value);
BlobHandle Sig(params byte[] bytes) => md.GetOrAddBlob(bytes);
BlobHandle Attr(Action<BlobBuilder> fixedArgs)
{
    var blob = new BlobBuilder();
    blob.WriteUInt16(1);
    fixedArgs(blob);
    blob.WriteUInt16(0);
    return md.GetOrAddBlob(blob);
}
static void SerString(BlobBuilder blob, string value)
{
    var bytes = System.Text.Encoding.UTF8.GetBytes(value);
    if (bytes.Length >= 0x80) throw new ArgumentOutOfRangeException(nameof(value));
    blob.WriteByte((byte)bytes.Length);
    blob.WriteBytes(bytes);
}
