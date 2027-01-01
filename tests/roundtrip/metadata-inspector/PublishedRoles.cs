using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;
using DotKt.Bir;
using Signatures = DotKt.Toolchain.RawSignatureTypeProvider<object>;

// Within a distribution, the same reference and implementation operation
// must expose the same Kotlin binder and slot roles. This does not compare
// source membership across releases: an old binary entry can become a
// forwarding method not offered for new Kotlin calls.
internal static class PublishedRoles
{
    internal static void Compare(string baseline, string candidate)
    {
        var expected = Read(baseline);
        var actual = Read(candidate);
        var differences = new List<string>();
        foreach (var (key, original) in expected)
        {
            if (!actual.TryGetValue(key, out var replacement))
                differences.Add($"{key}: missing published entry");
            else if (original != replacement)
                differences.Add($"{key}: {original} -> {replacement}");
        }
        if (differences.Count != 0)
            throw new InvalidOperationException($"{baseline} -> {candidate}:\n" + string.Join("\n", differences));
        Console.WriteLine($"{Path.GetFileName(baseline)}: {expected.Count} published role contracts matched");
    }

    static string Frame(NullableRepresentationFrame? frame, int arity) =>
        string.Join(",", Enumerable.Range(0, arity).Select(i => frame == null
            ? $"Ordinary:{i}" : $"{frame.PhysicalSlot(i).Representation}:{frame.PhysicalSlot(i).SourceIndex}"));

    static string Encode(string value) => Convert.ToBase64String(Encoding.UTF8.GetBytes(value));

    static string Signature(MethodSignature<string> signature) =>
        FormattableString.Invariant($"{signature.GenericParameterCount}:{signature.Header.RawValue}:{signature.RequiredParameterCount}:{Encode(signature.ReturnType)}:")
        + string.Join(",", signature.ParameterTypes.Select(Encode));

    static Dictionary<string, string> Read(string path)
    {
        using var image = new PEReader(File.OpenRead(path));
        var md = MetadataAttributes.ReadImage(image);
        var facts = new MetadataAttributes(md);
        if (!facts.IsDotKtAssembly) throw new InvalidOperationException($"{path}: expected a DotKt assembly");

        string Leaf(MetadataReader reader, EntityHandle handle)
        {
            var (scope, name) = Signatures.NominalLeaf(reader, handle);
            return $"{Encode(scope)}:{Encode(name)}";
        }

        var provider = new Signatures(Leaf);
        string Method(MethodDefinitionHandle handle)
        {
            var row = md.GetMethodDefinition(handle);
            var owner = row.GetDeclaringType();
            var methodName = md.GetString(row.Name);
            return $"[{Leaf(md, owner)}:{Encode(methodName)}:{Signature(row.DecodeSignature(provider, null!))}] {Signatures.NominalLeaf(md, owner).Name}.{methodName}";
        }

        // Links select a definition in THIS image, not a matching name in
        // the other one. Use a scoped signature only after following the link.
        string Definition(EntityHandle handle)
        {
            if (handle.Kind == HandleKind.TypeDefinition) return Leaf(md, handle);
            if (handle.Kind == HandleKind.MethodDefinition) return Method((MethodDefinitionHandle)handle);
            // A projected accessor can select storage directly, not a method.
            var field = md.GetFieldDefinition((FieldDefinitionHandle)handle);
            var kind = field.Attributes & FieldAttributes.Static;
            return $"field:{Leaf(md, field.GetDeclaringType())}:{kind}:{Encode(md.GetString(field.Name))}:{Encode(field.DecodeSignature(provider, null!))}";
        }

        var definitions = md.MethodDefinitions.ToDictionary(h => Signatures.DefinitionReference(md, h));
        string Source(DefinitionOperand source)
        {
            if (source.StdlibKey is { } key) return "stdlib:" + key.TokenText();
            if (source.MemberReference is { } reference)
            {
                var row = md.GetMemberReference((MemberReferenceHandle)MetadataTokens.EntityHandle(reference.Token));
                var parent = row.Parent.Kind == HandleKind.TypeSpecification
                    ? md.GetTypeSpecification((TypeSpecificationHandle)row.Parent).DecodeSignature(provider, null!)
                    : Leaf(md, row.Parent);
                return $"external:{Encode(parent)}:{Encode(md.GetString(row.Name))}:{Signature(row.DecodeMethodSignature(provider, null!))}";
            }
            return Method(definitions[source.Identity!]);
        }
        string Association(MethodLink? link)
        {
            if (link == null) return "";
            var sources = link.Sources is { } lineage
                ? lineage.Select(Source).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
                : Enumerable.Range(0, link.Rows.Length / sizeof(int))
                    .Select(i => Definition(MetadataTokens.EntityHandle(link.Row(i))));
            return $"{link.Role}:{string.Join(",", sources.Select(Encode))}";
        }

        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        // Both images were linked from *one* FIR payload. Compare each
        // source position's selected target, never an ordinal in a PE table.
        var site = 0;
        foreach (var part in facts.ReadDeclarations().Parts)
        {
            var fir = new FirCallableTypes(part.Message);
            foreach (var token in fir.TypeLinks().Select(link => link.Operand)
                .Concat(fir.FieldLinks().Select(link => link.Operand))
                .Concat(fir.Links().Select(link => link.Operand)))
                result.Add($"FIR site {site++}", Definition(MetadataTokens.EntityHandle(token)));
        }
        foreach (var owner in md.TypeDefinitions)
        {
            if (!Visible(owner)) continue;
            var definition = md.GetTypeDefinition(owner);
            var (_, name) = Signatures.NominalLeaf(md, owner);
            var ownerKey = Leaf(md, owner);
            var type = facts.TypeFacts(owner);
            result.Add($"[{ownerKey}] {name}", $"type={type?.Role}, captured={type?.InnerCaptured}, binders={Frame(type?.Hierarchy?.NullableFrame, definition.GetGenericParameters().Count)}");
            foreach (var handle in definition.GetMethods())
            {
                var row = md.GetMethodDefinition(handle);
                var access = row.Attributes & MethodAttributes.MemberAccessMask;
                if (access is not (MethodAttributes.Public or MethodAttributes.Family or MethodAttributes.FamORAssem)) continue;
                var identity = facts.DeclarationIdentity(handle);
                var member = facts.Member(handle);
                var method = facts.PhysicalMemberFrame(handle);
                var binders = identity == null ? "no source" : Frame(identity.NullableFrame, method.MethodArity);
                var slots = new DeclarationSlotRole[method.OperandCount];
                foreach (var parameter in row.GetParameters())
                {
                    var sequence = md.GetParameter(parameter).SequenceNumber;
                    if (sequence > 0) slots[sequence - 1] = facts.SlotRole(parameter);
                }
                result.Add(Method(handle), $"binders={binders}; slots={string.Join(",", slots)}; " +
                    $"reified={Indices(identity?.Reified)}; witnesses={Indices(identity?.NullableWitness)}; " +
                    $"reflected={Indices(identity?.ReflectedWitness)}; link={Association(member?.Link)}; " +
                    $"inner map={(member?.InnerFactory is { } factory ? Indices(factory.TypeArguments) : "none")}");
            }
        }
        return result;

        static string Indices(int[]? values) => string.Join(",", values ?? []);
        bool Visible(TypeDefinitionHandle handle)
        {
            var row = md.GetTypeDefinition(handle);
            return (row.Attributes & TypeAttributes.VisibilityMask) switch
            {
                TypeAttributes.Public => true,
                TypeAttributes.NestedPublic or TypeAttributes.NestedFamily or TypeAttributes.NestedFamORAssem =>
                    Visible(row.GetDeclaringType()),
                _ => false,
            };
        }
    }
}
