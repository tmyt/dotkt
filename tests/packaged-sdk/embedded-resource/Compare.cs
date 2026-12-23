using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

var oracle = Assembly.GetExecutingAssembly();
var actual = Assembly.LoadFile(Path.GetFullPath(args[0]));
var names = oracle.GetManifestResourceNames().Order(StringComparer.Ordinal).ToArray();
const string module = "DotKt.KotlinMetadata";
if (!names.SequenceEqual(actual.GetManifestResourceNames().Where(n => n != module)))
    throw new Exception("Resource names or order: " + string.Join(", ", actual.GetManifestResourceNames()));
foreach (var name in names)
{
    if (!actual.GetManifestResourceInfo(name).ResourceLocation.HasFlag(ResourceLocation.Embedded))
        throw new Exception("Resource not embedded: " + name);
    if (!Bytes(oracle, name).SequenceEqual(Bytes(actual, name)))
        throw new Exception("Resource bytes: " + name);
}
if (!Flags(oracle.Location).OrderBy(r => r.Name, StringComparer.Ordinal).SequenceEqual(Flags(args[0]).Where(r => r.Name != module)))
    throw new Exception("Resource visibility differs");
if (Flags(args[1]) is not [(module, ManifestResourceAttributes.Private)])
    throw new Exception("Expected only compiler metadata in reference assembly");
Console.WriteLine($"Compared {names.Length} resources");

static byte[] Bytes(Assembly assembly, string name)
{
    using var stream = assembly.GetManifestResourceStream(name);
    using var bytes = new MemoryStream();
    stream.CopyTo(bytes);
    return bytes.ToArray();
}

static (string Name, ManifestResourceAttributes Flags)[] Flags(string path)
{
    using var pe = new PEReader(File.OpenRead(path));
    var reader = pe.GetMetadataReader();
    return reader.ManifestResources.Select(h => reader.GetManifestResource(h))
        .Select(r => (reader.GetString(r.Name), r.Attributes)).ToArray();
}
