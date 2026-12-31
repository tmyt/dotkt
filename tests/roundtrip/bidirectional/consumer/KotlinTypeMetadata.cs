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
        var type = new MetadataAttributes(MetadataAttributes.ReadImage(image))
            .Slot(MetadataTokens.EntityHandle(parameter.MetadataToken), parameter.Position < 0
                ? MetadataTokens.MethodDefinitionHandle(parameter.Member.MetadataToken & 0xffffff) : default)?.Exact;
        Assert.That(type, Is.Not.Null, "slot lost its exact source type role");
        return Json(type!);
    }

    internal static JsonElement LogicalSuspendResult(MethodInfo method)
    {
        using var image = new PEReader(File.OpenRead(method.Module.FullyQualifiedName));
        var type = new MetadataAttributes(MetadataAttributes.ReadImage(image))
            .KotlinSuspendResult(MetadataTokens.MethodDefinitionHandle(method.MetadataToken & 0xffffff));
        Assert.That(type, Is.Not.Null, "method lost its logical suspend result");
        return Json(type!);
    }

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
