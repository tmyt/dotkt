using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ExistentialReceiverBinding
{
    internal static Index Collect(IReadOnlyList<BirFileDeclaration> roots,
        IReadOnlyDictionary<string, string> sourceDeclarations = null,
        IReadOnlyDictionary<string, SupertypeGraph.Def> sourceHierarchy = null,
        IReadOnlyDictionary<MethodDefinitionIdentity, ReferenceMetadataIndex.MetadataMethodSlot[]> nativeAccessors = null,
        IReadOnlyDictionary<MethodDefinitionIdentity, FBoundStarProjectionErasure.PrivateAccessSlot> privateAccess = null)
    {
        var index = new Index { SourceHierarchy = sourceHierarchy ?? SupertypeGraph.CollectSource(roots) };
        if (sourceDeclarations != null) index.SourceDeclarations = sourceDeclarations;
        var privateOwners = privateAccess?.Values.Select(access => access.AccessOwner.Name).ToHashSet(StringComparer.Ordinal);
        var privateCarriers = privateAccess?.Values.Select(access => access.Carrier).ToHashSet(StringComparer.Ordinal);
        foreach (var root in roots)
            foreach (var owner in root.Types.OrEmpty())
            {
                if (owner.Name.OrDefault() is not string name) continue;
                foreach (var field in owner.Fields.OrEmpty())
                    if (field.LocalFieldDefinition is { } storage && field.Type.HasValue)
                        index.Fields.Add(storage, BirGraphValue.CopyType(field.Type.Value));
                var source = owner switch {
                    BirInterfaceDefinition declaration => declaration.KotlinType.OrDefault(),
                    _ => null,
                };
                var semantic = source is TypeNode.Fqn { Args: { Length: > 0 } arguments } classifier
                    && arguments.All(argument => argument is TypeNode.Star) ? classifier : null;
                if (privateCarriers?.Contains(name) == true)
                    index.Bases[name] = owner.Interfaces.OrEmpty().OfType<TypeNode.Fqn>().ToArray();
                if (!owner.Generated.OrDefault() || !owner.Methods.HasValue
                    || semantic == null && privateOwners?.Contains(name) != true) continue;
                var members = new List<Member>();
                foreach (var method in owner.Methods.Value)
                {
                    if (method.Static.OrDefault() || !method.Name.HasValue) continue;
                    var identity = method.DeclarationId.OrDefault();
                    var definition = RuntimeMethodDefinitions.IdentityOf(method);
                    var member = ReadSlot(method, identity, definition,
                        identity == null ? null : index.SourceDeclarations.GetValueOrDefault(identity),
                        nativeAccessors?.GetValueOrDefault(definition));
                    if (semantic != null) members.Add(member);
                    if (privateAccess?.GetValueOrDefault(definition) is { } access && access.AccessOwner.Name == name)
                    {
                        if (!index.PrivateMembers.TryGetValue(access.Carrier, out var privateMembers))
                            index.PrivateMembers.Add(access.Carrier, privateMembers = new());
                        privateMembers.Add(new(access, member));
                    }
                }
                if (semantic == null) continue;
                index.Members[name] = members;
                index.SemanticOwnerByPhysical[name] = semantic;
                index.Bases[name] = owner.Interfaces.OrEmpty().OfType<TypeNode.Fqn>().ToArray();
            }
        return index;
    }

    static Member ReadSlot(BirFunctionDeclaration method, string identity, MethodDefinitionIdentity definition,
        string sourceId = null, ReferenceMetadataIndex.MetadataMethodSlot[] nativeAccessors = null)
    {
        var property = KotlinPropertyAccessors.TryIdentity(method, out var propertyName, out var accessor);
        return new(method.Name.Value, property ? propertyName : method.ExistentialSourceMember.OrDefault() ?? method.Name.Value,
            property ? accessor : null, method.Params.OrEmpty().Select(parameter => parameter.Type.OrDefault())
                .Where(type => type != null).Select(BirGraphValue.CopyType).ToArray(),
            BirGraphValue.CopyType(method.Ret.OrDefault()), method.TypeParams.OrEmpty().Length, identity,
            method.Params.OrEmpty().Select(FunctionSignatureIdentity.SignatureType).Select(BirGraphValue.CopyType).ToArray(),
            sourceId, definition, nativeAccessors);
    }

    // The late physical owner may already be the public carrier (for example
    // after suspend lowering). It does not declare the producer's private slot.
    // Select the recorded slot for this exact declaration before checking CLR access.
    internal static BirGraphValue BindProducerPrivateAccess(BirCallInstance call,
        ILookup<string, FBoundStarProjectionErasure.PrivateAccessSlot> privateSlots)
    {
        if (privateSlots == null || call.OwnerType.OrDefault() is not TypeNode.Fqn { DeclarationAssembly: null } carrier
            || !privateSlots.Contains(carrier.Name) || !call.Recv.HasValue || call.Super.OrDefault()
            || call.MemberRef.HasValue || call.NativeMethodKey.HasValue || call.ExternalMember.HasValue) return null;
        var sourceId = FBoundStarProjectionErasure.SelectedSourceDeclaration(call);
        var slots = privateSlots[carrier.Name].Where(slot => slot.Selects(sourceId, call.LocalMethodDefinition)).Take(2).ToArray();
        if (slots.Length == 0) return null;
        if (slots.Length > 1)
            throw new InvalidOperationException($"bir2cir: carrier '{carrier.Name}' has multiple private slots for its selected declaration");
        var access = slots[0];
        var method = access.Slot;
        var selected = new SlotSelection(access.AccessOwner,
            ReadSlot(method, method.DeclarationId.OrDefault(), RuntimeMethodDefinitions.IdentityOf(method)), PrivateAccess: true);
        var property = KotlinPropertyAccessors.TryCallIdentity(call.PropertyName.OrDefault(), call.PropertyAccessor.OrDefault(),
            call.Method.OrDefault(), call.Prop.OrDefault(), out var propertyName, out var accessor);
        var arguments = call.Args.OrEmpty();
        var count = call.Sig.OrDefault()?.Length ?? call.ArgTypes.OrDefault()?.Length ?? arguments.Length;
        var methodArguments = call.TypeArgs.OrEmpty();
        ValidateSlotShape(selected, call.Method.OrDefault(), property ? accessor : null, count, methodArguments.Length);
        return BindSelectedSourceCall(call, selected, arguments, methodArguments, property, propertyName, accessor, null);
    }

    internal static void Apply(BirFileDeclaration root, Index index, ReferenceMetadataIndex refs)
    {
        foreach (var method in root.Methods.OrEmpty()) VisitBody(method.Params, method.Body, method.Ret.OrDefault());
        foreach (var owner in root.Types.OrEmpty())
        {
            foreach (var method in owner.Methods.OrEmpty()) VisitBody(method.Params, method.Body, method.Ret.OrDefault());
            foreach (var constructor in owner.Ctors.OrEmpty()) VisitBody(constructor.Params, constructor.Body, null);
        }

        void VisitBody(OptionalField<BirParameter[]> parameters, OptionalField<IBirStatement[]> body, TypeNode result)
        {
            if (!parameters.HasValue || !body.HasValue) return;
            var locals = new Dictionary<BirLocalBinding, TypeNode>();
            foreach (var parameter in parameters.Value)
                if (parameter.Binding.HasValue && parameter.Type.HasValue) locals[parameter.Binding.Value] = parameter.Type.Value;
            Statements(body.Value, locals, result);
        }
        void Statements(IBirStatement[] body, Dictionary<BirLocalBinding, TypeNode> locals, TypeNode result = null)
        {
            for (var at = 0; at < body.Length; at++) body[at] = (IBirStatement)Visit((BirGraphValue)body[at], locals, result);
        }
        BirGraphValue Visit(BirGraphValue node, Dictionary<BirLocalBinding, TypeNode> locals, TypeNode expected = null)
        {
            if (node is IBirExecutablePayload) return node;
            void Expression(OptionalField<IBirExpression> value, Action<OptionalField<IBirExpression>> write, TypeNode wanted = null)
            {
                if (value.HasValue) write(OptionalField<IBirExpression>.Of((IBirExpression)Visit((BirGraphValue)value.Value, locals, wanted)));
            }
            switch (node)
            {
                case BirReturn value:
                    Expression(value.Value, replacement => value.Value = replacement, expected);
                    return node;
                case BirVariable variable:
                    Expression(variable.Init, replacement => variable.Init = replacement, variable.Type.OrDefault());
                    if (variable.Binding.HasValue && variable.Type.HasValue) locals[variable.Binding.Value] = variable.Type.Value;
                    return node;
                case BirValueBlock block:
                    if (block.Stmts.HasValue) Statements(block.Stmts.Value, locals);
                    Expression(block.Result, replacement => block.Result = replacement, expected ?? block.Type.OrDefault());
                    return node;
                case BirConditional conditional:
                    Expression(conditional.Cond, replacement => conditional.Cond = replacement);
                    var result = expected ?? conditional.Type.OrDefault();
                    Expression(conditional.Then, replacement => conditional.Then = replacement, result);
                    Expression(conditional.Else, replacement => conditional.Else = replacement, result);
                    return node;
            }
            if (node is BirCallInstance or BirPropertyGet or BirPropertySet)
                node = BindSourceCall(node, locals, index, refs, expected);
            if (node is BirClosureDefinition or BirInlineLambda or BirNewClosure or BirNewDelegate or BirNewSuspendLambda)
                return node;
            // Only actual executable children participate. Saved declarations,
            // selected foreign headers and opaque payloads are not source uses.
            node.VisitOwnChildSlots((_, role, slot) => {
                if (!NullableRepresentationViews.Frozen(role)) slot.Replace(Visit(slot.Value, locals));
            });
            return node;
        }
    }

    static BirGraphValue BindSourceCall(BirGraphValue node, IReadOnlyDictionary<BirLocalBinding, TypeNode> locals,
        Index index, ReferenceMetadataIndex refs, TypeNode expected)
    {
        // Only the source carrier pass has the override edges needed to replace
        // a selected CLR MethodDef. Do not substitute this binding by shape.
        if (node is BirCallInstance native && (native.NativeMethodKey.HasValue || native.ExternalMember.HasValue)) return node;
        var (method, receiver, owner, signature, arguments, methodArguments, name, kind, prop) = node switch {
            BirCallInstance call => (call.Method.OrDefault(), call.Recv.OrDefault(), call.OwnerType.OrDefault(),
                call.Sig.OrDefault() ?? call.ArgTypes.OrDefault(), call.Args.OrDefault(), call.TypeArgs.OrEmpty(),
                call.PropertyName.OrDefault(), call.PropertyAccessor.OrDefault(), call.Prop.OrDefault()),
            BirPropertyGet get => (get.Name.OrDefault(), get.Recv.OrDefault(), (TypeNode)null, get.Sig.OrDefault(),
                Array.Empty<IBirExpression>(), Array.Empty<TypeNode>(), get.PropertyName.OrDefault(), get.PropertyAccessor.OrDefault(), (string)null),
            BirPropertySet set => (set.Name.OrDefault(), set.Recv.OrDefault(), (TypeNode)null, set.Sig.OrDefault(),
                set.Value.HasValue ? new[] { set.Value.Value } : Array.Empty<IBirExpression>(), Array.Empty<TypeNode>(),
                set.PropertyName.OrDefault(), set.PropertyAccessor.OrDefault(), (string)null),
            _ => throw new InvalidOperationException("Unexpected existential receiver operation"),
        };
        if (method == null) return node;
        var property = KotlinPropertyAccessors.TryCallIdentity(name, kind,
            node is BirCallInstance ? method : null, prop, out var propertyName, out var accessor);
        if (!property && node is BirPropertyGet or BirPropertySet) return node;
        var authoredOwner = owner as TypeNode.Fqn;
        bool IsLocalCarrier(TypeNode.Fqn type) => type.DeclarationAssembly == null
            && (index.SemanticOwnerByPhysical.ContainsKey(type.Name) || index.PrivateMembers.ContainsKey(type.Name));
        bool IsCarrier(TypeNode.Fqn type) => IsLocalCarrier(type) || refs.IsExistentialPhysicalOwner(type);
        var physicalReceiver = authoredOwner != null && IsCarrier(authoredOwner)
            ? authoredOwner : SourceReceiverType(receiver as BirGraphValue, locals, index) as TypeNode.Fqn;
        if (physicalReceiver == null || !IsCarrier(physicalReceiver)) return node;
        // A producer such as an existential inner-constructor factory can
        // already bind the physical slot. Its display name is not a new
        // semantic member request.
        if (node is BirCallInstance { MemberRef.HasValue: true } linked
            && ClrMemberResolution.ExactDeclaringOwner(linked.MemberRef.Value) is { } declaring
            && TypeNodeDataEquality.Equal(ClrMemberResolution.SelectedPhysicalSlotKey(declaring, refs, linkedDefinition: true),
                ClrMemberResolution.SelectedPhysicalSlotKey(physicalReceiver, refs, linkedDefinition: true))) return node;
        var count = signature?.Length ?? arguments?.Length ?? (node is BirPropertySet ? 1 : 0);
        ReferenceMetadataIndex.MetadataMethodSlot? nativeAccessor = node switch {
            BirPropertyGet read => ClrMemberResolution.SelectedPropertySlot(refs, read.MemberRef.OrDefault()),
            BirPropertySet write => ClrMemberResolution.SelectedPropertySlot(refs, write.MemberRef.OrDefault()),
            _ => null,
        };
        SlotSelection Select(string identity, TypeNode.Fqn selectedSourceOwner = null) =>
            SelectSlot(index, refs, physicalReceiver, authoredOwner, property ? propertyName : method,
                accessor, count, methodArguments.Length, identity,
                authoredOwner == physicalReceiver ? node.LocalMethodDefinition : null, selectedSourceOwner, nativeAccessor,
                node.LocalMethodDefinition);
        var selectedId = FBoundStarProjectionErasure.SelectedSourceDeclaration(node);
        var referencedReceiver = !IsLocalCarrier(physicalReceiver);
        var inherited = !node.DeclarationIdentityFact.HasValue && node.LocalMethodDefinition == null && node is BirCallInstance callWithEdges
            ? SelectedInheritedReferenceTargets(callWithEdges.Overrides.OrEmpty(), referencedReceiver ? refs : null)
                .Where(target => selectedId == null || target.Identity == selectedId).Distinct().ToArray() : [];
        var selected = inherited.Length == 0 ? Select(selectedId) : null;
        if (inherited.Length != 0)
        {
            // A FIR fake override can give the use a receiver classifier but
            // no MethodDef. Its explicit inherited declarations are the only
            // authorities for a referenced slot, even when the names match.
            var slots = inherited.Select(target => Select(target.Identity, target.Owner))
                .Where(slot => slot?.Slot.DeclarationId != null)
                .DistinctBy(slot => (slot.Owner, slot.Slot.DeclarationId)).Take(2).ToArray();
            if (slots is [var only]) selected = only;
            else if (slots.Length > 1) throw new InvalidOperationException($"bir2cir: existential member '{method}' selects multiple inherited carrier slots");
        }
        if (selected == null)
        {
            // When the base and subclass come from different compilations there need not be a
            // forwarding slot. The selected non-generic class is itself a valid receiver for
            // every instantiation of the Kotlin subclass; never guess a closed generic owner.
            if (receiver == null || refs.SelectedReferenceMemberOwner(selectedId) is not { } target)
                return node;
            if (!refs.TryReferenceTypeShape(target, out var arity, out var shape, out _, out _)
                || arity != 0 || shape != "class") return node;
            var semantic = (physicalReceiver.DeclarationAssembly == null
                ? index.SemanticOwnerByPhysical.GetValueOrDefault(physicalReceiver.Name) : null)
                ?? refs.ExistentialSourceType(physicalReceiver);
            if (semantic == null || !SupertypeGraph.ReachesClassDeclaration(semantic, target, index.SourceHierarchy, refs))
                return node;
            var cast = new BirCast { Type = target, E = OptionalField<IBirExpression>.Of(receiver) };
            switch (node)
            {
                case BirCallInstance call: call.Recv = cast; break;
                case BirPropertyGet get: get.Recv = cast; break;
                case BirPropertySet set: set.Recv = cast; break;
            }
            return node;
        }
        return BindSelectedSourceCall(node, selected, arguments, methodArguments, property, propertyName, accessor, expected);
    }

    static BirGraphValue BindSelectedSourceCall(BirGraphValue node, SlotSelection selected, IBirExpression[] arguments,
        TypeNode[] methodArguments, bool property, string propertyName, string accessor, TypeNode expected)
    {
        var replacement = selected.Bind(node, arguments);
        if (property) { KotlinPropertyAccessors.PreserveCallIdentity(replacement, propertyName, accessor); replacement.Prop = default; }
        var physical = FBoundStarProjectionErasure.SubstituteMethodTypeArguments(selected.Slot.Return, methodArguments);
        if (replacement.ResultTypeStamp == null && expected != null) replacement.Sty = BirGraphValue.CopyType(expected);
        return (BirGraphValue)FBoundStarProjectionErasure.AlignCallResultSource(replacement, physical, protectExactCast: false);
    }

    static IEnumerable<(TypeNode.Fqn Owner, string Identity)> SelectedInheritedReferenceTargets(IEnumerable<BirOverride> edges,
        ReferenceMetadataIndex refs)
    {
        // A metadata build's source edge can be unscoped even when the
        // receiver is being lowered against the stdlib reference. The selected
        // declaration's published identity supplies its defining scope.
        TypeNode.Fqn DeclaringOwner(TypeNode type, string id) => type switch {
            TypeNode.Fqn { KotlinAssembly: not null } owner => owner with { Args = null },
            TypeNode.Fqn { DeclarationAssembly: null } => refs?.SelectedReferenceMemberOwner(id),
            _ => null,
        };
        foreach (var edge in edges)
        {
            if (edge.DeclarationId.HasValue)
            {
                if (DeclaringOwner(edge.Owner.OrDefault(), edge.DeclarationId.Value) is { } owner)
                    yield return (owner, edge.DeclarationId.Value);
                continue;
            }
            foreach (var target in edge.InheritedTargets.OrEmpty())
                if (target.DeclarationId.HasValue && DeclaringOwner(target.Owner.OrDefault(), target.DeclarationId.Value) is { } owner)
                    yield return (owner, target.DeclarationId.Value);
        }
    }

    static TypeNode SourceReceiverType(BirGraphValue receiver, IReadOnlyDictionary<BirLocalBinding, TypeNode> locals, Index index)
    {
        if (receiver is BirCast cast) return cast.Type.OrDefault();
        if (receiver is BirLocal { Binding.HasValue: true } local && locals.TryGetValue(local.Binding.Value, out var type)) return type;
        if (receiver is BirFieldGet { LocalFieldDefinition: { } selected } field
            && field.OwnerType.OrDefault() is TypeNode.Fqn owner && index.Fields.TryGetValue(selected, out var declaration))
            return SupertypeGraph.SubstOwnerTvs(declaration, owner.Args ?? Array.Empty<TypeNode>());
        TypeNode result = null, own = null, stamp = null;
        receiver?.VisitOwnTypeFields((slot, leaf) => {
            if (slot == "sty") stamp = leaf;
            else if (slot == "ret") result = leaf;
            else if (slot == "type") own = leaf;
        });
        return stamp ?? result ?? own;
    }
}
