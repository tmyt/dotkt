using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using Google.Protobuf.Collections;
using DotKt.Bir;
using DotKt.Klib.Metadata;
using KType = DotKt.Klib.Metadata.Type;
using KValue = DotKt.Klib.Metadata.Annotation.Types.Argument.Types.Value;

// Source declaration facts, not CLR signature decoding or executable generic frames.
internal sealed class KotlinSourceMetadata
{
    const string AliasAttribute = MetadataAttributes.DotKtNs + "KotlinTypeAliasAttribute";
    readonly IReadOnlyList<SourceTypeAlias> _declarations;
    const string CallableAttribute = MetadataAttributes.DotKtNs + "KotlinSourceCallableAttribute";
    readonly IReadOnlyDictionary<string, SourceCallable> _callables;
    const string SourceAnnotationsAttribute = MetadataAttributes.DotKtNs + "KotlinSourceAnnotationsAttribute";
    readonly ILookup<string, SourceDeclarationAnnotations> _classAnnotations;
    readonly ILookup<string, SourceDeclarationAnnotations> _fieldAnnotations;
    readonly IReadOnlyDictionary<string, SourceDeclarationAnnotations> _callableAnnotations;
    internal bool HasNativeBackingFields { get; }

    public KotlinSourceMetadata(MetadataReader reader, MetadataAttributes attributes)
    {
        attributes.ValidateCarrierTargets(AliasAttribute, HandleKind.AssemblyDefinition);
        attributes.ValidateCarrierTargets(CallableAttribute, HandleKind.AssemblyDefinition);
        attributes.ValidateCarrierTargets(SourceAnnotationsAttribute, HandleKind.AssemblyDefinition);
        var annotations = (reader.IsAssembly
            ? attributes.CarrierPayloads(MetadataTokens.EntityHandle(0x20000001), SourceAnnotationsAttribute)
                .Select(payload => BirCarrier.DecodeBody(payload.Codec, payload.Content,
                    SourceMetadataJson.ReadDeclarationAnnotations, SourceMetadataMessagePack.ReadDeclarationAnnotations)) : []).ToArray();
        _classAnnotations = annotations.Where(source => source.Classifier != null)
            .ToLookup(source => source.Classifier!.PackageName, StringComparer.Ordinal);
        _fieldAnnotations = annotations.Where(source => source.FieldProperty != null)
            .ToLookup(source => source.FieldProperty!.PackageName, StringComparer.Ordinal);
        HasNativeBackingFields = _fieldAnnotations.Any(group => group.Any(source => source.Sites.Any(site => site.NativeOrder != null)));
        _callableAnnotations = annotations.Where(source => source.DeclarationId != null)
            .ToDictionary(source => source.DeclarationId!, StringComparer.Ordinal);
        _callables = (reader.IsAssembly
            ? attributes.CarrierPayloads(MetadataTokens.EntityHandle(0x20000001), CallableAttribute)
                .Select(payload => BirCarrier.DecodeBody(payload.Codec, payload.Content,
                    SourceMetadataJson.ReadCallable, SourceMetadataMessagePack.ReadCallable)) : [])
            .ToDictionary(callable => callable.DeclarationId, StringComparer.Ordinal);
        _declarations = reader.IsAssembly
            ? attributes.CarrierPayloads(MetadataTokens.EntityHandle(0x20000001), AliasAttribute)
                .Select(payload => BirCarrier.DecodeBody(payload.Codec, payload.Content,
                    SourceMetadataJson.Read, SourceMetadataMessagePack.Read)).ToArray()
            : [];
        var identities = new HashSet<string>(StringComparer.Ordinal);
        foreach (var declaration in _declarations)
            if (!identities.Add(Identity(declaration)))
                throw new InvalidDataException($"duplicate Kotlin typealias declaration '{Identity(declaration)}'");
    }

    public IEnumerable<string> Packages => _declarations.Select(declaration => declaration.PackageName);

    internal SourceAnnotationSite? ClassDeclarationSite(SourceClassifier owner) =>
        _classAnnotations[owner.PackageName].FirstOrDefault(record =>
            SourceMetadataDataEquality.Equal(record.Classifier, owner))?.Sites.SingleOrDefault(site => site.Site == "declaration");

    internal SourceAnnotationSite? NativeBackingFieldSite(SourceClassifier field) =>
        _fieldAnnotations[field.PackageName].Where(record => SourceMetadataDataEquality.Equal(record.FieldProperty, field))
            .SelectMany(record => record.Sites).SingleOrDefault(site => site.Site == "field" && site.NativeOrder != null);

    internal IEnumerable<string> NativeCallableIds => _callableAnnotations.Where(entry =>
        entry.Value.Sites.Any(site => site.NativeOrder != null)).Select(entry => entry.Key);

    // K2 needs to resolve the annotation type and any containing classifiers without making them accessible APIs.
    public Dictionary<TypeDefinitionHandle, string> HiddenAnnotationDependencies(MetadataReader reader,
        Func<TypeDefinitionHandle, (string Package, IReadOnlyList<string> Chain)> classifier)
    {
        var hidden = new Dictionary<TypeDefinitionHandle, string>();
        var required = _classAnnotations.SelectMany(group => group).Where(scope => scope.AnnotationDependencyVisibility != null)
            .ToDictionary(scope => (scope.Classifier!.PackageName, string.Join('.', scope.Classifier.OwnerPath.Append(scope.Classifier.Name))),
                scope => scope.AnnotationDependencyVisibility!);
        if (!required.Values.Any(visibility => visibility != "public")) return hidden;
        foreach (var handle in reader.TypeDefinitions)
        {
            if (PublicTypeCatalog.HasProjectedVisibility(reader, handle)) continue;
            var (package, chain) = classifier(handle);
            if (required.TryGetValue((package, string.Join('.', chain)), out var visibility))
                hidden.Add(handle, visibility);
        }
        return hidden;
    }

    public void Project(string packageName, PackageFragment fragment, NameTable names,
        Func<SourceDeclarationAnnotations, SourceAnnotationSite, bool, SourceAnnotation[]> native)
    {
        ProjectAnnotations(packageName, fragment, names, native);
        var owners = fragment.Class.ToDictionary(klass => names.ClassName(klass.FqName)!, StringComparer.Ordinal);
        foreach (var declaration in _declarations.Where(declaration => declaration.PackageName == packageName))
        {
            var alias = new TypeAlias {
                Name = names.String(declaration.Name),
                Flags = Visibility(declaration.Visibility),
                UnderlyingType = Type(declaration.UnderlyingType, names),
                ExpandedType = Type(declaration.ExpandedType, names),
            };
            foreach (var parameter in declaration.TypeParameters)
            {
                alias.TypeParameter.Add(ProjectParameter(parameter, names));
            }
            alias.Annotation.Add(declaration.Annotations.Select(annotation => ReadAnnotation(annotation, names)));
            if (alias.Annotation.Count > 0) alias.Flags |= 1;
            if (declaration.OwnerPath.Length == 0) fragment.Package.TypeAlias.Add(alias);
            else if (owners.TryGetValue(string.Join('.', declaration.OwnerPath.Prepend(packageName).Where(part => part.Length > 0)), out var owner))
                owner.TypeAlias.Add(alias);
            // A source-invisible containing class is absent from the reference KLIB, including its aliases.
        }
    }

    private void ProjectAnnotations(string packageName, PackageFragment fragment, NameTable names,
        Func<SourceDeclarationAnnotations, SourceAnnotationSite, bool, SourceAnnotation[]> native)
    {
        SourceAnnotationSite Restore(SourceDeclarationAnnotations record, SourceAnnotationSite site, bool property = false) =>
            site.NativeOrder == null ? site :
                site with { Annotations = RestoreNativeOrder(site, native(record, site, property)),
                    NativeOrder = null, NativeField = null, NativeExternal = null, NativeArgumentOrders = null };
        IEnumerable<SourceAnnotationSite> Sites(SourceDeclarationAnnotations record, bool property = false) =>
            // A property can also have a function-shaped CLR view with the
            // same declaration ID. It does not own the property's sites.
            record.Sites.Where(site => site.Site switch {
                "getter" or "setter" or "setterParameter" or "field" or "delegate" => property,
                "valueParameter" => !property,
                _ => true,
            }).Select(site => Restore(record, site, property));

        if (!_classAnnotations.Contains(packageName) && !_fieldAnnotations.Contains(packageName) && _callableAnnotations.Count == 0)
            return;
        var targets = fragment.Class.ToDictionary(klass => klass.FqName);
        foreach (var record in _classAnnotations[packageName])
        {
            if (!targets.TryGetValue(Classifier(record.Classifier!, names), out var klass)) continue;
            foreach (var site in record.Sites)
                switch (site.Site)
                {
                    case "declaration":
                        // Native class sites are read at the actual TypeDef,
                        // before projected arity disambiguation changes its display name.
                        if (site.NativeOrder == null) Add(klass.ClassAnnotation, site, names);
                        klass.Flags |= 1;
                        break;
                    case "typeParameter":
                        var parameter = site.NativeOrder == null ? klass.TypeParameter.ElementAtOrDefault(site.Index!.Value)
                            : klass.TypeParameter.OrderBy(candidate => candidate.Id).ElementAtOrDefault(site.Index!.Value);
                        if (parameter != null)
                            Add(parameter.TypeParameterAnnotation, Restore(record, site), names);
                        break;
                    case "enumEntry":
                        var entry = klass.EnumEntry.SingleOrDefault(entry => names.StringValue(entry.Name) == site.Name);
                        if (entry != null) Add(entry.EnumEntryAnnotation, Restore(record, site), names);
                        break;
                }
        }
        foreach (var record in _fieldAnnotations[packageName])
        {
            var field = record.FieldProperty!;
            var properties = field.OwnerPath.Length == 0 ? fragment.Package.Property
                : targets.GetValueOrDefault(names.Class(packageName, field.OwnerPath))?.Property;
            // A field-backed declaration has no callable identity. Its Kotlin owner and receiverless property
            // name identify it independently of any receiver-bearing property with that name.
            var target = properties?.SingleOrDefault(property => property.ReceiverType == null &&
                property.ContextParameter.Count == 0 && names.StringValue(property.Name) == field.Name &&
                property.PropertyAnnotation.Any(annotation => annotation.Id == names.Class("kotlin.clr.ClrField")));
            if (target != null) ProjectPropertyAnnotations(target, record.Sites.Where(site => site.NativeOrder == null), names);
        }
        if (_callableAnnotations.Count == 0) return;
        var identityClass = names.Class("kotlin.clr.KotlinDeclarationIdentity");
        SourceDeclarationAnnotations? For(RepeatedField<Annotation> annotations) =>
            annotations.FirstOrDefault(annotation => annotation.Id == identityClass) is { } identity
                ? _callableAnnotations.GetValueOrDefault(names.StringValue(identity.Argument[0].Value.StringValue))
                : null;
        foreach (var function in fragment.Package.Function.Concat(fragment.Class.SelectMany(klass => klass.Function)))
            if (For(function.FunctionAnnotation) is { } record)
                foreach (var site in Sites(record))
                    switch (site.Site)
                    {
                        case "declaration":
                            Add(function.FunctionAnnotation, site, names);
                            function.Flags |= 1;
                            break;
                        case "receiver": Add(function.FunctionExtensionReceiverAnnotation, site, names); break;
                        case "valueParameter": AddParameter(function.ValueParameter.ElementAtOrDefault(site.Index!.Value), site, names); break;
                        case "contextParameter": AddParameter(function.ContextParameter.ElementAtOrDefault(site.Index!.Value), site, names); break;
                        case "typeParameter":
                            if (function.TypeParameter.ElementAtOrDefault(site.Index!.Value) is { } parameter)
                                Add(parameter.TypeParameterAnnotation, site, names);
                            break;
                    }
        foreach (var constructor in fragment.Class.SelectMany(klass => klass.Constructor))
            if (For(constructor.ConstructorAnnotation) is { } record)
                foreach (var site in Sites(record))
                    switch (site.Site)
                    {
                        case "declaration": Add(constructor.ConstructorAnnotation, site, names); constructor.Flags |= 1; break;
                        case "valueParameter": AddParameter(constructor.ValueParameter.ElementAtOrDefault(site.Index!.Value), site, names); break;
                    }
        foreach (var property in fragment.Package.Property.Concat(fragment.Class.SelectMany(klass => klass.Property)))
            if (For(property.PropertyAnnotation) is { } record)
                ProjectPropertyAnnotations(property, Sites(record, property: true), names);
    }

    private static void ProjectPropertyAnnotations(Property property, IEnumerable<SourceAnnotationSite> sites, NameTable names)
    {
        foreach (var site in sites)
            switch (site.Site)
            {
                case "declaration": Add(property.PropertyAnnotation, site, names); property.Flags |= 1; break;
                case "receiver": Add(property.PropertyExtensionReceiverAnnotation, site, names); break;
                case "getter":
                    Add(property.PropertyGetterAnnotation, site, names);
                    property.GetterFlags = (property.HasGetterFlags ? property.GetterFlags : property.Flags & 0x3e) | 1;
                    break;
                case "setter":
                    if (property.HasSetterFlags)
                    {
                        Add(property.PropertySetterAnnotation, site, names);
                        property.SetterFlags |= 1;
                    }
                    break;
                case "field": Add(property.PropertyBackingFieldAnnotation, site, names); break;
                case "delegate": Add(property.PropertyDelegatedFieldAnnotation, site, names); break;
                case "setterParameter": AddParameter(property.SetterValueParameter, site, names); break;
                case "contextParameter": AddParameter(property.ContextParameter.ElementAtOrDefault(site.Index!.Value), site, names); break;
                case "typeParameter":
                    if (property.TypeParameter.ElementAtOrDefault(site.Index!.Value) is { } parameter)
                        Add(parameter.TypeParameterAnnotation, site, names);
                    break;
            }
    }

    internal static SourceAnnotation[] RestoreNativeOrder(SourceAnnotationSite site, SourceAnnotation[] native)
    {
        var order = site.NativeOrder ?? throw new InvalidDataException("missing native annotation order");
        var restored = new SourceAnnotation[order.Length];
        var used = new HashSet<int>();
        var offset = 0;
        var externalCount = site.NativeExternal?.Length ?? 0;
        var localCount = native.Length - externalCount;
        if (localCount < 0) throw new InvalidDataException("missing selected CLR annotation rows");
        var externalOffset = 0;
        for (var position = 0; position < order.Length; ++position)
        {
            var index = order[position];
            if (index == -1 && offset < site.Annotations.Length)
                restored[position] = site.Annotations[offset++];
            else if (index == -2 && externalOffset < externalCount)
                restored[position] = native[localCount + externalOffset++];
            else if ((uint)index < (uint)localCount && used.Add(index))
                restored[position] = native[index];
            else
                throw new InvalidDataException("invalid native annotation position");
        }
        if (offset != site.Annotations.Length || externalOffset != externalCount || used.Count + externalCount == 0)
            throw new InvalidDataException("native annotation order does not describe the source site");
        var previousPosition = -1;
        foreach (var permutation in site.NativeArgumentOrders ?? [])
        {
            var position = permutation.Position;
            if ((uint)position >= (uint)restored.Length || position <= previousPosition || order[position] == -1)
                throw new InvalidDataException("invalid native annotation argument order position");
            var annotation = restored[position];
            if (permutation.Indices.Length != annotation.Arguments.Length)
                throw new InvalidDataException("native annotation argument order does not describe the CLR row");
            var arguments = new SourceAnnotationArgument[permutation.Indices.Length];
            var seen = new bool[arguments.Length];
            for (var i = 0; i < arguments.Length; i++)
            {
                var index = permutation.Indices[i];
                if ((uint)index >= (uint)arguments.Length || seen[index])
                    throw new InvalidDataException("invalid native annotation argument permutation");
                arguments[i] = annotation.Arguments[index];
                seen[index] = true;
            }
            restored[position] = annotation with { Arguments = arguments };
            previousPosition = position;
        }
        return restored;
    }

    internal static void Add(RepeatedField<Annotation> target, SourceAnnotationSite site, NameTable names)
    {
        // The source record is authoritative for its annotations, including repeatable applications.
        // Preserve unrelated compiler bindings already projected onto this declaration.
        var declared = site.Annotations.Select(annotation => ReadAnnotation(annotation, names)).ToArray();
        if (target.Count != 0)
        {
            var classifiers = declared.Select(annotation => annotation.Id).ToHashSet();
            for (var index = target.Count - 1; index >= 0; --index)
                if (classifiers.Contains(target[index].Id)) target.RemoveAt(index);
        }
        target.Add(declared);
    }

    private static void AddParameter(ValueParameter? parameter, SourceAnnotationSite site, NameTable names)
    {
        if (parameter == null) return;
        Add(parameter.ParameterAnnotation, site, names);
        parameter.Flags |= 1;
    }

    public Function? Callable(string? id, NameTable names)
    {
        if (id == null || !_callables.TryGetValue(id, out var source) || source.PropertyAccessors != null) return null;
        var function = new Function { Name = names.String(source.Name), Flags = source.Flags,
            ReturnType = Type(source.ReturnType, names) };
        if (source.ReceiverType is {} receiver) function.ReceiverType = Type(receiver, names);
        foreach (var parameter in source.TypeParameters)
        {
            var projected = ProjectParameter(parameter, names);
            projected.Reified = source.ReifiedParameters.Contains(parameter.Id);
            function.TypeParameter.Add(projected);
        }
        function.ValueParameter.Add(source.ValueParameters.Select(parameter => ProjectValueParameter(parameter, names)));
        function.ContextParameter.Add(source.ContextParameters.Select(parameter => ProjectValueParameter(parameter, names)));
        return function;
    }

    public bool HasProperty(string? getterIdentity) =>
        getterIdentity != null && _callables.TryGetValue(getterIdentity, out var source) && source.PropertyAccessors != null;

    public Property? Property(string? getterIdentity, NameTable names)
    {
        if (getterIdentity == null || !_callables.TryGetValue(getterIdentity, out var source) ||
            source.PropertyAccessors is not { } accessors) return null;
        var property = new Property { Name = names.String(source.Name), Flags = source.Flags,
            ReturnType = Type(source.ReturnType, names) };
        if (source.ReceiverType is {} receiver) property.ReceiverType = Type(receiver, names);
        foreach (var parameter in source.TypeParameters)
        {
            var projected = ProjectParameter(parameter, names);
            projected.Reified = source.ReifiedParameters.Contains(parameter.Id);
            property.TypeParameter.Add(projected);
        }
        property.ContextParameter.Add(source.ContextParameters.Select(parameter => ProjectValueParameter(parameter, names)));
        if (accessors.GetterFlags is int getter) property.GetterFlags = getter;
        if (accessors.SetterFlags is int setter) property.SetterFlags = setter;
        if (accessors.SetterParameter is {} value) property.SetterValueParameter = ProjectValueParameter(value, names);
        return property;
    }

    static ValueParameter ProjectValueParameter(SourceValueParameter parameter, NameTable names)
    {
        var value = new ValueParameter { Name = names.String(parameter.Name), Flags = parameter.Flags,
            Type = Type(parameter.Type, names) };
        if (parameter.VarargElementType is {} elem) value.VarargElementType = Type(elem, names);
        return value;
    }

    static TypeParameter ProjectParameter(SourceTypeParameter parameter, NameTable names)
    {
        var result = new TypeParameter { Id = parameter.Id, Name = names.String(parameter.Name),
            Variance = parameter.Variance switch {
                "inv" => TypeParameter.Types.Variance.Inv, "in" => TypeParameter.Types.Variance.In,
                "out" => TypeParameter.Types.Variance.Out, _ => throw new InvalidDataException("invalid source parameter variance"),
            } };
        result.UpperBound.Add(parameter.Bounds.Select(bound => Type(bound, names)));
        result.TypeParameterAnnotation.Add(parameter.Annotations.Select(annotation => ReadAnnotation(annotation, names)));
        return result;
    }

    static KType Type(SourceType source, NameTable names)
    {
        var result = new KType {
            Nullable = source.Nullable,
            Flags = (source.Suspend ? 1 : 0) | (source.DefinitelyNotNull ? 2 : 0),
        };
        switch (source)
        {
            case SourceType.ClassType node: result.ClassName = Classifier(node.Classifier, names); break;
            case SourceType.AliasType node: result.TypeAliasName = Classifier(node.Classifier, names); break;
            case SourceType.ParameterType node: result.TypeParameter = node.Id; break;
            default: throw new FormatException();
        }
        foreach (var argument in source.Arguments)
        {
            var projected = argument switch {
                SourceTypeArgument.InvArgument node => new KType.Types.Argument {
                    Projection = KType.Types.Argument.Types.Projection.Inv, Type = Type(node.Type, names) },
                SourceTypeArgument.InArgument node => new KType.Types.Argument {
                    Projection = KType.Types.Argument.Types.Projection.In, Type = Type(node.Type, names) },
                SourceTypeArgument.OutArgument node => new KType.Types.Argument {
                    Projection = KType.Types.Argument.Types.Projection.Out, Type = Type(node.Type, names) },
                SourceTypeArgument.StarArgument => new KType.Types.Argument {
                    Projection = KType.Types.Argument.Types.Projection.Star },
                _ => throw new FormatException(),
            };
            result.Argument.Add(projected);
        }
        result.TypeAnnotation.Add(source.Annotations.Select(annotation => ReadAnnotation(annotation, names)));
        if (source.OuterType is { } outer) result.OuterType = Type(outer, names);
        if (source.AbbreviatedType is { } abbreviated) result.AbbreviatedType = Type(abbreviated, names);
        if (source.FlexibleUpperBound is { } flexible)
        {
            result.FlexibleUpperBound = Type(flexible, names);
            result.FlexibleTypeCapabilitiesId = names.String(source.FlexibleCapabilities!);
        }
        return result;
    }

    internal static Annotation ReadAnnotation(SourceAnnotation source, NameTable names)
    {
        var result = new Annotation { Id = Classifier(source.Classifier, names) };
        foreach (var argument in source.Arguments)
            result.Argument.Add(new Annotation.Types.Argument {
                NameId = names.String(argument.Name), Value = Value(argument.Value, names),
            });
        return result;
    }

    static KValue Value(SourceAnnotationValue source, NameTable names)
    {
        var result = new KValue { Flags = source.Unsigned ? 1 : 0 };
        switch (source)
        {
            case SourceAnnotationValue.ByteValue node:
                result.Type = KValue.Types.Type.Byte; result.IntValue = node.Value; break;
            case SourceAnnotationValue.CharValue node:
                result.Type = KValue.Types.Type.Char; result.IntValue = node.Value; break;
            case SourceAnnotationValue.ShortValue node:
                result.Type = KValue.Types.Type.Short; result.IntValue = node.Value; break;
            case SourceAnnotationValue.IntValue node:
                result.Type = KValue.Types.Type.Int; result.IntValue = node.Value; break;
            case SourceAnnotationValue.LongValue node:
                result.Type = KValue.Types.Type.Long; result.IntValue = node.Value; break;
            case SourceAnnotationValue.BooleanValue node:
                result.Type = KValue.Types.Type.Boolean; result.IntValue = node.Value; break;
            case SourceAnnotationValue.FloatValue node:
                result.Type = KValue.Types.Type.Float; result.FloatValue = BitConverter.Int32BitsToSingle(checked((int)node.Bits)); break;
            case SourceAnnotationValue.DoubleValue node:
                result.Type = KValue.Types.Type.Double; result.DoubleValue = BitConverter.Int64BitsToDouble(node.Bits); break;
            case SourceAnnotationValue.StringValue node:
                result.Type = KValue.Types.Type.String; result.StringValue = names.String(node.Value); break;
            case SourceAnnotationValue.ClassValue node:
                result.Type = KValue.Types.Type.Class; result.ClassId = Classifier(node.Classifier, names);
                result.ArrayDimensionCount = node.ArrayDimensions; break;
            case SourceAnnotationValue.EnumValue node:
                result.Type = KValue.Types.Type.Enum; result.ClassId = Classifier(node.Classifier, names);
                result.EnumValueId = names.String(node.Name); break;
            case SourceAnnotationValue.AnnotationValue node:
                result.Type = KValue.Types.Type.Annotation; result.Annotation = ReadAnnotation(node.Value, names); break;
            case SourceAnnotationValue.ArrayValue node:
                result.Type = KValue.Types.Type.Array; result.ArrayElement.Add(node.Value.Select(value => Value(value, names))); break;
            default: throw new FormatException();
        }
        return result;
    }

    static int Classifier(SourceClassifier source, NameTable names) =>
        names.Class(source.PackageName, source.OwnerPath.Append(source.Name));
    static string Identity(SourceTypeAlias source) => string.Join('.', source.OwnerPath
        .Prepend(source.PackageName).Append(source.Name).Where(part => part.Length > 0));
    internal static int Visibility(string visibility) => visibility switch {
        "internal" => 0, "private" => 2, "protected" => 4, "public" => 6, "private_to_this" => 8, "local" => 10,
        _ => throw new InvalidDataException($"invalid Kotlin source visibility '{visibility}'"),
    };
}
