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

    sealed record Operator(bool Set, bool Historical, string LinkageName, TypeNode[] Indexes, bool[] Varargs, TypeNode Value);
    sealed record Accessor(Operator Source, BirFunctionDeclaration Method, TypeNode[] Indexes, TypeNode Value);
    sealed record AccessorChoices(Accessor Original, Accessor Surface, bool NominalView);
    sealed record Indexer(Accessor Get, Accessor Set)
    {
        internal Accessor Contract => Get ?? Set;
    }
    readonly Dictionary<string, Operator> operators = new(StringComparer.Ordinal);
    readonly Dictionary<MethodDefinitionIdentity, (MethodDefinitionIdentity Surface, bool NominalView)> publicMethods = new();

    internal void SelectPublicMethod(IBirTypeDeclaration owner, BirFunctionDeclaration source, BirFunctionDeclaration facade, bool nominalView)
    {
        if (owner != null && facade.Vis.OrDefault() is null or "public" && source.DeclarationId.OrDefault() is { } id
            && operators.ContainsKey(id))
            publicMethods.Add(RuntimeMethodDefinitions.IdentityOf(source), (RuntimeMethodDefinitions.IdentityOf(facade), nominalView));
    }

    internal static MemberIndexerProjection Capture(IReadOnlyList<BirFileDeclaration> roots, SourceDeclarationSignatures signatures)
    {
        var result = new MemberIndexerProjection();
        foreach (var owner in roots.SelectMany(file => file.Types.OrEmpty()))
        foreach (var method in owner.Methods.OrEmpty())
        {
            // Authored and historical operators have the same published naming
            // rule. Their source identity survives physical facade selection.
            if (method.Mods.OrDefault() is not { } mods || !mods.Operator.OrDefault() || mods.Suspend.OrDefault()
                || mods.InlineOnly.OrDefault() || method.Static.OrDefault() || method.Generated.OrDefault()
                || method.FakeOverride.OrDefault()
                || method.Vis.OrDefault() is not (null or "public") || method.TypeParams.OrEmpty().Length != 0
                || method.DeclarationSourceName.OrDefault() is not ("get" or "set")
                || method.DeclarationId.OrDefault() is not { } id) continue;
            var set = method.DeclarationSourceName.Value == "set";
            var parameters = method.Params.OrEmpty();
            var indexCount = parameters.Length - (set ? 1 : 0);
            if (indexCount <= 0 || parameters.Any(parameter => parameter.Mods.OrDefault() is { } parameterMods &&
                (parameterMods.ExtensionReceiver.OrDefault() || parameterMods.Context.OrDefault()))) continue;
            if (!signatures.TryGetValue(id, out var signature) || set && !SignatureValueTypes.IsUnitOrVoid(signature.Return)) continue;
            var suffix = signatures.Overloads.Method(method).Suffix("member-indexer", owner.Name.Value);
            var linkageName = (set ? "set_" : "get_") + SyntheticDefault + "$" + suffix;
            result.operators.Add(id, new(set, method.VersionOverload.HasValue, linkageName, signature.Parameters.Take(indexCount).ToArray(),
                parameters.Take(indexCount).Select(p => p.Mods.OrDefault()?.Vararg.OrDefault() == true).ToArray(),
                set ? signature.Parameters[^1] : signature.Return));
        }
        return result;
    }

    internal void Publish(IReadOnlyList<BirFileDeclaration> roots, ReferenceMetadataIndex refs, bool referenceBuild)
    {
        if (operators.Count == 0) return;
        var owners = roots.SelectMany(file => file.Types.OrEmpty()).ToDictionary(owner => owner.Name.Value);
        var candidates = new Dictionary<string, AccessorChoices[]>(StringComparer.Ordinal);
        foreach (var (name, owner) in owners)
        {
            // Native value/enum projections do not necessarily retain an
            // instance dispatch MethodDef of the original Kotlin type.
            if (owner.Kind.OrDefault() is not ("class" or "interface")) continue;
            var methods = owner.Methods.OrEmpty();
            var definitions = methods.Where(m => m.LocalMethodDefinition != null).ToDictionary(m => m.LocalMethodDefinition);
            var accessors = methods.Select(m => Select(m, definitions)).OfType<AccessorChoices>().ToArray();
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
            var publishProperties = declaredDefault == null || !string.IsNullOrEmpty(defaultMember);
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

            var forwarders = new Dictionary<(Operator Source, string Signature), BirFunctionDeclaration>();
            var propertiesToAdd = new List<BirPropertyDeclaration>();
            var self = new TypeNode.Fqn(name, TypeParameterFrame.Count(owner) == 0 ? null :
                Enumerable.Range(0, TypeParameterFrame.Count(owner)).Select(i => (TypeNode)new TypeNode.Tv("type", i)).ToArray());

            // Pair the source operators before a facade can change a key and
            // split the same source contract into two CLR properties.
            var setters = candidates[name].Where(a => a.Surface.Source.Set).ToArray();
            var paired = new HashSet<MethodDefinitionIdentity>();
            var coupledSetters = new List<(Accessor Setter, Accessor Getter)>();
            var indexers = new List<Indexer>();
            foreach (var getter in candidates[name].Where(a => !a.Surface.Source.Set))
            {
                var matching = setters.Where(a => SourceCompatible(getter.Surface.Source, a.Surface.Source)).ToArray();
                foreach (var setter in matching) paired.Add(RuntimeMethodDefinitions.IdentityOf(setter.Surface.Method));
                var writable = matching.Select(setter => SelectSetter(getter, setter)).OfType<Accessor>().ToArray();
                coupledSetters.AddRange(writable.Select(setter => (setter, getter.Surface)));
                indexers.Add(new(getter.Surface, UniquePreferred(writable, setter => setter.Source.Historical)));
            }
            foreach (var setter in setters)
                if (!paired.Contains(RuntimeMethodDefinitions.IdentityOf(setter.Surface.Method)))
                    indexers.Add(new(null, setter.Surface));

            // Prefer a getter as before, then an authored accessor over a
            // historical forwarder in the same role. C# cannot disambiguate
            // by return type or optional modifiers; do not break a tie.
            foreach (var group in indexers.GroupBy(indexer => Key(indexer.Contract.Indexes)))
            {
                if (!publishProperties || occupied.Contains((defaultMember, group.Key))) continue;
                // An explicit Kotlin declaration on the join can resolve
                // competing unrelated interface slots. Do not mistake two
                // paths to the same inherited declaration for competition.
                if (inheritedIndexes.TryGetValue(group.Key, out var supers) &&
                    (owner is not BirInterfaceDefinition || !CompetingInterfaces(supers))) continue;
                var indexer = UniquePreferred(group, p => (p.Get == null, p.Contract.Source.Historical));
                if (indexer == null) continue;
                var (get, set) = indexer;
                var selected = indexer.Contract;
                var read = get == null ? null : Forward(get);
                var write = set == null ? null : Forward(set, get);
                propertiesToAdd.Add(new() {
                    Name = defaultMember, Type = selected.Value, IndexParameters = selected.Indexes,
                    NullableFlags = get == null ? set.Method.Params.Value[^1].NullableFlags : get.Method.RetNullableFlags,
                    RoundtripMetadataPending = true,
                    SelectedPropertyAccessors = new(read == null ? null : RuntimeMethodDefinitions.IdentityOf(read),
                        write == null ? null : RuntimeMethodDefinitions.IdentityOf(write)),
                });
            }
            // Compiled C# calls the forwarder, not the PropertyDef. Retain
            // each source slot even if it no longer wins the C# projection,
            // including a setter signature adapted to a compatible getter.
            foreach (var accessor in candidates[name]) Forward(accessor.Surface);
            foreach (var (setter, getter) in coupledSetters) Forward(setter, getter);
            owner.Methods = owner.Methods.OrEmpty().Concat(forwarders.Values).ToArray();
            if (propertiesToAdd.Count != 0)
            {
                if (declaredDefault == null) owner.Attrs = owner.Attrs.OrEmpty().Append(DefaultMemberAttribute(defaultMember, refs)).ToArray();
                owner.Properties = owner.Properties.OrEmpty().Concat(propertiesToAdd).ToArray();
            }

            BirFunctionDeclaration Forward(Accessor accessor, Accessor getter = null)
            {
                var target = accessor.Method;
                var targetSignature = target.Params.Value.Select(FunctionSignatureIdentity.SignatureType).ToArray();
                TypeNode[] signature = accessor.Source.Set ? [.. accessor.Indexes, accessor.Value] : accessor.Indexes;
                var result = RequiredModifiers(target.Ret.Value);
                var key = (accessor.Source, DeclarationIdentityBinding.PhysicalSignature(0, signature, result, refs));
                if (forwarders.TryGetValue(key, out var existing)) return existing;
                var parameters = target.Params.Value.Select((p, i) => new BirParameter {
                    Name = p.Name, Type = signature[i],
                    NullableFlags = getter == null || SamePropertySlot(signature[i], targetSignature[i]) ? p.NullableFlags
                        : i < getter.Indexes.Length ? getter.Method.Params.Value[i].NullableFlags : getter.Method.RetNullableFlags,
                    RoundtripMetadataPending = true,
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
                    Name = accessor.Source.LinkageName, Vis = "public", Abstract = false, Generated = true, SpecialName = true,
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
                forwarders.Add(key, method);
                return method;
            }
        }

        bool CompetingInterfaces(IEnumerable<TypeNode.Fqn> ancestors)
        {
            var owners = ancestors.DistinctBy(SupertypeGraph.TypeKey).ToArray();
            return owners.Count(candidate => !owners.Any(other => other != candidate &&
                SupertypeGraph.Reaches(other, candidate, hierarchy, refs, linkedDefinitions: true))) > 1;
        }

        AccessorChoices Select(BirFunctionDeclaration method, Dictionary<MethodDefinitionIdentity, BirFunctionDeclaration> definitions)
        {
            var identity = method.RoundtripDeclarationIdentity.OrDefault()?.DeclarationId.OrDefault();
            if (identity == null || !operators.TryGetValue(identity, out var source)) return null;
            var selected = method;
            var nominalView = false;
            if (method.LocalMethodDefinition is { } original && publicMethods.TryGetValue(original, out var view))
            {
                selected = definitions[view.Surface];
                nominalView = view.NominalView;
            }
            if (selected.Vis.OrDefault() is not (null or "public") || Shape(source, selected) is not { } published) return null;
            return new(ReferenceEquals(method, selected) ? published : Shape(source, method), published, nominalView);
        }

        static Accessor Shape(Operator source, BirFunctionDeclaration method)
        {
            if (method.Static.OrDefault() || method.TypeParams.OrEmpty().Length != 0
                || method.Params.OrEmpty().Length != source.Indexes.Length + (source.Set ? 1 : 0)
                || SignatureValueTypes.IsVoid(method.Ret.Value) != source.Set) return null;
            var parameters = method.Params.Value.Select(p => RequiredModifiers(FunctionSignatureIdentity.SignatureType(p))).ToArray();
            // C# indexers do not support managed-reference index parameters.
            var indexes = parameters.Take(source.Indexes.Length).ToArray();
            if (indexes.Any(p => SignatureValueTypes.Of(p) is TypeNode.ByRef)) return null;
            return new(source, method, indexes, source.Set ? parameters[^1] : RequiredModifiers(method.Ret.Value));
        }

        static bool SourceCompatible(Operator get, Operator set) => get.Varargs.SequenceEqual(set.Varargs)
            && get.Indexes.Zip(set.Indexes, TypeNodeDataEquality.Equal).All(equal => equal)
            && TypeNodeDataEquality.Equal(get.Value, set.Value);

        bool SameContract(Accessor get, Accessor set) => get.Indexes.Zip(set.Indexes, SamePropertySlot).All(equal => equal)
            && SamePropertySlot(get.Value, set.Value);

        Accessor SelectSetter(AccessorChoices getter, AccessorChoices setter)
        {
            var surface = getter.Surface;
            if (SameContract(surface, setter.Surface)) return setter.Surface;
            var raw = setter.Original;
            if (raw == null) return null;
            if (SameContract(surface, raw)) return raw;
            // The getter's contract is stable when a setter appears. A raw
            // setter may accept it only by identity or a proven reference
            // upcast, never by reversing a callback or user conversion.
            if (!getter.NominalView || getter.Original == null || !SameContract(getter.Original, raw)) return null;
            return raw with { Indexes = surface.Indexes, Value = surface.Value };
        }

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

    static T UniquePreferred<T, TPriority>(IEnumerable<T> choices, Func<T, TPriority> priority) where T : class =>
        choices.GroupBy(priority).MinBy(group => group.Key)?.Take(2).ToArray() is [var only] ? only : null;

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
