using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class FBoundStarProjectionErasure
{
    sealed class SourceMemberUse(BirGraphValue node)
    {
        internal bool Invocation => node is BirCallInstance;
        internal bool Exact => node.ExactConstructedReceiverOwner || node switch { BirCallInstance value => value._exactExistentialBridgeOwnerCall.OrDefault() || value.MemberRef.HasValue,
            BirNewBoundDelegate value => value.MemberRef.HasValue, _ => true };
        internal TypeNode Owner { get => node switch { BirCallInstance value => value.OwnerType.OrDefault(),
            BirNewBoundDelegate value => value.OwnerType.OrDefault(), _ => null }; set {
            if (node is BirCallInstance call) call.Target = call.Target.WithOwnerType(BirGraphValue.CopyType(value));
            else ((BirNewBoundDelegate)node).OwnerType = BirGraphValue.CopyType(value);
        } }
        internal string Name { get => node is BirCallInstance call ? call.Method.OrDefault() : ((BirNewBoundDelegate)node).Method.OrDefault(); set {
            if (node is BirCallInstance call) call.Method = value; else ((BirNewBoundDelegate)node).Method = value;
        } }
        internal IBirExpression Receiver => node is BirCallInstance call ? call.Recv.OrDefault() : ((BirNewBoundDelegate)node).Recv.OrDefault();
        internal TypeNode[] Arguments => node.ApplicationTypeArguments.OrEmpty();
        internal OptionalField<TypeNode[]> Signature { get => node is BirCallInstance call ? call.Sig : ((BirNewBoundDelegate)node).Sig; set {
            if (node is BirCallInstance call) call.Sig = value; else ((BirNewBoundDelegate)node).Sig = value;
        } }
        internal OptionalField<TypeNode[]> ArgumentTypes => node is BirCallInstance call ? call.ArgTypes : ((BirNewBoundDelegate)node).ArgTypes;
        internal string NativeIdentity => (node as BirCallInstance)?.NativeMethodKey.OrDefault();
        internal TypeNode DeclaredReturn { get => node is BirCallInstance call ? call.Ret.OrDefault() : null; set {
            if (node is BirCallInstance call) call.Ret = BirGraphValue.CopyType(value);
        } }
        internal TypeNode[] SelectedSignature => Signature.OrDefault() ?? ArgumentTypes.OrDefault()
            ?? (node is BirCallInstance { ShapeTypes.HasValue: true } call
                && call.ShapeTypes.Value.Any(type => SignatureValueTypes.Of(type) is TypeNode.ByRef) ? call.ShapeTypes.Value : null);
        internal int ParameterCount => Signature.OrDefault()?.Length ?? ArgumentTypes.OrDefault()?.Length
            ?? (node as BirCallInstance)?.Args.OrEmpty().Length ?? 0;
        internal bool Property(out string name, out string accessor) => node is BirCallInstance call
            ? KotlinPropertyAccessors.TryCallIdentity(call.PropertyName.OrDefault(), call.PropertyAccessor.OrDefault(),
                call.Method.OrDefault(), call.Prop.OrDefault(), out name, out accessor)
            : KotlinPropertyAccessors.TryCallIdentity(null, null, Name, null, out name, out accessor);
        internal void BindOwner(string name) => BindOwner(new TypeNode.Fqn(name));
        internal void BindOwner(TypeNode.Fqn type)
        {
            Owner = type;
            if (node is BirCallInstance call) { call.MemberVisibility = default; call.MemberOwnerTypeParams = default; call.Virtual = true; }
            else { var target = (BirNewBoundDelegate)node; target.MemberVisibility = default; target.MemberOwnerTypeParams = default;
                target.CalleeOwner = BirGraphValue.CopyType(type); target.Virtual = true; }
        }
        internal void Parameters(IEnumerable<TypeNode> signature, IEnumerable<TypeNode> callee = null, bool writeCallee = true)
        {
            var types = signature.ToArray();
            Signature = types.Select(BirGraphValue.CopyType).ToArray();
            if (!writeCallee) return;
            var declarationTypes = (callee ?? types).Select(BirGraphValue.CopyType).ToArray();
            if (node is BirCallInstance call) call.CalleeParams = declarationTypes;
            else ((BirNewBoundDelegate)node).CalleeParams = declarationTypes;
        }
    }

    static TypeNode[] ProjectedReceiverArguments(TypeNode.Fqn owner, IBirExpression operand, TypeNode[] signature,
        SourceRewriteState state) => ProjectedReceiverArguments(owner, operand, signature, state, out _);

    static TypeNode[] ProjectedReceiverArguments(TypeNode.Fqn owner, IBirExpression operand, TypeNode[] signature,
        SourceRewriteState state, out bool ordinaryOwnerFallback)
    {
        ordinaryOwnerFallback = false;
        if (owner.Args is not { } args) return null;
        var refs = state.References;
        var projected = state.ProjectedType(operand as BirGraphValue);
        var ownerArguments = projected is { Args: { } projectedArgs } && (projected.Name == owner.Name
            || refs.TryExactPhysicalTypeName(projected, out var exact) && exact == owner.Name)
            ? projectedArgs : args;
        var lexical = operand is BirThis || operand is BirGraphValue receiver && SourceExactOuter(receiver)
            && !state.SharedOuters.Contains(owner.Name);
        var erasedCast = operand is BirCast cast && !cast._exactBridgeCast.OrDefault()
            && cast.Type.OrDefault() is TypeNode.Fqn { Args: { } castArguments } castOwner
            && castOwner.Name == owner.Name && castArguments.Any(ContainsStarOrTypeVariable);
        var existentialReceiver = projected != null || StripSourceNullability(SourceCarrierExpressionType(operand as BirGraphValue)) is TypeNode.Fqn receiverType
            && (receiverType.DeclarationAssembly == null && state.Owners.Values.Any(candidate => candidate.ErasedName == receiverType.Name)
                || refs.IsExistentialPhysicalOwner(receiverType));
        var reference = !lexical && signature?.Any(type => SignatureValueTypes.Of(type) is TypeNode.ByRef) == true;
        if (args.Any(IsExistentialArgument) || erasedCast || existentialReceiver || reference) return ownerArguments;
        ordinaryOwnerFallback = !lexical && state.Projection.RequiresKotlinValueCarrier(owner);
        return ordinaryOwnerFallback ? ownerArguments : null;
    }

    // Use the source graph and require the identical constructed frame, not
    // merely a compatible variance conversion. A nominal class receiver can
    // prove access to a constructed head; a closed interface view still
    // dispatches through the selected declaration's ordinary value slot.
    static bool ProvesConstructedReceiverOwner(TypeNode.Fqn owner, IBirExpression operand, SourceRewriteState state) =>
        StripSourceNullability(SourceCarrierExpressionType(operand as BirGraphValue)) is TypeNode.Fqn receiver
        && (receiver.DeclarationAssembly == null && state.Definition(receiver.Name) is { } definition
            ? definition.Kind.OrDefault() == "class" && !state.Projection.IsBindingAlias(receiver)
            : state.References.PhysicalOwnerDefinition(receiver) is { IsClass: true })
        && !ContainsStarOrTypeVariable(receiver) && !ContainsStarOrTypeVariable(owner)
        && !state.Projection.RequiresKotlinValueCarrier(receiver)
        && !state.Projection.RequiresOpaqueVariantAlias(receiver)
        && state.ProjectArguments(receiver, owner) is { } inherited && inherited.Count == owner.Args.Length
        && inherited.Zip(owner.Args, TypeNodeDataEquality.Equal).All(equal => equal)
        && state.Assignable(receiver, owner);

    static BirGraphValue AlignProjectedInvocation(BirCallInstance node, TypeNode physical, TypeNode declaration,
        IReadOnlyList<TypeNode> declarationOwner, TypeNode[] methodArguments, SourceRewriteState state)
    {
        var refs = state.References;
        var semantic = declarationOwner == null ? null : SubstituteDeclarationTypeArguments(declaration, declarationOwner, methodArguments);
        return semantic != null && ContainsExplicitExistential(semantic)
            && IsExistentialPhysicalCarrier(physical, state.Owners, refs)
            ? state.AlignExistential((IBirExpression)node, physical, semantic)
            : (BirGraphValue)AlignCallResultSource((IBirExpression)node, physical, protectExactCast: true);
    }

    static BirGraphValue BindInheritedStarMemberSource(BirGraphValue node, SourceRewriteState state, bool alignResult = true)
    {
        if (node is not (BirCallInstance or BirNewBoundDelegate)) return node;
        var call = new SourceMemberUse(node);
        if (call.Exact || call.Owner is not TypeNode.Fqn { Args: { } args } owner || call.Name == null) return node;
        if (call.NativeIdentity != null && node is BirCallInstance invocation
            && (invocation.ExternalMember.HasValue || invocation.Super.OrDefault())) return node;
        var context = state.Demand;
        var refs = state.References;
        state.Owners.TryGetLocalOwner(owner, out var start);
        var signature = call.SelectedSignature;
        var ownerArguments = ProjectedReceiverArguments(owner, call.Receiver, signature, state, out var ordinaryOwnerFallback);
        if (ownerArguments == null) return node;
        // Keep the current producer's exact selected definition when the
        // receiver proves it. An imported declaration's published value slot
        // remains its contract here; lexical and already bound uses are separate.
        if (ordinaryOwnerFallback && owner.DeclarationAssembly == null
            && node.DeclarationIdentityFact.OrDefault() is { } declaration
            && context.Preparation.Bindings.SourceLocalDeclarations.ContainsKey((owner.Name, declaration))
            && ProvesConstructedReceiverOwner(owner, call.Receiver, state))
        {
            node.ExactConstructedReceiverOwner = true;
            return node;
        }
        var property = call.Property(out var sourceProperty, out var accessor);
        var sourceMember = property ? sourceProperty : call.Name;
        // Every existential member use rebinds the declaration its producer selected. Nothing below may choose one.
        var selectedIdentity = SelectedSourceDeclaration(node, out var inheritedClosure);
        if (selectedIdentity == null && inheritedClosure is not { Length: > 0 } && call.NativeIdentity == null
            && node.LocalMethodDefinition == null)
            throw new InvalidOperationException($"bir2cir: existential member use '{owner.Name}.{sourceMember}' has no selected declaration");
        var authored = signature?.Any(type => type == null) == true ? null : signature;
        var arity = call.Arguments.Length;
        var count = call.ParameterCount;
        IReadOnlyList<TypeNode> OwnerArguments(string declaring) => declaring == owner.Name ? ownerArguments
            : start == null ? null : ProjectSourceOwnerArguments(start, ownerArguments, declaring, context);
        void CloseResult(TypeNode declaration, IReadOnlyList<TypeNode> declarationArguments = null)
        {
            if (declaration != null && call.DeclaredReturn != null && call.DeclaredReturn.Equals(declaration))
                call.DeclaredReturn = CloseDeclarationType(declaration, declarationArguments ?? args, call.Arguments);
        }
        BirGraphValue Align(TypeNode physical, TypeNode declaration, IReadOnlyList<TypeNode> declarationOwner)
        {
            if (!call.Invocation) return node;
            physical = SubstituteMethodTypeArguments(physical, call.Arguments);
            if (!alignResult) { SetSourceCallResult(node, physical); return node; }
            return AlignProjectedInvocation((BirCallInstance)node, physical, declaration, declarationOwner, call.Arguments, state);
        }
        BirGraphValue BindReference(SourceReferenceContract contract, TypeNode.Fqn application, string sourceId)
        {
            void RetainSelection(BirGraphValue replacement)
            {
                if (arity == 0) return;
                var slotId = contract.Slot.DeclarationId.OrDefault()
                    ?? throw new InvalidOperationException("Generic managed-reference call has no selected method slot");
                // The invoker owns dispatch, but its generic argument frame
                // is that of the exact contract slot it forwards to.
                state.SelectedMethodArgumentSlots[replacement] = (sourceId, slotId);
            }
            return (BirGraphValue)BindReferenceContractSource((IBirExpression)node, contract,
                state.ReferenceArguments(application, call.Receiver as BirGraphValue), property, sourceProperty, accessor,
                RetainSelection);
        }
        // A closure-only use selects its local view's published projection,
        // even when early abstract-obligation binding didn't attach a MethodDef.
        var keyed = selectedIdentity != null || node.LocalMethodDefinition != null || call.NativeIdentity != null;
        var localProjection = !keyed && start is { Needed: true } && inheritedClosure is { Length: > 0 }
            ? DeclarationIdentityBinding.InheritedProjectionId(start.Name, inheritedClosure) : null;
        if (start is { Needed: true } && (keyed || localProjection != null)
            && FindDeclaringSourceOwner(start, count, arity, selectedIdentity, node.LocalMethodDefinition,
                context, state.Declarations, call.NativeIdentity, localProjection) is { } selected)
        {
            var (declaring, row) = selected;
            if (call.NativeIdentity != null)
            {
                if (row.EmittedSlot == null) return node;
                // The selected CLR declaration is now represented by this exact carrier slot.
                ((BirCallInstance)node).Target = ((BirCallInstance)node).Target.ConsumeNativeKey();
            }
            if (row.ReferenceContract != null)
            {
                var application = new TypeNode.Fqn(declaring.Name, OwnerArguments(declaring.Name)?.ToArray());
                return BindReference(row.ReferenceContract, application, row.Declaration.DeclarationId.OrDefault() ?? localProjection);
            }
            CloseResult(row.Declaration.Ret.OrDefault());
            if (row.PrivateOwner is { } local)
            {
                // A peer can have different type arguments. Its nominal class implements
                // this local access view for every construction, not just our own.
                var receiver = OptionalField<IBirExpression>.Of(new BirCast {
                    E = OptionalField<IBirExpression>.Of(call.Receiver), Type = BirGraphValue.CopyType(local),
                    _exactBridgeCast = true,
                });
                if (node is BirCallInstance use) use.Recv = receiver;
                else ((BirNewBoundDelegate)node).Recv = receiver;
                call.BindOwner(local);
            }
            else call.BindOwner(declaring.ErasedName);
            call.Name = row.Slot.ExplicitClrName.OrDefault() ?? row.Slot.Name.OrDefault();
            call.Parameters(row.Slot.Params.OrEmpty().Select(parameter => parameter.Type.OrDefault()),
                row.Slot.Params.OrEmpty().Select(FunctionSignatureIdentity.SignatureType));
            if (arity != 0 && row.Slot.DeclarationId.HasValue)
                state.SelectedMethodArgumentSlots[node] = (row.Declaration.DeclarationId.OrDefault(), row.Slot.DeclarationId.Value);
            MarkPhysicalPropertyCallSource(node, property, sourceProperty, accessor,
                row.Declaration.LocalMethodDefinition?.ProjectedField == null && row.Declaration.DeclarationId.OrDefault() is { } identity
                    ? ExistentialSlotIdentity(identity, declaring.Name) : null);
            if (row.EmittedSlot is { } emitted)
                node.LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(emitted);
            var declarationResult = row.Declaration.Ret.OrDefault() ?? new TypeNode.Fqn("kotlin.Unit");
            return Align(EraseOwnerTv(declarationResult, state.Owners, refs), declarationResult, OwnerArguments(declaring.Name));
        }
        if (call.NativeIdentity != null) return node;
        // An id-less use selects a published projection on its view before resolving any inherited declaration.
        // Even a public original can name a logical contract (e.g. a function shape), not a CLR declaring view.
        // ProjectOwners already bound directly callable originals by declaration id.
        if (inheritedClosure is { Length: > 0 } && node.LocalMethodDefinition == null
            && refs.TryStarProjectionMember(owner, accessor, arity, count, null, inheritedClosure,
                out var projectedOwner, out var projectedMethod, out var projectedSignature, out var projectedDeclaration,
                out var projectedPhysical, out var projectedSelection))
        {
            CloseResult(projectedDeclaration);
            call.BindOwner(projectedOwner); call.Name = projectedMethod; call.Parameters(projectedSignature);
            if (call.Arguments.Length != 0) state.SelectedMethodArgumentSlots[node] = projectedSelection;
            MarkPhysicalPropertyCallSource(node, property, sourceProperty, accessor, projectedSelection.Slot);
            return Align(projectedPhysical, projectedDeclaration, ownerArguments);
        }
        // A source-local definition without a declaration id selects only a source-local slot.
        if (selectedIdentity is not { } selectedId)
        {
            if (inheritedClosure is { Length: > 0 } && node.LocalMethodDefinition == null)
                throw new InvalidOperationException($"bir2cir: existential member use '{owner.Name}.{sourceMember}' inherits "
                    + $"{inheritedClosure.Length} declarations and its view publishes no projection of them");
            return node;
        }
        if (start is { Needed: true } && FindInheritedSourceBaseMember(start, count, arity, selectedId, context, state.Declarations) is { } inherited)
        {
            var (bridgeOwner, row) = inherited;
            CloseResult(row.Source.Ret.OrDefault());
            call.BindOwner(bridgeOwner.ErasedName);
            call.Name = row.Emitted.Name.Value;
            call.Parameters(row.Emitted.Params.OrEmpty().Select(parameter => parameter.Type.Value),
                row.Emitted.Params.OrEmpty().Select(FunctionSignatureIdentity.SignatureType));
            node.LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(row.Emitted);
            var slotId = row.Emitted.DeclarationId.OrDefault()
                ?? row.Emitted.RoundtripDeclarationIdentity.OrDefault()?.DeclarationId.OrDefault();
            if (arity != 0 && slotId != null) state.SelectedMethodArgumentSlots[node] = (selectedId, slotId);
            MarkPhysicalPropertyCallSource(node, property, sourceProperty, accessor, slotId);
            var declarationResult = row.Source.Ret.OrDefault() ?? new TypeNode.Fqn("kotlin.Unit");
            return Align(row.Emitted.Ret.Value, declarationResult, OwnerArguments(row.DeclaringOwner));
        }
        if (authored?.Any(type => SignatureValueTypes.Of(type) is TypeNode.ByRef) == true)
            foreach (var (application, _) in SupertypeGraph.Reachable(new SupertypeGraph.Def { Base = owner }, context.Preparation.SourceSupertypes, refs))
                if (refs.TryManagedReferenceContract(application, arity, count, selectedId,
                    out var referenceOwner, out var member, out var methods))
                {
                    return BindReference(refs.ImportManagedReferenceContract(referenceOwner, member, methods),
                        application, member.SourceMethodDeclaration ?? selectedId);
                }
        if (refs.TryStarProjectionMember(owner, accessor, arity, count, selectedId, inheritedClosure,
            out var erasedOwner, out var erasedMethod, out var erasedSignature, out var declarationReturn, out var physicalReturn, out var selection))
        {
            CloseResult(declarationReturn);
            call.BindOwner(erasedOwner); call.Name = erasedMethod; call.Parameters(erasedSignature);
            // Slot constraints and source representation roles belong to different declarations.
            if (call.Arguments.Length != 0) state.SelectedMethodArgumentSlots[node] = selection;
            MarkPhysicalPropertyCallSource(node, property, sourceProperty, accessor, selection.Slot);
            return Align(physicalReturn, declarationReturn, ownerArguments);
        }
        // A fake override can name the child as its receiver while its selected
        // declaration and its physical forwarding slot belong to different ancestors.
        if (refs.TryReferenceExistentialCarrier(owner, out var carrier)
            && refs.SelectedReferenceMemberOwner(selectedId) is { } declaringOwner
            && refs.TryInheritedStarSlot(carrier, selectedId, arity, count, out var slotOwner, out var referenceSlot, out var sourceResult))
        {
            var declaringType = refs.SelectedTypeKey(declaringOwner)
                ?? throw new InvalidOperationException($"Selected declaration '{selectedId}' has no referenced declaring TypeDef");
            var frames = SupertypeGraph.Reachable(new SupertypeGraph.Def { Base = owner },
                context.Preparation.SourceSupertypes, refs, sourceFrames: true, physicalSourceApplications: true)
                // Source applications can have fewer arguments than their
                // physical TypeDefs. Resolve their keys without changing their
                // argument vectors, and compare the configured stdlib twins
                // by the same scanned TypeDef rather than their scope spelling.
                .Where(edge => edge.spec.DeclarationAssembly != null
                    ? refs.SelectedTypeKey(edge.spec) == declaringType
                    : SupertypeGraph.SameDeclaration(edge.spec, declaringOwner, refs))
                .Select(edge => edge.spec).Take(2).ToArray();
            // The selected declaration's owner must have exactly one application in the receiver's frame.
            if (frames.Length != 1)
                throw new InvalidOperationException($"bir2cir: existential member '{owner.Name}.{sourceMember}' reaches "
                    + $"{frames.Length} applications of its declaring owner '{declaringOwner.DeclarationAssembly}!{declaringOwner.Name}'");
            {
                // Reachable yields the physical start unchanged and source applications for its referenced parents.
                // Inner applications are own-first, whereas the declaration's type variables are enclosing-first.
                var application = ReferenceEquals(frames[0], owner)
                    ? owner with { Args = refs.SourceArgumentsOfPhysicalOwner(owner) } : frames[0];
                var frame = refs.SourceDeclarationArguments(application) ?? Array.Empty<TypeNode>();
                CloseResult(sourceResult, frame);
                call.BindOwner(slotOwner); call.Name = referenceSlot.Name;
                call.Parameters(referenceSlot.ParamTypeNodes, referenceSlot.SignatureParameters);
                // A referenced existential slot is physical-only: its published id is its declaration identity.
                var slotId = referenceSlot.DeclarationId ?? referenceSlot.PublishedPhysicalId
                    ?? throw new InvalidOperationException($"bir2cir: existential slot '{slotOwner.Name}.{referenceSlot.Name}' has no published identity");
                if (arity != 0) state.SelectedMethodArgumentSlots[node] = (referenceSlot.SourceMethodDeclaration ?? selectedId, slotId);
                MarkPhysicalPropertyCallSource(node, property, sourceProperty, accessor, slotId);
                return Align(refs.ProjectedInvocationResult(referenceSlot), sourceResult, frame);
            }
        }
        if (count == 0 && !call.Signature.HasValue) call.Signature = Array.Empty<TypeNode>();
        return node;
    }

    static string SourceSemanticMemberName(BirFunctionDeclaration declaration)
        => declaration.ExistentialSourceMember.OrDefault() ?? declaration.KotlinSourceMember.OrDefault()
            ?? declaration.Name.OrDefault();

    internal static string SelectedSourceDeclaration(BirGraphValue node) => SelectedSourceDeclaration(node, out _);

    // Once abstract-obligation binding selects a local MethodDef, the override edges
    // describe its ancestry, not another selection for the carrier projection.
    static string SelectedSourceDeclaration(BirGraphValue node, out string[] inheritedClosure)
    {
        inheritedClosure = null;
        if (node.DeclarationIdentityFact.OrDefault() is { } id) return id;
        if (node is not BirCallInstance { LocalMethodDefinition: null, Overrides.HasValue: true } call
            || call.NativeMethodKey.HasValue) return null;
        var edges = call.Overrides.Value;
        inheritedClosure = edges.Where(edge => edge.DeclarationId.HasValue).Select(edge => edge.DeclarationId.Value)
            .Distinct(StringComparer.Ordinal).ToArray();
        var marked = edges.Where(edge => edge.SelectedPublicDeclaration.OrDefault()).ToArray();
        if (marked.Length > 1)
            throw new InvalidOperationException($"bir2cir: member use '{call.Method.OrDefault()}' marks {marked.Length} selected declarations");
        if (marked.Length == 1)
            return marked[0].DeclarationId.OrDefault()
                ?? throw new InvalidOperationException($"bir2cir: member use '{call.Method.OrDefault()}' marks a selected edge without a declaration");
        return inheritedClosure is [var single] ? single : null;
    }

    // Exactly one key is the selection: the declaration id, the selected CLR MethodDef or the local MethodDef.
    // The nearest source level that declares it owns the slot; two rows at that level are an ambiguity, not an absence.
    static (Owner Owner, SourceSlot Slot)? FindDeclaringSourceOwner(Owner start, int count, int arity,
        string identity, MethodDefinitionIdentity definition, CarrierDemandPlan context,
        SourceCarrierDeclarations declarations, string nativeIdentity = null, string inheritedProjection = null)
    {
        if (inheritedProjection != null)
        {
            var key = ExistentialSlotIdentity(inheritedProjection, start.Name);
            var rows = declarations.Slots(start).Values
                .Where(row => row.Slot.RoundtripDeclarationIdentity.OrDefault()?.DeclarationId.OrDefault() == key).Take(2).ToArray();
            if (rows.Length == 0) return null;
            if (rows.Length > 1 || rows[0].Slot.Params.OrEmpty().Length != count || rows[0].Slot.TypeParams.OrEmpty().Length != arity)
                throw new InvalidOperationException($"bir2cir: existential projection '{inheritedProjection}' on '{start.Name}' has no unique slot of the selected shape");
            return (start, rows[0]);
        }
        if (identity == null && definition == null && nativeIdentity == null)
            throw new InvalidOperationException($"bir2cir: existential member on '{start.Name}' has no selected declaration");
        var frontier = new List<Owner> { start };
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (frontier.Count != 0)
        {
            var matches = new List<(Owner, SourceSlot)>();
            foreach (var owner in frontier)
                if (seen.Add(owner.Name))
                    foreach (var row in declarations.Slots(owner).Values)
                        if ((nativeIdentity != null ? MatchesSelectedNativeOverride(row.Declaration, nativeIdentity)
                                    && (identity == null || row.Declaration.DeclarationId.OrDefault() == identity)
                                : identity != null ? row.Declaration.DeclarationId.OrDefault() == identity
                                : row.Declaration.LocalMethodDefinition == definition)
                            && !row.Declaration.Static.OrDefault() && row.Declaration.Params.OrEmpty().Length == count
                            && row.Declaration.TypeParams.OrEmpty().Length == arity) matches.Add((owner, row));
            if (matches.Count == 1) return matches[0];
            if (matches.Count > 1)
                throw new InvalidOperationException($"bir2cir: existential member on '{start.Name}' selects {matches.Count} "
                    + "source slots at one level: " + string.Join(", ", matches.Select(match => match.Item1.Name + "." + match.Item2.Declaration.Name.OrDefault())));
            frontier = frontier.SelectMany(owner => SourceAncestors(owner, context.Owners)).ToList();
        }
        return null;
    }

    static bool MatchesSelectedNativeOverride(BirFunctionDeclaration declaration, string identity)
    {
        // A MethodDef key is open. Do not use it to collapse multiple constructed
        // applications of the same declaring interface into a single forwarding slot.
        return declaration.Overrides.OrEmpty()
            .Where(edge => edge.NativeMethodKey.OrDefault() == identity)
            .Select(edge => edge.Owner.OrDefault()).OfType<TypeNode.Fqn>().Distinct().Take(2).Count() == 1;
    }

    static (Owner BridgeOwner, InheritedBaseSlot Slot)? FindInheritedSourceBaseMember(
        Owner start, int count, int arity, string identity, CarrierDemandPlan context, SourceCarrierDeclarations declarations)
    {
        var frontier = new List<Owner> { start };
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (frontier.Count != 0)
        {
            var matches = new List<(Owner, InheritedBaseSlot)>();
            foreach (var owner in frontier)
                if (seen.Add(owner.Name) && declarations.InheritedSlot(owner, identity) is { } slot
                    && slot.Source.Params.OrEmpty().Length == count && slot.Source.TypeParams.OrEmpty().Length == arity)
                    matches.Add((owner, slot));
            if (matches.Count == 1) return matches[0];
            if (matches.Count > 1)
                throw new InvalidOperationException($"bir2cir: existential member on '{start.Name}' reaches its inherited base "
                    + $"declaration through {matches.Count} bridge owners at one level");
            frontier = frontier.SelectMany(owner => SourceAncestors(owner, context.Owners)).ToList();
        }
        return null;
    }

    static IEnumerable<Owner> SourceAncestors(Owner owner, IReadOnlyDictionary<string, Owner> owners)
    {
        if (owner.BaseType is { } baseType && owners.TryGetLocalOwner(baseType, out var baseOwner)) yield return baseOwner;
        foreach (var parent in owner.InterfaceTypes) if (owners.TryGetLocalOwner(parent, out var ancestor)) yield return ancestor;
    }

    static IReadOnlyList<TypeNode> ProjectSourceOwnerArguments(Owner start, IReadOnlyList<TypeNode> arguments,
        string target, CarrierDemandPlan context)
    {
        var pending = new Queue<(Owner Owner, TypeNode[] Arguments, int Depth)>();
        pending.Enqueue((start, arguments.ToArray(), 0));
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var matches = new Dictionary<string, TypeNode[]>(StringComparer.Ordinal);
        int? nearest = null;
        while (pending.Count != 0)
        {
            var (owner, current, depth) = pending.Dequeue();
            if (nearest is int limit && depth > limit) break;
            var key = owner.Name + "|[" + string.Join(",", current.Select(TypeNode.ToJson)) + "]";
            if (!seen.Add(key)) continue;
            if (owner.Name == target) { nearest = depth; matches.TryAdd(key, current); continue; }
            var edges = owner.BaseType == null ? owner.InterfaceTypes : new[] { owner.BaseType }.Concat(owner.InterfaceTypes);
            foreach (var edge in edges)
                if (context.Owners.TryGetLocalOwner(edge, out var ancestor)
                    && SubstituteDeclarationTypeArguments(edge, current, Array.Empty<TypeNode>()) is TypeNode.Fqn projected)
                {
                    var values = projected.Args ?? Array.Empty<TypeNode>();
                    if (values.Length == ((IBirTypeDeclaration)ancestor.DefinitionBinding.Source).TypeParams.OrEmpty().Length) pending.Enqueue((ancestor, values, depth + 1));
                }
        }
        return matches.Count == 1 ? matches.Values.Single() : null;
    }
}
