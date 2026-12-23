using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Reflection.Metadata.Ecma335;
using System.Text.Json;

using var input = File.OpenRead(args[0]);
using var pe = new PEReader(input);
var metadata = pe.GetMetadataReader();
var carriers = new List<object>();
if (metadata.TypeDefinitions.Any(h => metadata.StringComparer.Equals(metadata.GetTypeDefinition(h).Name, "KotlinMetadataAttribute")))
    throw new Exception("Obsolete metadata attribute defined");
var module = metadata.ManifestResources.Select(metadata.GetManifestResource)
    .Single(r => metadata.StringComparer.Equals(r.Name, "DotKt.KotlinMetadata"));
if (!module.Implementation.IsNil || module.Attributes != System.Reflection.ManifestResourceAttributes.Private)
    throw new Exception("Expected a private embedded module");
var directory = pe.PEHeaders.CorHeader!.ResourcesDirectory;
var resource = pe.GetSectionData(directory.RelativeVirtualAddress + (int)module.Offset).GetReader();
var size = resource.ReadInt32();
var encoding = resource.ReadByte() switch { 0 => "plain", 1 => "deflate", _ => throw new Exception("Unknown encoding") };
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
    // Inspect every embedded record declared by the compiler, including newly
    // added carriers. Skip native scalar attributes based on their actual ctor.
    var signature = metadata.GetBlobReader(metadata.GetMethodDefinition((MethodDefinitionHandle)attribute.Constructor).Signature);
    signature.ReadSignatureHeader();
    var arity = signature.ReadCompressedInteger();
    if (signature.ReadSignatureTypeCode() != SignatureTypeCode.Void || arity is not (2 or 3)) continue;
    if (arity == 3 && signature.ReadSignatureTypeCode() != SignatureTypeCode.Int32) continue;
    if (signature.ReadSignatureTypeCode() != SignatureTypeCode.String ||
        signature.ReadSignatureTypeCode() != SignatureTypeCode.SZArray ||
        signature.ReadSignatureTypeCode() != SignatureTypeCode.Byte || signature.RemainingBytes != 0) continue;
    var blob = metadata.GetBlobReader(attribute.Value);
    if (blob.ReadUInt16() != 1) throw new Exception("Invalid attribute prolog");
    int? index = arity == 3 ? blob.ReadInt32() : null;
    var codec = blob.ReadSerializedString();
    var length = blob.ReadInt32();
    var content = blob.ReadBytes(length);
    if (blob.ReadUInt16() != 0 || blob.RemainingBytes != 0) throw new Exception("Invalid carrier attribute envelope");
    var method = attribute.Parent.Kind == HandleKind.MethodDefinition
        ? metadata.GetString(metadata.GetMethodDefinition((MethodDefinitionHandle)attribute.Parent).Name) : null;
    var slotOwner = methods.TryGetValue(attribute.Parent, out var declaring)
        ? metadata.GetString(metadata.GetMethodDefinition(declaring).Name) : null;
    var target = MetadataTokens.GetToken(attribute.Parent);
    var parent = attribute.Parent.Kind == HandleKind.MethodDefinition
        ? metadata.GetMethodDefinition((MethodDefinitionHandle)attribute.Parent).GetDeclaringType() : attribute.Parent;
    var type = parent.Kind == HandleKind.TypeDefinition
        ? metadata.GetString(metadata.GetTypeDefinition((TypeDefinitionHandle)parent).Name) : null;
    carriers.Add(new { name, type, method, slotOwner, target, index, codec, content });
}
Console.WriteLine(JsonSerializer.Serialize(new { carriers, encoding, module = resource.ReadBytes(size - 1) }));
