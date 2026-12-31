using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// The CLR caller supplies exact CLI type arguments. This entry constructs CLR
// evidence, never the original spelling or projections of a Kotlin caller.
sealed partial class ClrGenericScalarFacades
{
    sealed record SourceSlots(int Arity, int?[] Parameters, int? Return, int[] Reified, bool CompanionExtension);
    sealed record SelectedMethod(Owner Owner, BirFunctionDeclaration Method, string Name);
    sealed record FacadeDraft(BirFunctionDeclaration Method, IBirExpression Forwarder);
    sealed record Candidate(SelectedMethod Kotlin, FacadeDraft Facade, SelectedMethod Marker);
    sealed record Publication(SelectedMethod Kotlin, string KotlinName, BirFunctionDeclaration Facade);
    sealed record Owner(BirFileDeclaration File, BirClassDefinition Type)
    {
        internal string Name => Type == null ? File.FileClass.OrDefault() : Type.Name.OrDefault();
        internal BirFunctionDeclaration[] Methods => Type == null ? File.Methods.OrEmpty() : Type.Methods.OrEmpty();
        internal void Append(BirFunctionDeclaration[] methods)
        {
            if (Type == null) File.Methods = Methods.Concat(methods).ToArray();
            else Type.Methods = Methods.Concat(methods).ToArray();
        }
    }

    readonly Dictionary<string, SourceSlots> sources = new(StringComparer.Ordinal);
    readonly List<Publication> publications = new();

    static IEnumerable<Owner> Owners(IEnumerable<BirFileDeclaration> roots)
    {
        foreach (var file in roots)
        {
            yield return new(file, null);
            foreach (var type in file.Types.OrEmpty().OfType<BirClassDefinition>())
                yield return new(file, type);
        }
    }

    internal ClrGenericScalarFacades(IEnumerable<BirFileDeclaration> roots, SourceDeclarationSignatures signatures)
    {
        foreach (var owner in Owners(roots))
        foreach (var method in owner.Methods)
        {
            if (!Eligible(method) || method.DeclarationId.OrDefault() is not string id
                || method.TypeParams.OrEmpty() is not { Length: > 0 } parameters
                || !signatures.TryGetValue(id, out var signature)) continue;
            var slots = signature.Parameters.Append(signature.Return).ToArray();
            // Scalar projection can change the visible slots. Reified methods
            // also need a CLR entry when their existing CLR signature can be
            // forwarded unchanged apart from the appended runtime evidence.
            var reified = Enumerable.Range(0, parameters.Length).Where(i => parameters[i].Reified.OrDefault()).ToArray();
            if (reified.Length == 0 && (!slots.All(Scalar) || !slots.Any(slot => slot is TypeNode.Tv))) continue;
            static int? Index(TypeNode type) => (type as TypeNode.Tv)?.I;
            sources.Add(id, new(parameters.Length, signature.Parameters.Select(Index).ToArray(), Index(signature.Return), reified,
                method.CompanionReceiver.HasValue));
        }
    }

    static bool Scalar(TypeNode type) => type switch {
        TypeNode.Tv { Scope: "method", DefinitelyNotNull: not true } => true,
        TypeNode.Fqn { Args: null or { Length: 0 } } => true,
        TypeNode.Nullable { Of: TypeNode.Fqn { Args: null or { Length: 0 } } } => true,
        TypeNode.Oblivious { Of: TypeNode.Fqn { Args: null or { Length: 0 } } } => true,
        _ => false,
    };

    static bool Eligible(BirFunctionDeclaration method) =>
        (method.RoundtripCallableVisibility.OrDefault() ?? method.Vis.OrDefault()) == "public"
        && !method.Generated.OrDefault() && !method.Abstract.OrDefault() && !method.Virtual.OrDefault()
        && !method.SourceCallableVirtual && !method.Override.OrDefault() && method.Overrides.OrEmpty().Length == 0
        && !method.RequiresClrOverride.OrDefault() && !method.HasNativeOverrideSlot && !method.Extern.OrDefault()
        && !method._physicalDeclarationSignature.OrDefault() && !method.FakeOverride.OrDefault()
        && method.Mods.OrDefault()?.Suspend.OrDefault() != true
        && method.Mods.OrDefault()?.External.OrDefault() != true
        // @IntroducedAt wrappers are binary declarations with their own
        // selected targets. Project them just like the original signature.
        && !method.PropertyName.HasValue && !method.SpecialName.OrDefault();

    internal IReadOnlyDictionary<string, string> Plan(IEnumerable<BirFileDeclaration> roots,
        IReadOnlyDictionary<string, string> allocatedNames, ReferenceMetadataIndex refs, bool referenceBuild, Func<TypeNode> runtimeKType,
        IReadOnlyList<CompanionExtensionBinding.StaticMethodPair> staticExtensions)
    {
        if (sources.Count == 0 && staticExtensions.Count == 0) return allocatedNames;
        var methods = (from owner in Owners(roots)
            where owner.Name != null
            from method in owner.Methods
            select new SelectedMethod(owner, method, method.DeclarationId.OrDefault() is { } id
                ? allocatedNames[id] : method.Name.OrDefault())).ToArray();
        var companionSignatures = CompanionSignatures(methods, staticExtensions);
        // Signature-only declarations have no executable witness demand.
        // Pair each with its actual implementation, even if no separate CLR
        // projection is possible. An accepted facade replaces this signature.
        foreach (var selected in methods)
            if (selected.Method.NullableWitnessIndices.OrEmpty().Length != 0
                && selected.Method.DeclarationId.OrDefault() is { } id
                && companionSignatures.TryGetValue(id, out var marker))
                ApplyCompanionSignature(marker.Method, selected.Method);
        var candidates = new List<Candidate>();
        foreach (var selected in methods)
        {
            if (selected.Method.DeclarationId.OrDefault() is not { } id || !sources.TryGetValue(id, out var source)
                || (selected.Owner.Type is { } type && TypeParameterFrame.Count(type) != 0)) continue;
            var marker = companionSignatures.GetValueOrDefault(id);
            if (source.CompanionExtension && marker == null) continue;
            var surfaceName = marker?.Name ?? selected.Name;
            var draft = Create(selected.Owner, selected.Method, source, refs, referenceBuild, runtimeKType);
            if (draft == null) continue;
            draft.Method.Name = surfaceName;
            candidates.Add(new(selected, draft, marker));
        }
        if (candidates.Count == 0) return allocatedNames;

        // Reserve the allocated C# signature (not return type or modifiers)
        // in every destination. File facade pieces can share a CLR TypeDef.
        var proposed = candidates.SelectMany(candidate => Destinations(candidate).Select(owner => Key(owner, candidate.Facade.Method,
            candidate.Facade.Method.Name.Value, refs))).ToLookup(key => key);
        var destinationNames = proposed.Select(group => group.Key.Owner).ToHashSet(StringComparer.Ordinal);
        var occupied = methods.Where(row => destinationNames.Contains(row.Owner.Name))
            .ToLookup(row => Key(row.Owner, row.Method, row.Name, refs));
        var renamed = allocatedNames.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        var coreKeys = occupied.Select(group => group.Key).ToHashSet();
        foreach (var candidate in candidates)
        {
            var facade = candidate.Facade.Method;
            if (Destinations(candidate).Any(owner => {
                var signature = Key(owner, facade, facade.Name.Value, refs);
                return proposed[signature].Count() != 1 || occupied[signature].Any(row =>
                    !ReferenceEquals(row, candidate.Kotlin) && !ReferenceEquals(row, candidate.Marker));
            })) continue;
            var selected = candidate.Kotlin;
            var stem = "dotkt$kotlin$" + selected.Name;
            var kotlinName = stem;
            for (var suffix = 1; !coreKeys.Add(Key(selected.Owner, selected.Method, kotlinName, refs)); suffix++)
                kotlinName = stem + "$" + suffix;
            renamed[selected.Method.DeclarationId.Value] = kotlinName;
            switch (candidate.Facade.Forwarder)
            {
                case BirCallStatic call: call.Method = kotlinName; break;
                case BirCallInstance call: call.Method = kotlinName; break;
            }
            if (candidate.Marker != null) ApplyCompanionSignature(candidate.Marker.Method, facade);
            publications.Add(new(selected, kotlinName, facade));
        }
        return renamed;
    }

    static IEnumerable<Owner> Destinations(Candidate candidate)
    {
        yield return candidate.Kotlin.Owner;
        if (candidate.Marker != null) yield return candidate.Marker.Owner;
    }

    static (string Owner, string Name, string Signature) Key(Owner owner, BirFunctionDeclaration method, string name,
        ReferenceMetadataIndex refs) => (owner.Name, name,
            DeclarationIdentityBinding.PhysicalSignature(method.TypeParams.OrEmpty().Length,
                method.Params.OrEmpty().Select(parameter => SignatureValueTypes.Of(parameter.Type.OrDefault())), null, refs));

    internal void Publish(Action<BirFileDeclaration, IBirTypeDeclaration, IReadOnlyList<BirFunctionDeclaration>> admit)
    {
        foreach (var batch in publications.GroupBy(item => item.Kotlin.Owner))
        {
            var owner = batch.Key;
            if (owner.Type != null && !owner.File.Types.OrEmpty().Any(type => ReferenceEquals(type, owner.Type)) ||
                batch.Any(item => item.Kotlin.Method.Name.OrDefault() != item.KotlinName ||
                    !owner.Methods.Any(method => ReferenceEquals(method, item.Kotlin.Method))))
                throw new InvalidOperationException("The selected Kotlin method did not retain its allocated facade owner and name");
            var added = batch.Select(item => item.Facade).ToArray();
            owner.Append(added);
            admit(owner.File, owner.Type, added);
        }
        publications.Clear();
    }

    // Preserve the public CLR contract (including Conditional and caller
    // information). Kotlin default expressions belong only to the linked
    // Kotlin declaration; the separate Param constant is a CLR contract.
    static OptionalField<BirAttribute[]> SurfaceAttributes(OptionalField<BirAttribute[]> attrs)
    {
        if (!attrs.HasValue) return default;
        return attrs.Value.Where(a => !DefaultBirCarrier.IsDefault(a))
            .Select(a => (BirAttribute)a.DeepClone()).ToArray();
    }

    static FacadeDraft Create(Owner owner, BirFunctionDeclaration target, SourceSlots source,
        ReferenceMetadataIndex refs, bool referenceBuild, Func<TypeNode> runtimeKType)
    {
        var frame = target.NullableRepresentationFrame.OrDefault() ??
            (source.Reified.Length == 0 ? null : new NullableRepresentationFrame(source.Arity, []));
        var originalParameters = target.Params.OrEmpty();
        var targetRows = target.TypeParams.OrEmpty();
        if (!Eligible(target) || !target.NullableWitnessIndices.OrEmpty().SequenceEqual(source.Reified)
            || frame == null || frame.SourceArity != source.Arity || frame.PhysicalArity != targetRows.Length
            || frame.Companions.Any(slot => slot.Representation != NullableRepresentationFrame.Role.Storage)
            || originalParameters.Length != source.Parameters.Length + source.Reified.Length || !target.Ret.HasValue) return null;

        static TypeNode Variable(int index) => new TypeNode.Tv("method", index);
        var arguments = Enumerable.Range(0, frame.PhysicalArity).Select(i => Variable(frame.PhysicalSlot(i).SourceIndex)).ToArray();
        TypeNode InFacade(TypeNode type) => FBoundStarProjectionErasure.SubstituteDeclarationTypeArguments(type, [], arguments);

        // Copy the ordinary row's actual CLI contract after rebasing it. A
        // companion must not ask for a stronger proof than that row provides.
        string BoundKey(TypeNode type) => DeclarationIdentityBinding.PhysicalTypeSignature(type, refs);
        var rows = new BirTypeParameter[source.Arity];
        var checks = new List<IBirStatement>();
        for (var i = 0; i < rows.Length; i++)
        {
            var ordinary = targetRows[frame.SourcePosition(i)];
            if (ordinary.SpecialConstraints.OrEmpty().Contains("allowsRefStruct")) return null;
            var constraints = ordinary.Constraints.OrEmpty().Select(InFacade).ToList();
            if (constraints.Any(c => c == Variable(i))) return null;
            var special = ordinary.SpecialConstraints;
            var nonNullable = false;
            foreach (var bound in target.MethodTypeParameterBoundsPre.OrDefault()?.Bounds.GetValueOrDefault(i) ?? [])
            {
                if (bound is TypeNode.Fqn { Name: "kotlin.Any", Args: null } any && BirTypeLowering.UsesCompilerVocabulary(any))
                {
                    // Kotlin Any admits value types. Its CLR contract is
                    // notnull, not a reference type constraint.
                    nonNullable = true;
                }
                else if (bound is TypeNode.Fqn { Name: "kotlin.Enum", Args: [TypeNode.Tv { Scope: "method" } self] } enumeration
                    && self.I == i && BirTypeLowering.UsesCompilerVocabulary(enumeration))
                {
                    // Only real CLR enums satisfy this .NET entry. Kotlin's
                    // class-based enums retain their separate Kotlin entry.
                    if (ordinary.SpecialConstraints.OrEmpty().Contains("class")) return null;
                    constraints.Add(refs.PlatformTypeNode("System.Enum"));
                    special = ordinary.SpecialConstraints.OrEmpty().Union(["struct", "new"]).ToArray();
                }
                else if (bound is TypeNode.Fqn { Args.Length: 1 } comparable
                    && refs.SameNominalTypeDefinition(refs.CompilerRuntimeDeclaration("kotlin.Comparable"), comparable))
                {
                    // The Kotlin bound has several runtime implementations,
                    // including enums. C# opts into its exact generic CLR face;
                    // only a direct binder projects without a construction frame.
                    if (comparable.Args[0] is not TypeNode.Tv { Scope: "method", DefinitelyNotNull: not true } compared
                        || compared.I < 0 || compared.I >= source.Arity) return null;
                    constraints.Add(refs.PlatformTypeNode("System.IComparable`1", [Variable(compared.I)]));
                }
                else if (!constraints.Any(physical => MatchesSourceBound(bound, physical, refs)))
                {
                    // A closed, erased Kotlin classifier can have a declared
                    // type predicate but no equivalent CLI constraint. Test
                    // the actual argument before entering the Kotlin body.
                    if (!source.Reified.Contains(i) || bound is not TypeNode.Fqn { Args: null or [] } erased
                        || refs.SelectedValueRepresentation(erased) is not { ComponentClassifier.Length: > 0 } binding)
                        return null;
                    nonNullable = true;
                    if (!referenceBuild) checks.Add(CheckBound(Variable(i), binding.ComponentClassifier, erased.Name, refs));
                }
            }
            rows[i] = new BirTypeParameter { Name = ordinary.Name, Constraints = constraints.DistinctBy(BoundKey).ToArray(),
                SpecialConstraints = special, Attrs = SurfaceAttributes(ordinary.Attrs) };
            // The file/class's normal NullableContext(1) is a notnull
            // constraint on an unannotated binder in C#. A Kotlin binder with
            // no bounds permits nullable type arguments; match Roslyn's NRT row.
            if (!nonNullable && constraints.Count == 0 && special.OrEmpty().Length == 0)
                rows[i].Attrs = rows[i].Attrs.OrEmpty().Append(RoundtripMetadata.NullableAttribute(new[] { 2 })).ToArray();
        }
        for (var i = 0; i < targetRows.Length; i++)
        {
            var proved = rows[frame.PhysicalSlot(i).SourceIndex];
            if (targetRows[i].SpecialConstraints.OrEmpty().Except(proved.SpecialConstraints.OrEmpty()).Any()
                || targetRows[i].Constraints.OrEmpty().Select(InFacade).Select(BoundKey)
                    .Except(proved.Constraints.OrEmpty().Select(BoundKey)).Any()) return null;
        }

        var targetReturn = target.Ret.Value;
        var targetSignature = originalParameters.Select(FunctionSignatureIdentity.SignatureType).ToArray();
        if (!Adaptable(source.Return, targetReturn)
            || !source.Parameters.Zip(targetSignature, Adaptable).All(value => value)) return null;
        bool Adaptable(int? slot, TypeNode physical) => slot.HasValue
            ? physical is TypeNode.Fqn { Name: "object" or "System.Object" }
            : physical is TypeNode.Fqn { Args: null or { Length: 0 } }
                || source.Reified.Length != 0 && !frame.RequiresMetadata
                    && SignatureValueTypes.Of(physical) is TypeNode.Fqn or TypeNode.Fn;

        var parameters = originalParameters.Take(source.Parameters.Length).Select((p, i) => new BirParameter {
            Name = p.Name, Type = source.Parameters[i] is { } index ? Variable(index) : BirGraphValue.CopyType(targetSignature[i]),
            NullableFlags = p.NullableFlags, Attrs = SurfaceAttributes(p.Attrs),
            Default = p.Default.HasValue
                ? OptionalField<IBirExpression>.Of((IBirExpression)((BirGraphValue)p.Default.Value).DeepClone()) : default,
        }).ToArray();
        var result = source.Return is { } resultIndex ? Variable(resultIndex) : BirGraphValue.CopyType(targetReturn);
        var facade = new BirFunctionDeclaration {
            Name = target.Name, Vis = target.Vis, Static = owner.Type == null || target.Static.OrDefault(),
            // CompilerGenerated excludes this CLR entry from dll2klib's source
            // API. It does not change the public MethodDef's CLI visibility.
            Generated = true, Params = parameters, Ret = result, TypeParams = rows,
            Attrs = SurfaceAttributes(target.Attrs), RetAttrs = SurfaceAttributes(target.RetAttrs),
            RetNullableFlags = target.RetNullableFlags,
        };
        if (referenceBuild)
        {
            facade.Body = RefBodySquash.LinkedThrowStubBody(refs);
            return new(facade, null);
        }

        var values = parameters.Select((p, i) => {
            var local = new BirLocal { Binding = p.Binding };
            return source.Parameters[i].HasValue ? new BirCast { Type = targetSignature[i], E = local,
                BoxPhysical = true } : (IBirExpression)local;
        }).Concat(source.Reified.Select(i => KotlinRuntimeTypeWitness.ClrArgument(Variable(i), refs, runtimeKType()))).ToArray();
        var selectedOwner = new TypeNode.Fqn(owner.Name) { LocalDefinition = true };
        var selection = RuntimeMethodDefinitions.IdentityOf(target);
        IBirExpression call = facade.Static.Value
            ? new BirCallStatic { Target = BirStaticTarget.Lowered(selectedOwner), LocalMethodDefinition = selection,
                Method = target.Name, TypeArgs = arguments, Args = values, Sig = targetSignature, Ret = targetReturn }
            : new BirCallInstance { Target = BirInstanceTarget.Lowered(selectedOwner), LocalMethodDefinition = selection,
                Method = target.Name, TypeArgs = arguments, Args = values, Sig = targetSignature, Ret = targetReturn,
                Recv = new BirThis(), Virtual = false };
        IBirStatement[] body = SignatureValueTypes.IsVoid(targetReturn)
            ? [new BirExpressionStatement { Expr = OptionalField<IBirExpression>.Of(call) }]
            : [new BirReturn { Value = OptionalField<IBirExpression>.Of(source.Return.HasValue
                ? new BirCast { Type = result, E = OptionalField<IBirExpression>.Of(call), BoxPhysical = true }
                : call) }];
        facade.Body = checks.Count == 0 ? body : checks.Concat(body).ToArray();
        return new(facade, call);
    }

    static BirIf CheckBound(TypeNode argument, string predicate, string name, ReferenceMetadataIndex refs)
    {
        var split = predicate.LastIndexOf('.');
        var boolean = ClrMemberResolution.CoreOwner(refs, "System.Boolean");
        var text = ClrMemberResolution.CoreOwner(refs, "System.String");
        var test = LocalRuntimeStaticCalls.Call(predicate[..split], predicate[(split + 1)..], boolean,
            [ClrMemberResolution.CoreOwner(refs, "System.Type")], null, new BirClassReference { Type = argument });
        var message = new BirConstant { Type = text,
            Value = new BirLiteral.TextLiteral($"The generic type argument must satisfy {name}.") };
        return new BirIf { Branches = new[] { new BirBranch {
            Cond = new BirBinaryOperation { Op = "==", Lhs = test, Rhs = new BirConstant {
                Type = boolean, Value = new BirLiteral.BooleanLiteral(false) } },
            Body = new IBirStatement[] { new BirThrow { Value = ClrMemberResolution.CoreConstruction(refs,
                "System.ArgumentException", [text], [message]) } }
        } } };
    }

    // The preserved source bound is not an input to physical lowering. In
    // particular, a source application can omit arguments required by the
    // selected CLR owner's representation frame. Require an exact witness in
    // a rebased physical constraint; don't reconstruct an absent one.
    static bool MatchesSourceBound(TypeNode source, TypeNode physical, ReferenceMetadataIndex refs)
    {
        if (source is TypeNode.Tv { Scope: "method", DefinitelyNotNull: not true } sourceVariable)
            return physical is TypeNode.Tv { Scope: "method" } variable && variable.I == sourceVariable.I;
        if (source is not TypeNode.Fqn sourceType || physical is not TypeNode.Fqn physicalType
            || !refs.SameNominalTypeDefinition(sourceType, physicalType)) return false;
        var sourceArguments = sourceType.Args ?? [];
        var physicalArguments = physicalType.Args ?? [];
        return sourceArguments.Length == physicalArguments.Length && sourceArguments.Zip(physicalArguments,
            (left, right) => MatchesSourceBound(left, right, refs)).All(matches => matches);
    }
}
