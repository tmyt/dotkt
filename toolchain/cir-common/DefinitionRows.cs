using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace DotKt.Cir;

// Build intermediates only. Keys belong to the producer; tokens belong to the emitted module.
internal static class DefinitionRows
{
    internal static void Write(Stream output, string image, IEnumerable<(int Token, string Key)> rows)
    {
        using var pe = new PEReader(File.OpenRead(image), PEStreamOptions.PrefetchMetadata);
        var reader = pe.GetMetadataReader();
        using var writer = new BinaryWriter(output, System.Text.Encoding.UTF8, leaveOpen: true);
        writer.Write(reader.GetGuid(reader.GetModuleDefinition().Mvid).ToByteArray());
        foreach (var (token, key) in rows)
        {
            writer.Write(token);
            writer.Write(key);
        }
    }

    internal static IEnumerable<(int Token, string Key)> Read(string image, Guid mvid)
    {
        using var reader = new BinaryReader(File.OpenRead(image + ".definitions"));
        if (new Guid(reader.ReadBytes(16)) != mvid)
            throw new InvalidDataException("Definition rows do not belong to " + image);
        while (reader.BaseStream.Position < reader.BaseStream.Length)
            yield return (reader.ReadInt32(), reader.ReadString());
    }
}
