using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// A producer owns one box per entry. Keep the initializer out of normal
// widening: it is the one place where the CLR must actually allocate a box.
sealed class EnumEntryBoxes
{
    readonly Dictionary<string, (TypeNode.Fqn Owner, Dictionary<string, BirFieldDeclaration> Fields)> local = new();
    readonly List<(BirFileDeclaration File, BirClassDefinition Holder)> pending = new();

    internal EnumEntryBoxes(IEnumerable<BirFileDeclaration> files, IReadOnlySet<string> names,
        ReferenceMetadataIndex refs, bool referenceBuild)
    {
        var reserved = new HashSet<string>(names, StringComparer.Ordinal);
        var next = 0;
        foreach (var file in files)
        foreach (var type in file.Types.OrEmpty().OfType<BirEnumDefinition>())
        {
            if (type.Kind.OrDefault() != "enum") continue;
            var source = new TypeNode.Fqn(type.Name.Value);
            string name;
            // A top-level initializer cannot access a private nested enum.
            // Give the holder the same lexical access as the declaration.
            var prefix = type.NestedIn.HasValue ? type.NestedIn.Value + "." : "";
            do name = prefix + "dotkt$EnumBoxes$" + next++; while (!reserved.Add(name));
            var owner = new TypeNode.Fqn(name);
            var fields = new Dictionary<string, BirFieldDeclaration>(StringComparer.Ordinal);
            foreach (var entry in type.Entries.Value)
            {
                var field = new BirFieldDeclaration {
                    Name = "entry" + entry.Ordinal.Value, Static = true, InitOnly = true, ReadOnly = true,
                    Vis = "public", Type = new TypeNode.Fqn("System.Object"),
                };
                if (!referenceBuild)
                    field.Init = new BirCast { Type = field.Type, E = new BirEnumValue {
                        Type = source, Entry = entry.Name, Ordinal = entry.Ordinal,
                        Underlying = entry.Underlying, PhysicalValue = entry.PhysicalValue } };
                fields.Add(entry.Name.Value, field);
            }
            local.Add(source.Name, (owner, fields));
            type.Attrs = type.Attrs.OrEmpty().Append(RoundtripMetadata.TypeLink(refs,
                CompilerCarrierCatalog.BasicEnum, owner)).ToArray();
            pending.Add((file, new BirClassDefinition {
                Name = name, Kind = "class", Vis = "internal", Final = true, Abstract = true,
                Generated = true, NestedIn = type.NestedIn, Fields = fields.Values.ToArray(),
            }));
        }
    }

    internal void Publish()
    {
        foreach (var group in pending.GroupBy(item => item.File))
            group.Key.Types = group.Key.Types.OrEmpty().Concat(group.Select(item => item.Holder)).ToArray();
    }

    internal bool Owns(TypeNode.Fqn type, ReferenceMetadataIndex refs) =>
        type.DeclarationAssembly == null ? local.ContainsKey(type.Name) : refs.TryKotlinBasicEnum(type, out _);

    internal BirStaticFieldGet Literal(BirEnumValue value, TypeNode.Fqn type)
    {
        var plan = local[type.Name];
        var field = plan.Fields[value.Entry.Value];
        return LocalFieldDefinitions.Select(new BirStaticFieldGet {
            OwnerType = plan.Owner, Name = field.Name, Ret = field.Type,
        }, field);
    }
}
