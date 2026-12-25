using System.Collections.Immutable;
using System.Reflection;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ForeignStarProjectionBinding
{
    internal sealed record SourceMaterialization(BirFileDeclaration File,
        IReadOnlyList<BirClassDefinition> AppendedTypes);

    // What a declaration proves about its local: the type its initializer has after binding, and the closed
    // view a star-typed immutable local was initialized from.
    sealed record LocalFacts(TypeNode DependentType, TypeNode.Fqn ClosedView);

    internal static void ResetModule()
    {
        ContinueWithProjection(null, null);
        _localClrAliases = new Dictionary<string, string>(StringComparer.Ordinal);
        BeginBinding(null, resetUsage: true);
    }

    // The initial owner resets usage/adapter numbering once for the module.
    // ApplyLate deliberately retains that usage and continues the same names.
    static void BeginBinding(IReadOnlyDictionary<string, string> owners, bool resetUsage)
    {
        _bindProjectedHelpers = !resetUsage;
        if (resetUsage) { UsedRuntimeFallback = false; _nextDelegateAdapter = 0; }
        _localExistentialOwners = owners ?? new Dictionary<string, string>(StringComparer.Ordinal);
        _reservedNames = new HashSet<string>(StringComparer.Ordinal);
        _nextTemp = 0;
    }

    internal static IReadOnlyList<SourceMaterialization> ApplyAll(IReadOnlyList<BirFileDeclaration> roots,
        IReadOnlyDictionary<string, string> localExistentialOwners, ReferenceMetadataIndex refs,
        IReadOnlyDictionary<string, string> localClrAliases, Func<TypeNode, bool, TypeNode> projectValueType,
        Func<TypeNode,TypeNode> materialMethodArgument, Action<IReadOnlyList<BirClassDefinition>> projectMaterialized,
        Func<string, bool> localNativeOwner = null)
    {
        _localClrAliases = localClrAliases ?? new Dictionary<string, string>(StringComparer.Ordinal);
        ContinueWithProjection(projectValueType, materialMethodArgument);
        return BindSourceRoots(roots, localExistentialOwners, refs, resetUsage: true,
            admitMaterialized: null, projectMaterialized, localNativeOwner);
    }

    internal static IReadOnlyList<SourceMaterialization> ApplyLate(IReadOnlyList<BirFileDeclaration> roots,
        IReadOnlyDictionary<string, string> localExistentialOwners, ReferenceMetadataIndex refs,
        SourceHelperBinder sourceHelpers,
        Action<BirFileDeclaration, IReadOnlyList<BirClassDefinition>> admitMaterialized,
        Action<IReadOnlyList<BirClassDefinition>> projectMaterialized,
        Func<string, bool> localNativeOwner = null)
        => BindSourceRoots(roots, localExistentialOwners, refs, resetUsage: false,
            admitMaterialized ?? throw new ArgumentNullException(nameof(admitMaterialized)), projectMaterialized, localNativeOwner,
            sourceHelpers);

    static IReadOnlyList<SourceMaterialization> BindSourceRoots(IReadOnlyList<BirFileDeclaration> roots,
        IReadOnlyDictionary<string, string> localExistentialOwners, ReferenceMetadataIndex refs, bool resetUsage,
        Action<BirFileDeclaration, IReadOnlyList<BirClassDefinition>> admitMaterialized,
        Action<IReadOnlyList<BirClassDefinition>> projectMaterialized, Func<string, bool> localNativeOwner,
        SourceHelperBinder sourceHelpers = null)
    {
        BeginBinding(localExistentialOwners, resetUsage);
        void Names(BirGraphValue node)
        {
            if (node is IBirExecutablePayload) return;
            node.VisitNameFields(name => _reservedNames.Add(name), includeVariableNames: false);
            node.VisitChildren(Names);
        }
        foreach (var root in roots) Names(root);
        var result = new List<SourceMaterialization>();
        var writes = new SourceGraphRewrite.LocalWrites(roots);
        foreach (var file in roots)
        {
            var synthesized = new HashSet<BirClosureDefinition>(ReferenceEqualityComparer.Instance);
            Walk(new BirGraphSlot(() => file, _ => throw new InvalidOperationException("A file is not an expression")), null,
                ImmutableDictionary.Create<string, LocalFacts>(StringComparer.Ordinal));
            result.Add(MaterializeSourceAdapters(file, synthesized, refs, admitMaterialized, projectMaterialized));

            ImmutableDictionary<string, LocalFacts> Walk(BirGraphSlot slot, BirGraphValue owner,
                ImmutableDictionary<string, LocalFacts> locals)
            {
                var node = slot.Value;
                if (node is null or IBirExecutablePayload) return locals;
                if (node is BirLocal { Name.HasValue: true } local
                    && locals.GetValueOrDefault(local.Name.Value)?.DependentType is { } localType)
                    local.Sty = BirGraphValue.CopyType(localType);
                // The view is a fact of the authored initializer; binding below may replace that expression.
                var variable = node as BirVariable;
                var view = variable == null ? null : DeclaredClosedView(variable, owner, writes,
                    name => locals.GetValueOrDefault(name)?.ClosedView, refs);
                locals = SourceGraphRewrite.VisitChildren(node, locals, (child, scope) => Walk(child, node, scope));
                if (variable is { Name.HasValue: true })
                {
                    TypeNode dependent = null;
                    if (variable.Init.HasValue && BirNodeType.Of(variable.Init.Value as BirGraphNode) is { } initial
                        && IsForeignStarType(initial, refs))
                        variable.Type = BirGraphValue.CopyType(dependent = initial);
                    // A declaration without facts still hides an outer one of the same name.
                    locals = dependent == null && view == null ? locals.Remove(variable.Name.Value)
                        : locals.SetItem(variable.Name.Value, new(dependent, view));
                }
                if (localNativeOwner != null && ReadSourceCall(node) is { Receiver: not null } access
                    && TryLocalNativeStarOwner(access.Owner, localNativeOwner, out _, out _))
                    throw new NotSupportedException(
                        $"bir2cir: a member on projected local CLR owner '{TypeNode.ToJson(access.Owner)}' requires a concrete construction");
                var replacement = (_bindProjectedHelpers ? RewriteSourceStaticHelper(node, refs, sourceHelpers) : null)
                    ?? RewriteSourceClassifier(node, refs, localNativeOwner, locals)
                    ?? RewriteSourceCall(node, refs, synthesized, locals);
                if (replacement == null) return locals;
                UsedRuntimeFallback = true;
                slot.Replace(node is BirSetField ? SourceStatement(replacement) : (BirGraphValue)replacement);
                return locals;
            }

        }
        return result;
    }

    static SourceMaterialization MaterializeSourceAdapters(BirFileDeclaration file,
        HashSet<BirClosureDefinition> synthesized, ReferenceMetadataIndex refs,
        Action<BirFileDeclaration, IReadOnlyList<BirClassDefinition>> admitMaterialized,
        Action<IReadOnlyList<BirClassDefinition>> projectMaterialized)
    {
        var occurrences = new List<ClosureSynthesis.MaterializedOccurrence>();
        Find(new BirGraphSlot(() => file, _ => throw new InvalidOperationException("A file is not an expression")), default);
        var materialized = ClosureSynthesis.ApplyMaterialized(file, occurrences, refs);
        // Report the exact already-attached records before their narrow
        // projection can require declaration/proof bindings. Initial entry's
        // null admission retains its original report-after-project order.
        admitMaterialized?.Invoke(file, materialized.AppendedTypes);
        projectMaterialized(materialized.AppendedTypes);
        foreach (var type in materialized.AppendedTypes) SharedSyntheticSynthesis.DropSyntheticTypeArgs(type);
        return new(file, materialized.AppendedTypes);

        void Find(BirGraphSlot slot, ClosureSynthesis.CaptureContext context)
        {
            var node = slot.Value;
            if (node is null or IBirExecutablePayload) return;
            context = ClosureSynthesis.ContextFor(node, context);
            if (node is BirNewClosure { SynthClass.HasValue: true } closure
                && synthesized.Contains(closure.SynthClass.Value))
            {
                occurrences.Add(new(slot, context));
                return;
            }
            node.VisitChildSlots(child => Find(child, context));
        }
    }

    // Selection facts do not own executable operands. Rendering consumes the
    // selected CLR declaration and its reached view, not a new runtime overload search.
    abstract record ForeignMember(TypeNode DeclaringView, TypeNode DeclarationReturn);
    sealed record ForeignMethod(TypeNode DeclaringView, TypeNode DeclarationReturn, bool ReturnsVoid, MethodInfo Method,
        BirMemberReference Reference)
        : ForeignMember(DeclaringView, DeclarationReturn);
    sealed record ForeignField(TypeNode DeclaringView, TypeNode DeclarationReturn, MemberRefNode Reference)
        : ForeignMember(DeclaringView, DeclarationReturn);

    static ForeignMember SelectForeignMember(TypeNode.Fqn owner, string sourceName, string propertyAccess,
        int methodArity, TypeNode[] signature, ReferenceMetadataIndex refs,
        BirMemberReference selectedReference = null, string declarationId = null, string nativeKey = null,
        BirMemberReference selectedStorage = null)
    {
        if ((selectedReference ?? selectedStorage) is { Kind: { HasValue: true, Value: MemberRefNode.Kinds.Field } } field)
            return new ForeignField(ClrMemberResolution.ExactDeclaringOwner(field),
                SignatureValueTypes.Of(field.ReturnType.Value), TypedCirProjection.ProjectMemberReference(field));
        // The selected storage gives us the accessor's open declaration.
        // Its mapped application is not proof of an invariant CLR receiver;
        // compute the reached view for that exact accessor on this receiver.
        var selectedAccessor = selectedStorage == null ? null : refs.ResolveSelectedMethod(selectedStorage)
            ?? throw new InvalidOperationException("The projected property has no selected CLR accessor");
        if (refs.TryBindSelectedForeignStarMethod(owner, sourceName, propertyAccess, methodArity, signature,
            out var view, out var ret, out var isVoid, out var method, selectedReference, declarationId, nativeKey, selectedAccessor))
            return new ForeignMethod(view, ret, isVoid, method, selectedReference);
        throw new NotSupportedException($"bir2cir: cannot bind exact foreign star member `{owner.Name}.{sourceName}`/"
            + $"{signature.Length}<{methodArity}>");
    }

    static bool SelectForeignOwner(TypeNode.Fqn authored, TypeNode receiverType, ReferenceMetadataIndex refs,
        out TypeNode.Fqn owner, out TypeNode nominalReceiver)
    {
        nominalReceiver = null;
        if (TryForeignStarOwner(authored, refs, out owner, out _)) return true;
        if (!TryForeignStarOwner(receiverType, refs, out owner, out _)) return false;
        // An explicitly selected base construction is a nominal recovery, not
        // a proof that the receiver has the same existential generic closure.
        if (!ContainsExistential(authored) && !AliasVarianceRepresentation.RequiresErasure(owner, refs)
            && refs.ResolveForeignProjectionType(authored) is { } nominal
            && nominal != refs.ResolveForeignProjectionType(owner)
            && nominal.GetGenericArguments().Length == (authored.Args?.Length ?? 0))
        {
            nominalReceiver = authored;
            return false;
        }
        return true;
    }

    static void ValidateForeignMethod(TypeNode.Fqn owner, string name, TypeNode[] signature,
        TypeNode result, ReferenceMetadataIndex refs)
    {
        if (signature.Any(t => t is TypeNode.ByRef))
            throw new NotSupportedException($"bir2cir: foreign star member `{owner.Name}.{name}` has ref/out parameters; "
                + "the object[] reflection ABI cannot preserve managed-reference aliasing");
        if (result is TypeNode.ByRef)
            throw new NotSupportedException($"bir2cir: foreign star member `{owner.Name}.{name}` has a ref return; "
                + "the object reflection ABI cannot preserve lvalue identity");
        if (signature.Any(t => ContainsByRefLike(t, refs)) || ContainsByRefLike(result, refs))
            throw new NotSupportedException($"bir2cir: foreign star member `{owner.Name}.{name}` contains a byref-like parameter or result; "
                + "the object reflection ABI cannot box that signature");
    }

    sealed record ForeignResult(TypeNode AdapterType, TypeNode.Fn Target, bool Adapt, TypeNode Projected);
    static ForeignResult PlanForeignResult(TypeNode declaration, TypeNode semantic, TypeNode.Fqn owner,
        ReferenceMetadataIndex refs, TypeNode[] selectedOwnerArguments, IReadOnlyList<TypeNode> methodArguments = null,
        bool field = false)
    {
        // The open declaration's slots belong to its selected declaring application,
        // not to the projected receiver or to the caller supplying the actuals.
        var resultOwnerArguments = selectedOwnerArguments ?? AliasVarianceRepresentation.ResultOwnerArguments(owner, refs);
        // The semantic result is already instantiated in the caller frame.
        var adapter = semantic;
        var target = UnwrapFunction(adapter);
        var adapt = UnwrapFunction(declaration) is { } declaredFunction && (field || !declaredFunction.Suspend)
            && DependsOnProjectedOwnerSlot(declaration, resultOwnerArguments) && target != null;
        var projected = field && adapt ? null : ProjectResult(declaration, resultOwnerArguments, refs, methodArguments);
        // The native view's open argument selects a member, not a cast for a
        // Kotlin value. Keep a distinct caller value slot if supplied;
        // otherwise let the consumer impose its own physical type.
        if (selectedOwnerArguments == null && declaration is TypeNode.Tv { Scope: "type" } && projected is TypeNode.Tv &&
            (semantic is TypeNode.Tv || IsObjectish(semantic)) && AliasVarianceRepresentation.RequiresErasure(owner, refs))
            projected = semantic == projected ? AnyN : semantic;
        return new(adapter, target, adapt, projected);
    }

    internal static bool TryLocalNativeStarOwner(TypeNode target, Func<string, bool> localNativeOwner,
        out TypeNode.Fqn owner, out bool nullable)
    {
        nullable = false;
        while (target is TypeNode.Nullable or TypeNode.Oblivious)
            if (target is TypeNode.Nullable n) { nullable = true; target = n.Of; }
            else target = ((TypeNode.Oblivious)target).Of;
        owner = target as TypeNode.Fqn;
        return owner?.Args is { Length: > 0 } args && localNativeOwner?.Invoke(owner.Name) == true
            && args.Any(ContainsExistential);
    }

    sealed record ForeignClassifier(TypeNode.Fqn Owner, bool Nullable, TypeNode.Fqn OpenType, string Method, TypeNode Result, bool Local);
    static ForeignClassifier PlanForeignClassifier(string kind, TypeNode target, ReferenceMetadataIndex refs,
        Func<string, bool> localNativeOwner)
    {
        var local = TryLocalNativeStarOwner(target, localNativeOwner, out var owner, out var nullable);
        if (!local && !TryForeignStarOwner(target, refs, out owner, out nullable)) return null;
        if (refs.IsByRefLikeFqn(owner))
            throw new NotSupportedException($"bir2cir: foreign byref-like generic star projection `{owner.Name}<*>` has no boxable CLR existential representation");
        var open = (local ? owner with { Args = null } : OpenType(owner, refs))
            ?? throw new NotSupportedException($"bir2cir: cannot resolve foreign star classifier `{owner.Name}`/{owner.Args.Length}");
        return new(owner, nullable, open,
            kind switch { "isInst" => "starProjectionIsInstance", "isInstRef" => "starProjectionSafeCast", _ => "starProjectionCast" },
            kind == "isInst" ? Bool : kind == "cast" ? Any : AnyN, local);
    }

    static IBirExpression RewriteSourceClassifier(BirGraphValue node, ReferenceMetadataIndex refs,
        Func<string, bool> localNativeOwner = null, ImmutableDictionary<string, LocalFacts> locals = null)
    {
        var (kind, target, operand) = node switch {
            BirIsInstance value => ("isInst", value.Type.OrDefault(), value.E.OrDefault()),
            BirInstanceOrNull value => ("isInstRef", value.Type.OrDefault(), value.E.OrDefault()),
            BirCast value => ("cast", value.Type.OrDefault(), value.E.OrDefault()),
            _ => (null, (TypeNode)null, (IBirExpression)null),
        };
        if (operand == null || PlanForeignClassifier(kind, target, refs, localNativeOwner) is not { } plan) return null;
        var (owner, nullable, open, method, result, local) = plan;
        var typeToken = refs.PlatformTypeNode("System.Type");
        var nullableTypeToken = new TypeNode.Nullable(typeToken);
        var hint = local ? SourceConstant(nullableTypeToken, new BirLiteral.NullLiteral())
            : SourceClosedViewHint(operand, owner, open, refs, locals, preferExplicit: true);
        IBirExpression Invoke(IBirExpression value) => SourceCall(method, new[] { AnyN, typeToken, nullableTypeToken }, result,
            value, SourceClassRef(open), hint);
        if (!nullable || kind == "isInstRef") return Invoke(operand);
        var temp = FreshTemp();
        return SourceBlock(new[] { SourceVariable(temp, AnyN, operand) }, new BirConditional {
            Cond = Expr(SourceBinary("===", SourceLocal(temp), SourceConstant(AnyN, new BirLiteral.NullLiteral()))),
            Then = Expr(kind == "isInst" ? SourceConstant(Bool, new BirLiteral.BooleanLiteral(true))
                : SourceConstant(AnyN, new BirLiteral.NullLiteral())),
            Else = Expr(Invoke(SourceLocal(temp))),
        });
    }

    sealed record SourceCallInput(string Name, string Property, bool Static, TypeNode Owner,
        IBirExpression Receiver, Action<IBirExpression> SetReceiver, TypeNode[] Signature,
        TypeNode[] MethodArguments, IBirExpression[] Arguments, IBirExpression SetValue, TypeNode Result,
        BirMemberReference Reference = null, string DeclarationId = null, string NativeKey = null,
        BirMemberReference SelectedStorage = null);

    static SourceCallInput ReadSourceCall(BirGraphValue node) => node switch {
        BirCallInstance value => new(value.Method.OrDefault(), value.Prop.OrDefault(), value.Static.OrDefault(),
            value.OwnerType.OrDefault(), value.Recv.OrDefault(), receiver => value.Recv = Expr(receiver),
            value.Sig.OrDefault() ?? value.ArgTypes.OrDefault() ?? value.ResolvedMemberParams.OrDefault(),
            value.TypeArgs.OrEmpty(), value.Args.OrEmpty(), null, value.Ret.OrDefault() ?? BirNodeType.Of(value),
            value.MemberRef.OrDefault(), value.DeclarationId.OrDefault(), value.NativeMethodKey.OrDefault()),
        BirNativeInstance value => new(value.Method.OrDefault(), value.Prop.OrDefault(), false,
            value.Type.OrDefault(), value.Recv.OrDefault(), receiver => value.Recv = Expr(receiver),
            value._foreignDeclarationSignature.OrDefault()?.Types.ToArray() ?? value.Sig.OrDefault()
                ?? value.ArgTypes.OrDefault() ?? value.ResolvedMemberParams.OrDefault(),
            value.TypeArgs.OrEmpty(), value.Args.OrEmpty(), null, value.Ret.OrDefault() ?? BirNodeType.Of(value),
            value.MemberRef.OrDefault(), NativeKey: value.NativeMethodKey.OrDefault()),
        BirGenericInstance value => new(value.Method.OrDefault(), null, false,
            value.Type.OrDefault(), value.Recv.OrDefault(), receiver => value.Recv = Expr(receiver),
            value._foreignDeclarationSignature.OrDefault()?.Types.ToArray() ?? value.ResolvedMemberParams.OrDefault(),
            value.TypeArgs.OrEmpty(), value.Args.OrEmpty(), null, value.Ret.OrDefault() ?? BirNodeType.Of(value),
            value.MemberRef.OrDefault(), NativeKey: value.NativeMethodKey.OrDefault()),
        BirConstrainedCall value => new(value.Method.OrDefault(), value.Prop.OrDefault(), false,
            value.Iface.OrDefault(), value.Recv.OrDefault(), receiver => value.Recv = Expr(receiver),
            value._foreignDeclarationSignature.OrDefault()?.Types.ToArray() ?? value.Sig.OrDefault()
                ?? value.ArgTypes.OrDefault() ?? value.ResolvedMemberParams.OrDefault(),
            value.TypeArgs.OrEmpty(), value.Args.OrEmpty(), null, value.Ret.OrDefault() ?? BirNodeType.Of(value),
            value.MemberRef.OrDefault(), value.DeclarationId.OrDefault(), value.NativeMethodKey.OrDefault()),
        BirPropertyGet value => new(value.Name.OrDefault(), "get", value.Static.OrDefault(),
            value.Type.OrDefault(), value.Recv.OrDefault(), receiver => value.Recv = Expr(receiver),
            value._foreignDeclarationSignature.OrDefault()?.Types.ToArray() ?? value.Sig.OrDefault()
                ?? value.ResolvedMemberParams.OrDefault(),
            Array.Empty<TypeNode>(), Array.Empty<IBirExpression>(), null, value.Ret.OrDefault() ?? BirNodeType.Of(value),
            value.MemberRef.OrDefault(), value.DeclarationId.OrDefault(), SelectedStorage: value.SelectedStorage.OrDefault()),
        BirPropertySet value => new(value.Name.OrDefault(), "set", value.Static.OrDefault(),
            value.Type.OrDefault(), value.Recv.OrDefault(), receiver => value.Recv = Expr(receiver),
            value._foreignDeclarationSignature.OrDefault()?.Types.ToArray() ?? value.Sig.OrDefault()
                ?? value.ResolvedMemberParams.OrDefault(),
            Array.Empty<TypeNode>(), Array.Empty<IBirExpression>(), value.Value.OrDefault(), BirNodeType.Of(value),
            value.MemberRef.OrDefault(), value.DeclarationId.OrDefault(), SelectedStorage: value.SelectedStorage.OrDefault()),
        BirFieldGet field when field.MemberRef.OrDefault()?.Kind.OrDefault() == MemberRefNode.Kinds.Field =>
            new(field.Name.OrDefault(), "get", false, field.OwnerType.OrDefault(), field.Recv.OrDefault(),
                receiver => field.Recv = Expr(receiver), null, [], [], null,
                field.Ret.OrDefault() ?? BirNodeType.Of(field), field.MemberRef.Value),
        BirFieldSetExpression field when field.MemberRef.OrDefault()?.Kind.OrDefault() == MemberRefNode.Kinds.Field =>
            new(field.Name.OrDefault(), "set", false, field.OwnerType.OrDefault(), field.Recv.OrDefault(),
                receiver => field.Recv = Expr(receiver), null, [], [], field.Value.OrDefault(),
                BirNodeType.Of(field), field.MemberRef.Value),
        BirSetField field when field.MemberRef.OrDefault()?.Kind.OrDefault() == MemberRefNode.Kinds.Field =>
            new(field.Name.OrDefault(), "set", false, field.OwnerType.OrDefault(), field.Recv.OrDefault(),
                receiver => field.Recv = Expr(receiver), null, [], [], field.Value.OrDefault(),
                null, field.MemberRef.Value),
        _ => null,
    };

    static IBirExpression RewriteSourceCall(BirGraphValue node, ReferenceMetadataIndex refs,
        HashSet<BirClosureDefinition> synthesized, ImmutableDictionary<string, LocalFacts> locals = null)
    {
        var input = ReadSourceCall(node);
        if (input == null || input.Static || input.Receiver == null || input.Owner is not TypeNode.Fqn authored) return null;
        var receiver = input.Receiver;
        if (!SelectForeignOwner(authored, BirNodeType.Of(receiver as BirGraphNode), refs, out var owner, out var nominal))
        {
            if (nominal != null) input.SetReceiver(SourceCast(nominal, receiver));
            return null;
        }
        if (refs.IsByRefLikeFqn(owner))
            throw new NotSupportedException($"bir2cir: foreign byref-like generic star projection `{owner.Name}<*>` has no boxable CLR existential representation");
        if (node is (BirPropertyGet or BirPropertySet)
            && input.Reference == null && input.SelectedStorage == null && input.DeclarationId == null)
            throw new InvalidOperationException("bir2cir: projected property has no selected storage declaration");
        var valueReceiver = refs.IsValueType(owner);
        var signature = input.Signature ?? (input.SetValue != null
            ? new[] { BirNodeType.Of(input.SetValue as BirGraphNode) } : Array.Empty<TypeNode>());
        if (signature.Any(t => t == null))
            throw new NotSupportedException($"bir2cir: foreign star call `{owner.Name}.{input.Name}` has an incomplete signature");
        var member = SelectForeignMember(owner, input.Name, input.Property,
            input.MethodArguments.Length, signature, refs, input.Reference, input.DeclarationId, input.NativeKey, input.SelectedStorage);
        var selectedOwnerArguments = input.Reference != null ? ((TypeNode.Fqn)member.DeclaringView).Args ?? [] : null;
        var applied = input.Reference != null && !ContainsExistential(member.DeclaringView);
        var typeToken = refs.PlatformTypeNode("System.Type");
        var nullableTypeToken = new TypeNode.Nullable(typeToken);
        var hint = applied ? SourceConstant(nullableTypeToken, new BirLiteral.NullLiteral())
            : SourceClosedViewHint(receiver, owner, member.DeclaringView, refs, locals);
        if (member is ForeignField field)
        {
            var fieldDefinition = RuntimeMethodDefinitions.SelectExternalField(field.Reference, applied, refs);
            if (input.SetValue != null)
                return valueReceiver ? SourceValueReceiverFieldSet(receiver, fieldDefinition, hint, input.SetValue, nullableTypeToken)
                    : SourceFieldSet(receiver, fieldDefinition, hint, input.SetValue, nullableTypeToken);
            var call = SourceCall("starProjectionGetField", new[] { Any, BirNodeType.Of(fieldDefinition), nullableTypeToken }, AnyN,
                receiver, fieldDefinition, hint);
            var fieldResult = PlanForeignResult(field.DeclarationReturn, input.Result, owner, refs, selectedOwnerArguments, field: true);
            if (fieldResult.Adapt) return SourceDelegateResult(call, fieldResult.AdapterType, fieldResult.Target, synthesized);
            return IsObjectish(fieldResult.Projected) ? call : SourceCast(fieldResult.Projected, call);
        }
        var selected = (ForeignMethod)member;
        ValidateForeignMethod(owner, input.Name, signature, selected.DeclarationReturn, refs);
        var arguments = input.SetValue == null ? input.Arguments : input.Arguments.Append(input.SetValue).ToArray();
        var methodArguments = input.MethodArguments.Select((type, i) =>
            ClrMemberResolution.RequiresMaterialMethodArgument(selected.Method, i) ? _materialMethodArgument(type) : type).ToArray();
        var reference = selected.Reference == null ? null : TypedCirProjection.ProjectMemberReference(selected.Reference);
        IBirExpression definition = applied
            ? RuntimeMethodDefinitions.SelectConstructedExternal(reference, methodArguments, selected.Method, refs)
            : reference != null ? RuntimeMethodDefinitions.SelectExternal(reference, refs)
            : RuntimeMethodDefinitions.SelectExternal(selected.Method, refs);
        IBirExpression Invoke(string method, TypeNode result, IBirExpression runtimeReceiver, IBirExpression runtimeArguments) =>
            SourceCall(method, new TypeNode[] { Any, nullableTypeToken, new TypeNode.Array(typeToken), new TypeNode.Array(AnyN),
                BirNodeType.Of((BirGraphNode)definition) }, result,
                runtimeReceiver, (IBirExpression)((BirGraphValue)hint).DeepClone(),
                SourceArray(typeToken, applied ? [] : methodArguments.Select(SourceClassRef)),
                runtimeArguments, definition);
        var resultPlan = PlanForeignResult(selected.DeclarationReturn, input.Result, owner, refs, selectedOwnerArguments, input.MethodArguments);
        var (adapterType, target, adapt, projected) = resultPlan;
        if (valueReceiver)
        {
            var invoke = SourceValueReceiverInvocation(receiver, arguments, signature, selected.ReturnsVoid,
                adapt ? AnyN : projected, Invoke, refs);
            return adapt ? SourceDelegateResult(invoke, adapterType, target, synthesized) : invoke;
        }
        IBirExpression Fallback(IBirExpression recv, IEnumerable<IBirExpression> args) =>
            Invoke(selected.ReturnsVoid ? "starProjectionInvokeUnit" : "starProjectionInvoke",
                selected.ReturnsVoid ? new TypeNode.Fqn("kotlin.Unit") : AnyN, recv, SourceArray(AnyN, args));
        if (!applied && input.MethodArguments.Length == 0 && !adapt && selected.Method.DeclaringType?.IsClass == true
            && GenericRepresentationPolicy.IsMutableListStorage(refs.Vocabulary.Aliases.GetOwnerOrDefault(owner))
            && hint is BirClassReference { Type.Value: TypeNode.Fqn { Args.Length: > 0 } nativeClass }
            && !ContainsExistential(nativeClass))
            return ExactMutableViewDispatch.Wrap(refs, receiver, nativeClass, null,
                selected.ReturnsVoid ? MemberRefNode.Void : projected, arguments,
                (recv, args) => ClrMemberResolution.ExactInstanceCall(null, refs, selected.Method, nativeClass, recv, args),
                (recv, args) => {
                    var fallback = Fallback(recv, args);
                    return selected.ReturnsVoid || IsObjectish(projected) ? fallback : SourceCast(projected, fallback);
                });
        if (!applied && input.MethodArguments.Length == 0 && !adapt
            && ExactMutableViewDispatch.TrySourceView(owner, refs, type => _projectValueType(type, false),
                out var nativeView, out var family))
        {
            var directOwner = ExactMutableViewDispatch.CloseDeclaring((TypeNode.Fqn)selected.DeclaringView, nativeView.Args);
            return ExactMutableViewDispatch.Wrap(refs, receiver, nativeView, family,
                selected.ReturnsVoid ? MemberRefNode.Void : projected, arguments,
                (recv, args) => ClrMemberResolution.ExactInstanceCall(null, refs, selected.Method, directOwner, recv, args),
                (recv, args) => {
                    var fallback = Fallback(recv, args);
                    return selected.ReturnsVoid || IsObjectish(projected) ? fallback : SourceCast(projected, fallback);
                });
        }
        var runtime = Fallback(receiver, arguments);
        if (selected.ReturnsVoid) return runtime;
        if (adapt) return SourceDelegateResult(runtime, adapterType, target, synthesized);
        return IsObjectish(projected) ? runtime : SourceCast(projected, runtime);
    }

    static IBirExpression SourceClosedViewHint(IBirExpression receiver, TypeNode.Fqn owner, TypeNode declaringView,
        ReferenceMetadataIndex refs, ImmutableDictionary<string, LocalFacts> locals, bool preferExplicit = false)
        => ClosedViewHintType(receiver is BirLocal { Name.HasValue: true } local
                ? locals?.GetValueOrDefault(local.Name.Value)?.ClosedView : null,
            owner, declaringView, refs, preferExplicit) is { } hint ? SourceClassRef(hint)
            : SourceConstant(new TypeNode.Nullable(refs.PlatformTypeNode("System.Type")), new BirLiteral.NullLiteral());

    internal static IBirExpression TypeClassifierCheck(TypeNode.Fqn owner, IBirExpression runtimeType,
        ReferenceMetadataIndex refs)
    {
        if (OpenType(owner, refs) is not { } open) return null;
        var typeToken = refs.PlatformTypeNode("System.Type");
        return SourceCall("starProjectionHasView", [typeToken, typeToken], Bool, runtimeType, SourceClassRef(open));
    }

    static OptionalField<IBirExpression> Expr(IBirExpression value) => OptionalField<IBirExpression>.Of(value);
    static BirLocal SourceLocal(string name) => new() { Name = name };
    static BirConstant SourceInteger(int value) => SourceConstant(Int, new BirLiteral.IntegerLiteral(value));
    static BirConstant SourceConstant(TypeNode type, BirLiteral value) => new() { Type = BirGraphValue.CopyType(type), Value = value };
    static BirClassReference SourceClassRef(TypeNode type) => new() { Type = BirGraphValue.CopyType(type) };
    static BirNewArray SourceArray(TypeNode element, IEnumerable<IBirExpression> values)
        => new() { Elem = BirGraphValue.CopyType(element), Elems = values.ToArray() };
    static BirCast SourceCast(TypeNode type, IBirExpression value) => new() { Type = BirGraphValue.CopyType(type), E = Expr(value) };
    static BirBinaryOperation SourceBinary(string op, IBirExpression left, IBirExpression right)
        => new() { Op = op, Lhs = Expr(left), Rhs = Expr(right) };
    static BirVariable SourceVariable(string name, TypeNode type, IBirExpression value)
        => new() { Name = name, Type = BirGraphValue.CopyType(type), Init = Expr(value) };
    static BirExpressionStatement SourceStatement(IBirExpression value) => new() { Expr = Expr(value) };
    static BirValueBlock SourceBlock(IEnumerable<IBirStatement> statements, IBirExpression result)
        => new() { Stmts = statements.ToArray(), Result = Expr(result) };
    internal static BirCallStatic SourceCall(string method, IReadOnlyList<TypeNode> signature, TypeNode result,
        params IBirExpression[] arguments)
    {
        return ReflectionCall(RuntimeOwner, method, signature, result, arguments);
    }

    internal static BirCallStatic ReflectionCall(string owner, string method, IReadOnlyList<TypeNode> signature,
        TypeNode result, params IBirExpression[] arguments)
    {
        // The reference twin declares Kotlin reflection aliases; the shipped
        // helper uses their BCL counterparts. Keep the source expression type
        // independent of those two declaration signatures.
        var returnsVoid = (SignatureValueTypes.IsVoid(result) || result is TypeNode.Fqn { Name: "kotlin.Unit" });
        var bodyResult = returnsVoid ? new TypeNode.Fqn("void") : result;
        var sourceSignature = signature.Select(BirGraphValue.CopyType).ToArray();
        return LocalRuntimeStaticCalls.KotlinCall(owner, method,
            new TypeNode.Fn(false, ReflectionHelperSlot(bodyResult, reference: true),
                sourceSignature.Select(type => ReflectionHelperSlot(type, reference: true)).ToArray()),
            ReflectionHelperSlot(bodyResult, reference: false),
            sourceSignature.Select(type => ReflectionHelperSlot(type, reference: false)).ToArray(), arguments)
                with { Sig = sourceSignature, Ret = BirGraphValue.CopyType(result) };
    }

    static TypeNode ReflectionHelperSlot(TypeNode type, bool reference) => type switch {
        TypeNode.Nullable n => ReflectionHelperSlot(n.Of, reference),
        TypeNode.Array a => a with { Elem = ReflectionHelperSlot(a.Elem, reference) },
        // This result is a TypeDef of the helper's own stdlib, not a Kotlin
        // source-scoped reference in the shipped CLR signature.
        TypeNode.Fqn { Name: InvocationOutcome } => new TypeNode.Fqn(InvocationOutcome) {
            ProducerRelative = reference ? null : true,
        },
        TypeNode.Fqn f when reference && f.Args == null => f.Name switch {
            "System.Type" => new TypeNode.Fqn("DotKt.Runtime.CompilerServices.StarProjectionType"),
            "System.Reflection.MethodInfo" => new TypeNode.Fqn("DotKt.Runtime.CompilerServices.StarProjectionMethod"),
            "System.Reflection.FieldInfo" => new TypeNode.Fqn("DotKt.Runtime.CompilerServices.StarProjectionField"),
            "System.Reflection.ConstructorInfo" => new TypeNode.Fqn("DotKt.Runtime.CompilerServices.StarProjectionConstructor"),
            "System.Int32" or "int" => Int,
            "System.Boolean" or "bool" => Bool,
            "System.Object" or "object" => Any,
            _ => f,
        },
        _ => reference ? type : BirTypeLowering.CanonicalExpressionResult(type),
    };

    static IBirExpression SourceDelegateResult(IBirExpression value, TypeNode semanticResult, TypeNode.Fn target,
        HashSet<BirClosureDefinition> synthesized)
    {
        if (semanticResult is not (TypeNode.Nullable or TypeNode.Oblivious))
            return SourceDelegateAdapter(value, target, synthesized);
        var temp = FreshTemp();
        return SourceBlock(new[] { SourceVariable(temp, AnyN, value) }, new BirConditional {
            Cond = Expr(SourceBinary("===", SourceLocal(temp), SourceConstant(AnyN, new BirLiteral.NullLiteral()))),
            Then = Expr(SourceConstant(semanticResult, new BirLiteral.NullLiteral())),
            Else = Expr(SourceDelegateAdapter(SourceLocal(temp), target, synthesized)),
        });
    }

    static BirNewClosure SourceDelegateAdapter(IBirExpression value, TypeNode.Fn target,
        HashSet<BirClosureDefinition> synthesized)
    {
        var name = FreshDelegateAdapterName();
        var owner = new TypeNode.Fqn(name);
        var parameters = target.DelegateParams.Select((type, index) => new BirLambdaParameter {
            Name = "p" + index, Type = BirGraphValue.CopyType(type),
        }).ToArray();
        var read = new BirFieldGet { OwnerType = owner, Sty = BirGraphValue.CopyType(AnyN),
            Recv = Expr(new BirThis()), Name = "source" };
        var invoke = SourceCall("starProjectionInvokeDelegate", new TypeNode[] { AnyN, new TypeNode.Array(AnyN) }, AnyN,
            read, SourceArray(AnyN, parameters.Select(parameter => (IBirExpression)SourceLocal(parameter.Name.Value))));
        var body = SignatureValueTypes.IsUnitOrVoid(target.Ret)
            ? new IBirStatement[] { SourceStatement(invoke), new BirReturn() }
            : new IBirStatement[] { new BirReturn { Value = Expr(IsObjectish(target.Ret) ? invoke : SourceCast(target.Ret, invoke)) } };
        var arguments = new List<TypeNode.Tv>();
        CollectTypeVariables(target, arguments);
        var declaration = new BirClosureDefinition { Name = name,
            Fields = new[] { new BirCaptureDescriptor { Name = "source", Type = BirGraphValue.CopyType(AnyN) } },
            Params = parameters, Ret = BirGraphValue.CopyType(target.Ret), Body = body,
        };
        var closure = new BirNewClosure { ClosureType = BirGraphValue.CopyType(owner), Captures = new[] { value },
            Method = "invoke", FuncType = BirGraphValue.CopyType(target), SynthClass = declaration };
        if (arguments.Count != 0)
        {
            declaration.TypeParams = arguments.Select((_, index) => new BirTypeParameter { Name = "T" + index }).ToArray();
            closure.TypeArgs = arguments.Select(BirGraphValue.CopyType).ToArray();
        }
        synthesized.Add(declaration);
        return closure;
    }

    static IBirExpression SourceFieldSet(IBirExpression receiver, BirFieldInfo definition,
        IBirExpression hint, IBirExpression value, TypeNode nullableTypeToken) =>
        SourceCall("starProjectionSetField", new[] { Any, BirNodeType.Of(definition), nullableTypeToken, AnyN },
            new TypeNode.Fqn("kotlin.Unit"), receiver, definition, hint, value);

    static IBirExpression SourceValueReceiverFieldSet(IBirExpression receiver, BirFieldInfo definition,
        IBirExpression hint, IBirExpression value, TypeNode nullableTypeToken)
    {
        var pointer = FreshTemp();
        var boxed = FreshTemp();
        var unit = new TypeNode.Fqn("kotlin.Unit");
        return SourceBlock(new IBirStatement[] {
            SourceVariable(pointer, new TypeNode.ByRef(Any), new BirByRefOf { Inner = Expr(receiver) }),
            SourceVariable(boxed, Any, SourceCall("starProjectionCloneValue", new[] { Any }, Any,
                new BirByRefLoad { Ptr = new BirLocal { Name = pointer }, Elem = BirGraphValue.CopyType(Any) })),
            SourceStatement(SourceFieldSet(SourceLocal(boxed), definition, hint, value, nullableTypeToken)),
            SourceStatement(new BirByRefStore { Ptr = new BirLocal { Name = pointer }, Elem = BirGraphValue.CopyType(Any), Value = Expr(SourceLocal(boxed)) }),
        }, SourceConstant(unit, new BirLiteral.NullLiteral()));
    }

    static IBirExpression SourceValueReceiverInvocation(IBirExpression receiver, IBirExpression[] arguments,
        TypeNode[] signature, bool returnsVoid, TypeNode projectedResult,
        Func<string, TypeNode, IBirExpression, IBirExpression, IBirExpression> invoke, ReferenceMetadataIndex refs)
    {
        if (arguments.Length != signature.Length)
            throw new NotSupportedException("bir2cir: foreign star value-receiver call lost its positional argument vector");
        if (signature.Any(t => t is TypeNode.ByRef))
            throw new InvalidOperationException("bir2cir: foreign star ref/out signature reached value-receiver lowering");
        var statements = new List<IBirStatement>();
        var pointer = FreshTemp();
        statements.Add(SourceVariable(pointer, new TypeNode.ByRef(Any), new BirByRefOf { Inner = Expr(receiver) }));
        var boxed = FreshTemp();
        statements.Add(SourceVariable(boxed, Any, SourceCall("starProjectionCloneValue", new[] { Any }, Any,
            new BirByRefLoad { Ptr = new BirLocal { Name = pointer }, Elem = BirGraphValue.CopyType(Any) })));
        var elements = new List<IBirExpression>();
        foreach (var argument in arguments)
        {
            var name = FreshTemp();
            statements.Add(SourceVariable(name, AnyN, argument));
            elements.Add(SourceLocal(name));
        }
        var array = FreshTemp();
        statements.Add(SourceVariable(array, new TypeNode.Array(AnyN), SourceArray(AnyN, elements)));
        var outcome = FreshTemp();
        var outcomeType = refs.CompilerRuntimeDeclaration(InvocationOutcome);
        statements.Add(SourceVariable(outcome, outcomeType,
            invoke("starProjectionInvokeCaptured", outcomeType, SourceLocal(boxed), SourceLocal(array))));
        statements.Add(SourceStatement(new BirByRefStore { Ptr = new BirLocal { Name = pointer }, Elem = BirGraphValue.CopyType(Any), Value = Expr(SourceLocal(boxed)) }));
        IBirExpression result;
        if (returnsVoid)
        {
            statements.Add(SourceStatement(SourceCall("starProjectionInvocationUnit", new TypeNode[] { outcomeType },
                new TypeNode.Fqn("void"), SourceLocal(outcome))));
            result = ClrMemberResolution.RequestUnitSingleton();
        }
        else
        {
            result = SourceCall("starProjectionInvocationValue", new TypeNode[] { outcomeType }, AnyN, SourceLocal(outcome));
            if (!IsObjectish(projectedResult)) result = SourceCast(projectedResult, result);
        }
        return SourceBlock(statements, result);
    }
}
