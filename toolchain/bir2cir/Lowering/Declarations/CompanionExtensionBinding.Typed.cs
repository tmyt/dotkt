using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class CompanionExtensionBinding
{
    sealed class ExtensionGroup
    {
        internal readonly List<BirFunctionDeclaration> Functions = new();
        internal readonly List<BirFunctionDeclaration> Accessors = new();
        internal readonly List<BirFieldDeclaration> Fields = new();
    }
    sealed class PropertyParts
    {
        internal string SourceName;
        internal BirFunctionDeclaration Getter, Setter;
        internal BirFieldDeclaration Field;
    }

    public static LocalIndex Apply(IReadOnlyList<BirFileDeclaration> roots, ReferenceMetadataIndex refs,
        SourceDeclarationSignatures signatures, NullableWitnessDemand witnesses)
    {
        var bindings = new Dictionary<string, Binding>(StringComparer.Ordinal);
        var staticMethods = new List<StaticMethodPair>();
        var wrappers = new List<WrapperMethodPair>();
        ExtensionMarker marker = null;
        var localTypes = roots.SelectMany(root => root.Types.OrEmpty()).Where(type => type.Name.HasValue)
            .ToDictionary(type => type.Name.Value, StringComparer.Ordinal);
        foreach (var root in roots)
        {
            var owner = root.FileClass.OrDefault()
                ?? throw new InvalidOperationException("BIR file has no fileClass while binding companion extensions");
            var groups = new Dictionary<string, ExtensionGroup>(StringComparer.Ordinal);
            ExtensionGroup Group(TypeNode receiver)
            {
                var key = TypeNode.ToJson(receiver);
                if (!groups.TryGetValue(key, out var group)) groups[key] = group = new ExtensionGroup();
                return group;
            }
            var retained = new List<BirFunctionDeclaration>();
            foreach (var method in root.Methods.OrEmpty())
            {
                if (method.CompanionReceiver.HasValue && method.CompanionMemberKind.OrDefault() == "function"
                    && method.Mods.OrDefault()?.Suspend.OrDefault() != true)
                    Group(method.CompanionReceiver.Value).Functions.Add(method);
                else if (method.CompanionReceiver.HasValue && method.CompanionMemberKind.OrDefault() is "get" or "set"
                    && !method.Params.OrEmpty().Any(parameter => parameter.Mods.OrDefault()?.Context.OrDefault() == true))
                    Group(method.CompanionReceiver.Value).Accessors.Add(method);
                else { BindDeclaration(owner, method, bindings); retained.Add(method); }
            }
            if (root.Methods.HasValue) root.Methods = retained.ToArray();
            foreach (var field in root.Fields.OrEmpty())
            {
                if (!field.CompanionReceiver.HasValue) continue;
                var receiver = field.CompanionReceiver.Value;
                if (field.CompanionMemberKind.Value == "storage")
                    PrepareStorage(field, TypeNode.ToJson(receiver));
                else
                    Group(receiver).Fields.Add(field);
            }
            foreach (var (receiver, group) in groups)
            {
                marker ??= new ExtensionMarker(refs.RuntimeCapabilities.ExtensionMarkerConstructor());
                MaterializeCSharp14Members(root, owner, receiver, group, bindings, localTypes, refs, marker, staticMethods, wrappers);
            }
        }
        MaterializeExtensionIndexers(roots, localTypes, refs, signatures, witnesses, ref marker);
        foreach (var root in roots) RewriteUses(root, bindings, refs);
        return new LocalIndex(bindings, marker is { Constructor: null }, staticMethods, wrappers);
    }

    static void BindDeclaration(string owner, BirFunctionDeclaration declaration, Dictionary<string, Binding> bindings)
    {
        var (receiver, name, kind) = (declaration.CompanionReceiver, declaration.CompanionSourceName, declaration.CompanionMemberKind);
        if (!receiver.HasValue) return;
        var sourceName = name.OrDefault() ?? throw new InvalidOperationException("companion extension declaration has no source name");
        var memberKind = kind.OrDefault();
        ValidateKind(memberKind);
        var encodedReceiver = TypeNode.ToJson(receiver.Value);
        var physicalRoot = PhysicalRoot(encodedReceiver, sourceName);
        var physicalName = memberKind is "get" or "set" ? KotlinPropertyAccessors.PhysicalName(physicalRoot, memberKind) : physicalRoot;
        // Only a declaration with an identity can be selected by a use.
        var key = DeclarationKeyOf(declaration.DeclarationId.OrDefault());
        if (key != null) AddBinding(bindings, key, new Binding(physicalName, new TypeNode.Fqn(owner)), owner, sourceName);
        declaration.Name = physicalName;
    }

    static void MaterializeCSharp14Members(BirFileDeclaration root, string semanticOwner, string receiver,
        ExtensionGroup declarations, Dictionary<string, Binding> bindings,
        IReadOnlyDictionary<string, IBirTypeDeclaration> localTypes, ReferenceMetadataIndex refs, ExtensionMarker markerAttribute,
        List<StaticMethodPair> staticMethods, List<WrapperMethodPair> wrappers)
    {
        var movedProperties = new Dictionary<string, BirPropertyDeclaration>(StringComparer.Ordinal);
        if (declarations.Accessors.Count != 0)
        {
            var moved = declarations.Accessors.Select(accessor => accessor.PropertyAssociation.OrDefault()
                ?? throw new InvalidOperationException("companion-extension accessor has no property association")).ToHashSet(StringComparer.Ordinal);
            if (!root.Properties.HasValue) throw new InvalidOperationException("BIR file has no property declarations");
            foreach (var property in root.Properties.Value)
                if (property.PropertyAssociation.HasValue && moved.Contains(property.PropertyAssociation.Value))
                    movedProperties.Add(property.PropertyAssociation.Value, property);
            root.Properties = root.Properties.Value.Where(property => !property.PropertyAssociation.HasValue
                || !moved.Contains(property.PropertyAssociation.Value)).ToArray();
        }
        var receiverType = ReceiverHead(TypeNode.Parse(receiver))
            ?? throw new InvalidOperationException("companion extension receiver is not a classifier type: " + receiver);
        var classifier = receiverType.Name;
        var scoped = receiverType.DeclarationAssembly != null;
        var alias = scoped ? null : refs.DeclaredClrAlias(receiverType);
        var physicalClassifier = classifier;
        if (!scoped && alias == null && !localTypes.ContainsKey(classifier)
            && refs.TryExactPhysicalTypeName(classifier, refs.OwnerArity(classifier), out var exact))
            physicalClassifier = exact ?? throw new InvalidOperationException($"ambiguous CLR metadata identity for companion-extension receiver '{classifier}'");
        var graphKey = semanticOwner + "\u001f" + ReceiverIdentity(receiverType);
        var containerName = semanticOwner + "$extensions$" + StableId(graphKey).ToLowerInvariant();
        var groupSimple = "<G>$" + StableId("group\u001f" + graphKey);
        var markerSimple = "<M>$" + StableId("marker\u001f" + graphKey);
        var parameters = scoped ? refs.SelectedOwnerTypeParametersInPhysicalFrame(receiverType)
            : ReceiverTypeParameters(classifier, localTypes, refs);
        var frame = (scoped ? refs.OwnerRepresentationFrame(receiverType) : localTypes.TryGetValue(classifier, out var definition)
                ? NullableRepresentationViews.TypeFacts((BirGraphValue)definition)?.NullableFrame
                : refs.Vocabulary.NullableFrames.GetValueOrDefault(classifier))
            ?? new NullableRepresentationFrame(parameters.Length, Array.Empty<int>());
        var physicalParameters = PhysicalReceiverTypeParameters(parameters);
        var arity = parameters.Length;
        var arguments = arity == 0 ? null
            : Enumerable.Range(0, arity).Select(index => (TypeNode)new TypeNode.Tv("type", index)).ToArray();
        // The marker consumes the selected physical application as a whole. A generic Kotlin
        // receiver can project to a non-generic CLR classifier without changing the group's own frame.
        var markerReceiver = scoped ? ReferenceMetadataIndex.ClrDefinitionType(refs.ResolveSelectedType(receiverType)) with { Args = arguments }
            : alias != null ? refs.BindAliasTarget(
                BirTypeLowering.PhysicalHead(classifier, alias.Name, arguments, selectedFrame: frame, references: refs), alias)
            : arity == 0 ? TypeNode.Parse(receiver) : new TypeNode.Fqn(physicalClassifier, arguments);
        var implementations = new List<BirFunctionDeclaration>();
        var signatures = new List<BirFunctionDeclaration>();
        var properties = new List<BirPropertyDeclaration>();
        MethodDefinitionIdentity AddWrapper(BirFunctionDeclaration core, BirFunctionDeclaration signature, string name, string coreName)
        {
            if (arity == 0) return null;
            var wrapper = WrapperImplementation(core, name, coreName, containerName, parameters, frame);
            implementations.Add(wrapper);
            var selected = RuntimeMethodDefinitions.IdentityOf(wrapper);
            wrappers.Add(new(RuntimeMethodDefinitions.IdentityOf(signature), selected, arity));
            return selected;
        }
        foreach (var declaration in declarations.Functions)
        {
            var name = declaration.CompanionSourceName.OrDefault()
                ?? throw new InvalidOperationException("companion extension declaration has no source name");
            var coreName = arity == 0 ? name : CoreName("function", name);
            if (declaration.DeclarationId.OrDefault() is { } functionId)
                AddBinding(bindings, DeclarationKey(functionId), new Binding(coreName, new TypeNode.Fqn(containerName)), semanticOwner, name);
            var signature = Signature(refs, declaration, name, markerAttribute.Apply(markerSimple), specialName: false);
            signatures.Add(signature);
            declaration.Name = coreName;
            RemoveCompanionFacts(declaration);
            implementations.Add(declaration);
            var wrapper = AddWrapper(declaration, signature, name, coreName);
            if (declaration.DeclarationId.OrDefault() is { } implementationId)
                staticMethods.Add(new(implementationId, RuntimeMethodDefinitions.IdentityOf(signature), wrapper, arity));
        }
        var partsByAssociation = new Dictionary<string, PropertyParts>(StringComparer.Ordinal);
        foreach (var accessor in declarations.Accessors)
        {
            var name = accessor.CompanionSourceName.OrDefault()
                ?? throw new InvalidOperationException("companion extension accessor has no source name");
            var association = accessor.PropertyAssociation.Value;
            if (!partsByAssociation.TryGetValue(association, out var parts))
                partsByAssociation.Add(association, parts = new PropertyParts { SourceName = name });
            if (accessor.CompanionMemberKind.OrDefault() == "get")
            {
                if (parts.Getter != null) throw new InvalidOperationException($"duplicate companion-extension getter '{semanticOwner}.{name}'");
                parts.Getter = accessor;
            }
            else
            {
                if (parts.Setter != null) throw new InvalidOperationException($"duplicate companion-extension setter '{semanticOwner}.{name}'");
                parts.Setter = accessor;
            }
        }
        foreach (var field in declarations.Fields)
        {
            var name = field.CompanionSourceName.OrDefault()
                ?? throw new InvalidOperationException("companion extension field has no source name");
            partsByAssociation.Add(field.PropertyAssociation.Value, new PropertyParts { SourceName = name, Field = field });
        }
        foreach (var (association, parts) in partsByAssociation)
        {
            if (parts.Field != null) MaterializeFieldBackedProperty(parts, semanticOwner, receiver);
            if (parts.Getter == null) throw new InvalidOperationException($"companion-extension property '{semanticOwner}.{parts.SourceName}' has no getter");
            var valueType = TypeNode.ToJson(parts.Getter.Ret.Value);
            var getterName = parts.Getter.ExplicitClrName.OrDefault() ?? KotlinPropertyAccessors.PhysicalName(parts.SourceName, "get");
            var setterName = parts.Setter?.ExplicitClrName.OrDefault() ?? KotlinPropertyAccessors.PhysicalName(parts.SourceName, "set");
            var getCore = arity == 0 ? getterName : CoreName("get", parts.SourceName);
            var setCore = arity == 0 ? setterName : CoreName("set", parts.SourceName);
            BindAccessor(bindings, parts, parts.Getter, "get", new Binding(getCore, new TypeNode.Fqn(containerName), valueType,
                parts.Getter.DeclarationId.OrDefault()), semanticOwner);
            PrepareImplementationAccessor(parts.Getter, getCore, implementations);
            var getterSignature = Signature(refs, parts.Getter, getterName, markerAttribute.Apply(markerSimple), specialName: true);
            AddWrapper(parts.Getter, getterSignature, getterName, getCore);
            BirFunctionDeclaration setterSignature = null;
            if (parts.Setter != null)
            {
                BindAccessor(bindings, parts, parts.Setter, "set", new Binding(setCore, new TypeNode.Fqn(containerName), valueType,
                    parts.Setter.DeclarationId.OrDefault()), semanticOwner);
                PrepareImplementationAccessor(parts.Setter, setCore, implementations);
                setterSignature = Signature(refs, parts.Setter, setterName, markerAttribute.Apply(markerSimple), specialName: true);
                AddWrapper(parts.Setter, setterSignature, setterName, setCore);
            }
            // The marker group's PropertyDef must follow the allocated signature
            // MethodDefs, not the tentative C# extension spellings above.
            getterSignature.PropertyAssociation = association;
            if (setterSignature != null) setterSignature.PropertyAssociation = association;
            signatures.Add(getterSignature);
            if (setterSignature != null) signatures.Add(setterSignature);
            var sourceAttributes = parts.Field?.CompanionPropertyAttrs.OrEmpty()
                ?? movedProperties[association].Attrs.OrEmpty();
            if (parts.Field != null) parts.Field.CompanionPropertyAttrs = default;
            var property = new BirPropertyDeclaration {
                Name = parts.SourceName, PropertyAssociation = association,
                KotlinAccessors = setterSignature == null ? new[] { "get" } : new[] { "get", "set" },
                Type = BirGraphValue.CopyType(parts.Getter.Ret.Value),
                Attrs = sourceAttributes.Append(markerAttribute.Apply(markerSimple)).ToArray(),
            };
            properties.Add(property);
        }
        PublishExtensionGroup(root, containerName, groupSimple, markerSimple, markerReceiver, physicalParameters,
            implementations, signatures, properties, refs);
    }

    static void PublishExtensionGroup(BirFileDeclaration root, string containerName, string groupSimple,
        string markerSimple, TypeNode markerReceiver, BirTypeParameter[] physicalParameters,
        List<BirFunctionDeclaration> implementations, List<BirFunctionDeclaration> signatures,
        List<BirPropertyDeclaration> properties, ReferenceMetadataIndex refs, string defaultMember = null)
    {
        var groupName = containerName + "." + groupSimple;
        var markerName = groupName + "." + markerSimple;
        var arity = physicalParameters.Length;
        var container = Shell(containerName, abstractType: true);
        container.BeforeFieldInit = true; container.Methods = implementations.ToArray(); container.Attrs = new[] { ExtensionAttribute() };
        var group = Shell(groupName, abstractType: false);
        group.Abstract = default; group.NestedIn = containerName; group.SpecialName = true;
        // Roslyn omits constructors on this sealed, non-abstract metadata shell.
        // PersistedAssemblyBuilder would synthesize a public default constructor
        // outside the reference-stubbing path, so declare an inaccessible stub.
        group.Ctors = new[] { new BirConstructor {
            Vis = "private", Params = Array.Empty<BirParameter>(), Body = ThrowStubBody(refs),
        } };
        group.Methods = signatures.ToArray(); group.Properties = properties.ToArray();
        group.Attrs = defaultMember == null ? new[] { ExtensionAttribute() } : new[] {
            ExtensionAttribute(), Attribute("System.Reflection.DefaultMemberAttribute", new BirAttributeLiteral {
                Value = new BirLiteral.TextLiteral(defaultMember), Type = new TypeNode.Fqn("System.String"),
            }),
        };
        if (arity != 0) group.TypeParams = physicalParameters.Select(parameter => (BirTypeParameter)parameter.DeepClone()).ToArray();
        var marker = Shell(markerName, abstractType: true);
        marker.NestedIn = groupName; marker.SpecialName = true; marker.Properties = default;
        marker.Methods = new[] { new BirFunctionDeclaration {
            Name = "<Extension>$", Static = true, Override = false, Virtual = false, Abstract = false,
            SpecialName = true, Generated = true, _physicalDeclarationSignature = true, Vis = "public",
            Params = new[] { new BirParameter { Name = "", Type = markerReceiver } },
            Ret = new TypeNode.Fqn("void"), Body = Array.Empty<IBirStatement>(), Attrs = Array.Empty<BirAttribute>(),
        } };
        if (arity != 0) marker.CapturedTypeParams = physicalParameters.Select(parameter => (BirTypeParameter)parameter.DeepClone()).ToArray();
        root.Types = root.Types.OrEmpty().Concat(new IBirTypeDeclaration[] { container, group, marker }).ToArray();
    }

    static BirClassDefinition Shell(string name, bool abstractType) => new() {
        Name = name, Kind = "class", Vis = "public", Abstract = abstractType, Final = true, Generated = true,
        Interfaces = Array.Empty<TypeNode>(), Fields = Array.Empty<BirFieldDeclaration>(), Methods = Array.Empty<BirFunctionDeclaration>(),
        Properties = Array.Empty<BirPropertyDeclaration>(), Ctors = Array.Empty<BirConstructor>(), Attrs = Array.Empty<BirAttribute>(),
    };

    // An accessor is selected by its own declaration; the storage of a field-backed property is selected by its
    // source field in that accessor's role, and a storage use becomes a call of that accessor.
    static void BindAccessor(Dictionary<string, Binding> bindings, PropertyParts parts, BirFunctionDeclaration accessor,
        string role, Binding binding, string owner)
    {
        if (accessor.DeclarationId.OrDefault() is { } id) AddBinding(bindings, DeclarationKey(id), binding, owner, parts.SourceName);
        if (parts.Field?.SourceFieldId.OrDefault() is { } field)
            AddBinding(bindings, StorageKey(field, role), binding, owner, parts.SourceName);
    }

    static void AddBinding(Dictionary<string, Binding> bindings, string key, Binding binding, string owner, string name)
    {
        if (bindings.TryGetValue(key, out var prior) && prior != binding)
            throw new InvalidOperationException($"inconsistent companion-extension physical identity for '{owner}.{name}'");
        bindings[key] = binding;
    }
}
