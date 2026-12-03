using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using NUnit.Framework;
using DotKt.Bir;

internal static class KotlinTypeMetadata
{
    internal static JsonElement Read(ParameterInfo parameter)
    {
        var attribute = parameter.GetCustomAttributesData().Single(value =>
            value.AttributeType.FullName == SlotMetadataCodec.AttributeName);
        var target = parameter.Position < 0 ? SlotMetadataTarget.Return : SlotMetadataTarget.Parameter;
        var type = SlotMetadataCodec.Decode((string)attribute.ConstructorArguments[0].Value!,
            Content(attribute), target).Exact;
        Assert.That(type, Is.Not.Null, "slot lost its exact source type role");
        return Json(type!);
    }

    internal static JsonElement Read(IEnumerable<CustomAttributeData> attributes, string carrier)
    {
        var attribute = attributes.Single(value =>
            value.AttributeType.FullName == "DotKt.Runtime.CompilerServices." + carrier);
        var codec = (string)attribute.ConstructorArguments[0].Value!;
        Assert.That(codec, Is.EqualTo(TypeNodeCarrier.Codec));
        return Json(TypeNodeCarrier.Decode(codec, Content(attribute)));
    }

    private static byte[] Content(CustomAttributeData attribute) =>
        ((IEnumerable<CustomAttributeTypedArgument>)attribute.ConstructorArguments[1].Value!)
            .Select(value => (byte)value.Value!).ToArray();

    private static JsonElement Json(TypeNode type)
    {
        using var document = JsonDocument.Parse(TypeNode.ToJson(type));
        return document.RootElement.Clone();
    }

    internal static void Named(JsonElement type, string name)
    {
        Assert.That(type.GetProperty("t").GetString(), Is.EqualTo("fqn"));
        Assert.That(type.GetProperty("name").GetString(), Is.EqualTo(name));
    }

    internal static JsonElement Nullable(JsonElement type)
    {
        Assert.That(type.GetProperty("t").GetString(), Is.EqualTo("nullable"));
        return type.GetProperty("of");
    }
}
