using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Reflection.Metadata.Ecma335;
using System.Text.Json;

using var input = File.OpenRead(args[0]);
using var pe = new PEReader(input);
var metadata = pe.GetMetadataReader();
var carriers = new List<object>();
var module = metadata.ManifestResources.Select(metadata.GetManifestResource)
    .Single(r => metadata.StringComparer.Equals(r.Name, "DotKt.KotlinMetadata"));
if (!module.Implementation.IsNil || module.Attributes != System.Reflection.ManifestResourceAttributes.Private)
    throw new Exception("Expected a private embedded module");
var directory = pe.PEHeaders.CorHeader!.ResourcesDirectory;
var resource = pe.GetSectionData(directory.RelativeVirtualAddress + (int)module.Offset).GetReader();
var size = resource.ReadInt32();
var encoding = ReadEncoding(ref resource);
var methods = metadata.MethodDefinitions.SelectMany(m => metadata.GetMethodDefinition(m).GetParameters()
    .Select(p => (Parameter: (EntityHandle)p, Method: m))).ToDictionary(pair => pair.Parameter, pair => pair.Method);
foreach (var handle in metadata.CustomAttributes)
{
    var attribute = metadata.GetCustomAttribute(handle);
    // The tested producer defines its own compiler metadata carrier classes.
    if (attribute.Constructor.Kind != HandleKind.MethodDefinition) continue;
    var owner = metadata.GetTypeDefinition(metadata.GetMethodDefinition((MethodDefinitionHandle)attribute.Constructor).GetDeclaringType());
    if (metadata.GetString(owner.Namespace) != "DotKt.Runtime.CompilerServices") continue;
    var name = metadata.GetString(owner.Name);
    if (name is not ("KotlinDotKtAbiAttribute" or "KotlinBodyAttribute")) continue;
    var body = name == "KotlinBodyAttribute";
    var signature = metadata.GetBlobReader(metadata.GetMethodDefinition((MethodDefinitionHandle)attribute.Constructor).Signature);
    if (!signature.ReadSignatureHeader().IsInstance ||
        signature.ReadCompressedInteger() != (body ? 2 : 1) ||
        signature.ReadSignatureTypeCode() != SignatureTypeCode.Void ||
        body && signature.ReadSignatureTypeCode() != SignatureTypeCode.Int32 ||
        signature.ReadSignatureTypeCode() != SignatureTypeCode.SZArray ||
        signature.ReadSignatureTypeCode() != SignatureTypeCode.Byte || signature.RemainingBytes != 0)
        throw new Exception($"Invalid {name} constructor signature");
    var blob = metadata.GetBlobReader(attribute.Value);
    if (blob.ReadUInt16() != 1) throw new Exception("Invalid attribute prolog");
    int? index = body ? blob.ReadInt32() : null;
    var length = blob.ReadInt32();
    if (length < 2 || length > blob.RemainingBytes - 2) throw new Exception("Invalid framed carrier size");
    var carrierEncoding = ReadEncoding(ref blob);
    var content = blob.ReadBytes(length - 1);
    if (blob.ReadUInt16() != 0 || blob.RemainingBytes != 0) throw new Exception("Invalid carrier attribute envelope");
    var method = attribute.Parent.Kind == HandleKind.MethodDefinition
        ? metadata.GetString(metadata.GetMethodDefinition((MethodDefinitionHandle)attribute.Parent).Name) : null;
    var slotOwner = methods.TryGetValue(attribute.Parent, out var declaring)
        ? metadata.GetString(metadata.GetMethodDefinition(declaring).Name) : null;
    var target = MetadataTokens.GetToken(attribute.Parent);
    carriers.Add(new { name, method, slotOwner, target, index, encoding = carrierEncoding, content });
}
Console.WriteLine(JsonSerializer.Serialize(new { carriers, encoding, module = resource.ReadBytes(size - 1) }));

static string ReadEncoding(ref BlobReader reader) => reader.ReadByte() switch
{
    0 => "plain", 1 => "deflate", _ => throw new Exception("Unknown encoding")
};
