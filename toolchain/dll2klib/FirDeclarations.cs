using System.Buffers;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using DotKt.Bir;
using DotKt.Klib.Metadata;
using Google.Protobuf.Collections;
using MessagePack;

internal sealed partial class AssemblyScanner
{
    // Parse the upstream graph in place. Protobuf retains unrecognized fields, and no
    // existing row in the declaration's string, type or qualified-name tables moves.
    internal static (Header Header, IReadOnlyList<Fragment> Parts) ReadDeclarations(MetadataAttributes attributes)
    {
        var payload = attributes.CarrierPayloads(MetadataTokens.EntityHandle(0x20000001),
            CompilerCarrierCatalog.KotlinMetadata).Single();
        var reader = new MessagePackReader(BirCarrier.LogicalMessagePack(payload.Codec, payload.Content));
        var count = reader.ReadArrayHeader() - 1;
        var header = Header.Parser.ParseFrom(reader.ReadBytes()!.Value.ToArray());
        var parts = new List<Fragment>(count);
        for (var i = 0; i < count; i++)
        {
            var fragment = PackageFragment.Parser.ParseFrom(reader.ReadBytes()!.Value.ToArray());
            KlibStringTables.RestoreIndexedTable(fragment.Strings);
            parts.Add(new Fragment(fragment.FqName, fragment));
        }
        return (header, parts);
    }

    internal (Header Header, IReadOnlyList<Fragment> Parts)? KotlinModule()
    {
        if (!_md.IsAssembly || !_attrs.IsDotKtAssembly || _attrs.IsStandardLibrary) return null;
        var (header, parts) = ReadDeclarations(_attrs);
        // Within this assembly a FIR ClassId identifies its declaration, including the
        // package/nested-type boundary. Do not search the reference universe or use
        // the CLR spelling of a lifted companion as its Kotlin classifier.
        var owners = new Dictionary<(string Package, string Classes), TypeDefinitionHandle>();
        foreach (var type in _md.TypeDefinitions)
        {
            var facts = _attrs.TypeFacts(type);
            if (facts?.Role != KotlinTypeRole.Authored && facts?.Companion == null) continue;
            var (package, chain) = KotlinDefinitionPath(type);
            owners.Add((package, string.Join('/', chain)), type);
        }
        var methods = new Dictionary<string, MethodDefinitionHandle>(StringComparer.Ordinal);
        var fields = new Dictionary<string, FieldDefinitionHandle>(StringComparer.Ordinal);
        foreach (var field in _md.FieldDefinitions)
            if (_attrs.DeclarationIdentity(field) is { } fieldIdentity)
                fields.Add(fieldIdentity.Id, field);
        foreach (var method in _md.MethodDefinitions)
            if (_attrs.DeclarationIdentity(method) is { PhysicalOnly: false } identity)
                methods.Add(identity.Id, method);
        var events = _md.EventDefinitions.Select(handle => _md.GetEventDefinition(handle).GetAccessors())
            .Select(row => (Id: PublishedEventAdderId(row.Adder), Accessors: row))
            .Where(row => row.Id != null).ToDictionary(row => row.Id!, row => row.Accessors, StringComparer.Ordinal);
        foreach (var (_, fragment) in parts)
        {
            var names = new NameTable(fragment);

            string? Take(RepeatedField<CompilerPluginData> data, string role)
            {
                var link = data.SingleOrDefault(record => names.StringValue(record.PluginId) == role);
                if (link == null) return default;
                data.Remove(link);
                return link.Data.ToStringUtf8();
            }

            MethodDefinitionHandle Bind(RepeatedField<CompilerPluginData> data, RepeatedField<Annotation> annotations,
                bool topLevel, bool property = false)
            {
                var id = Take(data, "dotkt.binding");
                var setter = Take(data, "dotkt.setter") ?? "";
                if (id == null) return default;
                if (!methods.TryGetValue(id, out var method))
                {
                    if (property && events.TryGetValue(DeclarationIdentityCodec.EventAccessorId(id, "add"), out var accessors))
                        annotations.Add(EventDeclarationAnnotation(names, _md, accessors, allowRaise: true));
                    return default;
                }
                annotations.Add(KotlinDeclarationIdentityAnnotation(names, id, setter));
                if (topLevel)
                    annotations.Add(ClrExternalFacadeAnnotation(names, _md.GetMethodDefinition(method).GetDeclaringType()));
                return method;
            }

            void Members(IEnumerable<Function> functions, IEnumerable<Property> properties, bool topLevel)
            {
                foreach (var fn in functions)
                    if (!Bind(fn.CompilerPluginData, fn.FunctionAnnotation, topLevel).IsNil)
                        fn.Flags |= 1;
                foreach (var prop in properties)
                {
                    if (Take(prop.CompilerPluginData, "dotkt.field") is { } key)
                    {
                        var field = fields[key];
                        var owner = _md.GetFieldDefinition(field).GetDeclaringType();
                        if (topLevel) prop.PropertyAnnotation.Add(ClrExternalFacadeAnnotation(names, owner));
                        prop.PropertyAnnotation.Add(ClrFieldAnnotation(names));
                        AttachFieldKey(prop, names, owner, _md, field);
                        prop.Flags |= 1;
                    }
                    else
                    {
                        // A field-like event has no getter MethodDef. Its source property selects the
                        // generated add method, whose Event row owns all physical accessors.
                        var getter = Bind(prop.CompilerPluginData, prop.PropertyAnnotation, topLevel, property: true);
                        AddEventAssociation(prop, getter, names);
                        if (prop.PropertyAnnotation.Count != 0) prop.Flags |= 1;
                    }
                }
            }

            Members(fragment.Package.Function, fragment.Package.Property, true);
            foreach (var klass in fragment.Class)
            {
                var chain = new Stack<string>();
                for (var index = klass.FqName; index >= 0;)
                {
                    var row = fragment.QualifiedNames.QualifiedName[index];
                    if (row.Kind != QualifiedNameTable.Types.QualifiedName.Types.Kind.Class) break;
                    chain.Push(names.StringValue(row.ShortName));
                    index = row.ParentQualifiedName;
                }
                if (owners.TryGetValue((fragment.FqName, string.Join('/', chain)), out var owner))
                {
                    klass.ClassAnnotation.Add(ScopedExternalAnnotation(names, owner));
                    klass.Flags |= 1;
                }
                Members(klass.Function, klass.Property, false);
                foreach (var ctor in klass.Constructor)
                    if (!Bind(ctor.CompilerPluginData, ctor.ConstructorAnnotation, false).IsNil)
                        ctor.Flags |= 1;
            }
        }
        return (header, parts);
    }
}
