using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class CapturedGenericInvocation
{
    // A closed CLR construction can flow into a separately compiled, opaque
    // Kotlin value slot. At its typed origin we can supply executable code for
    // the exact argument without inspecting the value or predicting its uses.
    internal static void SupplyCapturedTypes(IReadOnlyList<BirFileDeclaration> roots, ReferenceMetadataIndex refs)
    {
        var projectedViews = refs.CapturedStorageViewPositions();
        if (projectedViews.Count == 0) return;
        var hierarchy = SupertypeGraph.CollectSource(roots);
        var cache = new Dictionary<TypeNode.Fqn, TypeNode[]>();
        var nativeType = refs.PlatformTypeNode("System.Type");
        var noResult = new TypeNode.Fqn("void");
        var owned = refs.OwnsStdlibRuntimeDeclaration(RuntimeOwner);
        const string method = "supplyCapturedType";
        BirMemberReference imported = null;

        foreach (var root in roots)
            root.VisitChildSlots(Visit);

        void Visit(BirGraphSlot slot)
        {
            var node = slot.Value;
            if (node == null || node is IBirExecutablePayload or BirAttribute or BirExpressionQuote) return;
            node.VisitChildSlots(Visit);
            if (PhysicalProducer(node, refs) is not { } produced || CaptureOwner(produced) is not { } owner)
                return;
            var supplied = Arguments(owner);
            if (supplied.Length == 0) return;

            // Run after the original constructor/return succeeds, before its
            // value crosses the surrounding edge. The exact original value is
            // still used, including null, and the producer is evaluated once.
            var value = new BirVariable {
                Type = BirGraphValue.CopyType(produced), Init = OptionalField<IBirExpression>.Of((IBirExpression)node),
            };
            slot.Replace(new BirValueBlock {
                Type = BirGraphValue.CopyType(produced),
                Stmts = OptionalField<IBirStatement[]>.Of([value, .. supplied.Select(argument =>
                    new BirExpressionStatement { Expr = OptionalField<IBirExpression>.Of(Supply(argument)) })]),
                Result = new BirLocal { Binding = value.Binding },
            });
        }

        IBirExpression Supply(TypeNode argument)
        {
            var token = ClassRef(BirGraphValue.CopyType(argument));
            var types = new[] { BirGraphValue.CopyType(argument) };
            if (owned)
            {
                var signature = new TypeNode.Fn(false, noResult, [nativeType]);
                return LocalRuntimeStaticCalls.KotlinGenericCall(RuntimeOwner, method, signature, signature, types, noResult, token);
            }
            imported ??= ClrMemberResolution.BindGeneratedStatic(refs,
                new TypeNode.Fqn(RuntimeOwner) { Assembly = refs.CompileStdlibName }, method, 1, [RuntimeTypeAlias(refs)]);
            return new BirGenericStatic {
                Type = ClrMemberResolution.ExactDeclaringOwner(imported), Method = imported.Name,
                MemberRef = imported, TypeArgs = types, Args = new IBirExpression[] { token }, Ret = noResult,
            };
        }

        TypeNode[] Arguments(TypeNode.Fqn owner)
        {
            if (cache.TryGetValue(owner, out var arguments)) return arguments;
            var result = new List<TypeNode>();
            foreach (var (view, _) in SupertypeGraph.ReachableFromClass(owner, hierarchy, refs))
            {
                if (view.Args is not { Length: > 0 } parts || view.DeclarationAssembly == null && hierarchy.ContainsKey(view.Name)
                    || refs.ReferenceTypeOf(view, parts.Length) is not { } selected
                    || !projectedViews.TryGetValue(selected, out var positions)) continue;
                foreach (var position in positions)
                {
                    var part = parts[position];
                    if (part is TypeNode.Tv { Scope: "type" or "method" } || ClosedToken(part)) result.Add(part);
                }
            }
            return cache[owner] = result.Distinct().ToArray();
        }

        // Supplying T itself cannot expand a generic frame. Supplying F<T>
        // can cause the operation instantiated at T to require F<F<T>>, etc.
        // Closed tokens must also be visible here: a public CLR type can
        // implement an interface over an inaccessible argument.
        bool ClosedToken(TypeNode type) => type switch {
            TypeNode.Fqn named => !SignatureValueTypes.IsVoid(named) && !ByRefLike(named, refs)
                && (named.DeclarationAssembly is not { } scope || refs.ResolvePhysicalMemberOwner(named, scope) is { IsVisible: true })
                && (named.Args == null || named.Args.All(ClosedToken)),
            TypeNode.Array array => ClosedToken(array.Elem),
            TypeNode.Oblivious oblivious => ClosedToken(oblivious.Of),
            TypeNode.Nullable nullable => ClosedToken(nullable.Of),
            _ => false,
        };
    }

    static TypeNode PhysicalProducer(BirGraphValue node, ReferenceMetadataIndex refs)
    {
        // Constructors own the physical application even when their containing
        // Kotlin factory returns object. Do not inspect that factory's signature.
        if (node is BirNew construction) return construction.Type.OrDefault();
        if (node is BirNewClr clrConstruction) return clrConstruction.Type.OrDefault();

        // An incoming CLR result owns its application in the selected MemberRef.
        // A Kotlin result may instead describe a logical view, not its backing
        // construction; that producer supplies at its own typed origin.
        var member = node switch {
            BirCallStatic call => call.MemberRef.OrDefault(),
            BirCallInstance call => call.MemberRef.OrDefault(),
            BirConstrainedCall call => call.MemberRef.OrDefault(),
            BirNativeStatic call => call.MemberRef.OrDefault(),
            BirNativeInstance call => call.MemberRef.OrDefault(),
            BirGenericStatic call => call.MemberRef.OrDefault(),
            BirGenericInstance call => call.MemberRef.OrDefault(),
            BirPropertyGet property => property.MemberRef.OrDefault(),
            _ => null,
        };
        // MemberRefs here already name the shipped definition. In particular,
        // a runtime-only stdlib helper need not exist in the reference twin.
        if (member?.ReturnType.OrDefault() is not { } declared
            || ClrMemberResolution.ExactDeclaringOwner(member) is not { } declaring
            || refs.ResolvePhysicalMemberOwner(declaring, member.Assembly.Value) is not { } definition
            || ReferenceMetadataReader.IsDotKtEmittedAssembly(definition.Assembly)) return null;
        var result = SignatureValueTypes.Of(PhysicalValueCoercion.Close(declared, declaring.Args, node.ApplicationTypeArguments.OrDefault()));
        return CaptureOwner(result) is { } application && !ByRefLike(application, refs) ? result : null;
    }
}

sealed partial class ReferenceMetadataIndex
{
    internal Dictionary<ReferenceTypeKey, int[]> CapturedStorageViewPositions()
    {
        var views = new Dictionary<ReferenceTypeKey, HashSet<int>>();
        if (ScopedReference(CompileStdlibName) is not { } stdlib) return new();
        foreach (var (exact, alias) in stdlib.DotKt.AliasesByTypeDef)
        {
            var key = new ReferenceTypeKey(stdlib.Name, exact);
            var frame = NullableFrameOf(key);
            var arity = frame?.SourceArity ?? TypeArity(key);
            if (arity == 0 || TypeParameterRows(key) is not { } rows
                || alias.Assembly is { } provider && !_snapshot.Universe.References(provider)) continue;
            var variances = rows.Select(row => row.Variance.OrDefault()).ToArray();
            var invariant = Enumerable.Range(0, arity).Where(position =>
                variances[frame?.SourcePosition(position) ?? position] is not ("out" or "in")).ToArray();
            if (invariant.Length == 0) continue;

            // This is the same declaration-owned opaque alias rule consumed
            // by CapturedParameterWitnesses. Feed it the selected TypeDef's
            // own rows and alias; the canonical spelling is only vocabulary
            // for the erasure policy, not a reverse lookup of the declaration.
            var logical = new TypeNode.Fqn(ReferenceDotKtMetadata.CanonicalSpelling(exact),
                Enumerable.Range(0, arity).Select(index => (TypeNode)new TypeNode.Tv("type", index)).ToArray());
            if (!AliasVarianceRepresentation.RequiresErasureFromSource(logical, this, variances, frame, alias)
                || AliasTypeKey(key) is not { } physical) continue;
            if (!views.TryGetValue(physical, out var positions)) views.Add(physical, positions = new());
            positions.UnionWith(invariant);
        }
        return views.ToDictionary(entry => entry.Key, entry => entry.Value.Order().ToArray());
    }
}
