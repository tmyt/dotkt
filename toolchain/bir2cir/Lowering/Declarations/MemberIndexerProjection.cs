using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// An indexed property is a CLR view of ordinary Kotlin functions. It neither
// changes their MethodDefs nor participates in selecting their override slots.
sealed class MemberIndexerProjection
{
    const string DefaultMember = "System.Reflection.DefaultMemberAttribute";
    // Angle brackets cannot be spelled in even a backticked Kotlin identifier.
    const string SyntheticDefault = "<Item>";

    sealed record Operator(bool Set, TypeNode[] Indexes, bool[] Varargs, TypeNode Value);
    sealed record Accessor(Operator Source, BirFunctionDeclaration Method, TypeNode[] Indexes, TypeNode Value);
    readonly Dictionary<string, Operator> operators = new(StringComparer.Ordinal);
    readonly Dictionary<MethodDefinitionIdentity, MethodDefinitionIdentity> publicMethods = new();

    internal void SelectPublicMethod(IBirTypeDeclaration owner, BirFunctionDeclaration source, BirFunctionDeclaration facade)
    {
        if (owner != null && facade.Vis.OrDefault() is null or "public" && source.DeclarationId.OrDefault() is { } id
            && operators.ContainsKey(id))
            publicMethods.Add(RuntimeMethodDefinitions.IdentityOf(source), RuntimeMethodDefinitions.IdentityOf(facade));
    }

    internal static MemberIndexerProjection Capture(IReadOnlyList<BirFileDeclaration> roots, SourceDeclarationSignatures signatures)
    {
        var result = new MemberIndexerProjection();
        foreach (var owner in roots.SelectMany(file => file.Types.OrEmpty()))
        foreach (var method in owner.Methods.OrEmpty())
        {
            if (method.Mods.OrDefault() is not { } mods || !mods.Operator.OrDefault() || mods.Suspend.OrDefault()
                || mods.InlineOnly.OrDefault() || method.Static.OrDefault() || method.Generated.OrDefault()
                || method.FakeOverride.OrDefault() || method.VersionOverload.OrDefault()
                || method.Vis.OrDefault() is not (null or "public") || method.TypeParams.OrEmpty().Length != 0
                || method.DeclarationSourceName.OrDefault() is not ("get" or "set")
                || method.DeclarationId.OrDefault() is not { } id) continue;
            var set = method.DeclarationSourceName.Value == "set";
            var parameters = method.Params.OrEmpty();
            var indexCount = parameters.Length - (set ? 1 : 0);
            if (indexCount <= 0 || parameters.Any(parameter => parameter.Mods.OrDefault() is { } parameterMods &&
                (parameterMods.ExtensionReceiver.OrDefault() || parameterMods.Context.OrDefault()))) continue;
            if (!signatures.TryGetValue(id, out var signature) || set && !SignatureValueTypes.IsUnitOrVoid(signature.Return)) continue;
            result.operators.Add(id, new(set, signature.Parameters.Take(indexCount).ToArray(),
                parameters.Take(indexCount).Select(p => p.Mods.OrDefault()?.Vararg.OrDefault() == true).ToArray(),
                set ? signature.Parameters[^1] : signature.Return));
        }
        return result;
    }

    internal void Publish(IReadOnlyList<BirFileDeclaration> roots, ReferenceMetadataIndex refs, bool referenceBuild)
    {
        if (operators.Count == 0) return;
        var owners = roots.SelectMany(file => file.Types.OrEmpty()).ToDictionary(owner => owner.Name.Value);
        var candidates = new Dictionary<string, Accessor[]>(StringComparer.Ordinal);
        foreach (var (name, owner) in owners)
        {
            // Native value/enum projections do not necessarily retain an
            // instance dispatch MethodDef of the original Kotlin type.
            if (owner.Kind.OrDefault() is not ("class" or "interface")) continue;
            var methods = owner.Methods.OrEmpty();
            var definitions = methods.Where(m => m.LocalMethodDefinition != null).ToDictionary(m => m.LocalMethodDefinition);
            var accessors = methods.Select(m => Select(m, definitions)).OfType<Accessor>().ToArray();
            if (accessors.Length != 0) candidates.Add(name, accessors);
        }
        if (candidates.Count == 0) return;

        var hierarchy = SupertypeGraph.CollectSource(roots);
        var completed = new HashSet<string>(StringComparer.Ordinal);
        var native = new Dictionary<Type, (string Default, (string Name, TypeNode[] Indexes)[] Properties)>();
        foreach (var name in candidates.Keys) Complete(name);

        void Complete(string name)
        {
            if (!completed.Add(name)) return;
            var owner = owners[name];
            var inherited = SupertypeGraph.Reachable(hierarchy[name], hierarchy, refs,
                linkedDefinitions: true, includeInterfaces: owner is BirInterfaceDefinition).ToArray();
            var declaredDefault = DefaultAttribute(owner);
            var defaultMember = DefaultName(declaredDefault);
            // Retain even a deliberately empty authored attribute, without
            // publishing a second attribute or a malformed PropertyDef name.
            if (declaredDefault != null && string.IsNullOrEmpty(defaultMember)) return;
            var occupied = DeclaredIndexes(owner).Select(p => (p.Name, Key(p.Indexes))).ToHashSet();
            var inheritedIndexes = new Dictionary<string, List<TypeNode.Fqn>>(StringComparer.Ordinal);
            foreach (var (parent, _) in inherited)
            {
                string parentDefault;
                IEnumerable<(string Name, TypeNode[] Indexes)> properties;
                if (parent.DeclarationAssembly == null && owners.TryGetValue(parent.Name, out var local))
                {
                    if (candidates.ContainsKey(parent.Name)) Complete(parent.Name);
                    parentDefault = DefaultName(DefaultAttribute(local));
                    properties = DeclaredIndexes(local, publicOnly: true);
                }
                else if (refs.DefinitionOf(parent) is { } definition)
                    (parentDefault, properties) = NativeIndexes(definition);
                else continue;
                if (!string.IsNullOrEmpty(parentDefault)) defaultMember ??= parentDefault;
                // Do not shadow an inherited C# slot with an independent
                // projection. In particular, overriding only its getter
                // must not hide its inherited setter from a derived receiver.
                foreach (var property in properties)
                    if (property.Name == parentDefault)
                    {
                        var key = Key(property.Indexes.Select(t => SupertypeGraph.SubstOwnerTvs(t, parent.Args ?? [])));
                        if (!inheritedIndexes.TryGetValue(key, out var declaring)) inheritedIndexes.Add(key, declaring = []);
                        declaring.Add(parent);
                    }
            }
            defaultMember ??= SyntheticDefault;

            var declarations = new List<BirFunctionDeclaration>();
            var propertiesToAdd = new List<BirPropertyDeclaration>();
            var methodNames = owner.Methods.OrEmpty().Select(m => (m.Name.Value, MethodKey(m))).ToHashSet();
            var self = new TypeNode.Fqn(name, TypeParameterFrame.Count(owner) == 0 ? null :
                Enumerable.Range(0, TypeParameterFrame.Count(owner)).Select(i => (TypeNode)new TypeNode.Tv("type", i)).ToArray());

            // C# cannot disambiguate a PropertyDef by return type or optional
            // modifiers. Keep ambiguous methods callable without adding a property.
            foreach (var group in candidates[name].GroupBy(accessor => Key(accessor.Indexes)))
            {
                if (occupied.Contains((defaultMember, group.Key))) continue;
                // An explicit Kotlin declaration on the join can resolve
                // competing unrelated interface slots. Do not mistake two
                // paths to the same inherited declaration for competition.
                if (inheritedIndexes.TryGetValue(group.Key, out var supers) &&
                    (owner is not BirInterfaceDefinition || !CompetingInterfaces(supers))) continue;
                var gets = group.Where(a => !a.Source.Set).Take(2).ToArray();
                if (gets.Length > 1) continue;
                var get = gets.SingleOrDefault();
                var sets = group.Where(a => a.Source.Set && (get == null || Compatible(get, a))).Take(2).ToArray();
                var set = sets.Length == 1 ? sets[0] : null;
                var selected = get ?? set;
                if (selected == null) continue;
                var read = get == null ? null : Forward(get);
                var write = set == null ? null : Forward(set);
                propertiesToAdd.Add(new() {
                    Name = defaultMember, Type = selected.Value, IndexParameters = selected.Indexes,
                    NullableFlags = get == null ? set.Method.Params.Value[^1].NullableFlags : get.Method.RetNullableFlags,
                    RoundtripMetadataPending = true,
                    SelectedPropertyAccessors = new(read == null ? null : RuntimeMethodDefinitions.IdentityOf(read),
                        write == null ? null : RuntimeMethodDefinitions.IdentityOf(write)),
                });
            }
            if (propertiesToAdd.Count == 0) return;
            if (declaredDefault == null) owner.Attrs = owner.Attrs.OrEmpty().Append(DefaultMemberAttribute(defaultMember, refs)).ToArray();
            owner.Methods = owner.Methods.OrEmpty().Concat(declarations).ToArray();
            owner.Properties = owner.Properties.OrEmpty().Concat(propertiesToAdd).ToArray();

            BirFunctionDeclaration Forward(Accessor accessor)
            {
                var target = accessor.Method;
                // MethodSemantics does not require get_Item/set_Item. Reserve
                // those ordinary CLR names for user methods and unindexed Item
                // properties. Only an exact collision with the synthetic slot
                // can displace its ABI name; never rename an existing method.
                var stem = (accessor.Source.Set ? "set_" : "get_") + SyntheticDefault;
                var methodName = stem;
                var targetSignature = target.Params.Value.Select(FunctionSignatureIdentity.SignatureType).ToArray();
                var result = RequiredModifiers(target.Ret.Value);
                var key = DeclarationIdentityBinding.PhysicalSignature(0, targetSignature.Select(RequiredModifiers), result, refs);
                for (var suffix = 1; !methodNames.Add((methodName, key)); suffix++) methodName = stem + "$" + suffix;
                var parameters = target.Params.Value.Select((p, i) => new BirParameter {
                    Name = p.Name, Type = RequiredModifiers(targetSignature[i]),
                    NullableFlags = p.NullableFlags, RoundtripMetadataPending = true,
                    Attrs = ClrGenericScalarFacades.SurfaceAttributes(p.Attrs),
                    Default = p.Default.OrDefault() is BirConstant constant ? (BirConstant)constant.DeepClone() : default(OptionalField<IBirExpression>),
                    Mods = i < accessor.Source.Varargs.Length && accessor.Source.Varargs[i]
                        ? new BirModifiers { Vararg = true } : default(OptionalField<BirModifiers>),
                }).ToArray();
                var call = new BirCallInstance {
                    Target = BirInstanceTarget.Lowered(self), Method = target.Name, Recv = new BirThis(),
                    LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(target),
                    Sig = targetSignature, Ret = result, CalleeRet = target.Ret,
                    Args = parameters.Select(p => (IBirExpression)new BirLocal { Binding = p.Binding }).ToArray(),
                    Virtual = target.Virtual.OrDefault() || target.Override.OrDefault() || target.Abstract.OrDefault()
                        || target.RequiresClrOverride.OrDefault(),
                };
                var method = new BirFunctionDeclaration {
                    Name = methodName, Vis = "public", Abstract = false, Generated = true, SpecialName = true,
                    // Like C# indexers, a new overload hides by signature, not
                    // by name: differently typed base indexers remain visible.
                    HideBySig = true,
                    Params = parameters, Ret = result, RetNullableFlags = target.RetNullableFlags,
                    RoundtripMetadataPending = true,
                    Attrs = ClrGenericScalarFacades.SurfaceAttributes(target.Attrs),
                    RetAttrs = ClrGenericScalarFacades.SurfaceAttributes(target.RetAttrs),
                    Body = referenceBuild ? RefBodySquash.LinkedThrowStubBody(refs)
                        : accessor.Source.Set ? [new BirExpressionStatement { Expr = call }, new BirReturn()]
                        : [new BirReturn { Value = call }],
                };
                declarations.Add(method);
                return method;
            }
        }

        bool CompetingInterfaces(IEnumerable<TypeNode.Fqn> ancestors)
        {
            var owners = ancestors.DistinctBy(SupertypeGraph.TypeKey).ToArray();
            return owners.Count(candidate => !owners.Any(other => other != candidate &&
                SupertypeGraph.Reaches(other, candidate, hierarchy, refs, linkedDefinitions: true))) > 1;
        }

        Accessor Select(BirFunctionDeclaration method, Dictionary<MethodDefinitionIdentity, BirFunctionDeclaration> definitions)
        {
            var identity = method.RoundtripDeclarationIdentity.OrDefault()?.DeclarationId.OrDefault();
            if (identity == null || !operators.TryGetValue(identity, out var source)) return null;
            if (method.LocalMethodDefinition is { } original && publicMethods.TryGetValue(original, out var surface))
                method = definitions[surface];
            if (method.Static.OrDefault() || method.Vis.OrDefault() is not (null or "public")
                || method.TypeParams.OrEmpty().Length != 0
                || method.Params.OrEmpty().Length != source.Indexes.Length + (source.Set ? 1 : 0)
                || SignatureValueTypes.IsVoid(method.Ret.Value) != source.Set) return null;
            var parameters = method.Params.Value.Select(p => RequiredModifiers(FunctionSignatureIdentity.SignatureType(p))).ToArray();
            // C# indexers do not support managed-reference index parameters.
            var indexes = parameters.Take(source.Indexes.Length).ToArray();
            if (indexes.Any(p => SignatureValueTypes.Of(p) is TypeNode.ByRef)) return null;
            return new(source, method, indexes, source.Set ? parameters[^1] : RequiredModifiers(method.Ret.Value));
        }

        bool Compatible(Accessor get, Accessor set) => get.Source.Varargs.SequenceEqual(set.Source.Varargs)
            && get.Source.Indexes.Zip(set.Source.Indexes, TypeNodeDataEquality.Equal).All(equal => equal)
            && TypeNodeDataEquality.Equal(get.Source.Value, set.Source.Value)
            && get.Indexes.Zip(set.Indexes, SamePropertySlot).All(equal => equal)
            && SamePropertySlot(get.Value, set.Value);

        // MethodDef optional modifiers can distinguish Kotlin overloads but
        // are not part of the common value contract required by MethodSemantics.
        bool SamePropertySlot(TypeNode left, TypeNode right) => Slot(RequiredModifiers(left)) == Slot(RequiredModifiers(right));
        static TypeNode RequiredModifiers(TypeNode type) => type switch {
            TypeNode.Mod { Req: false } modifier => RequiredModifiers(modifier.Of),
            TypeNode.Mod modifier => modifier with { Of = RequiredModifiers(modifier.Of) },
            _ => type,
        };

        (string Default, (string Name, TypeNode[] Indexes)[] Properties) NativeIndexes(Type type)
        {
            if (!native.TryGetValue(type, out var result))
            {
                var name = MetadataDeclaredMembers.DeclaredDefaultMemberName(type);
                var properties = name == null ? [] : MetadataDeclaredMembers.Properties(type)
                    .Where(p => p.Name == name && p.GetIndexParameters().Length > 0)
                    .Select(p => p.GetMethod is { IsPublic: true, IsStatic: false } get ? (p, get, false)
                        : p.SetMethod is { IsPublic: true, IsStatic: false } set ? (p, set, true) : default)
                    .Where(row => row.Item2 != null)
                    .Select(row => (row.p.Name, refs.LinkMethodSignature(row.Item2, required: true)
                        .Parameters.SkipLast(row.Item3 ? 1 : 0).ToArray())).ToArray();
                native.Add(type, result = (name, properties));
            }
            return result;
        }

        string Key(IEnumerable<TypeNode> indexes) => string.Join(";", indexes.Select(type => Slot(SignatureValueTypes.Of(type))));
        string Slot(TypeNode type) => DeclarationIdentityBinding.PhysicalPropertyTypeSignature(type, refs);
        string MethodKey(BirFunctionDeclaration method) => DeclarationIdentityBinding.PhysicalSignature(
            method.TypeParams.OrEmpty().Length, method.Params.OrEmpty().Select(FunctionSignatureIdentity.SignatureType),
            method.Ret.Value, refs);

        BirAttribute DefaultAttribute(IBirTypeDeclaration owner) => owner.Attrs.OrEmpty()
            .FirstOrDefault(attribute => attribute.Attr.OrDefault() is TypeNode.Fqn type && type.Name == DefaultMember
                && refs.DefinitionOf(type) == refs.CoreType(DefaultMember));

        static string DefaultName(BirAttribute attribute) => attribute?.Args.OrEmpty() switch {
            [BirAttributeLiteral { Value.Value: BirLiteral.TextLiteral text }] => text.Value,
            [BirConstant { Value.Value: BirLiteral.TextLiteral text }] => text.Value,
            _ => null,
        };

        static IEnumerable<(string Name, TypeNode[] Indexes)> DeclaredIndexes(IBirTypeDeclaration owner, bool publicOnly = false)
        {
            var visible = publicOnly ? owner.Methods.OrEmpty()
                .Where(m => m.LocalMethodDefinition != null && !m.Static.OrDefault() && m.Vis.OrDefault() is null or "public")
                .Select(m => m.LocalMethodDefinition).ToHashSet() : null;
            foreach (var p in owner.Properties.OrEmpty())
                if (p.IndexParameters.OrEmpty().Length > 0 && (!publicOnly || p.SelectedPropertyAccessors is { } accessors
                    && (visible.Contains(accessors.Get) || visible.Contains(accessors.Set))))
                    yield return (p.Name.Value, p.IndexParameters.Value);
        }
    }

    static BirAttribute DefaultMemberAttribute(string name, ReferenceMetadataIndex refs)
    {
        var attribute = ClrMemberResolution.CoreOwner(refs, DefaultMember);
        var text = ClrMemberResolution.CoreOwner(refs, "System.String");
        return new() {
            Attr = attribute, AttrExternal = true, AttrAssembly = attribute.Assembly, ArgTypes = new TypeNode[] { text },
            Args = new IBirAttributeValue[] { new BirAttributeLiteral { Type = text, Value = new BirLiteral.TextLiteral(name) } },
        };
    }
}
