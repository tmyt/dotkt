using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using NUnit.Framework;
using DotKt.Bir;

internal static class KotlinTypeMetadata
{
    internal static JsonElement Read(ParameterInfo parameter)
    {
        using var image = new PEReader(File.OpenRead(parameter.Member.Module.FullyQualifiedName));
        var type = new MetadataAttributes(image.GetMetadataReader())
            .Slot(MetadataTokens.EntityHandle(parameter.MetadataToken))?.Exact;
        Assert.That(type, Is.Not.Null, "slot lost its exact source type role");
        return Json(type!);
    }

    internal static JsonElement LogicalSuspendResult(MethodInfo method)
    {
        using var image = new PEReader(File.OpenRead(method.Module.FullyQualifiedName));
        var type = new MetadataAttributes(image.GetMetadataReader())
            .KotlinSuspendResult(MetadataTokens.MethodDefinitionHandle(method.MetadataToken & 0xffffff));
        Assert.That(type, Is.Not.Null, "method lost its logical suspend result");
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
