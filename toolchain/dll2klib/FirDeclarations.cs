using System.Buffers;
using System.Reflection;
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
        var native = new Dictionary<(string Package, string Name, int Arity), TypeDefinitionHandle>();
        foreach (var type in _md.TypeDefinitions)
        {
            var facts = _attrs.TypeFacts(type);
            if (facts == null && _md.GetTypeDefinition(type) is var def &&
                (def.Attributes & TypeAttributes.VisibilityMask) == TypeAttributes.Public)
            {
                var path = KotlinDefinitionPath(type);
                native.Add((path.Package, path.Chain.Single(), def.GetGenericParameters().Count), type);
            }
            if (facts?.Role != KotlinTypeRole.Authored && facts?.Companion == null) continue;
            var (package, chain) = KotlinDefinitionPath(type);
            owners.Add((package, string.Join('/', chain)), type);
        }
        var methods = new Dictionary<string, MethodDefinitionHandle>(StringComparer.Ordinal);
        var fields = new Dictionary<string, FieldDefinitionHandle>(StringComparer.Ordinal);
        var authored = new HashSet<MethodDefinitionHandle>();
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
            // The standalone compiler need not know the final PE name. Bind
            // self references to this module; never retarget external scopes.
            var scopes = fragment.ClassifierAuthority;
            var self = _md.GetString(_md.GetAssemblyDefinition().Name);
            int? module = null;
            for (var i = 1; i < scopes.Count; i += 2)
                if (self != fragment.DeclaringAssembly && fragment.Strings.String[scopes[i]] == fragment.DeclaringAssembly)
                    scopes[i] = module ??= new NameTable(fragment).String(self);
            var names = new NameTable(fragment);
            var signatures = FragmentSignatures(names);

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
                authored.Add(method);
                if (methods.TryGetValue(setter, out var setterHandle)) authored.Add(setterHandle);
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
                        var marker = ClrFieldAnnotation(names);
                        if (!prop.PropertyAnnotation.Any(a => a.Id == marker.Id ||
                            a.Id == names.Class("kotlin.clr.ClrField", MetadataAttributes.StdlibClassifierAssembly)))
                            prop.PropertyAnnotation.Add(marker);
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
            for (var i = 0; i < fragment.Class.Count; ++i)
            {
                var klass = fragment.Class[i];
                var chain = new Stack<string>();
                for (var index = klass.FqName; index >= 0;)
                {
                    var row = fragment.QualifiedNames.QualifiedName[index];
                    if (row.Kind != QualifiedNameTable.Types.QualifiedName.Types.Kind.Class) break;
                    chain.Push(names.StringValue(row.ShortName));
                    index = row.ParentQualifiedName;
                }
                // @ClrClass publishes a top-level ordinary CLR type, even in a
                // mixed assembly. Its methods carry no Kotlin declaration links.
                if (chain.Count == 1 && klass.ClassAnnotation.Count != 0 &&
                    klass.ClassAnnotation.Any(a => a.Id == names.Class("kotlin.clr.ClrClass", MetadataAttributes.StdlibClassifierAssembly)))
                {
                    var clr = native[(fragment.FqName, chain.Peek(), klass.TypeParameter.Count)];
                    fragment.Class[i] = ReadClass(clr, _md.GetTypeDefinition(clr), names, signatures);
                    continue;
                }
                Members(klass.Function, klass.Property, false);
                if (owners.TryGetValue((fragment.FqName, string.Join('/', chain)), out var owner))
                {
                    klass.ClassAnnotation.Add(ScopedExternalAnnotation(names, owner));
                    klass.Flags |= 1;
                    var def = _md.GetTypeDefinition(owner);
                    if (IsSystemType(def.BaseType, "System", "Enum") && IsExactSystemFlagsEnum(owner, def))
                        AddFlagsEnumOperations(owner, klass, names);
                    var abstractClass = (def.Attributes & (TypeAttributes.Abstract | TypeAttributes.Interface)) ==
                        TypeAttributes.Abstract;
                    if (abstractClass || def.GetInterfaceImplementations().Count > 0)
                    {
                        var ids = SourceTypeParameters(def, NullableFrameMetadata.TypeFrame(_attrs, owner));
                        var decoder = signatures.ForDeclaration(owner);
                        var typeContext = new GenericContext(owner, default, ids);
                        var properties = klass.Property.Select(p => names.StringValue(p.Name)).ToHashSet(StringComparer.Ordinal);
                        var accessors = KotlinAccessorPairs(owner, def, ids);
                        foreach (var pair in accessors)
                            if (!pair.Getter.IsNil && KotlinPropertyAccessorCarrier(pair.Getter)?.Inherited == true &&
                                !properties.Contains(pair.Name) &&
                                InheritedEventGetterView(def, pair.Name, pair.Getter, names, decoder, typeContext) is { } view)
                            {
                                klass.Property.Add(view);
                                properties.Add(pair.Name);
                            }
                        if (abstractClass)
                        {
                            // FIR omits fake overrides. A retained abstract class obligation
                            // owns a separate MethodDef even when several contracts meet.
                            bool Obligation(MethodDefinitionHandle method) =>
                                !method.IsNil && !authored.Contains(method) &&
                                (_md.GetMethodDefinition(method).Attributes & MethodAttributes.Abstract) != 0 &&
                                IsPublicOrProtected(_md.GetMethodDefinition(method).Attributes) &&
                                !_attrs.IsDotKtImplementationMethod(method) &&
                                _attrs.DeclarationIdentity(method) is { PhysicalOnly: false };
                            foreach (var accessor in accessors)
                                if ((Obligation(accessor.Getter) || Obligation(accessor.Setter)) &&
                                    (accessor.Getter.IsNil || KotlinPropertyAccessorCarrier(accessor.Getter)?.Inherited != true))
                                {
                                    klass.Property.Add(KotlinAccessorProperty(owner, accessor.Declaration, accessor.Name,
                                        accessor.Getter, accessor.Setter, names, decoder, ids));
                                    properties.Add(accessor.Name);
                                }
                            foreach (var method in def.GetMethods().Where(Obligation))
                            {
                                if (PropertyAccessorAssociation(method) != null) continue;
                                var context = new GenericContext(owner, method, ids);
                                var signature = _md.GetMethodDefinition(method).DecodeProjectedSignature(decoder, context);
                                if (ProjectMethod(klass.FqName, context, names, decoder, signature,
                                        KotlinDeclarationIdentityCarrier(method)) is { } function)
                                    klass.Function.Add(function);
                            }
                        }
                        // The CLR projector compares inline types. FIR declarations can instead
                        // point into a type table; don't feed them back into that projector.
                        var views = new Class();
                        ProjectInterfaceSlots(owner, def, views, names, decoder, typeContext, properties,
                            [], carrierViewsOnly: true);
                        klass.Function.Add(views.Function);
                        klass.Property.Add(views.Property);
                    }
                }
                foreach (var ctor in klass.Constructor)
                    if (!Bind(ctor.CompilerPluginData, ctor.ConstructorAnnotation, false).IsNil)
                        ctor.Flags |= 1;
            }
            fragment.ClassifierAuthority.Add(names.ClassifierAuthorities);
        }
        return (header, parts);
    }
}
