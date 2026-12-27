using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class CompanionRepresentationLowering
{
    // Member substitution consumes physical singleton/member operands. No
    // semantic companion value may survive into that capability boundary.
    internal static void AssertNoCompanionValues(BirGraphValue root)
    {
        root.Visit(node => {
            if (node is BirCompanionValue value)
                throw new InvalidOperationException("companionValue survived CLR companion use binding: "
                    + "owner=" + (value.OwnerType.OrDefault() as TypeNode.Fqn)?.Name
                    + " semantic=" + (value.CompanionType.OrDefault() as TypeNode.Fqn)?.Name);
        });
    }

    public static LocalIndex Apply(IReadOnlyList<BirFileDeclaration> roots, ReferenceMetadataIndex references,
        bool publishRuntimeAliases = false, LocalClassifierNames classifiers = null)
    {
        var types = roots.SelectMany(root => root.Types.OrEmpty()).ToArray();
        var byName = types.ToDictionary(type => type.Name.Value, StringComparer.Ordinal);
        var associations = new List<Association>();
        var unplaced = types.OfType<BirClassDefinition>().Where(type => type.KotlinCompanion.HasValue
                && type.Name.OrDefault() != type.KotlinCompanion.Value.Owner.OrDefault())
            .ToDictionary(type => type.Name.Value, StringComparer.Ordinal);
        var placing = new HashSet<string>(StringComparer.Ordinal);
        IBirTypeDeclaration ResolveOwner(string name)
        {
            if (unplaced.TryGetValue(name, out var companion)) Place(name, companion);
            return byName.GetValueOrDefault(name);
        }
        void Place(string semanticName, BirClassDefinition companion)
        {
            if (!placing.Add(semanticName)) throw new InvalidOperationException($"cyclic Kotlin companion ownership for '{semanticName}'");
            var fact = companion.KotlinCompanion.Value;
            var ownerName = Required(fact.Owner.OrDefault(), "owner");
            var sourceName = Required(fact.Name.OrDefault(), "name");
            var visibility = Required(fact.Visibility.OrDefault(), "visibility");
            var suffixStart = semanticName.LastIndexOf(".<companion:", StringComparison.Ordinal);
            if (suffixStart < 0) throw new InvalidOperationException($"semantic companion '{semanticName}' has no declaration owner identity");
            var sourceOwner = semanticName[..suffixStart];
            var declarationOwnerName = classifiers?.Binding(sourceOwner) ?? sourceOwner;
            if (!byName.TryGetValue(declarationOwnerName, out var owner))
                throw new InvalidOperationException($"semantic companion '{ownerName}.{sourceName}' has no owner declaration");
            var physicalOwner = PhysicalMetadataName(owner, ResolveOwner);
            var hoisted = owner.CapturedTypeParams.OrEmpty().Length + owner.TypeParams.OrEmpty().Length != 0;
            var physicalParent = hoisted ? LocalTypeAccessPlacement.RequiredScope(owner, ResolveOwner) : owner.Name.Value;
            var physicalName = !hoisted ? sourceOwner + ".$" + sourceName
                : physicalParent == null ? physicalOwner.Replace('+', '$') + HoistedMarker + sourceName
                : NestedSidecarName(physicalParent, physicalOwner, sourceName, ResolveOwner);
            if (!byName.TryAdd(physicalName, companion))
                throw new InvalidOperationException($"reserved physical companion type identity '{physicalName}' is already declared");
            var constructor = companion.Ctors.OrEmpty().Single(ctor => ctor.Primary.OrDefault());
            var singleton = new BirFieldDeclaration {
                Name = "$INSTANCE", Type = new TypeNode.Fqn(physicalName), Static = true, ObjectSingleton = true,
                DeclarationId = DeclarationIdentityBinding.PhysicalOnlyId(semanticName, "companion-singleton"),
                ReadOnly = true, InitOnly = true, Init = new BirNew {
                    Type = new TypeNode.Fqn(physicalName), ArgTypes = Array.Empty<TypeNode>(), Args = Array.Empty<IBirExpression>(),
                    ConstructorDeclarationId = Required(constructor.DeclarationId.OrDefault(), "primary constructor identity"),
                },
            };
            var association = new Association(declarationOwnerName, ownerName, semanticName, sourceName, visibility,
                physicalName, physicalParent, singleton);
            if (owner is BirClassDefinition ownerClass) ownerClass.KotlinCompanion = default;
            Materialize(owner, companion, association, references);
            associations.Add(association);
            unplaced.Remove(semanticName);
            placing.Remove(semanticName);
        }
        foreach (var name in unplaced.Keys.ToArray()) ResolveOwner(name);
        foreach (var type in types)
            foreach (var field in type.Fields.OrEmpty())
                if (field.ObjectSingleton.OrDefault()) PublishInConstructor(type, field);
        // A bound stdlib declaration cannot stamp the actual type in a framework assembly.
        // Publish its exact native token and the very same carrier in the trusted stdlib instead.
        if (publishRuntimeAliases)
        {
            // Two exported declarations can erase to one token (e.g. Enum and Any).
            // The token then identifies neither declaration's singleton.
            var unique = types.Where(t => t.Vis.OrDefault() is not ("private" or "internal"))
                .Select(t => (Owner: t.Name.Value, Token: references.LocalAliasDefinitionToken(t)))
                .Where(alias => alias.Token != null).GroupBy(alias => alias.Token).Where(group => group.Count() == 1)
                .ToDictionary(group => group.Single().Owner, group => group.Key, StringComparer.Ordinal);
            var external = associations.Where(a => unique.ContainsKey(a.OwnerName)).Select(a =>
                RoundtripMetadata.TypeLink(references, RoundtripMetadata.RuntimeAliasedCompanionAttribute, unique[a.OwnerName], new TypeNode.Fqn(a.PhysicalName))).ToArray();
            if (external.Length != 0) roots[0].AssemblyAttrs = roots[0].AssemblyAttrs.OrEmpty().Concat(external).ToArray();
        }
        var moved = associations.Select(association => association.SemanticName).ToHashSet(StringComparer.Ordinal);
        foreach (var type in types)
            if (type.SemanticOwner.HasValue && moved.Contains(type.SemanticOwner.Value)
                && type.Vis.OrDefault() is "private" or "protected")
            {
                RoundtripMetadata.PreserveTypeVisibility(type);
                type.Vis = type.Vis.Value == "private" ? "internal" : "protectedInternal";
            }
        foreach (var root in roots) RewriteUses(root, associations);
        return new LocalIndex(associations);
    }

    // A Kotlin object is visible to reentrant reads from its own initializers. Pass the
    // selected slot from the type initializer, which may take the address of an initonly
    // field. The instance constructor publishes this after base construction, before
    // user code. Both ordinary objects and placed companions have the same contract.
    static void PublishInConstructor(IBirTypeDeclaration owner, BirFieldDeclaration field)
    {
        var create = (BirNew)field.Init.Value;
        var index = ClrMemberResolution.SelectedLocalConstructorIndex(owner,
            create.ConstructorDeclarationId.OrDefault(), create.LocalCtorIndex).Value;
        var ctor = owner.Ctors.Value[index];
        var type = field.Type.Value;
        var slot = new TypeNode.ByRef(type);
        var storage = LocalFieldDefinitions.Select(new BirStaticFieldGet {
            OwnerType = type, Name = field.Name, Sty = type,
        }, field);
        create.Args = new IBirExpression[] { storage };
        create.ArgTypes = new TypeNode[] { slot };
        var parameter = new BirParameter { Name = "dotkt$singleton", Type = slot };
        ctor.Params = new[] { parameter };
        ctor.Body = ctor.Body.OrEmpty().Prepend<IBirStatement>(new BirExpressionStatement {
            Expr = new BirByRefStore { Ptr = new BirLocal { Binding = parameter.Binding }, Elem = type, Value = new BirThis() },
        }).ToArray();
    }

    static string Required(string value, string key) => value
        ?? throw new InvalidOperationException($"malformed companion fact: '{key}' is required");

    static string PhysicalMetadataName(IBirTypeDeclaration type, Func<string, IBirTypeDeclaration> resolveOwner)
    {
        var name = type.Name.OrDefault() ?? throw new InvalidOperationException("companion owner has no physical name");
        var parentName = LocalTypeAccessPlacement.Parent(type);
        if (parentName == null) return name;
        var parent = resolveOwner(parentName);
        return (parent == null ? parentName : PhysicalMetadataName(parent, resolveOwner))
            + "+" + name[(name.LastIndexOf('.') + 1)..];
    }

    static string NestedSidecarName(string parent, string physicalOwner, string sourceName,
        Func<string, IBirTypeDeclaration> resolveOwner)
    {
        // Placement was already selected by the parent edge. Only the
        // carrier's reserved short name comes from its owner's relative path.
        var prefix = (resolveOwner(parent) is { } declaration ? PhysicalMetadataName(declaration, resolveOwner) : parent) + "+";
        var suffix = physicalOwner[prefix.Length..].Replace('+', '$');
        return parent + "." + suffix + HoistedMarker + sourceName;
    }

    static void Materialize(IBirTypeDeclaration owner, BirClassDefinition companion, Association association, ReferenceMetadataIndex references)
    {
        companion.Name = association.PhysicalName;
        companion.NestedIn = association.PhysicalParent == null ? default : OptionalField<string>.Of(association.PhysicalParent);
        companion.KotlinCompanion = default;
        companion.Vis = "public";
        companion.Generated = true;
        if (!companion.Mods.HasValue) companion.Mods = new BirModifiers();
        companion.Mods.Value.Object = true;
        companion.Fields = new[] { association.Singleton }.Concat(companion.Fields.OrEmpty()).ToArray();
        companion.CompanionCarrier = new BirCompanionCarrier {
            Owner = association.KotlinOwnerName, Name = association.SourceName, Visibility = association.Visibility,
        };
        owner.Attrs = owner.Attrs.OrEmpty().Append(RoundtripMetadata.TypeLink(references, RoundtripMetadata.RuntimeCompanionAttribute,
            new TypeNode.Fqn(association.PhysicalName))).ToArray();
        if (owner.Kind.OrDefault() == "enum") return;
        if (owner.Fields.OrEmpty().Any(field => field.Name.OrDefault() == association.SourceName))
            throw new InvalidOperationException($"companion value accessor '{association.OwnerName}.{association.SourceName}' collides with an existing field");
        owner.Fields = owner.Fields.OrEmpty().Append(new BirFieldDeclaration {
            Name = association.SourceName, Type = new TypeNode.Fqn(association.PhysicalName), Static = true,
            DeclarationId = DeclarationIdentityBinding.PhysicalOnlyId(association.SemanticName, "companion-value"),
            ReadOnly = true, InitOnly = true, Vis = association.Visibility,
            Init = SingletonLoad(association),
        }).ToArray();
    }

    static BirStaticFieldGet SingletonLoad(Association association)
    {
        var read = SingletonLoad(new TypeNode.Fqn(association.PhysicalName));
        read.Name = association.Singleton.Name;
        return LocalFieldDefinitions.Select(read, association.Singleton);
    }
    // The carrier classifier is the whole selection: its validated companion association, never a field
    // spelling, selects the singleton FieldDef when the load is bound.
    static BirStaticFieldGet SingletonLoad(TypeNode.Fqn owner) => new() {
        OwnerType = owner, Sty = owner, ObjectValue = true,
    };

    static void RewriteUses(BirGraphValue root, IReadOnlyList<Association> associations)
    {
        BirGraphValue Walk(BirGraphValue node)
        {
            if (node is IBirExecutablePayload) return node;
            foreach (var association in associations)
            {
                // An inline body can carry the selected singleton's classifier
                // but cannot serialize the local FieldDef occurrence.
                if (node is BirStaticFieldGet { LocalFieldDefinition: null } read && read.ObjectValue.OrDefault()
                    && read.OwnerType.OrDefault() is TypeNode.Fqn { DeclarationAssembly: null } carrier
                    && carrier.Name == association.PhysicalName)
                {
                    read.Name = association.Singleton.Name;
                    return LocalFieldDefinitions.Select(read, association.Singleton);
                }
                if (node is BirCompanionValue companionValue && companionValue.CompanionType.OrDefault() is TypeNode.Fqn { DeclarationAssembly: null } named
                    && named.Name == association.SemanticName) return SingletonLoad(association);
                var (owner, receiver) = node switch {
                    BirCallInstance value => (value.OwnerType.OrDefault(), value.Recv.OrDefault()),
                    BirFieldGet value => (value.OwnerType.OrDefault(), value.Recv.OrDefault()),
                    BirSetField value => (value.OwnerType.OrDefault(), value.Recv.OrDefault()),
                    BirFieldSetExpression value => (value.OwnerType.OrDefault(), value.Recv.OrDefault()),
                    BirLateinitGet value => (value.OwnerType.OrDefault(), value.Recv.OrDefault()),
                    BirNewBoundDelegate value => (value.OwnerType.OrDefault(), value.Recv.OrDefault()),
                    _ => (null, null),
                };
                if (owner is TypeNode.Fqn { DeclarationAssembly: null } selected && IsCompanionMemberOwner(selected.Name, association)
                    && receiver is BirCompanionValue receiverValue
                    && receiverValue.CompanionType.OrDefault() is TypeNode.Fqn { DeclarationAssembly: null } source
                    && source.Name == association.SemanticName)
                {
                    var physical = new TypeNode.Fqn(association.PhysicalName);
                    switch (node) {
                        case BirCallInstance value: value.Target = value.Target.WithOwnerType(physical); break;
                        case BirFieldGet value: value.OwnerType = physical; break;
                        case BirSetField value: value.OwnerType = physical; break;
                        case BirFieldSetExpression value: value.OwnerType = physical; break;
                        case BirLateinitGet value: value.OwnerType = physical; break;
                        case BirNewBoundDelegate value: value.OwnerType = physical; value.CalleeOwner = new TypeNode.Fqn(association.PhysicalName); break;
                    }
                }
                string Owner(string current) => current == association.SemanticName ? association.PhysicalName : current;
                switch (node) {
                    case IBirTypeDeclaration value when value.SemanticOwner.HasValue: value.SemanticOwner = Owner(value.SemanticOwner.Value); break;
                    case BirFunctionDeclaration value when value.SemanticOwner.HasValue: value.SemanticOwner = Owner(value.SemanticOwner.Value); break;
                    case BirClosureDefinition value when value.SemanticOwner.HasValue: value.SemanticOwner = Owner(value.SemanticOwner.Value); break;
                    case BirCallInline value when value.SemanticOwner.HasValue: value.SemanticOwner = Owner(value.SemanticOwner.Value); break;
                    case BirCallEvaluation value when value.SemanticOwner.HasValue: value.SemanticOwner = Owner(value.SemanticOwner.Value); break;
                }
                node.RewriteTypeFieldsInPlace(type => RewriteCompanionType(type, association));
            }
            node.VisitChildSlots(slot => slot.Replace(Walk(slot.Value)));
            return node;
        }
        Walk(root);
    }

    // Structural recursion over TypeNode data; the only representation decision
    // is the explicit semantic-to-physical association allocated above.
    static TypeNode RewriteCompanionType(TypeNode type, Association association) => MapCompanionTypes(type,
        named => named.DeclarationAssembly == null && named.Name == association.SemanticName
            ? new TypeNode.Fqn(association.PhysicalName) : named);

    static TypeNode MapCompanionTypes(TypeNode type, Func<TypeNode.Fqn, TypeNode> rewrite) => type switch {
        TypeNode.Fqn named => rewrite(named with { Args = named.Args?.Select(argument => MapCompanionTypes(argument, rewrite)).ToArray() }),
        TypeNode.Nullable value => value with { Of = MapCompanionTypes(value.Of, rewrite) },
        TypeNode.Oblivious value => value with { Of = MapCompanionTypes(value.Of, rewrite) },
        TypeNode.Projection value => value with { Of = MapCompanionTypes(value.Of, rewrite) },
        TypeNode.Array value => value with { Elem = MapCompanionTypes(value.Elem, rewrite) },
        TypeNode.ByRef value => value with { Of = MapCompanionTypes(value.Of, rewrite) },
        TypeNode.Ptr value => value with { Of = MapCompanionTypes(value.Of, rewrite) },
        TypeNode.Mod value => value with { M = MapCompanionTypes(value.M, rewrite), Of = MapCompanionTypes(value.Of, rewrite) },
        TypeNode.Fn value => value with {
            Ret = MapCompanionTypes(value.Ret, rewrite), Params = value.Params.Select(parameter => MapCompanionTypes(parameter, rewrite)).ToArray(),
            Recv = value.Recv == null ? null : MapCompanionTypes(value.Recv, rewrite),
            Ctx = value.Ctx?.Select(context => MapCompanionTypes(context, rewrite)).ToArray(),
        },
        TypeNode.FnPtr value => value with { Ret = MapCompanionTypes(value.Ret, rewrite),
            Params = value.Params.Select(parameter => MapCompanionTypes(parameter, rewrite)).ToArray() },
        _ => type,
    };
}
