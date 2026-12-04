using System;
using System.IO;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

if (args.Length is < 1 or > 2) throw new ArgumentException("expected output DLL path and optional carrier case");
var variant = args.Length == 2 ? args[1] : "member";
var staticCarrier = variant != "member";
var dangling = variant is "missing-site" or "missing-module";

var md = new MetadataBuilder();
var module = md.AddModule(0, S("UnsupportedCompanionExtensionTarget.dll"), md.GetOrAddGuid(Guid.NewGuid()), default, default);
md.AddAssembly(S("UnsupportedCompanionExtensionTarget"), new Version(1, 0, 0, 0), default, default,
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
    S("DotKt.Runtime.CompilerServices"), S(dangling ? "KotlinBasicEnumAttribute" : "KotlinTypeMetadataAttribute"),
    attributeType, firstField, firstMethod);
var payloadSignature = dangling ? Sig(0x20, 0, 1) : Sig(0x20, 0x02, 0x01, 0x0e, 0x1d, 0x05);
EntityHandle carrierCtor = default;
var methodCount = 0;
if (variant != "missing")
{
    carrierCtor = md.AddMethodDefinition(MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName,
        MethodImplAttributes.Runtime, S(".ctor"), variant == "wrong-signature" ? Sig(0x20, 0x01, 0x01, 0x0e) : payloadSignature,
        0, MetadataTokens.ParameterHandle(1));
    methodCount++;
}
if (!staticCarrier)
{
    var companionAttr = md.AddTypeDefinition(TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit,
        S("DotKt.Runtime.CompilerServices"), S("KotlinMemberMetadataAttribute"), attributeType,
        firstField, MetadataTokens.MethodDefinitionHandle(2));
    carrierCtor = md.AddMethodDefinition(MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName,
        MethodImplAttributes.Runtime, S(".ctor"), payloadSignature, 0,
        MetadataTokens.ParameterHandle(1));
    md.AddCustomAttribute(companionAttr, noArgCtor, Attr(_ => { }));
    methodCount++;
}
else if (variant is not ("static" or "missing-site"))
{
    EntityHandle referenceOwner = variant switch
    {
        "type-def" or "missing" or "wrong-signature" => fileAttr,
        "module-ref" => md.AddTypeReference(module, S("DotKt.Runtime.CompilerServices"), S("KotlinTypeMetadataAttribute")),
        "missing-module" => md.AddTypeReference(MetadataTokens.EntityHandle(TableIndex.Module, 2),
            S("DotKt.Runtime.CompilerServices"), S("KotlinBasicEnumAttribute")),
        "foreign-ref" => md.AddTypeReference(runtime, S("DotKt.Runtime.CompilerServices"), S("KotlinTypeMetadataAttribute")),
        _ => throw new ArgumentException("unknown carrier constructor case"),
    };
    carrierCtor = md.AddMemberReference(referenceOwner, S(".ctor"), payloadSignature);
}
var afterConstructors = MetadataTokens.MethodDefinitionHandle(methodCount + 1);
var iface = md.AddTypeDefinition(TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract,
    S("Fixture"), S("I"), default, firstField, afterConstructors);
var implementation = md.AddTypeDefinition(TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit,
    S("Fixture"), S("Implementation"), objectType, firstField, afterConstructors);
var interfaceImpl = md.AddInterfaceImplementation(implementation, iface);

md.AddCustomAttribute(MetadataTokens.EntityHandle(TableIndex.Assembly, 1), assemblyMetadataCtor,
    Attr(blob => { SerString(blob, "DotKt.Compiler"); SerString(blob, "metadata-v1"); }));
md.AddCustomAttribute(fileAttr, noArgCtor, Attr(_ => { }));
EntityHandle site = variant switch
{
    "missing-site" => MetadataTokens.TypeDefinitionHandle(100),
    "missing-module" => implementation,
    _ => interfaceImpl,
};
md.AddCustomAttribute(site, carrierCtor, Attr(blob => {
    if (dangling) return;
    SerString(blob, "bir-msgpack/1");
    byte[] payload = staticCarrier
        ? [0x81, 7, 0x81, 0xa5, .."owner"u8, 0xb6, .."Fixture.Implementation"u8]
        : [0x83, 0xa8, .."receiver"u8, 0x82, 0xa1, .."t"u8, 0xa3, .."fqn"u8,
           0xa4, .."name"u8, 0xb6, .."Fixture.Implementation"u8, 0xa4, .."name"u8, 0xa3, .."bad"u8,
           0xa4, .."kind"u8, 0xa8, .."function"u8];
    blob.WriteInt32(payload.Length);
    blob.WriteBytes(payload);
}));

var pe = new ManagedPEBuilder(
    new PEHeaderBuilder(imageCharacteristics: Characteristics.ExecutableImage | Characteristics.Dll),
    new MetadataRootBuilder(md, suppressValidation: dangling), new BlobBuilder(), flags: CorFlags.ILOnly);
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
