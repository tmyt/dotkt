using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Physical method formals remain in their own binder (!!i). An enclosing !i
// in a constraint must still be substituted from the selected declaring owner.
sealed record ProjectedMethodPlan(BirTypeParameter[] Parameters, ProjectedClassStorageFrame.WitnessSlot[] Facets, int[] AddressOperands)
{
    internal int[] NativeIndices { get; init; } = [];
    internal int[] RelatedArguments { get; init; } = [];
    internal MemberLocationUse[] LocationUses { get; init; } = [];
    internal sealed record RelatedUse(TypeNode.Fqn Source, TypeNode.Fqn Physical);
    internal sealed record NativeCrossing(TypeNode[] Arguments, TypeNode Result);
    internal RelatedUse[] RelatedUses { get; init; } = [];
    internal int FirstRelated => PrimaryArity + Facets.Length + NativeIndices.Length;
    bool IsRelated(int physicalIndex) => (uint)(physicalIndex - FirstRelated) < (uint)RelatedArguments.Length;
    int FirstNative => FirstRelated - NativeIndices.Length;
    internal int[] ReferenceIndices { get; init; } = [];
    internal string RepresentationDeclaration { get; init; }
    // Each value-capable slot carries a reference-only choice and independent
    // upper witnesses for its nominal, material and storage inputs. An
    // interface bound cannot be transported by variance for a value type.
    // Keep the upper edge for each independently selected representation.
    internal enum UpperRole { Primary, Material, Storage }
    internal static readonly UpperRole[] UpperRoles = Enum.GetValues<UpperRole>();
    internal int[] ReferenceStorage { get; init; } = [];
    internal const int WeakWitnessWidth = MemberInvocationPlan.Method.WeakWitnessWidth;
    internal int PrimaryArity => Parameters.Length - Facets.Length - NativeIndices.Length - RelatedArguments.Length
        - AddressOperands.Length - WeakWitnessWidth * ReferenceIndices.Length;

    internal int ReferencePosition(int primary) => Array.IndexOf(ReferenceIndices, primary) is var i && i >= 0
        ? Parameters.Length - WeakWitnessWidth * ReferenceIndices.Length + i : -1;

    internal int UpperPosition(int primary, UpperRole role) => ReferencePosition(primary) is var i && i >= 0
        ? i + ReferenceIndices.Length * (1 + (int)role) : -1;

    internal int UpperInput(int primary, UpperRole role) => role switch {
        UpperRole.Material => ((TypeNode.Tv)NativeArgument(new TypeNode.Tv("method", primary))).I,
        UpperRole.Storage => ReferenceStorage[Array.IndexOf(ReferenceIndices, primary)],
        _ => primary,
    };

    internal IEnumerable<T> UpperArguments<T>(Func<int, UpperRole, T> select) =>
        UpperRoles.SelectMany(role => ReferenceIndices.Select(i => select(i, role)));

    internal TypeNode NativeArgument(TypeNode argument) =>
        argument is TypeNode.Tv { Scope: "method" } tv && Array.IndexOf(NativeIndices, tv.I) is var i && i >= 0
            ? new TypeNode.Tv("method", PrimaryArity + Facets.Length + i) : argument;

    // Select at the declaring CLR slot, not recursively from an outer container:
    // e.g. an inner nominally constrained slot keeps its class witness even if
    // the outer container is invariant.
    internal static TypeNode NativeUses(TypeNode type, ReferenceMetadataIndex references,
        Func<TypeNode.Tv, BirTypeParameter, TypeNode[], bool, TypeNode> variable,
        Func<TypeNode.Fqn, TypeNode.Fqn> construction = null) =>
        SourceDeclarationSignature.RewriteType(type, owner => {
            if (owner.Args is not { Length: > 0 } args || references?.ResolveForeignProjectionType(owner, args)
                is not { IsGenericTypeDefinition: true } foreign) return owner;
            var rows = foreign.GetGenericArguments();
            return owner with { Args = args.Select((arg, i) => {
                if (arg is not TypeNode.Tv v) return arg;
                var row = references.SelectedNativeTypeParameter(rows[i]);
                if (row.Constraints.OrEmpty().Select(c => SupertypeGraph.SubstOwnerTvs(c, args))
                    .OfType<TypeNode.Fqn>().Any(c => !FBoundStarProjectionErasure.IsReferenceRoot(c, references, physicalTypes: true)
                        && references.IsClassType(c))) return arg;
                return variable(v, row, args, (rows[i].GenericParameterAttributes &
                    System.Reflection.GenericParameterAttributes.VarianceMask) == 0) ?? arg;
            }).ToArray() };
        }, construction);

    internal TypeNode NativeUse(TypeNode type, ReferenceMetadataIndex references,
        IReadOnlyDictionary<string, SupertypeGraph.Def> hierarchy) =>
        type == null || NativeIndices.Length == 0 ? type : SelectNativeUse(type, references, hierarchy,
            tv => NativeArgument(tv) is TypeNode.Tv native && native != tv ? native : null,
            dependent: application => DependentNativeUse(application, references));

    internal TypeNode.Fqn DependentNativeUse(TypeNode.Fqn application, ReferenceMetadataIndex references) =>
        RelatedUses.FirstOrDefault(use => SameApplication(use.Source, application, references)) is { } selected
            ? application with { Args = selected.Physical.Args } : null;

    static bool SameApplication(TypeNode.Fqn left, TypeNode.Fqn right, ReferenceMetadataIndex references) =>
        left.Args is { } a && right.Args is { } b && a.SequenceEqual(b) && references.SameNativeDeclaration(left, right);

    // In an imported entry the selected MethodDef already owns the open
    // construction. Only the links from its supplemental formals to the
    // declaration's primary formals are Kotlin metadata.
    internal ProjectedMethodPlan WithRelatedSignature(TypeNode[] parameters, TypeNode result, TypeNode[] source)
    {
        var uses = new List<RelatedUse>();
        foreach (var type in parameters.Append(result))
            BirGraphNameFields.VisitTypeNodes(type, node => {
                if (node is not TypeNode.Fqn { Args.Length: > 0 } physical ||
                    !physical.Args.All(a => a is TypeNode.Tv { Scope: "method" } tv &&
                        (tv.I < PrimaryArity || tv.I >= FirstNative && tv.I < FirstRelated || IsRelated(tv.I))) ||
                    !physical.Args.Cast<TypeNode.Tv>().Any(v => IsRelated(v.I))) return;
                var source = physical with { Args = physical.Args.Cast<TypeNode.Tv>().Select(v => (TypeNode)(v with {
                    I = IsRelated(v.I) ? RelatedArguments[v.I - FirstRelated]
                        : v.I >= FirstNative ? NativeIndices[v.I - FirstNative] : v.I,
                })).ToArray() };
                if (!uses.Any(use => use.Physical == physical)) uses.Add(new(source, physical));
            });
        foreach (var link in LocationUses)
        {
            var original = Constructions(source[link.Operand])[link.Construction];
            uses.Add(new(original, original with { Args = link.Parameters
                .Select(i => (TypeNode)new TypeNode.Tv("method", i)).ToArray() }));
        }
        return this with { RelatedUses = uses.ToArray() };
    }

    static List<TypeNode.Fqn> Constructions(TypeNode type)
    {
        var result = new List<TypeNode.Fqn>();
        BirGraphNameFields.VisitTypeNodes(type, t => {
            if (t is TypeNode.Fqn { Args.Length: > 0 } f) result.Add(f);
        });
        return result;
    }

    // An open body either constructs a related use with its linked arguments
    // or uses the ordinary frame. Closed uses have already been selected
    // together, using the construction rule before Kotlin value erasure.
    internal TypeNode[] CloseRelated(TypeNode[] actual, TypeNode[] owner, ProjectedMethodPlan lexical,
        RelatedUse[] closedUses, ReferenceMetadataIndex references, IReadOnlyDictionary<string, SupertypeGraph.Def> hierarchy)
    {
        if (RelatedArguments.Length == 0) return [];
        var choices = new TypeNode[RelatedArguments.Length];
        foreach (var use in RelatedUses)
        {
            var selected = closedUses?.FirstOrDefault(shape => SameApplication(use.Source, shape.Source, references))?.Physical;
            // Substitution may turn a dependent pair B : A into X : X.
            // Ask for the caller's actual construction, including its ordinary
            // material slots when there is no longer a relation to prove.
            if (selected == null && lexical != null)
                selected = (TypeNode.Fqn)lexical.NativeUse(FBoundStarProjectionErasure.SubstituteDeclarationTypeArguments(
                    use.Source, owner, actual), references, hierarchy);
            if (selected == null) continue;
            for (var i = 0; i < use.Physical.Args.Length; i++)
                if (use.Physical.Args[i] is TypeNode.Tv v && IsRelated(v.I))
                    choices[v.I - FirstRelated] = selected.Args[i];
        }
        return choices;
    }

    internal Dictionary<int, TypeNode> ClosedNativeArguments(RelatedUse[] uses, ReferenceMetadataIndex references,
        IReadOnlyDictionary<string, SupertypeGraph.Def> hierarchy)
    {
        if (uses == null || RelatedArguments.Length == 0) return null;
        var result = new Dictionary<int, TypeNode>();
        foreach (var use in uses)
        {
            var shape = (TypeNode.Fqn)NativeUse(use.Source, references, hierarchy);
            for (var i = 0; i < shape.Args.Length; i++)
            {
                if (shape.Args[i] is not TypeNode.Tv { Scope: "method" } variable || variable.I < FirstNative || variable.I >= FirstRelated)
                    continue;
                var source = NativeIndices[variable.I - FirstNative];
                var selected = use.Physical.Args[i];
                if (result.TryGetValue(source, out var old) && references.WitnessConstraintKey(old) != references.WitnessConstraintKey(selected))
                    throw new InvalidOperationException("A shared native method slot has different selected CLR arguments");
                result[source] = selected;
            }
        }
        return result;
    }

    internal NativeCrossing CloseNativeCrossing(TypeNode[] parameters, TypeNode result, TypeNode[] owner, TypeNode[] actual,
        ReferenceMetadataIndex references)
    {
        if (RelatedArguments.Length == 0) return null;
        TypeNode Close(TypeNode type, TypeNode[] arguments) =>
            FBoundStarProjectionErasure.SubstituteDeclarationTypeArguments(type, owner, arguments);
        var exact = new TypeNode[actual.Length];
        TypeNode projectedResult = null;
        foreach (var type in parameters.Prepend(result))
        {
            if (SignatureValueTypes.Of(type) is not TypeNode.Fqn { Args.Length: > 0 } formal ||
                !formal.Args.All(a => a is TypeNode.Tv { Scope: "method" } v && (uint)v.I < (uint)exact.Length) ||
                DependentNativeUse((TypeNode.Fqn)Close(formal, actual), references) is not { } selected) continue;
            if (ReferenceEquals(type, result)) projectedResult = selected;
            for (var i = 0; i < formal.Args.Length; i++)
            {
                var row = ((TypeNode.Tv)formal.Args[i]).I;
                // Independent open rows need not be the same variable in the
                // caller. The fixed MethodSpec binds one argument per formal;
                // its closed parameter types check *all* operands on entry.
                exact[row] ??= selected.Args[i];
            }
        }
        // This crossing applies only when the selected invariant application
        // supplies the full CLR method frame. Other calls keep their existing
        // nominal, facet and managed-location binding rules.
        return exact.Any(t => t == null) ? null : new(exact, projectedResult ?? Close(result, exact));
    }

    static TypeNode SelectNativeUse(TypeNode type, ReferenceMetadataIndex references,
        IReadOnlyDictionary<string, SupertypeGraph.Def> hierarchy, Func<TypeNode.Tv, TypeNode.Tv> material,
        Action<TypeNode.Tv, TypeNode[]> requirePrimary = null, Func<TypeNode.Fqn, TypeNode.Fqn> dependent = null) =>
        NativeUses(type, references, (tv, _, _, _) => material(tv),
            application => dependent?.Invoke(application) ?? FBoundStarProjectionErasure.SelectRelatedNativeApplication(
                application, references, hierarchy, material, requirePrimary));

    internal static bool HasMethodLocation(BirParameter parameter, ReferenceMetadataIndex references)
    {
        if (SignatureValueTypes.Of(parameter.Type.OrDefault()) is not TypeNode.ByRef reference) return false;
        // A managed ref to a stack-only CLR construction has a nominal, invariant
        // pointee. Keep that construction in the signature and method body: it
        // cannot be transported as an opaque, potentially boxed Kotlin value.
        if (reference.Of is TypeNode.Fqn f && references.IsByRefLikeFqn(f)) return false;
        bool dependsOnMethod = false;
        BirGraphNameFields.VisitTypeNodes(reference.Of, t => dependsOnMethod |= t is TypeNode.Tv { Scope: "method" });
        return dependsOnMethod;
    }

    internal static IEnumerable<TypeNode> MaterialSignature(BirParameter[] operands, TypeNode result) =>
        operands.Select(p => p.DelegateRestorationType ?? p.Type.OrDefault()).Append(result).Where(t => t != null);

    internal static ProjectedMethodPlan Declare(ProjectedClassStorageFrame frame, BirParameter[] operands,
        ReferenceMetadataIndex references, NullableRepresentationFrame representations, TypeNode result, Func<BirTypeParameter, bool> nominal,
        GenericRepresentationPolicy values, IEnumerable<int> independent, IReadOnlyDictionary<string, SupertypeGraph.Def> hierarchy,
        int? capturedOwnerStart)
    {
        var formals = frame.Declare().ToList();
        // Only the projected entry separates the nominal class witness from the
        // value's representation inside a nullable native argument. The nominal
        // witness need not implement that representation; source bounds remain.
        if (representations != null)
            foreach (var index in representations.NullableIndices)
            {
                if (index >= capturedOwnerStart) continue;
                var ordinary = representations.SourcePosition(index);
                var nullable = representations.NullableVariable(new TypeNode.Tv("method", index));
                var row = formals[ordinary];
                row.Constraints = row.Constraints.OrEmpty().Where(bound => bound != nullable).ToArray();
            }
        var facets = frame.Interfaces.Select((slot, i) =>
            new ProjectedClassStorageFrame.WitnessSlot(slot.OwnerIndex, slot.Bound, slot.NativeArgument) {
                Evidence = formals[frame.PrimaryArity + i].Constraints.OrEmpty() }).ToArray();
        var native = new SortedSet<int>();
        var requirements = new List<(int Source, BirTypeParameter Row, TypeNode[] Arguments)>();
        foreach (var type in MaterialSignature(operands, result))
            NativeUses(type, references, (v, row, args, invariant) => {
                if (v.Scope != "method") return null;
                if (invariant && (facets.Any(f => f.OwnerIndex == v.I) || nominal(formals[v.I]))) native.Add(v.I);
                requirements.Add((v.I, row, args));
                return null;
            });
        // The storage slot may represent several concrete types by one Kotlin
        // carrier. A native construction needs a distinct material argument;
        // its joint interface bounds are already part of the published frame.
        var materialBounds = new Dictionary<int, TypeNode[]>();
        var independentIndices = independent.Distinct().ToArray();
        IEnumerable<TypeNode> DeclaredProofs(int origin)
        {
            // A : K, K : I conveys the same storage-safe interface proof as
            // A : I. Carry that proof, not the nominal K chosen for a star.
            var pending = new Stack<int>();
            var seen = new HashSet<int>();
            pending.Push(origin);
            while (pending.TryPop(out var i))
            {
                if (!seen.Add(i)) continue;
                foreach (var facet in facets.Where(f => f.OwnerIndex == i)) yield return facet.Bound;
                foreach (var bound in formals[i].Constraints.OrEmpty())
                    if (bound is TypeNode.Tv { Scope: "method" } v) pending.Push(v.I);
                    else if (bound is TypeNode.Fqn named)
                        // Storage proofs traverse the selected Kotlin hierarchy.
                        // Publish each surviving bound in the CLR frame, just
                        // like the facet evidence on the projected class.
                        foreach (var proof in values.StorageBoundRows(named))
                            if (!proof.Erased) yield return references.PhysicalConstraintType(proof.Bound);
            }
        }
        foreach (var ordinary in independentIndices)
        {
            native.Add(ordinary);
            // The selected native slot can require storage-safe interfaces
            // supplied by either a nominal base or a Kotlin interface.
            materialBounds[ordinary] = DeclaredProofs(ordinary).Concat(ProjectedClassStorageFrame.StorageProofs(
                representations, formals, new TypeNode.Tv("method", ordinary))).Distinct().ToArray();
        }
        foreach (var group in facets.GroupBy(f => f.OwnerIndex))
        {
            var ordinary = group.Key;
            var bounds = group.Select(f => f.Bound).Distinct().ToArray();
            // The selected frame may join independently inherited slots. Its
            // constraints, not the implementation's substituted spelling, define the entry.
            if (!values.NeedsVirtualStorageWitness(formals[ordinary].Constraints.OrEmpty().Concat(bounds).OfType<TypeNode.Fqn>())) continue;
            native.Add(ordinary);
            materialBounds[ordinary] = (materialBounds.GetValueOrDefault(ordinary) ?? []).Concat(bounds).Distinct().ToArray();
        }
        // A dependent native row B : A must stay in the same frame as A.
        // The nominal B : A edge remains on the original Kotlin formals.
        bool changed;
        do {
            changed = false;
            foreach (var r in requirements)
                if (!native.Contains(r.Source) && r.Row.Constraints.OrEmpty().Any(c => {
                    bool depends = false;
                    BirGraphNameFields.VisitTypeNodes(SupertypeGraph.SubstOwnerTvs(c, r.Arguments), t =>
                        depends |= t is TypeNode.Tv { Scope: "method" } v && native.Contains(v.I));
                    return depends;
                })) changed |= native.Add(r.Source);
        } while (changed);
        var firstNative = formals.Count;
        var indices = native.ToArray();
        TypeNode.Tv Material(TypeNode.Tv tv) => tv.Scope == "method" && Array.IndexOf(indices, tv.I) is var i && i >= 0
            ? new TypeNode.Tv("method", firstNative + i) : null;
        TypeNode InNativeFrame(TypeNode arg) => TypedExecutableFrames.RewriteType(arg, Material);
        var relatedArguments = new List<int>();
        var relatedUses = new List<RelatedUse>();
        var relatedRows = new List<BirTypeParameter>();
        foreach (var type in MaterialSignature(operands, result))
            BirGraphNameFields.VisitTypeNodes(type, node => {
                if (node is not TypeNode.Fqn { Args.Length: > 1 } application ||
                    !application.Args.All(arg => arg is TypeNode.Tv { Scope: "method" }) ||
                    relatedUses.Any(use => SameApplication(use.Source, application, references)) ||
                    FBoundStarProjectionErasure.SelectedDependentNativeFormals(application, references) is not { } rows) return;
                var originals = application.Args.Cast<TypeNode.Tv>().ToArray();
                var related = FBoundStarProjectionErasure.RelatedNativeBinders(application, rows);
                // A dependency belongs to the native construction as a whole.
                // When one of its operands splits, even a direct operand (e.g.
                // the nullable row in B : N(A)) participates in that closing.
                // Do not impose the native edge on B's nominal proof instead.
                if (!related.Any(native.Contains)) return;
                var slots = new Dictionary<int, TypeNode>();
                var arguments = originals.Select(v => {
                    if (!related.Contains(v.I)) return Material(v) ?? v;
                    if (!slots.TryGetValue(v.I, out var slot))
                    {
                        slot = new TypeNode.Tv("method", firstNative + indices.Length + relatedArguments.Count);
                        slots.Add(v.I, slot);
                        relatedArguments.Add(v.I);
                        relatedRows.Add(new BirTypeParameter { Name = "$related$" + relatedRows.Count });
                    }
                    return slot;
                }).ToArray();
                for (var i = 0; i < rows.Length; i++)
                {
                    if (!related.Contains(originals[i].I)) continue;
                    var slot = (TypeNode.Tv)arguments[i];
                    var row = relatedRows[slot.I - firstNative - indices.Length];
                    row.Constraints = row.Constraints.OrEmpty().Concat(rows[i].Constraints.OrEmpty()
                        .Select(c => SupertypeGraph.SubstOwnerTvs(c, arguments))).Where(c => c != slot).Distinct().ToArray();
                }
                relatedUses.Add(new(application, application with { Args = arguments }));
            });
        var selectedUses = new Dictionary<int, List<(BirTypeParameter Row, TypeNode[] Arguments)>>();
        if (indices.Length != 0)
            foreach (var type in MaterialSignature(operands, result))
            {
                var selected = SelectNativeUse(type, references, hierarchy, Material, (tv, bounds) => {
                    if (tv.Scope != "method" || bounds.Length == 0) return;
                    var row = formals[tv.I];
                    row.Constraints = row.Constraints.OrEmpty().Concat(bounds).Where(bound => bound != tv).Distinct().ToArray();
                }, application => relatedUses.FirstOrDefault(use => SameApplication(use.Source, application, references))?.Physical);
                // Collect constraints from the arguments the signature actually uses.
                // A dependent native application can select ordinary A and B, even
                // when independent material witnesses for both appear in the frame.
                NativeUses(selected, references, (tv, row, args, _) => {
                    if (tv.Scope != "method" || tv.I < firstNative || tv.I >= firstNative + indices.Length) return null;
                    if (!selectedUses.TryGetValue(tv.I, out var uses)) selectedUses[tv.I] = uses = [];
                    uses.Add((row, args));
                    return null;
                });
            }
        foreach (var index in indices)
        {
            var uses = selectedUses.GetValueOrDefault(formals.Count) ?? [];
            var row = new BirTypeParameter { Name = "$native$" + index };
            var bounds = uses.SelectMany(r => r.Row.Constraints.OrEmpty().Select(c =>
                SupertypeGraph.SubstOwnerTvs(c, r.Arguments))).Concat(
                    (materialBounds.GetValueOrDefault(index) ?? []).Select(InNativeFrame)).Where(c =>
                    c != new TypeNode.Tv("method", formals.Count)).Distinct().ToArray();
            var ordinary = formals[index];
            // Splitting a nominal class witness from the material argument
            // does not turn a reference-only source parameter into a value type.
            var referenceOnly = materialBounds.ContainsKey(index) && (ordinary.SpecialConstraints.OrEmpty().Contains("class")
                || nominal(ordinary) && ordinary.Constraints.OrEmpty().OfType<TypeNode.Fqn>().All(bound =>
                    references.PhysicalConstraintType(bound) is not TypeNode.Fqn physical || !values.AdmitsValueArgument(physical)));
            var special = uses.SelectMany(r => r.Row.SpecialConstraints.OrEmpty()).Concat(referenceOnly ? ["class"] : Array.Empty<string>())
                .Where(s => s != "allowsRefStruct").Distinct().ToArray();
            if (bounds.Length != 0) row.Constraints = bounds;
            if (special.Length != 0) row.SpecialConstraints = special;
            formals.Add(row);
        }
        formals.AddRange(relatedRows);
        var addresses = new List<int>();
        for (int i = 0; i < operands.Length; i++)
        {
            if (!HasMethodLocation(operands[i], references)) continue;
            addresses.Add(i);
            formals.Add(new BirTypeParameter { Name = "$location$" + i });
        }
        // A field's actual address may be object& even when its value has a
        // dependent native type. Retain the location row. Link only groups
        // absent from the projected signature to the original operand.
        MemberLocationUse[] LocationLinks()
        {
            if (addresses.Count == 0 || relatedUses.Count == 0) return [];
            var hidden = relatedUses.ToList();
            void Visible(TypeNode type)
            {
                if (type == null) return;
                foreach (var f in Constructions(type))
                    hidden.RemoveAll(u => SameApplication(u.Source, f, references));
            }
            Visible(result);
            for (int i = 0; i < operands.Length; i++)
                if (!addresses.Contains(i)) Visible(operands[i].DelegateRestorationType ?? operands[i].Type.OrDefault());
            var links = new List<MemberLocationUse>();
            foreach (var i in addresses)
            {
                var applications = Constructions(operands[i].Type.Value);
                for (int j = 0; j < applications.Count; j++)
                {
                    var use = hidden.Find(u => SameApplication(u.Source, applications[j], references));
                    if (use == null) continue;
                    links.Add(new(i, j, use.Physical.Args.Cast<TypeNode.Tv>().Select(v => v.I).ToArray()));
                    hidden.Remove(use);
                }
            }
            return links.ToArray();
        }
        // A weak virtual slot can be implemented by either a value or a
        // reference-constrained receiver. Only the latter needs a separate
        // class proof when the material row itself does not already supply it.
        // A nonvirtual entry can forward this same contract to a virtual one.
        var referenceIndices = independentIndices.Where(i =>
            !formals[firstNative + Array.IndexOf(indices, i)].SpecialConstraints.OrEmpty().Contains("class")).ToArray();
        foreach (var i in referenceIndices)
            formals.Add(new BirTypeParameter { Name = "$referenceMaterial$" + i, SpecialConstraints = new[] { "class" } });
        foreach (var prefix in new[] { "$primaryUpper$", "$materialUpper$", "$storageUpper$" })
            foreach (var i in referenceIndices)
                formals.Add(new BirTypeParameter { Name = prefix + i });
        return new(formals.ToArray(), facets, addresses.ToArray()) {
            NativeIndices = indices, RelatedArguments = relatedArguments.ToArray(), RelatedUses = relatedUses.ToArray(),
            LocationUses = LocationLinks(),
            ReferenceIndices = referenceIndices,
            ReferenceStorage = referenceIndices.Select(i => representations.Variable(
                new TypeNode.Tv("method", representations.PhysicalSlot(i).SourceIndex), NullableRepresentationFrame.Role.Storage).I).ToArray()
        };
    }

    internal void ApplyAddressFormals(BirParameter[] parameters)
    {
        for (int i = 0; i < AddressOperands.Length; i++)
        {
            var parameter = parameters[AddressOperands[i]];
            parameter.Type = AddressFormal(i, parameter.Type.Value);
        }
    }

    // A modifier discriminates the selected MethodDef, not the address.
    // Replace the pointee in both declarations and operands, retaining its slot.
    TypeNode AddressFormal(int i, TypeNode signature) => signature is TypeNode.Mod modifier
        ? modifier with { Of = AddressFormal(i, modifier.Of) }
        : new TypeNode.ByRef(new TypeNode.Tv("method", FirstRelated + RelatedArguments.Length + i));

    internal TypeNode[] SelectedSignature(TypeNode[] exact, ReferenceMetadataIndex references,
        IReadOnlyDictionary<string, SupertypeGraph.Def> hierarchy)
    {
        var selected = exact.Select(t => NativeUse(t, references, hierarchy)).ToArray();
        for (int i = 0; i < AddressOperands.Length; i++) selected[AddressOperands[i]] = AddressFormal(i, exact[AddressOperands[i]]);
        return selected;
    }

    internal TypeNode[] AddressArguments(TypeNode[] exact, TypeNode[] owner, TypeNode[] actual) =>
        AddressOperands.Select(i => FBoundStarProjectionErasure.SubstituteDeclarationTypeArguments(
            ((TypeNode.ByRef)SignatureValueTypes.Of(exact[i])).Of, owner, actual)).ToArray();

    BirTypeParameter[] CopyRows() => Parameters.Select(p => (BirTypeParameter)p.DeepClone()).ToArray();

    internal BirTypeParameter[] CloneParameters()
    {
        var rows = CopyRows();
        foreach (var i in ReferenceIndices)
        {
            foreach (var role in UpperRoles)
            {
                var input = UpperInput(i, role);
                rows[input].Constraints = rows[input].Constraints.OrEmpty().Append(new TypeNode.Tv("method", UpperPosition(i, role))).ToArray();
            }
        }
        return rows;
    }

    internal TypeNode[] ForwardTo(ProjectedMethodPlan target, Func<TypeNode,TypeNode> physicalKey)
    {
        var primary = PrimaryArity;
        if (primary != target.PrimaryArity) throw new InvalidOperationException("Projected override primary frames disagree");
        var slots = target.Facets.Select(t => Array.FindIndex(Facets,
            s => s.OwnerIndex == t.OwnerIndex && physicalKey(s.Bound) == physicalKey(t.Bound))).ToArray();
        if (slots.Any(s => s < 0)) throw new InvalidOperationException("Projected override lacks an inherited witness");
        var locations = target.AddressOperands.Select(i => Array.IndexOf(AddressOperands, i)).ToArray();
        if (locations.Any(i => i < 0)) throw new InvalidOperationException("Projected override lacks an inherited address");
        var related = RelatedForwarding(target, physicalKey);
        if (related == null) throw new InvalidOperationException("Projected override lacks inherited native relation evidence");
        if (slots.Length == Facets.Length && slots.Select((s, i) => s == i).All(s => s)
            && NativeIndices.SequenceEqual(target.NativeIndices) && target.AddressOperands.SequenceEqual(AddressOperands)
            && related.Length == RelatedArguments.Length && related.Select((position, i) => position == FirstRelated + i).All(s => s)
            && ReferenceIndices.SequenceEqual(target.ReferenceIndices)) return null;
        var natives = target.NativeIndices.Select(i => Array.IndexOf(NativeIndices, i)).ToArray();
        if (natives.Any(i => i < 0)) throw new InvalidOperationException("Projected override lacks an invariant CLR argument");
        var references = target.ReferenceIndices.Select(ReferencePosition).ToArray();
        if (references.Any(i => i < 0)) throw new InvalidOperationException("Projected override lacks a reference-material proof");
        return Enumerable.Range(0, primary).Concat(slots.Select(s => primary + s)).Concat(natives.Select(i => primary + Facets.Length + i))
            .Concat(related).Concat(locations.Select(i => FirstRelated + RelatedArguments.Length + i))
            .Concat(references).Concat(target.UpperArguments(UpperPosition)).Select(i => (TypeNode)new TypeNode.Tv("method", i)).ToArray();
    }

    internal int[] RelatedForwarding(ProjectedMethodPlan target, Func<TypeNode,TypeNode> physicalKey)
    {
        var positions = Enumerable.Repeat(-1, target.RelatedArguments.Length).ToArray();
        foreach (var use in target.RelatedUses)
        {
            var source = RelatedUses.FirstOrDefault(candidate => physicalKey(candidate.Source) == physicalKey(use.Source));
            if (source == null) return null;
            for (var i = 0; i < use.Physical.Args.Length; i++)
                if (use.Physical.Args[i] is TypeNode.Tv v && target.IsRelated(v.I))
                {
                    if (source.Physical.Args[i] is not TypeNode.Tv row || !IsRelated(row.I)) return null;
                    positions[v.I - target.FirstRelated] = row.I;
                }
        }
        return Array.IndexOf(positions, -1) < 0 ? positions : null;
    }

    internal TypeNode[] RelatedOnSlot(ProjectedMethodPlan slot, Func<int, int> primaryPosition,
        IEnumerable<TypeNode> signature, ReferenceMetadataIndex references)
    {
        if (RelatedArguments.Length == 0) return [];
        var arguments = new TypeNode[RelatedArguments.Length];
        foreach (var use in RelatedUses)
        {
            var open = (TypeNode.Fqn)TypedExecutableFrames.RewriteType(use.Source,
                v => v.Scope == "method" ? new TypeNode.Tv("method", primaryPosition(v.I)) : v);
            var supplied = slot?.DependentNativeUse(open, references);
            if (supplied == null)
            {
                // An ordinary signature can carry the very same construction
                // without supplemental slots. Its selected open TypeSpec,
                // not a newly chosen material or weak witness, proves that.
                foreach (var type in signature)
                    BirGraphNameFields.VisitTypeNodes(type, t => {
                        if (t is TypeNode.Fqn f && SameApplication(open, f, references)) supplied = f;
                    });
            }
            if (supplied == null)
                throw new InvalidOperationException("The selected virtual slot does not supply the required native construction");
            for (var i = 0; i < use.Physical.Args.Length; i++)
                if (use.Physical.Args[i] is TypeNode.Tv v && IsRelated(v.I))
                    arguments[v.I - FirstRelated] = supplied.Args[i];
        }
        return arguments;
    }

    internal ProjectedMethodPlan OnOwner(TypeNode[] arguments)
    {
        var parameters = CopyRows();
        foreach (var p in parameters)
            if (p.Constraints.HasValue) p.Constraints = p.Constraints.Value.Select(c => SupertypeGraph.SubstOwnerTvs(c, arguments)).ToArray();
        return this with { Parameters = parameters, Facets = Facets.Select((f, i) => f with {
            Bound = SupertypeGraph.SubstOwnerTvs(f.Bound, arguments),
            Evidence = parameters[PrimaryArity + i].Constraints.OrEmpty() }).ToArray() };
    }

    internal sealed record Application(bool Projected, TypeNode[] Arguments);

    internal Application Close(TypeNode[] actual, TypeNode[] ownerArgs, BirMethodWitness[] candidates,
        BirTypeParameter[] original, NullableRepresentationFrame representations, bool requireProjectedEntry,
        Func<TypeNode, TypeNode, TypeNode[], TypeNode> lexicalProof, Func<TypeNode, TypeNode, bool> declares,
        Func<TypeNode, TypeNode, bool> proves)
    {
        var arguments = actual.ToArray();
        foreach (var candidate in candidates)
            if (Facets.Any(f => f.OwnerIndex == candidate.Argument.Value))
                arguments[candidate.Argument.Value] = candidate.Primary.Value;
        TypeNode Closed(TypeNode bound) => FBoundStarProjectionErasure.SubstituteDeclarationTypeArguments(bound, ownerArgs, arguments);
        TypeNode Facet(ProjectedClassStorageFrame.WitnessSlot slot)
        {
            var bound = Closed(slot.Bound);
            var constraints = (slot.Evidence ?? [slot.Bound]).Select(Closed).ToArray();
            var evidence = candidates.FirstOrDefault(c => c.Argument.Value == slot.OwnerIndex);
            if (evidence != null)
            {
                var choices = new[] { actual[slot.OwnerIndex] }.Concat(evidence.Interfaces.Value).Append(evidence.Primary.Value);
                return choices.FirstOrDefault(t => constraints.All(c => proves(t, c)))
                    ?? throw new NotSupportedException("No single CLR type argument satisfies the projected method's interface constraints");
            }
            return lexicalProof(actual[slot.OwnerIndex], bound, constraints);
        }
        if (representations is { } map)
            for (var i = 0; i < actual.Length; i++)
            {
                var source = map.SourcePosition(map.PhysicalSlot(i).SourceIndex);
                if (source == i) continue;
                var bounds = original[i].Constraints.OrEmpty().Select(Closed).ToArray();
                if (bounds.Length == 0) continue;
                // A companion is one CLR type argument. Its witness must
                // satisfy the whole conjunction, not just one interface.
                if (lexicalProof(actual[source], bounds[0], bounds) is { } proof) arguments[i] = proof;
                else if (!bounds.All(b => declares(actual[i], b)) && bounds.All(b => declares(actual[source], b)))
                    arguments[i] = actual[source];
            }
        var proofs = Facets.Select(Facet).ToArray();
        if (proofs.All(p => p == null) && !requireProjectedEntry) return new(false, arguments);
        // Nominal and material arguments close independently. For B : A,
        // if A's class witness changed, B's nominal row can use that same
        // witness; its more precise CLR container argument remains separate.
        var closedNominal = new HashSet<int>();
        void CloseNominal(int i)
        {
            if (!closedNominal.Add(i) || Parameters[i].Constraints.OrEmpty() is not
                [TypeNode.Tv { Scope: "method" } upper] || !NativeIndices.Contains(upper.I)) return;
            CloseNominal(upper.I);
            if (arguments[upper.I] != actual[upper.I] && arguments[i] != arguments[upper.I] &&
                !declares(arguments[i], arguments[upper.I]) && !proves(arguments[i], arguments[upper.I]))
                arguments[i] = arguments[upper.I];
        }
        foreach (var i in NativeIndices) CloseNominal(i);
        // A projected callee may need just the interface, not the class.
        // Bind its ordinary parameter to evidence for the constraints on
        // that selected entry, leaving its independent nullable slot alone.
        if (representations != null)
            foreach (var source in representations.NullableIndices)
            {
                var i = representations.SourcePosition(source);
                var bounds = Parameters[i].Constraints.OrEmpty().Select(Closed).ToArray();
                if (actual[i] is TypeNode.Tv && bounds.Length != 0 && !bounds.All(c => declares(actual[i], c)) &&
                    lexicalProof(actual[i], bounds[0], bounds) is { } witness) arguments[i] = witness;
            }
        return new(true, arguments.Concat(proofs.Select((p, i) => p ?? actual[Facets[i].OwnerIndex])).ToArray());
    }
}
