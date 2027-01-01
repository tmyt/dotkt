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
    // The plan's vectors are ordered mappings. TypeNode equality preserves the
    // bound's scope and open binder without pinning its incidental FIR spelling.
    sealed record Contract(string Roles, string Invocation = "", MemberPlanFacet[]? Facets = null)
    {
        public bool Matches(Contract other) => Roles == other.Roles && Invocation == other.Invocation
            && (Facets ?? []).SequenceEqual(other.Facets ?? []);

        public override string ToString() => Roles + (Invocation == "" ? "" :
            $"; invocation={Invocation}, facets=[{string.Join(", ", (Facets ?? []).Select(f =>
                $"{f.PrimaryIndex}:{TypeNode.ToJson(f.Bound)}:{f.NativeArgument}"))}]");
    }

    internal static void Compare(string baseline, string candidate, bool invocationOnly = false)
    {
        var expected = Read(baseline, invocationOnly);
        var actual = Read(candidate, invocationOnly);
        if (invocationOnly && expected.Count == 0)
            throw new InvalidOperationException($"{baseline}: no published invocation plans to compare");
        var differences = new List<string>();
        foreach (var (key, original) in expected)
        {
            if (!actual.TryGetValue(key, out var replacement))
                differences.Add($"{key}: missing published entry");
            else if (!original.Matches(replacement))
                differences.Add($"{key}: {original} -> {replacement}");
        }
        if (differences.Count != 0)
            throw new InvalidOperationException($"{baseline} -> {candidate}:\n" + string.Join("\n", differences));
        Console.WriteLine($"{Path.GetFileName(baseline)}: {expected.Count} published {(invocationOnly ? "invocation" : "role")} contracts matched");
    }

    static string Frame(NullableRepresentationFrame? frame, int arity) =>
        string.Join(",", Enumerable.Range(0, arity).Select(i => frame == null
            ? $"Ordinary:{i}" : $"{frame.PhysicalSlot(i).Representation}:{frame.PhysicalSlot(i).SourceIndex}"));

    static string Encode(string value) => Convert.ToBase64String(Encoding.UTF8.GetBytes(value));

    static string Signature(MethodSignature<string> signature) =>
        FormattableString.Invariant($"{signature.GenericParameterCount}:{signature.Header.RawValue}:{signature.RequiredParameterCount}:{Encode(signature.ReturnType)}:")
        + string.Join(",", signature.ParameterTypes.Select(Encode));

    static Dictionary<string, Contract> Read(string path, bool invocationOnly)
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

        // Match only the constraint edges the plan interprets as reference
        // storage inputs, not unrelated constraint ordering or private rows.
        string ReferenceStorage(MethodDefinitionHandle handle, MemberInvocationPlan.Method plan, int arity)
        {
            if (plan.ReferenceArguments.Length == 0) return "";
            var primary = plan.PrimaryArity(arity);
            var formals = md.GetMethodDefinition(handle).GetGenericParameters().Select(md.GetGenericParameter)
                .Where(p => p.Index < primary).ToArray();
            // Storage uppers are the final block of the invocation frame.
            var firstStorageUpper = arity - plan.ReferenceArguments.Length;
            return string.Join(",", plan.ReferenceArguments.Select((_, i) => formals.Single(formal =>
                formal.GetConstraints().Any(constraint => NativeSignatureReader.Type(md, md.GetGenericParameterConstraint(constraint).Type)
                    == new TypeNode.Tv("method", firstStorageUpper + i))).Index));
        }

        Contract Invocation(string roles, MethodDefinitionHandle handle, int arity, MemberInvocationPlan? plan) => plan switch {
            null => new(roles),
            MemberInvocationPlan.Factory factory => new(roles,
                $"factory primary={factory.Primary}, captured={factory.Captured}", factory.Facets),
            MemberInvocationPlan.Method method => new(roles,
                $"method addresses=[{Indices(method.Addresses)}], native=[{Indices(method.NativeArguments)}], " +
                $"related=[{Indices(method.RelatedArguments)}], reference=[{Indices(method.ReferenceArguments)}], " +
                $"locationUses=[{string.Join(",", method.LocationUses.Select(use => $"{use.Operand}:{use.Construction}=[{Indices(use.Parameters)}]"))}], " +
                $"storage=[{ReferenceStorage(handle, method, arity)}], " +
                $"representation={Representation(method.RepresentationDeclaration)}", method.Facets),
            _ => throw new InvalidOperationException("Unknown projected invocation plan"),
        };

        string Representation(string? id) => id == null ? "none"
            : definitions.TryGetValue(id, out var target) ? Method(target) : id;

        var result = new Dictionary<string, Contract>(StringComparer.Ordinal);
        // Both images were linked from *one* FIR payload. Compare each
        // source position's selected target, never an ordinal in a PE table.
        if (!invocationOnly)
        {
            var site = 0;
            foreach (var part in facts.ReadDeclarations().Parts)
            {
                var fir = new FirCallableTypes(part.Message);
                foreach (var token in fir.TypeLinks().Select(link => link.Operand)
                    .Concat(fir.FieldLinks().Select(link => link.Operand))
                    .Concat(fir.Links().Select(link => link.Operand)))
                    result.Add($"FIR site {site++}", new(Definition(MetadataTokens.EntityHandle(token))));
            }
        }
        foreach (var owner in md.TypeDefinitions)
        {
            if (!Visible(owner)) continue;
            var definition = md.GetTypeDefinition(owner);
            var (_, name) = Signatures.NominalLeaf(md, owner);
            var ownerKey = Leaf(md, owner);
            if (!invocationOnly)
            {
                var type = facts.TypeFacts(owner);
                result.Add($"[{ownerKey}] {name}", new($"type={type?.Role}, captured={type?.InnerCaptured}, binders={Frame(type?.Hierarchy?.NullableFrame, definition.GetGenericParameters().Count)}"));
            }
            foreach (var handle in definition.GetMethods())
            {
                var row = md.GetMethodDefinition(handle);
                var access = row.Attributes & MethodAttributes.MemberAccessMask;
                if (access is not (MethodAttributes.Public or MethodAttributes.Family or MethodAttributes.FamORAssem)) continue;
                var member = facts.Member(handle);
                if (invocationOnly && member?.InvocationPlan == null) continue;
                var identity = facts.DeclarationIdentity(handle);
                var method = facts.PhysicalMemberFrame(handle);
                var binders = identity == null ? "no source" : Frame(identity.NullableFrame, method.MethodArity);
                var slots = new DeclarationSlotRole[method.OperandCount];
                foreach (var parameter in row.GetParameters())
                {
                    var sequence = md.GetParameter(parameter).SequenceNumber;
                    if (sequence > 0) slots[sequence - 1] = facts.SlotRole(parameter);
                }
                var roles = $"binders={binders}; slots={string.Join(",", slots)}; " +
                    $"reified={Indices(identity?.Reified)}; witnesses={Indices(identity?.NullableWitness)}; " +
                    $"reflected={Indices(identity?.ReflectedWitness)}; link={Association(member?.Link)}; " +
                    $"inner map={(member?.InnerFactory is { } factory ? Indices(factory.TypeArguments) : "none")}";
                result.Add(Method(handle), Invocation(roles, handle, method.MethodArity, member?.InvocationPlan));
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
