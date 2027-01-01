using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using DotKt.Bir;
using DotKt.Klib.Metadata;
using Google.Protobuf.Collections;

internal sealed partial class AssemblyScanner
{
    internal (Header Header, IReadOnlyList<Fragment> Parts, string? Dialect)? KotlinModule(ISet<Class> nativeClasses)
    {
        if (!_md.IsAssembly || !_attrs.IsDotKtAssembly || _attrs.IsStandardLibrary) return null;
        var (header, parts, dialect) = _attrs.ReadDeclarations();
        var authored = new HashSet<MethodDefinitionHandle>();
        foreach (var (_, fragment) in parts)
        {
            // The standalone compiler need not know the final PE name. Bind
            // self references to this module; never retarget external scopes.
            var scopes = fragment.ClassifierAuthority;
            // A consumer can have a different arity catalog or a forwarded
            // TypeDef. Project the exact selected native leaf in that catalog;
            // never look up a declaration by the producer's Kotlin spelling.
            var strings = new NameTable(fragment);
            foreach (var entry in fragment.NativeAuthority.Chunk(3))
            {
                var (index, assembly) = (entry[0], entry[1]);
                var physical = entry[2] == 0 ? FirCallableTypes.Qualified(fragment, index).Name
                    : strings.StringValue(entry[2] - 1);
                if (_publicTypeCatalog.ResolveScopedDefinition(strings.StringValue(assembly), physical) is { } selected)
                {
                    var path = SignatureDecoderSeeds.DefinitionKotlinPath(selected.Reader, _arityNames, selected.Handle);
                    fragment.QualifiedNames.QualifiedName[index].ShortName = strings.String(path.Names[^1]);
                    assembly = strings.String(SignatureDecoderSeeds.ClassifierAssembly(selected.Reader)!);
                }
                scopes.Add(index);
                scopes.Add(assembly);
            }
            fragment.NativeAuthority.Clear();
            var self = _md.GetString(_md.GetAssemblyDefinition().Name);
            int? module = null;
            for (var i = 1; i < scopes.Count; i += 2)
                if (self != fragment.DeclaringAssembly && fragment.Strings.String[scopes[i]] == fragment.DeclaringAssembly)
                    scopes[i] = module ??= new NameTable(fragment).String(self);
            var names = new NameTable(fragment);
            var signatures = FragmentSignatures(names);

            EntityHandle Take(RepeatedField<CompilerPluginData> data, string role)
            {
                var link = data.SingleOrDefault(record => names.StringValue(record.PluginId) == role);
                if (link == null) return default;
                data.Remove(link);
                var token = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(link.Data.Span);
                return token == 0 ? default : MetadataTokens.EntityHandle(token);
            }

            MethodDefinitionHandle Bind(RepeatedField<CompilerPluginData> data, RepeatedField<Annotation> annotations,
                bool topLevel, bool property = false)
            {
                var target = Take(data, "dotkt.binding");
                var setter = Take(data, "dotkt.setter");
                if (target.IsNil) return default;
                var method = (MethodDefinitionHandle)target;
                if (property && _attrs.EventAdders.TryGetValue(method, out var accessors))
                {
                    annotations.Add(EventDeclarationAnnotation(names, _md, accessors, allowRaise: true, selectedRows: true));
                    return default;
                }
                authored.Add(method);
                var setterKey = "";
                if (!setter.IsNil)
                {
                    var setterHandle = (MethodDefinitionHandle)setter;
                    authored.Add(setterHandle);
                    setterKey = _attrs.MethodReference(setterHandle);
                }
                BindMethod(names, data, _attrs.MethodReference(method), setterKey);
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
                    if (Take(prop.CompilerPluginData, "dotkt.field") is { IsNil: false } key)
                    {
                        var field = (FieldDefinitionHandle)key;
                        var owner = _md.GetFieldDefinition(field).GetDeclaringType();
                        if (topLevel) prop.PropertyAnnotation.Add(ClrExternalFacadeAnnotation(names, owner));
                        var marker = ClrFieldAnnotation(names);
                        if (!prop.PropertyAnnotation.Any(a => a.Id == marker.Id ||
                            a.Id == names.Class("kotlin.clr.ClrField", MetadataAttributes.StdlibClassifierAssembly)))
                            prop.PropertyAnnotation.Add(marker);
                        AttachFieldKey(prop, names, owner, _md, field, selectedRow: true);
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
                // Class-level enum operands have already been indexed with their FIR entries.
                if (klass.CompilerPluginData.SingleOrDefault(d => names.StringValue(d.PluginId) == "dotkt.richEnum") is { } rich)
                    klass.CompilerPluginData.Remove(rich);
                if (Take(klass.CompilerPluginData, "dotkt.nativeType") is { IsNil: false } native)
                {
                    var clr = (TypeDefinitionHandle)native;
                    fragment.Class[i] = ReadClass(clr, _md.GetTypeDefinition(clr), names, signatures);
                    nativeClasses.Add(fragment.Class[i]);
                    continue;
                }
                Members(klass.Function, klass.Property, false);
                if (Take(klass.CompilerPluginData, "dotkt.type") is { IsNil: false } selected)
                {
                    var owner = (TypeDefinitionHandle)selected;
                    klass.ClassAnnotation.Add(ScopedExternalTypeAnnotation(names, owner));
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
                            // Its Kotlin entry may be concrete to dispatch to an abstract CLR slot.
                            bool Obligation(MethodDefinitionHandle method) =>
                                !method.IsNil && !authored.Contains(method) &&
                                Flags.DeclaredModality(CallableModality(_md.GetMethodDefinition(method).Attributes),
                                    _attrs.KotlinMemberFlags(method)) == 2 &&
                                IsPublicOrProtected(_md.GetMethodDefinition(method).Attributes) &&
                                _attrs.DeclarationIdentity(method) is { PhysicalOnly: false } &&
                                _attrs.Member(method)?.Link?.Role is null or MethodRole.Inherited;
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
        return (header, parts, dialect);
    }
}
