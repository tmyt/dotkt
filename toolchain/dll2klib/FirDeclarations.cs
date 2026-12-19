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
    internal (Header Header, IReadOnlyList<Fragment> Parts)? KotlinModule()
    {
        if (!_md.IsAssembly || !_attrs.IsDotKtAssembly) return null;
        var payload = _attrs.CarrierPayloads(MetadataTokens.EntityHandle(0x20000001),
            CompilerCarrierCatalog.KotlinMetadata).SingleOrDefault();
        if (payload.Content == null) return null;
        var reader = new MessagePackReader(BirCarrier.LogicalMessagePack(payload.Codec, payload.Content));
        var count = reader.ReadArrayHeader() - 1;
        var header = Header.Parser.ParseFrom(reader.ReadBytes()!.Value.ToArray());
        var parts = new List<Fragment>(count);
        var methods = new Dictionary<string, MethodDefinitionHandle>(StringComparer.Ordinal);
        var fields = new Dictionary<string, FieldDefinitionHandle>(StringComparer.Ordinal);
        foreach (var field in _md.FieldDefinitions)
            if (_attrs.DeclarationIdentity(field) is { } fieldIdentity)
                fields.Add(fieldIdentity.Id, field);
        foreach (var method in _md.MethodDefinitions)
            if (_attrs.DeclarationIdentity(method) is { PhysicalOnly: false } identity)
                methods.Add(identity.Id, method);
        for (var i = 0; i < count; i++)
        {
            var fragment = PackageFragment.Parser.ParseFrom(reader.ReadBytes()!.Value.ToArray());
            var names = new NameTable(fragment);
            parts.Add(new Fragment(fragment.FqName, fragment));

            string? Take(RepeatedField<CompilerPluginData> data, string role)
            {
                var link = data.SingleOrDefault(record => names.StringValue(record.PluginId) == role);
                if (link == null) return default;
                data.Remove(link);
                return link.Data.ToStringUtf8();
            }

            MethodDefinitionHandle Bind(RepeatedField<CompilerPluginData> data, RepeatedField<Annotation> annotations,
                bool topLevel)
            {
                var id = Take(data, "dotkt.binding");
                var setter = Take(data, "dotkt.setter") ?? "";
                if (id == null || !methods.TryGetValue(id, out var method)) return default;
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
                    else if (!Bind(prop.CompilerPluginData, prop.PropertyAnnotation, topLevel).IsNil)
                        prop.Flags |= 1;
                }
            }

            Members(fragment.Package.Function, fragment.Package.Property, true);
            foreach (var klass in fragment.Class)
            {
                Members(klass.Function, klass.Property, false);
                foreach (var ctor in klass.Constructor)
                    if (!Bind(ctor.CompilerPluginData, ctor.ConstructorAnnotation, false).IsNil)
                        ctor.Flags |= 1;
            }
        }
        return (header, parts);
    }
}
