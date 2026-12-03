using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using MessagePack;
using System.Globalization;
using System.Reflection.Metadata;
using A = DotKt.Cir.AttributeArgument;

static partial class RoundtripMetadata
{
    internal static Dictionary<object, NullableRepresentationFrame> CaptureAnnotationFrames(IReadOnlyList<BirFileDeclaration> files,
        out Dictionary<IBirTypeDeclaration, string> staticOwners)
    {
        var frames = new Dictionary<object, NullableRepresentationFrame>(ReferenceEqualityComparer.Instance);
        staticOwners = new(ReferenceEqualityComparer.Instance);
        foreach (var file in files)
        {
            Methods(file.Methods.OrEmpty());
            foreach (var type in file.Types.OrEmpty())
            {
                if (HeaderSupertypes(type)?.NullableFrame is { } frame) frames.Add(type, frame);
                if (type.StaticCarrier.OrDefault()?.Owner.OrDefault() is { } owner) staticOwners.Add(type, owner);
                Methods(type.Methods.OrEmpty());
            }
        }
        return frames;

        void Methods(BirFunctionDeclaration[] methods)
        {
            foreach (var method in methods)
                if (method.RoundtripDeclarationIdentity.OrDefault()?.NullableRepresentationFrame.OrDefault() is { } frame)
                    frames.Add(method, frame);
        }
    }

    internal static void PreferNativeAnnotations(IReadOnlyList<BirFileDeclaration> files,
        IReadOnlySet<string> nativeImports = null,
        IReadOnlyDictionary<object, NullableRepresentationFrame> frames = null, ReferenceMetadataIndex references = null,
        IReadOnlyDictionary<IBirTypeDeclaration, string> staticOwners = null,
        PendingTypeVariance typeVariance = null)
    {
        // Use the final emitted declarations, not a source-only annotation class
        // that might have no encodable constructor in this DLL view.
        var types = files.SelectMany(file => file.Types.OrEmpty())
            .Where(type => type.Name.HasValue).ToLookup(type => type.Name.Value, StringComparer.Ordinal);
        var owners = NativeTypeSites(types);
        var linkedOwners = new Dictionary<IBirTypeDeclaration, SourceClassifier>(ReferenceEqualityComparer.Instance);
        var bySource = owners.ToLookup(entry => NativeAnnotationValues.OwnerKey(entry.Value), entry => entry.Key);
        var enums = owners.Keys.OfType<BirEnumDefinition>()
            .Where(type => HasMarker(type.Attrs.OrEmpty(), AKBasicEnum))
            .ToDictionary(type => type.Name.Value, type => NativeEnum(type, owners[type]), StringComparer.Ordinal);
        NativeAnnotationValues.EnumDefinition EnumFor(TypeNode type) =>
            type is TypeNode.Fqn { Assembly: null, Args: null or { Length: 0 } } nominal
            ? enums.GetValueOrDefault(nominal.Name) : null;
        NativeAnnotationValues.Slot Slot(TypeNode type) => NativeAnnotationValues.PhysicalSlot(type, EnumFor);
        SourceAnnotationValue.ClassValue TypeToken(TypeNode type)
        {
            var dimensions = 0;
            while (type is TypeNode.Array { Rank: 1, SzArray: true } vector)
            {
                dimensions++;
                type = vector.Elem;
            }
            if (type is not TypeNode.Fqn { Args: null or { Length: 0 } } nominal) return null;
            var locals = types[nominal.Name].Take(2).ToArray();
            if (locals.Length != 0)
                return nominal.Assembly == null && locals is [var local] &&
                    (owners.GetValueOrDefault(local) ?? LinkedClassifier(local)) is { } classifier &&
                    NativeAnnotationValues.IsSimpleMetadataPath(classifier)
                    ? new(false, classifier, dimensions) : null;
            if ((nominal.Assembly == null || NativeAnnotationValues.IsPrimitiveAssembly(nominal.Assembly)) &&
                NativeAnnotationValues.PrimitiveClassToken(nominal.Name, dimensions) is { } primitive)
                return primitive;
            if (references?.ResolveAnnotationTypeToken(nominal) is not { IsGenericType: false, AssemblyQualifiedName: { } name } reference)
                return null;
            if (ReferenceMetadataReader.LinkedAnnotationClassifier(reference) is { } linked &&
                NativeAnnotationValues.IsSimpleMetadataPath(linked))
                return new(false, linked, dimensions);
            return TypeName.TryParse(name, out var token) ? NativeAnnotationValues.NominalClassToken(token, dimensions) : null;
        }

        SourceClassifier LinkedClassifier(IBirTypeDeclaration token)
        {
            // The literal names a generated physical classifier. Both type
            // arguments of its existing identity attribute name exact TypeDefs.
            if (!HasMarker(token.Attrs.OrEmpty(), KotlinImplementationTypeAttribute)) return null;
            var links = token.Attrs.OrEmpty().Where(attribute => !attribute.AttrExternal.OrDefault() &&
                attribute.Attr.OrDefault() is TypeNode.Fqn { Name: RuntimeClassifierAttribute }).Take(2).ToArray();
            if (links is not [var link] || link.Args.OrEmpty() is not [
                    BirClassReference { DefinitionToken.Value: true, Type.Value: TypeNode.Fqn { Assembly: null } classifierRef },
                    BirClassReference { DefinitionToken.Value: true, Type.Value: TypeNode.Fqn { Assembly: null } declarationRef },
                    BirConstant { Value.Value: BirLiteral.TextLiteral { Value: var name } },
                    BirConstant { Value.Value: BirLiteral.BooleanLiteral { Value: false } },
                ] || classifierRef.Name != token.Name.Value ||
                types[declarationRef.Name].Take(2).ToArray() is not [var declaration])
                return null;
            var path = NativeTypeClassifier(types, declaration, linkedOwners, staticOwners);
            return path != null && NativeAnnotationValues.QualifiedClassifierName(path) == name
                ? path : null;
        }
        var annotations = types.SelectMany(group => group).OfType<BirClassDefinition>()
            .Where(type => owners.ContainsKey(type)
                && type.Base.OrDefault() is TypeNode.Fqn { Name: "System.Attribute" }
                && type.TypeParams.OrEmpty().Length == 0 && type.CapturedTypeParams.OrEmpty().Length == 0
                && type.Ctors.OrEmpty().Length == 1
                && type.Ctors.Value[0].Params.OrEmpty().All(parameter => Slot(parameter.Type.OrDefault()).Supported))
            .ToDictionary(type => type.Name.Value, type => new NativeAnnotationDefinition(owners[type], type), StringComparer.Ordinal);
        SourceAnnotation[] Applications(BirAttribute[] attributes, HandleKind kind, out bool candidate) =>
            NativeApplications(attributes, annotations, kind, Slot, TypeToken, out candidate);
        SourceAnnotationSite Minimize(SourceAnnotationSite site, BirAttribute[] attributes, HandleKind kind,
            BirFunctionDeclaration method = null, IBirTypeDeclaration fieldOwner = null) =>
            MinimizeSite(site, Applications(attributes, kind, out _),
                ExternalApplications(attributes, kind, references, Slot, TypeToken, method,
                    HasExplicitAnnotationLayout(fieldOwner, references)));
        var callableIds = annotations.Count == 0 && references == null ? [] : files.SelectMany(file => file.DeclarationAnnotations.OrEmpty())
            .Select(record => record.DeclarationId).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var callables = callableIds.Count == 0 ? [] : NativeCallableSites(files, callableIds, frames);

        foreach (var file in files)
        {
            var records = file.DeclarationAnnotations.OrEmpty().ToList();
            foreach (var type in file.Types.OrEmpty())
            {
                if (!owners.TryGetValue(type, out var owner)) continue;
                var native = Applications(type.Attrs.OrEmpty(), HandleKind.TypeDefinition, out var candidate);
                var recordIndex = records.FindIndex(record => SourceMetadataDataEquality.Equal(record.Classifier, owner));
                var existing = recordIndex < 0 ? null : records[recordIndex];
                if (existing != null)
                {
                    existing = existing with {
                        Sites = existing.Sites.Select(site => TypeRow(type, site, frames, typeVariance) is { } row
                            ? Minimize(site, row.Attributes, row.Kind) : site).ToArray(),
                        // Only hidden dependency visibility is needed in addition
                        // to the public top-level TypeDef's own visibility.
                        AnnotationDependencyVisibility = owner.OwnerPath.Length == 0 && existing.AnnotationDependencyVisibility == "public" &&
                            type.Vis.OrDefault("public") == "public" ? null : existing.AnnotationDependencyVisibility,
                    };
                    records[recordIndex] = existing;
                }
                var source = existing?.Sites.SingleOrDefault(site => site.Site == "declaration");
                if (candidate && native != null && source != null &&
                    SourceMetadataDataEquality.Equal(source, new SourceAnnotationSite("declaration", native)))
                {
                    var remaining = existing.Sites.Where(site => site.Site != "declaration").ToArray();
                    if (remaining.Length == 0 && existing.AnnotationDependencyVisibility == null)
                        records.RemoveAt(recordIndex);
                    else
                        records[recordIndex] = existing with { Sites = remaining };
                }
                else if (source != null)
                {
                    var delta = MinimizeSite(source, native,
                        ExternalApplications(type.Attrs.OrEmpty(), HandleKind.TypeDefinition, references, Slot, TypeToken));
                    if (!ReferenceEquals(delta, source))
                        records[recordIndex] = existing with { Sites = existing.Sites.Select(site =>
                            ReferenceEquals(site, source) ? delta : site).ToArray() };
                }
                else if (candidate)
                {
                    // A plugin can add native applications after source capture.
                    // An explicit empty site prevents them from becoming source annotations.
                    var suppressed = new SourceAnnotationSite("declaration", []);
                    if (existing != null)
                        records[recordIndex] = existing with { Sites = existing.Sites.Append(suppressed).ToArray() };
                    else
                        records.Add(new([suppressed], Classifier: owner));
                }
            }
            for (var i = 0; i < records.Count; ++i)
            {
                var record = records[i];
                if (record.FieldProperty is { } field &&
                    FieldPropertyRow(file, field, bySource) is { } fieldRow)
                {
                    // A field-only property has no Property row. Its field
                    // site can use the FieldDef; its property site cannot.
                    records[i] = record with { Sites = record.Sites.Select(site => site.Site == "field"
                        ? Minimize(site, fieldRow.Field.Attrs.OrEmpty(), HandleKind.FieldDefinition, fieldOwner: fieldRow.Owner)
                        : site).ToArray() };
                    continue;
                }
                if (record.DeclarationId is not { } id || !callables.TryGetValue(id, out var owner)) continue;
                records[i] = record with { Sites = record.Sites.Select(site => {
                    if (site.Site == "declaration" && nativeImports?.Contains(id) == true)
                        site = site with { Annotations = WithoutNativeImport(site.Annotations) };
                    if (owner.StorageRow(site.Site) is { } storage)
                    {
                        var delta = Minimize(site, storage.Field.Attrs.OrEmpty(), HandleKind.FieldDefinition, fieldOwner: storage.Owner);
                        if (delta.NativeOrder == null) return delta;
                        var fieldName = storage.Field.Name.Value;
                        if (ReferenceEquals(storage.Owner, owner.Owner) &&
                            (storage.Owner != null || ReferenceEquals(storage.File, owner.File)))
                            return delta with { NativeField = fieldName };
                        // Relocated companion extension storage lives in a file
                        // facade. Reuse its existing property-storage link for
                        // const/lateinit; ordinary storage only needs it when
                        // at least one annotation can be read from the field.
                        if (storage.Owner != null || storage.File.FileClass.OrDefault() is not { Length: > 0 } facade ||
                            storage.Field.Vis.OrDefault() != "private" || !storage.Field.Static.OrDefault())
                            return site;
                        var getter = owner.Definition;
                        if (!HasMarker(getter.Attrs.OrEmpty(), AKPropertyStorage))
                            StampPropertyStorage(getter, facade, fieldName);
                        else if (ReadCarrierItem(getter.Attrs.OrEmpty(), AKPropertyStorage, "owner", IrMessagePack.ReadString) != facade ||
                            ReadCarrierItem(getter.Attrs.OrEmpty(), AKPropertyStorage, "field", IrMessagePack.ReadString) != fieldName)
                            return site;
                        return delta;
                    }
                    return owner.Row(site) is { } row
                        ? Minimize(site, row.Attributes, row.Kind, row.Kind == HandleKind.MethodDefinition
                            ? site.Site == "setter" ? owner.Setter : owner.Definition : null) : site;
                }).ToArray() };
            }
            records.RemoveAll(record => record.Classifier != null && record.Sites.Length == 0 && record.AnnotationDependencyVisibility == null);
            if (records.Count != 0 || file.DeclarationAnnotations.HasValue)
                file.DeclarationAnnotations = records.ToArray();
            foreach (var field in file.Fields.OrEmpty().Concat(file.Types.OrEmpty().SelectMany(type => type.Fields.OrEmpty())))
            {
                field.AnnotationBackingGetter = default;
                field.AnnotationBackingRole = default;
            }
        }
    }

    static (BirFieldDeclaration Field, IBirTypeDeclaration Owner)? FieldPropertyRow(BirFileDeclaration file, SourceClassifier property,
        ILookup<(string Package, string Path), IBirTypeDeclaration> types)
    {
        BirFieldDeclaration[] fields;
        BirPropertyDeclaration[] properties;
        IBirTypeDeclaration owner = null;
        if (property.OwnerPath.Length == 0)
        {
            if (file.FileClass.OrDefault() is not { } facade ||
                facade[..Math.Max(0, facade.LastIndexOf('.'))] != property.PackageName) return null;
            fields = file.Fields.OrEmpty();
            properties = file.Properties.OrEmpty();
        }
        else
        {
            if (types[(property.PackageName, string.Join('.', property.OwnerPath))].Take(2).ToArray() is not [var type]) return null;
            owner = type;
            fields = type.Fields.OrEmpty();
            properties = type.Properties.OrEmpty();
        }
        // A receiverless field-backed property is projected with its exact
        // FieldDef name, unless an actual Property row owns that name.
        if (properties.Any(candidate => candidate.Name.OrDefault() == property.Name)) return null;
        return fields.Where(field => field.Name.OrDefault() == property.Name &&
            field.Vis.OrDefault("public") is "public" or "protected" or "protectedInternal" &&
            !field.CompanionReceiver.HasValue &&
            !HasMarker(field.Attrs.OrEmpty(), AKCompanionExt)).Take(2).ToArray() is [var field] ? (field, owner) : null;
    }

    static (BirAttribute[] Attributes, HandleKind Kind)? TypeRow(IBirTypeDeclaration type, SourceAnnotationSite site,
        IReadOnlyDictionary<object, NullableRepresentationFrame> frames, PendingTypeVariance typeVariance)
    {
        switch (site.Site)
        {
            case "typeParameter":
                NullableRepresentationFrame frame = null;
                if (typeVariance?.TryGetFrame(type, out frame) != true && HasFrame(type.Attrs.OrEmpty(), AKSupertypes))
                {
                    if (frames == null || !frames.TryGetValue(type, out frame)) return null;
                }
                var own = type.TypeParams.OrEmpty();
                var captured = type.CapturedTypeParams.OrEmpty().Length;
                return NativeAnnotationValues.ClassTypeParameter(site.Index.Value, captured + own.Length, captured, frame) is { } slot
                    ? (own[slot.Physical - captured].Attrs.OrEmpty(), HandleKind.GenericParameter) : null;
            case "enumEntry" when type is BirEnumDefinition enumeration:
                var entry = enumeration.Entries.OrEmpty().SingleOrDefault(value => value.Name.OrDefault() == site.Name);
                return entry == null ? null : (entry.Attrs.OrEmpty(), HandleKind.FieldDefinition);
            default: return null;
        }
    }

    static SourceAnnotationSite MinimizeSite(SourceAnnotationSite source, SourceAnnotation[] native,
        (SourceExternalAnnotationRow Row, SourceAnnotation Annotation, bool CustomAttribute)[] external)
    {
        native ??= [];
        if (native.Length + external.Length == 0 || source.Annotations.Length == 0) return source;
        var used = new bool[native.Length];
        var usedExternal = new bool[external.Length];
        var order = new int[source.Annotations.Length];
        var remainder = new List<SourceAnnotation>();
        var externalRows = new List<SourceExternalAnnotationRow>();
        List<SourceAnnotationArgumentOrder> argumentOrders = null;
        for (var i = 0; i < order.Length; ++i)
        {
            var application = source.Annotations[i];
            var index = 0;
            int[] permutation = null;
            while (index < native.Length && (used[index] || !SourceMetadataDataEquality.Equal(application, native[index]))) ++index;
            if (index == native.Length)
            {
                index = 0;
                while (index < native.Length &&
                    (used[index] || !TryNativeArgumentPermutation(application, native[index], out permutation))) ++index;
            }
            if (index != native.Length)
            {
                order[i] = index;
                used[index] = true;
                if (permutation != null) (argumentOrders ??= []).Add(new(i, permutation));
                continue;
            }
            var other = 0;
            SourceExternalAnnotationRow selected = null;
            while (other < external.Length &&
                (usedExternal[other] || (selected = MatchExternalApplication(application, external[other])) == null)) ++other;
            if (other == external.Length)
            {
                other = 0;
                while (other < external.Length && (usedExternal[other] || !external[other].CustomAttribute ||
                    !TryNativeArgumentPermutation(application, external[other].Annotation, out permutation))) ++other;
                if (other < external.Length) selected = external[other].Row;
            }
            if (other == external.Length) { order[i] = -1; remainder.Add(application); }
            else
            {
                order[i] = -2;
                usedExternal[other] = true;
                externalRows.Add(selected);
                if (permutation != null) (argumentOrders ??= []).Add(new(i, permutation));
            }
        }
        return remainder.Count == order.Length ? source : source with {
            Annotations = remainder.ToArray(), NativeOrder = order,
            NativeExternal = externalRows.Count == 0 ? null : externalRows.ToArray(),
            NativeArgumentOrders = argumentOrders?.ToArray(),
        };
    }

    static bool TryNativeArgumentPermutation(SourceAnnotation source, SourceAnnotation native, out int[] permutation)
    {
        permutation = null;
        if (source.Arguments.Length < 2 || source.Arguments.Length != native.Arguments.Length ||
            !SourceMetadataDataEquality.Equal(source.Classifier, native.Classifier)) return false;
        var indices = new Dictionary<string, int>(native.Arguments.Length, StringComparer.Ordinal);
        for (var index = 0; index < native.Arguments.Length; index++)
            if (!indices.TryAdd(native.Arguments[index].Name, index)) return false;

        var order = new int[source.Arguments.Length];
        for (var index = 0; index < order.Length; index++)
        {
            var argument = source.Arguments[index];
            if (!indices.Remove(argument.Name, out var physical) ||
                !SourceMetadataDataEquality.Equal(argument, native.Arguments[physical])) return false;
            order[index] = physical;
        }
        permutation = order;
        return true;
    }

    static SourceExternalAnnotationRow MatchExternalApplication(SourceAnnotation source,
        (SourceExternalAnnotationRow Row, SourceAnnotation Annotation, bool CustomAttribute) native)
    {
        if (SourceMetadataDataEquality.Equal(source, native.Annotation)) return native.Row;
        if (native.Row.PseudoArgumentOrder is not { } names || source.Arguments.Length != names.Length)
            return null;

        // The descriptor has a physical operand order. Kotlin can name the
        // constructor argument too, so keep the order of all explicit operands.
        var arguments = new SourceAnnotationArgument[names.Length];
        var sourceOrder = new string[names.Length];
        for (var i = 0; i < names.Length; i++)
        {
            var name = source.Arguments[i].Name;
            var index = Array.IndexOf(names, name);
            if (index < 0) return null;
            arguments[i] = native.Annotation.Arguments[index];
            sourceOrder[i] = name;
        }
        return sourceOrder.Distinct(StringComparer.Ordinal).Count() == names.Length &&
            SourceMetadataDataEquality.Equal(source, native.Annotation with { Arguments = arguments })
            ? native.Row with { PseudoArgumentOrder = sourceOrder } : null;
    }

    sealed record NativeAnnotationDefinition(SourceClassifier Classifier, BirClassDefinition Type);

    static NativeAnnotationValues.EnumDefinition NativeEnum(BirEnumDefinition type, SourceClassifier classifier)
    {
        var underlying = type.Underlying.OrDefault() is TypeNode.Fqn nominal ? nominal.Name : "System.Int32";
        var storage = NativeAnnotationValues.EnumStorage(underlying);
        if (storage == SignatureTypeCode.Invalid) return null;
        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var literal in type.Entries.OrEmpty())
        {
            var physical = literal.PhysicalValue.HasValue && literal.Underlying.HasValue
                ? literal.Underlying.Value == underlying ? literal.PhysicalValue.Value : null
                : storage == SignatureTypeCode.Int32 && literal.Ordinal.HasValue
                    ? literal.Ordinal.Value.ToString(CultureInfo.InvariantCulture) : null;
            if (physical == null || !entries.TryAdd(physical, literal.Name.Value)) return null;
        }
        return new(classifier, storage, entries);
    }

    static SourceAnnotation[] NativeApplications(BirAttribute[] attributes,
        IReadOnlyDictionary<string, NativeAnnotationDefinition> annotations, HandleKind owner,
        Func<TypeNode, NativeAnnotationValues.Slot> slot, Func<TypeNode, SourceAnnotationValue.ClassValue> typeToken,
        out bool candidate)
    {
        candidate = false;
        if (annotations.Count == 0 || attributes.Length == 0) return [];
        var native = new List<SourceAnnotation>();
        var complete = true;
        foreach (var attribute in attributes)
        {
            if (attribute.AttrExternal.OrDefault() || attribute.NamedArgs.OrEmpty().Length != 0 ||
                attribute.Attr.OrDefault() is not TypeNode.Fqn annotation ||
                !NativeAnnotationValues.HasCustomAttributeRow(owner, annotation.Name) ||
                !annotations.TryGetValue(annotation.Name, out var definition)) continue;
            candidate = true;
            var parameters = definition.Type.Ctors.Value[0].Params.OrEmpty();
            var arguments = attribute.Args.OrEmpty();
            if (arguments.Length != parameters.Length ||
                !parameters.Select(parameter => slot(parameter.Type.Value))
                    .SequenceEqual(attribute.ArgTypes.OrEmpty().Select(slot)))
            { complete = false; continue; }
            var values = new SourceAnnotationArgument[parameters.Length];
            var index = 0;
            for (; index < parameters.Length; ++index)
            {
                var parameter = parameters[index];
                var value = NativeAnnotationValue(slot(parameter.Type.Value),
                    TypedCirProjection.ProjectAttributeArgument(arguments[index]), slot, typeToken);
                if (value == null || parameter.Name.OrDefault() is not { Length: > 0 } name) break;
                values[index] = new(name, value);
            }
            if (index == parameters.Length) native.Add(new(definition.Classifier, values));
            else complete = false;
        }
        return complete ? native.ToArray() : null;
    }

    sealed record NativeStorageSite(BirFieldDeclaration Field, IBirTypeDeclaration Owner, BirFileDeclaration File);

    sealed record NativeCallableSite(BirAttribute[] Method, BirParameter[] Parameters, BirTypeParameter[] TypeParameters,
        BirPropertyDeclaration Property = null, BirFunctionDeclaration Setter = null, bool Accessor = false, bool Inner = false,
        NullableRepresentationFrame Frame = null, NativeStorageSite[] Storage = null, BirFunctionDeclaration Definition = null,
        IBirTypeDeclaration Owner = null, BirFileDeclaration File = null)
    {
        internal NativeStorageSite StorageRow(string role)
        {
            if (role is not ("field" or "delegate") || Storage == null) return null;
            return Storage.Where(site => site.Field.AnnotationBackingRole.OrDefault() == role)
                .Take(2).ToArray() is [var match] ? match : null;
        }

        internal (BirAttribute[] Attributes, HandleKind Kind)? Row(SourceAnnotationSite site)
        {
            switch (site.Site)
            {
                case "declaration" when Property != null: return (Property.Attrs.OrEmpty(), HandleKind.PropertyDefinition);
                case "declaration" when !Accessor:
                case "getter" when Accessor: return (Method, HandleKind.MethodDefinition);
                case "setter" when Setter != null: return (Setter.Attrs.OrEmpty(), HandleKind.MethodDefinition);
                case "typeParameter" when !Accessor && (!HasFrame(Method, AKDeclarationIdentity) ||
                    Frame != null && site.Index is int index && (uint)index < (uint)Frame.SourceArity &&
                    Frame.SourcePosition(index) == index):
                    return TypeParameters.ElementAtOrDefault(site.Index.Value) is { } type
                        ? (type.Attrs.OrEmpty(), HandleKind.GenericParameter) : null;
                case "valueParameter" when !Accessor:
                case "contextParameter" when !Accessor:
                case "receiver" when !Accessor:
                    return Parameter(site, Parameters, Method, Inner);
                case "setterParameter" when Setter != null:
                    var parameters = SemanticAnnotationParameters(Setter.Params.OrEmpty(), Setter.Attrs.OrEmpty(), false);
                    return parameters.LastOrDefault() is { } value ? (value.Attrs.OrEmpty(), HandleKind.Parameter) : null;
                default: return null;
            }
        }
    }

    static (BirAttribute[] Attributes, HandleKind Kind)? Parameter(SourceAnnotationSite site, BirParameter[] parameters,
        BirAttribute[] method, bool inner)
    {
        var selected = SemanticAnnotationParameters(parameters, method, inner).Where(parameter => site.Site switch {
            "receiver" => HasMarker(parameter.Attrs.OrEmpty(), AKExtReceiver),
            "contextParameter" => HasMarker(parameter.Attrs.OrEmpty(), AKCtxParam),
            _ => !HasMarker(parameter.Attrs.OrEmpty(), AKExtReceiver) && !HasMarker(parameter.Attrs.OrEmpty(), AKCtxParam),
        }).ElementAtOrDefault(site.Index ?? 0);
        return selected == null ? null : (selected.Attrs.OrEmpty(), HandleKind.Parameter);
    }

    static IEnumerable<BirParameter> SemanticAnnotationParameters(BirParameter[] parameters, BirAttribute[] method, bool inner)
    {
        var start = inner ? 1 : 0;
        var witnesses = ReadCarrierItem(method, AKDeclarationIdentity, "nullableWitness",
            static (ref MessagePackReader reader) => reader.ReadArrayHeader());
        return parameters.Skip(start).Take(parameters.Length - start - witnesses);
    }

    static Dictionary<string, NativeCallableSite> NativeCallableSites(IReadOnlyList<BirFileDeclaration> files,
        IReadOnlySet<string> wanted, IReadOnlyDictionary<object, NullableRepresentationFrame> frames)
    {
        var result = new Dictionary<string, NativeCallableSite>(StringComparer.Ordinal);
        var ambiguous = new HashSet<string>(StringComparer.Ordinal);
        var storage = files.SelectMany(file => Fields(file, null, file.Fields.OrEmpty())
            .Concat(file.Types.OrEmpty().SelectMany(type => Fields(file, type, type.Fields.OrEmpty()))))
            .ToLookup(site => site.Field.AnnotationBackingGetter.Value, StringComparer.Ordinal);
        foreach (var file in files)
        {
            Collect(file, file.Methods.OrEmpty(), file.Properties.OrEmpty(), [], false, null);
            foreach (var type in file.Types.OrEmpty())
                Collect(file, type.Methods.OrEmpty(), type.Properties.OrEmpty(), type.Ctors.OrEmpty(),
                    HasMarker(type.Attrs.OrEmpty(), AKInner), type);
        }
        return result;

        IEnumerable<NativeStorageSite> Fields(BirFileDeclaration file, IBirTypeDeclaration type, BirFieldDeclaration[] fields) =>
            fields.Where(field => field.AnnotationBackingGetter.HasValue && wanted.Contains(field.AnnotationBackingGetter.Value) &&
                fields.Count(candidate => candidate.Name.OrDefault() == field.Name.OrDefault()) == 1)
                .Select(field => new NativeStorageSite(field, type, file));

        string WantedIdentity(BirAttribute[] attributes) =>
            ReadCarrierItem(attributes, AKDeclarationIdentity, "id", IrMessagePack.ReadString) is { } id &&
            wanted.Contains(id) && !ambiguous.Contains(id) ? id : null;

        void Add(string id, NativeCallableSite site)
        {
            if (result.TryAdd(id, site)) return;
            ambiguous.Add(id);
            result.Remove(id);
        }

        void Collect(BirFileDeclaration file, BirFunctionDeclaration[] methods, BirPropertyDeclaration[] properties,
            BirConstructor[] constructors, bool inner, IBirTypeDeclaration declaring)
        {
            foreach (var method in methods)
            {
                var attributes = method.Attrs.OrEmpty();
                if (WantedIdentity(attributes) is not { } id) continue;
                var matches = properties.Where(property => property.Get.OrDefault() == method.Name.OrDefault() &&
                    ReferenceEquals(AccessorFor(methods, property, true), method)).Take(2).ToArray();
                var property = matches.Length == 1 ? matches[0] : null;
                var accessor = matches.Length != 0 || method.PropertyAccessor.HasValue || method.EventProperty.HasValue ||
                    attributes.Any(attr => attr.Attr.OrDefault() is TypeNode.Fqn { Name: AKPropertyAccessor });
                Add(id, new(attributes, method.Params.OrEmpty(), method.TypeParams.OrEmpty(),
                    property, property == null ? null : AccessorFor(methods, property, false), accessor,
                    // Extension cores keep the source getter identity but
                    // do not own a CLR Property row or its accessor marker.
                    Frame: frames?.GetValueOrDefault(method), Storage: storage[id].ToArray(),
                    Definition: method, Owner: declaring, File: file));
            }
            foreach (var constructor in constructors)
                if (WantedIdentity(constructor.Attrs.OrEmpty()) is { } id)
                    Add(id, new(constructor.Attrs.OrEmpty(), constructor.Params.OrEmpty(), [], Inner: inner));
        }
    }

    static BirFunctionDeclaration AccessorFor(BirFunctionDeclaration[] methods, BirPropertyDeclaration property, bool get)
    {
        var name = (get ? property.Get : property.Set).OrDefault();
        var signature = (get ? property.GetSig : property.SetSig).OrDefault();
        if (name == null || signature == null) return null;
        var arity = (get ? property.GetMethodArity : property.SetMethodArity).OrDefault();
        var result = (get ? property.GetRet : property.SetRet).OrDefault();
        // Compare the resolved CLR accessor descriptor, not the Kotlin name
        // or an inferred get_/set_ convention.
        var candidates = methods.Where(method => method.Name.OrDefault() == name &&
            method.TypeParams.OrEmpty().Length == arity && TypeNodeDataEquality.Equal(method.Ret.OrDefault(), result) &&
            method.Params.OrEmpty().Length == signature.Length &&
            method.Params.OrEmpty().Select(FunctionSignatureIdentity.SignatureType)
                .Zip(signature, (left, right) => TypeNodeDataEquality.Equal(left, right)).All(equal => equal)).Take(2).ToArray();
        return candidates.Length == 1 ? candidates[0] : null;
    }

    static bool HasMarker(IEnumerable<BirAttribute> attrs, string name) =>
        attrs.Any(attribute => attribute.Attr.OrDefault() is TypeNode.Fqn type && type.Name == name);

    static bool HasFrame(IEnumerable<BirAttribute> attrs, string carrier) =>
        ReadCarrierItem(attrs, carrier, NullableRepresentationFrame.MetadataKey, static (ref MessagePackReader _) => true);

    delegate T CarrierItemReader<T>(ref MessagePackReader reader);

    static T ReadCarrierItem<T>(IEnumerable<BirAttribute> attributes, string carrier, string key, CarrierItemReader<T> read)
    {
        // StampIdentity has already attached the semantic identity to the
        // final MethodDef. Read that fact rather than matching source names.
        foreach (var attribute in attributes)
        {
            if (attribute.Attr.OrDefault() is not TypeNode.Fqn type || type.Name != carrier ||
                attribute.Args.OrEmpty() is not [_, BirOpaqueBytes { Bytes.HasValue: true } body]) continue;
            var reader = new MessagePackReader(body.Bytes.Value);
            var count = reader.ReadMapHeader();
            for (var i = 0; i < count; ++i)
            {
                if (reader.ReadString() == key) return read(ref reader);
                reader.Skip();
            }
        }
        return default;
    }

    static SourceAnnotationValue NativeAnnotationValue(NativeAnnotationValues.Slot slot, A argument,
        Func<TypeNode, NativeAnnotationValues.Slot> slotFor, Func<TypeNode, SourceAnnotationValue.ClassValue> typeToken)
    {
        if (!slot.Array) return Element(argument);
        if (argument is not A.ArrayValue array) return null;
        var values = array.Elems.Select(Element).ToArray();
        return values.All(value => value != null) ? new SourceAnnotationValue.ArrayValue(false, values) : null;

        SourceAnnotationValue Element(A item)
        {
            if (slot.Element is SignatureTypeCode.Object or NativeAnnotationValues.ClassToken)
                return item is A.TypeValue { Type: { } token } ? typeToken(token) : null;
            if (slot.Enum is not { } enumeration) return NativeAnnotationValues.Scalar(slot.Element, ScalarAttributeValue(item));
            if (item is not A.EnumValue { Type: { } type } value || slotFor(type).Enum != enumeration) return null;
            var physical = value.PhysicalValue != null && value.Underlying != null
                ? NativeAnnotationValues.EnumStorage(value.Underlying) == enumeration.Storage ? value.PhysicalValue : null
                : enumeration.Storage == SignatureTypeCode.Int32 ? value.Ordinal?.ToString(CultureInfo.InvariantCulture) : null;
            return physical == null ? null : enumeration.Value(physical);
        }
    }

    static Dictionary<IBirTypeDeclaration, SourceClassifier> NativeTypeSites(ILookup<string, IBirTypeDeclaration> types)
    {
        var result = new Dictionary<IBirTypeDeclaration, SourceClassifier>(ReferenceEqualityComparer.Instance);
        foreach (var group in types)
            if (group.Take(2).Count() == 1) NativeTypeClassifier(types, group.Single(), result);
        return result;
    }

    static SourceClassifier NativeTypeClassifier(ILookup<string, IBirTypeDeclaration> types, IBirTypeDeclaration type,
        Dictionary<IBirTypeDeclaration, SourceClassifier> paths,
        IReadOnlyDictionary<IBirTypeDeclaration, string> staticOwners = null)
    {
        if (paths.TryGetValue(type, out var known)) return known;
        var attributes = type.Attrs.OrEmpty();
        if (!HasMarker(attributes, KotlinTypeAbiAttribute) || HasMarker(attributes, AKStaticCarrier) ||
            HasMarker(attributes, AKCompanion) || HasMarker(attributes, RuntimeCompanionAttribute))
            return null;
        var name = type.Name.Value;
        var split = name.LastIndexOf('.');
        var simple = name[(split + 1)..];
        SourceClassifier path;
        if (type.NestedIn.OrDefault() is { } parentName)
        {
            // A linked declaration can be nested in a published static
            // carrier. Follow its recorded owner, never its generated name.
            if (types[parentName].Take(2).ToArray() is not [var parent]) return null;
            if (HasMarker(parent.Attrs.OrEmpty(), AKStaticCarrier) &&
                staticOwners?.GetValueOrDefault(parent) is { } ownerName)
            {
                if (types[ownerName].Take(2).ToArray() is not [var owner]) return null;
                parent = owner;
            }
            if (NativeTypeClassifier(types, parent, paths, staticOwners) is not { } enclosing) return null;
            path = new(enclosing.PackageName, enclosing.OwnerPath.Append(enclosing.Name).ToArray(), simple);
        }
        else path = new(split < 0 ? "" : name[..split], [], simple);
        paths.Add(type, path);
        return path;
    }

    static object ScalarAttributeValue(A value) => value switch
    {
        A.BooleanValue item => item.Value,
        A.CharValue item => (char)item.Value,
        A.Int8Value item => item.Value,
        A.UInt8Value item => item.Value,
        A.Int16Value item => item.Value,
        A.UInt16Value item => item.Value,
        A.Int32Value item => item.Value,
        A.UInt32Value item => item.Value,
        A.Int64Value item => item.Value,
        A.UInt64Value item => item.Value,
        A.Float32Value item => BitConverter.Int32BitsToSingle(item.Bits),
        A.Float64Value item => BitConverter.Int64BitsToDouble(item.Bits),
        A.TextValue item => item.Value,
        _ => null,
    };
}
