using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class KotlinGenericScalarSlots
{
    sealed record ScalarConstructor(BirConstructor Declaration, TypeNode.Tv[] ErasedSlots);
    sealed record ConstructorForwarder(BirConstructor Target, TypeNode.Tv[] ErasedSlots, TypeNode[] Types, string Key);

    internal static (Action ProtectKotlinConstructors, IReadOnlyDictionary<string, TypeNode.Tv[]> ClrForwarders,
        IReadOnlyDictionary<FieldDefinitionIdentity, TypeNode> InitializerStorage)
        ProjectOwners(IReadOnlyList<BirFileDeclaration> roots, GenericRepresentationPolicy policy, ReferenceMetadataIndex refs)
    {
        var declarations = roots.SelectMany(file => file.Types.OrEmpty()).ToArray();
        var byOwner = declarations.Where(owner => owner.Name.HasValue)
            .ToDictionary(owner => owner.Name.Value, StringComparer.Ordinal);
        var plans = new List<ScalarConstructor>();
        var forwarders = new Dictionary<string, TypeNode.Tv[]>(StringComparer.Ordinal);
        var physical = new TypeNode.Fqn("object");
        var owners = declarations.OfType<BirClassDefinition>()
            .Where(owner => OwnsManagedAutoLayoutStorage(owner, policy, refs))
            .Select(owner => (Owner: owner, Scalar: OwnsScalarStorage(owner, policy, refs))).ToArray();
        var initializerStorage = ProjectStorage(roots, owners, policy, refs);
        foreach (var (owner, scalar) in owners)
        {
            if (!scalar) continue;
            foreach (var constructor in owner.Ctors.OrEmpty())
            {
                var parameters = constructor.Params.OrEmpty();
                var slots = parameters.Select(parameter => parameter.Type.OrDefault() as TypeNode.Tv).ToArray();
                if (!slots.Any(slot => slot != null)) continue;
                var visibility = constructor.RoundtripCallableVisibility.OrDefault() ?? constructor.Vis.OrDefault();
                plans.Add(new(constructor, slots));
                if ((visibility is null or "public" or "protected") && HasVisibleSourceOwner(owner))
                    forwarders.Add(constructor.DeclarationId.Value, slots);
                for (var index = 0; index < parameters.Length; index++)
                {
                    if (slots[index] is not { } variable) continue;
                    var parameter = parameters[index];
                    if (!parameter.KotlinType.HasValue) parameter.KotlinType = parameter.NullableGeneric.OrDefault() ?? variable;
                    parameter.Type = physical;
                }
            }
        }

        bool HasVisibleSourceOwner(IBirTypeDeclaration owner)
        {
            // Follow the source's enclosing declaration edge. CLR promotion
            // of a Kotlin-internal type is not public source visibility.
            while (true)
            {
                if (owner.Vis.OrDefault() is not (null or "public" or "protected")) return false;
                var enclosing = owner.SemanticOwner.OrDefault() ?? owner.NestedIn.OrDefault();
                if (enclosing == null) return true;
                if (!byOwner.TryGetValue(enclosing, out owner)) return false;
            }
        }

        return (ProtectKotlinConstructors, forwarders, initializerStorage);

        void ProtectKotlinConstructors()
        {
            foreach (var (declaration, slots) in plans)
            {
                var parameters = declaration.Params.Value;
                if (parameters.Length != slots.Length)
                    throw new InvalidOperationException("Scalar constructor parameter count changed during frame materialization");
                for (var index = 0; index < parameters.Length; index++)
                {
                    if (slots[index] == null) continue;
                    var parameter = parameters[index];
                    // Use the constructor's already-materialized nominal marker.
                    // The source declaration ID still selects this MethodDef, not
                    // the generated CLR overload. Every reference must keep this modreq.
                    parameter.Type = new TypeNode.Mod(true,
                        BirGraphValue.CopyType(parameter.NominalParameterSignatureIdentity.Value), parameter.Type.Value);
                }
            }
        }
    }

    internal static void PublishConstructorForwarders(IReadOnlyList<BirFileDeclaration> roots,
        IReadOnlyList<BirFileDeclaration> runtimeWitnesses, IReadOnlyDictionary<string, TypeNode.Tv[]> forwarders,
        ReferenceMetadataIndex refs, bool referenceBuild)
    {
        if (forwarders.Count == 0) return;
        // A reference build can retain classifiers that collapse in the runtime
        // image. Use the runtime collision witnesses as well as the actual graph;
        // never publish an entry that only looks unique in the reference form.
        var runtimeEntries = Owners(runtimeWitnesses).SelectMany(Unambiguous)
            .Select(draft => draft.Target.DeclarationId.Value).ToHashSet(StringComparer.Ordinal);
        foreach (var owner in Owners(roots))
        {
            var added = Unambiguous(owner).Where(draft => runtimeEntries.Contains(draft.Target.DeclarationId.Value))
                .Select(CreateForwarder).ToArray();
            if (added.Length != 0) owner.Ctors = owner.Ctors.Value.Concat(added).ToArray();
        }

        static IEnumerable<BirClassDefinition> Owners(IEnumerable<BirFileDeclaration> files) =>
            files.SelectMany(file => file.Types.OrEmpty()).OfType<BirClassDefinition>().Where(type => type.Ctors.HasValue);

        static TypeNode SurfaceType(TypeNode type)
        {
            // Modifiers allocated for a selected Kotlin declaration distinguish
            // MethodDefs, not source-callable CLR overloads. Do not export them.
            while (type is TypeNode.Mod modifier) type = modifier.Of;
            return type;
        }

        string Key(IEnumerable<TypeNode> types) => DeclarationIdentityBinding.PhysicalSignature(0,
            types.Select(SurfaceType), null, refs);

        IEnumerable<ConstructorForwarder> Unambiguous(BirClassDefinition owner)
        {
            var declarations = owner.Ctors.Value;
            var frame = owner.KotlinSupertypesPre.OrDefault()?.NullableFrame;
            var drafts = new List<ConstructorForwarder>();
            foreach (var target in declarations)
            {
                if (target.DeclarationId.OrDefault() is not { } id || !forwarders.TryGetValue(id, out var slots)) continue;
                var parameters = target.Params.OrEmpty();
                if (parameters.Length != slots.Length) continue;
                var types = parameters.Select((parameter, index) => slots[index] is { } variable
                    ? new TypeNode.Tv("type", frame?.SourcePosition(variable.I) ?? variable.I)
                    : SurfaceType(parameter.Type.Value)).ToArray();
                drafts.Add(new(target, slots, types, Key(types)));
            }
            if (drafts.Count == 0) return [];
            var existing = declarations.Select(ctor => Key(ctor.Params.OrEmpty().Select(p => p.Type.Value)))
                .ToHashSet(StringComparer.Ordinal);
            // Do not choose a Kotlin overload by its occurrence order when
            // erasure makes two generated candidates indistinguishable to CLR callers.
            return drafts.GroupBy(draft => draft.Key, StringComparer.Ordinal)
                .Where(group => !existing.Contains(group.Key) && group.Count() == 1).Select(group => group.Single());
        }

        BirConstructor CreateForwarder(ConstructorForwarder draft)
        {
            var (target, slots, types, _) = draft;
            var parameters = target.Params.Value;
            var inputs = new BirParameter[parameters.Length];
            var arguments = new IBirExpression[parameters.Length];
            for (var index = 0; index < parameters.Length; index++)
            {
                var parameter = parameters[index];
                var type = BirGraphValue.CopyType(types[index]);
                inputs[index] = new BirParameter {
                    Name = parameter.Name,
                    Type = type,
                    Attrs = ConstructorSurfaceAttributes(parameter.Attrs),
                    Default = parameter.Default.HasValue
                        ? OptionalField<IBirExpression>.Of((IBirExpression)((BirGraphValue)parameter.Default.Value).DeepClone()) : default,
                    // Keep ParamArray, but not Kotlin parameter roles or context-function facts.
                    Mods = parameter.Mods.OrDefault()?.Vararg.OrDefault() == true
                        ? OptionalField<BirModifiers>.Of(new BirModifiers { Vararg = true }) : default,
                    NullableFlags = slots[index] == null ? parameter.NullableFlags : default,
                };
                var input = new BirLocal { Binding = inputs[index].Binding, Sty = type };
                arguments[index] = slots[index] == null ? input : new BirCast {
                    Type = new TypeNode.Fqn("object"), E = OptionalField<IBirExpression>.Of(input), BoxPhysical = true,
                };
            }
            return new BirConstructor {
                Params = inputs, Vis = target.Vis, ThisArgs = arguments,
                Body = referenceBuild ? RefBodySquash.LinkedThrowStubBody(refs) : Array.Empty<IBirStatement>(),
                DelegationDeclarationId = target.DeclarationId,
                DelegationSig = parameters.Select(p => BirGraphValue.CopyType(p.Type.Value)).ToArray(),
                Attrs = ConstructorSurfaceAttributes(target.Attrs).OrEmpty().Append(new BirAttribute {
                    Attr = new TypeNode.Fqn("System.Runtime.CompilerServices.CompilerGeneratedAttribute"),
                    AttrExternal = true, AttrAssembly = "System.Runtime",
                    ArgTypes = Array.Empty<TypeNode>(), Args = Array.Empty<IBirAttributeValue>(),
                }).ToArray(),
            };
        }
    }

    // A field and the constructors that can receive an owner scalar must
    // agree on the transport convention. In particular, dropping a field's
    // demand cannot silently retarget an untouched Kotlin constructor to !T.
    static bool HasOrdinaryScalarConstructors(BirClassDefinition owner, BirTypeParameter[] binders, ReferenceMetadataIndex refs)
    {
        foreach (var constructor in owner.Ctors.OrEmpty())
        {
            var parameters = constructor.Params.OrEmpty();
            var scalar = parameters.Select(parameter => parameter.Type.OrDefault()).OfType<TypeNode.Tv>().ToArray();
            if (scalar.Length == 0) continue;
            // Historical entries transport the same owner scalars as ordinary
            // constructors; excluding one changes the owner's physical frame.
            if (!constructor.DeclarationId.HasValue || !constructor.Body.HasValue
                || constructor.Attrs.OrEmpty().Any(attr => HasFixedStorageLayout(attr, refs)
                    || IsExactPlatformAttribute(attr, "System.Runtime.CompilerServices.CompilerGeneratedAttribute", refs))
                || scalar.Any(slot => !IsOrdinaryOwnerBinder(slot, binders))
                || constructor.Vis.OrDefault() != "private" && parameters.Any(parameter => HasNativeConstructorParameter(parameter, refs))) return false;
        }
        return true;
    }

    static bool HasNativeConstructorParameter(BirParameter parameter, ReferenceMetadataIndex refs)
    {
        if (!parameter.Type.HasValue || parameter.Outer.OrDefault() || parameter.SharedCellType.HasValue
            || parameter.Attrs.OrEmpty().Any(attr => HasFixedStorageLayout(attr, refs))) return true;
        var native = false;
        BirGraphNameFields.VisitTypeNodes(parameter.Type.Value, type => {
            if (type is TypeNode.ByRef or TypeNode.Ptr or TypeNode.FnPtr or TypeNode.Mod
                || type is TypeNode.Fqn named && (named.Name == BirTypeLowering.PointerIntrinsicFqn
                    || named.Name == FunctionPointerVocabulary.Pointer || refs.IsByRefLikeFqn(named))) native = true;
        });
        return native;
    }

    // CLR callers see declaration attributes and CLI constants, not the
    // Kotlin default evaluator or the FIR association on the erased entry.
    static OptionalField<BirAttribute[]> ConstructorSurfaceAttributes(OptionalField<BirAttribute[]> attributes) =>
        attributes.HasValue ? OptionalField<BirAttribute[]>.Of(attributes.Value.Where(attr => !DefaultBirCarrier.IsDefault(attr))
            .Select(attr => (BirAttribute)attr.DeepClone()).ToArray()) : default;
}
