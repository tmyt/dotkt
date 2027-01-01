#nullable enable
using System.Reflection;
using System.Reflection.Metadata;
using System.Runtime.CompilerServices;

namespace DotKt.Toolchain;

// Assembly-level admission, before any DotKt carrier or resource is read.
// Neither a matching type spelling nor an ABI value alone supplies provenance.
internal static class AssemblyAbiProfile
{
    internal const string AttributeName = "System.Reflection.AssemblyMetadataAttribute";
    internal const string OriginKey = "DotKt.Compiler";
    internal const string OriginValue = "metadata-v1";
    internal const string ProfileKey = "DotKt.Abi";
    internal const string V1 = "1";

    private sealed record Admission(bool IsDotKt);
    private static readonly ConditionalWeakTable<MetadataReader, Admission> Admissions = new();

    internal static bool IsDotKt(MetadataReader reader) => Admissions.GetValue(reader, Read).IsDotKt;

    private static Admission Read(MetadataReader reader)
    {
        if (!reader.IsAssembly) return new(false);

        var trusted = false;
        var profiles = 0;
        string? profile = null;
        var assembly = reader.GetAssemblyDefinition();
        foreach (var handle in assembly.GetCustomAttributes())
        {
            var attribute = reader.GetCustomAttribute(handle);
            if (attribute.Constructor.Kind != HandleKind.MemberReference) continue;
            var ctor = reader.GetMemberReference((MemberReferenceHandle)attribute.Constructor);
            if (ctor.Parent.Kind != HandleKind.TypeReference) continue;
            var type = reader.GetTypeReference((TypeReferenceHandle)ctor.Parent);
            if (type.ResolutionScope.Kind != HandleKind.AssemblyReference ||
                !reader.StringComparer.Equals(type.Namespace, "System.Reflection") ||
                !reader.StringComparer.Equals(type.Name, "AssemblyMetadataAttribute") ||
                !reader.StringComparer.Equals(ctor.Name, ".ctor") ||
                !IsFrameworkScope(reader.GetAssemblyReference((AssemblyReferenceHandle)type.ResolutionScope).GetAssemblyName()))
                continue;
            // Instance void .ctor(string, string).
            ReadOnlySpan<byte> signature = [0x20, 0x02, 0x01, 0x0e, 0x0e];
            if (!reader.GetBlobContent(ctor.Signature).AsSpan().SequenceEqual(signature)) continue;

            string? key = null;
            string? value = null;
            try
            {
                var blob = reader.GetBlobReader(attribute.Value);
                if (blob.ReadUInt16() != 1) continue;
                key = blob.ReadSerializedString();
                if (key != OriginKey && key != ProfileKey) continue;
                var text = blob.ReadSerializedString();
                if (blob.ReadUInt16() == 0 && blob.RemainingBytes == 0) value = text;
            }
            catch (BadImageFormatException) { }
            if (key == OriginKey && value == OriginValue) trusted = true;
            if (key == ProfileKey)
            {
                profiles++;
                profile = value;
            }
        }
        if (!trusted) return new(false);
        if (profiles == 1 && profile == V1) return new(true);
        throw new InvalidDataException($"{reader.GetString(assembly.Name)}: invalid DotKt ABI profile");
    }

    // The marker can resolve through a framework reference facade or to
    // CoreLib. A same-named assembly with a different identity is not trusted.
    internal static bool IsFrameworkScope(AssemblyName assembly)
    {
        ReadOnlySpan<byte> token = assembly.GetPublicKeyToken();
        return assembly.Name switch
        {
            "System.Runtime" => token is [0xb0, 0x3f, 0x5f, 0x7f, 0x11, 0xd5, 0x0a, 0x3a],
            "System.Private.CoreLib" => token is [0x7c, 0xec, 0x85, 0xd7, 0xbe, 0xa7, 0x79, 0x8e],
            "netstandard" => token is [0xcc, 0x7b, 0x13, 0xff, 0xcd, 0x2d, 0xdd, 0x51],
            "mscorlib" => token is [0xb7, 0x7a, 0x5c, 0x56, 0x19, 0x34, 0xe0, 0x89],
            _ => false,
        };
    }
}
