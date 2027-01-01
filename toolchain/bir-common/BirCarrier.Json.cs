#nullable enable
using System.Text.Json;

namespace DotKt.Bir;

// JSON for compiler-local graphs and diagnostics, never a DLL payload format.
public static partial class BirCarrier
{
    internal delegate T JsonBodyReader<T>(ref Utf8JsonReader reader);

    internal static byte[] WriteJsonBody<T>(T body, Action<Utf8JsonWriter, T> write)
    {
        using var output = new MemoryStream();
        using (var writer = new Utf8JsonWriter(output, new JsonWriterOptions { MaxDepth = BirJson.MaxDepth }))
            write(writer, body);
        return output.ToArray();
    }

    internal static T ReadJsonBody<T>(ReadOnlySpan<byte> content, JsonBodyReader<T> read)
    {
        var reader = new Utf8JsonReader(content, new JsonReaderOptions {
            MaxDepth = BirJson.DocOptions.MaxDepth, CommentHandling = BirJson.DocOptions.CommentHandling,
            AllowTrailingCommas = BirJson.DocOptions.AllowTrailingCommas,
        });
        if (!reader.Read()) throw new FormatException();
        var body = read(ref reader);
        if (reader.Read()) throw new FormatException();
        return body;
    }
}
