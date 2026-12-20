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
        // Fixed-width ASCII MVID followed by little-endian (token, byte count, UTF-8 key).
        // The stdlib KLIB producer reads the same transient stream as the PE linker.
        writer.Write(System.Text.Encoding.ASCII.GetBytes(reader.GetGuid(reader.GetModuleDefinition().Mvid).ToString("N")));
        foreach (var (token, key) in rows)
        {
            writer.Write(token);
            var bytes = System.Text.Encoding.UTF8.GetBytes(key);
            writer.Write(bytes.Length);
            writer.Write(bytes);
        }
    }

    internal static IEnumerable<(int Token, string Key)> Read(string image, Guid mvid)
    {
        using var reader = new BinaryReader(File.OpenRead(image + ".definitions"));
        if (System.Text.Encoding.ASCII.GetString(reader.ReadBytes(32)) != mvid.ToString("N"))
            throw new InvalidDataException("Definition rows do not belong to " + image);
        while (reader.BaseStream.Position < reader.BaseStream.Length)
            yield return (reader.ReadInt32(), System.Text.Encoding.UTF8.GetString(reader.ReadBytes(reader.ReadInt32())));
    }
}
