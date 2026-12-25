#nullable enable
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DotKt.Bir;

/// <summary>
/// Carrier codec entry points (spec §0). Typed binary domains supply both JSON and MessagePack
/// callbacks through BirCarrier.MessagePack.cs; domains still migrating use the JSON-only overloads here.
/// The declared codec selects transport explicitly, without content sniffing or fallback.
/// </summary>
public static partial class BirCarrier
{
    public const string JsonV1 = "bir-json/1";

    public delegate T JsonBodyReader<T>(ref Utf8JsonReader reader);

    public static byte[] EncodeBody<T>(string version, T body, Action<Utf8JsonWriter, T> write)
    {
        if (version != JsonV1) throw new NotSupportedException($"unsupported carrier codec `{version}`");
        using var output = new MemoryStream();
        using (var writer = new Utf8JsonWriter(output, new JsonWriterOptions { MaxDepth = BirJson.MaxDepth }))
            write(writer, body);
        return output.ToArray();
    }

    public static T DecodeBody<T>(string version, byte[] content, JsonBodyReader<T> read)
    {
        if (version != JsonV1) throw new NotSupportedException($"unsupported carrier codec `{version}`");
        return ReadJsonBody(content, read);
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

    public static byte[] EncodeBody(string version, JsonNode body)
    {
        return version switch
        {
            JsonV1 => Encoding.UTF8.GetBytes(body.ToJsonString(new JsonSerializerOptions { WriteIndented = false })),
            _ => throw new NotSupportedException($"unsupported carrier codec `{version}`"),
        };
    }

    public static JsonNode DecodeBody(string version, byte[] content)
    {
        return version switch
        {
            JsonV1 => JsonNode.Parse(Encoding.UTF8.GetString(content), documentOptions: BirJson.DocOptions)
                      ?? throw new FormatException("carrier body decoded to a null JSON node"),
            _ => throw new NotSupportedException($"unsupported carrier codec `{version}`"),
        };
    }
}
