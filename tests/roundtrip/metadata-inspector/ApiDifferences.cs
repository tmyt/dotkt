using System.Collections.Immutable;
using System.IO.Compression;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Xml.Linq;
using DotKt.Bir;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Signatures = DotKt.Toolchain.RawSignatureTypeProvider<object>;

// ApiCompat's XML report supplies exact asset pairs and Roslyn declaration
// IDs. Never supply this output as a suppression list to another comparison.
internal static class ApiDifferences
{
    internal static void Check(string report, string previous, string current)
    {
        var differences = XDocument.Load(report).Root;
        if (differences?.Name != "Suppressions" || !differences.HasElements)
            throw new InvalidDataException("Expected nonempty ApiCompat differences");
        var packages = current.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase);
        var images = new Dictionary<(string, string), Dictionary<string, Carrier?>>();
        Dictionary<string, Carrier?> Read(string container, string item)
        {
            if (images.TryGetValue((container, item), out var known)) return known;
            if (!packages && item != container) throw new InvalidDataException("Unexpected compared assembly: " + item);
            using var package = packages ? ZipFile.OpenRead(container) : null;
            using var input = package == null ? File.OpenRead(item)
                : package.GetEntry(item)?.Open() ?? throw new InvalidDataException("Missing compared asset: " + item);
            using var buffer = new MemoryStream();
            input.CopyTo(buffer);
            return images[(container, item)] = Carriers(ImmutableArray.Create(buffer.ToArray()));
        }

        foreach (var row in differences.Elements())
        {
            if (row.Name == "Suppression" && (string?)row.Element("DiagnosticId") == "CP0006"
                && (!packages || (bool?)row.Element("IsBaselineSuppression") == true)
                && (string?)row.Element("Target") is string member
                && (string?)row.Element("Left") is string left && (string?)row.Element("Right") is string right)
            {
                var previousCarriers = Read(previous, left);
                if (Read(current, right).TryGetValue(member, out var carrier) && carrier is not null
                    && !previousCarriers.ContainsKey(member)
                    && previousCarriers.TryGetValue(carrier.Type, out var original) && original == carrier)
                {
                    Console.WriteLine("Class projection gained a callable entry: " + member);
                    continue;
                }
            }
            Console.Error.WriteLine($"Incompatible API: {row.Element("DiagnosticId")?.Value} {row.Element("Target")?.Value}"
                + $" [{row.Element("Left")?.Value} -> {row.Element("Right")?.Value}]");
            Environment.ExitCode = 1;
        }
    }

    sealed record Carrier(string Type, string Owner);

    static Dictionary<string, Carrier?> Carriers(ImmutableArray<byte> bytes)
    {
        using var pe = new PEReader(bytes);
        var md = MetadataAttributes.ReadImage(pe);
        var facts = new MetadataAttributes(md);
        var result = new Dictionary<string, Carrier?>(StringComparer.InvariantCultureIgnoreCase);
        if (!facts.IsDotKtAssembly) return result;
        var owners = new Dictionary<int, string>();
        foreach (var owner in md.TypeDefinitions)
        {
            var definition = md.GetTypeDefinition(owner);
            if ((definition.Attributes & TypeAttributes.Interface) != 0 || facts.FirClassifier(owner) is not { } classifier) continue;
            foreach (var edge in definition.GetInterfaceImplementations())
            {
                var target = md.GetInterfaceImplementation(edge).Interface;
                if (target.Kind != HandleKind.TypeDefinition) continue;
                var view = (TypeDefinitionHandle)target;
                // Follow the selected local InterfaceImpl and its T4 link back
                // to this very class, not an inherited interface's view.
                if (facts.TypeFacts(view)?.StarProjection is not { } source
                    || source.DeclarationAssembly is { } scope && scope != facts.ClassifierAssembly
                    || source.Name != NativeAnnotationValues.QualifiedClassifierName(classifier)) continue;
                owners.Add(MetadataTokens.GetToken(view), Signatures.NominalLeaf(md, owner).Name);
            }
        }

        // SDK report targets compare case-insensitively. Keep the declarations
        // outside the exception, too: a shared ID cannot prove a class-only change.
        var reference = MetadataReference.CreateFromImage(bytes);
        var compilation = CSharpCompilation.Create("Inspect", references: [reference]);
        var assembly = (IAssemblySymbol)compilation.GetAssemblyOrModuleSymbol(reference)!;
        Visit(assembly.GlobalNamespace);
        return result;

        void Record(string id, Carrier? carrier)
        {
            if (!result.TryAdd(id, carrier)) result[id] = null;
        }

        void Visit(INamespaceOrTypeSymbol scope)
        {
            foreach (var nested in scope.GetMembers().OfType<INamespaceOrTypeSymbol>())
            {
                Visit(nested);
                if (nested is not INamedTypeSymbol { TypeKind: TypeKind.Interface } type
                    || type.GetDocumentationCommentId() is not { } id) continue;
                var carrier = owners.TryGetValue(type.MetadataToken, out var owner) ? new Carrier(id, owner) : null;
                Record(id, carrier);
                foreach (var method in type.GetMembers().OfType<IMethodSymbol>())
                    if (method.GetDocumentationCommentId() is { } member)
                        Record(member, method.IsAbstract && !method.IsStatic ? carrier : null);
            }
        }
    }
}
