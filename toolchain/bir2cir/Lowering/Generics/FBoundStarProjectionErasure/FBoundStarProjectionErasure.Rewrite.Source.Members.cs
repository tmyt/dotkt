using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class FBoundStarProjectionErasure
{
    sealed class SourceMemberUse(BirGraphValue node)
    {
        internal BirGraphValue Node => node;
        internal bool Invocation => node is BirCallInstance;
        internal bool Exact => node switch { BirCallInstance value => value._exactExistentialBridgeOwnerCall.OrDefault() || value.MemberRef.HasValue,
            BirNewBoundDelegate value => value.MemberRef.HasValue, _ => true };
        internal TypeNode Owner { get => node switch { BirCallInstance value => value.OwnerType.OrDefault(),
            BirNewBoundDelegate value => value.OwnerType.OrDefault(), _ => null }; set {
            if (node is BirCallInstance call) call.OwnerType = BirGraphValue.CopyType(value);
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
        internal string Identity => node.DeclarationIdentityFact.OrDefault();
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

    static BirGraphValue BindInheritedStarMemberSource(BirGraphValue node, SourceRewriteState state, bool alignResult = true,
        ReferenceMetadataIndex.ReferencedFieldProjection fieldProjection = null)
    {
        if (node is not (BirCallInstance or BirNewBoundDelegate)) return node;
        var call = new SourceMemberUse(node);
        if (call.Exact || call.Owner is not TypeNode.Fqn { Args: { } args } owner || call.Name == null) return node;
        if (call.NativeIdentity != null && node is BirCallInstance invocation
            && (invocation.ExternalMember.HasValue || invocation.Super.OrDefault())) return node;
        var context = state.Demand;
        var refs = state.References;
        var start = owner.DeclarationAssembly == null ? state.Owners.GetValueOrDefault(owner.Name) : null;
        var projected = state.ProjectedType(call.Receiver as BirGraphValue);
        var ownerArguments = projected is { Args: { } projectedArgs } && (projected.Name == owner.Name
            || refs.TryExactPhysicalTypeName(projected.Name, projectedArgs.Length, out var exact) && exact == owner.Name)
            ? projectedArgs : args;
        var lexical = call.Receiver is BirThis || call.Receiver is BirGraphValue receiver && SourceExactOuter(receiver)
            && !state.SharedOuters.Contains(owner.Name);
        var erasedCast = call.Receiver is BirCast cast && !cast._exactBridgeCast.OrDefault()
            && cast.Type.OrDefault() is TypeNode.Fqn { Args: { } castArguments } castOwner
            && castOwner.Name == owner.Name && castArguments.Any(ContainsStarOrTypeVariable);
        var existentialReceiver = projected != null || StripSourceNullability(SourceCarrierExpressionType(call.Receiver as BirGraphValue)) is TypeNode.Fqn receiverType
            && (receiverType.DeclarationAssembly == null && state.Owners.Values.Any(candidate => candidate.ErasedName == receiverType.Name)
                || refs.IsExistentialPhysicalOwner(receiverType));
        var signature = call.SelectedSignature;
        var reference = !lexical && signature?.Any(type => SignatureValueTypes.Of(type) is TypeNode.ByRef) == true;
        if (!args.Any(IsExistentialArgument) && !erasedCast && !existentialReceiver
            && !(!lexical && state.Projection.RequiresKotlinValueCarrier(owner)) && !reference) return node;
        var property = call.Property(out var sourceProperty, out var accessor);
        var sourceMember = property ? sourceProperty : call.Name;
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
            var semantic = declarationOwner == null ? null : SubstituteDeclarationTypeArguments(declaration, declarationOwner, call.Arguments);
            return semantic != null && ContainsExplicitExistential(semantic)
                && IsExistentialPhysicalCarrier(physical, state.Owners, refs)
                ? state.AlignExistential((IBirExpression)node, physical, semantic)
                : (BirGraphValue)AlignCallResultSource((IBirExpression)node, physical, refs, protectExactCast: true);
        }
        if (fieldProjection is { } field)
        {
            CloseResult(field.DeclarationResult);
            call.BindOwner(field.Owner);
            call.Name = field.Slot.Name;
            call.Parameters(field.Slot.SignatureParameters ?? field.Slot.ParamTypeNodes);
            MarkPhysicalPropertyCallSource(node, property, sourceProperty, accessor, field.Slot.PublishedPhysicalId);
            return Align(refs.ProjectedInvocationResult(field.Slot) ?? field.Slot.ReturnType,
                field.DeclarationResult, ownerArguments);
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
                refs, RetainSelection);
        }
        if (start is { Needed: true } && FindDeclaringSourceOwner(start, sourceMember, accessor, count, arity,
            authored, call.Identity, node.LocalMethodDefinition, context, state.Declarations, call.NativeIdentity) is { } selected)
        {
            var (declaring, row) = selected;
            if (call.NativeIdentity != null)
            {
                if (row.EmittedSlot == null) return node;
                // The selected CLR declaration is now represented by this exact carrier slot.
                ((BirCallInstance)node).NativeMethodKey = default;
            }
            if (row.ReferenceContract != null)
            {
                var application = new TypeNode.Fqn(declaring.Name, OwnerArguments(declaring.Name)?.ToArray());
                return BindReference(row.ReferenceContract, application, row.Declaration.DeclarationId.OrDefault());
            }
            CloseResult(row.Declaration.Ret.OrDefault());
            call.BindOwner(declaring.ErasedName);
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
        if (start is { Needed: true } && FindInheritedSourceBaseMember(start, sourceMember, accessor, count, arity,
            call.Identity, context) is { } inherited)
        {
            var (bridgeOwner, declaring, declaration) = inherited;
            CloseResult(declaration.Ret.OrDefault());
            call.BindOwner(bridgeOwner.ErasedName);
            call.Name = BaseStarMethodNameSource(declaring, (IBirTypeDeclaration)context.Preparation.Bindings.SourceDefinitions[declaring].Source, declaration);
            call.Parameters(declaration.Params.OrEmpty().Select(parameter => EraseOwnerTv(parameter.Type.OrDefault(), state.Owners, refs)),
                writeCallee: false);
            if (arity != 0 && declaration.DeclarationId.OrDefault() is string inheritedId)
                state.SelectedMethodArgumentSlots[node] = (inheritedId, ExistentialSlotIdentity(inheritedId, bridgeOwner.Name));
            MarkPhysicalPropertyCallSource(node, property, sourceProperty, accessor,
                declaration.DeclarationId.OrDefault() is { } identity ? ExistentialSlotIdentity(identity, bridgeOwner.Name) : null);
            var declarationResult = declaration.Ret.OrDefault() ?? new TypeNode.Fqn("kotlin.Unit");
            return Align(EraseOwnerTv(declarationResult, state.Owners, refs), declarationResult, OwnerArguments(declaring));
        }
        if (authored?.Any(type => SignatureValueTypes.Of(type) is TypeNode.ByRef) == true)
            foreach (var (application, _) in SupertypeGraph.Reachable(new SupertypeGraph.Def { Base = owner }, context.Preparation.SourceSupertypes, refs))
                if (refs.TryManagedReferenceContract(application, sourceMember, accessor, arity, authored, count, call.Identity,
                    out var referenceOwner, out var member, out var methods))
                {
                    return BindReference(refs.ImportManagedReferenceContract(referenceOwner, member, methods),
                        application, member.SourceMethodDeclaration ?? call.Identity);
                }
        // A fake override can select a property through its inherited targets
        // without declaring a getter/setter on the receiver's source view.
        // The later receiver binder already resolves those exact edges in the
        // carrier frame; do not interpret an inherited selection as keyless.
        if (call.Identity == null && accessor is "get" or "set" && node is BirCallInstance inheritedProperty
            && inheritedProperty.Overrides.OrEmpty().Any(edge => edge.DeclarationId.HasValue
                && edge.Kind.OrDefault() == (accessor == "get" ? "getter" : "setter"))) return node;
        if (refs.TryStarProjectionMember(owner, sourceMember, accessor, arity, authored, count, call.Identity,
            out var erasedOwner, out var erasedMethod, out var erasedSignature, out var declarationReturn, out var physicalReturn, out var selection))
        {
            CloseResult(declarationReturn);
            call.BindOwner(erasedOwner); call.Name = erasedMethod; call.Parameters(erasedSignature);
            // Slot constraints and source representation roles belong to different declarations.
            if (selection.Slot != null && call.Arguments.Length != 0) state.SelectedMethodArgumentSlots[node] = selection;
            MarkPhysicalPropertyCallSource(node, property, sourceProperty, accessor, selection.Slot);
            return Align(physicalReturn, declarationReturn, ownerArguments);
        }
        // A fake override can name the child as its receiver while its selected
        // declaration and its physical forwarding slot belong to different ancestors.
        if (call.Identity is { } id && refs.TryReferenceExistentialCarrier(owner, out var carrier)
            && refs.TryDeclarationIdentity(id, out _, out var declaringName, out _, out _)
            && refs.TryInheritedStarSlot(carrier, id, arity, count, out var slotOwner, out var referenceSlot, out var sourceResult))
        {
            var frames = SupertypeGraph.Reachable(new SupertypeGraph.Def { Base = owner },
                context.Preparation.SourceSupertypes, refs, sourceFrames: true, physicalSourceApplications: true)
                .Where(edge => edge.spec.Name == declaringName).Select(edge => edge.spec).Take(2).ToArray();
            if (frames.Length == 1)
            {
                // Reachable yields the physical start unchanged and source applications for its referenced parents.
                // Inner applications are own-first, whereas the declaration's type variables are enclosing-first.
                var application = ReferenceEquals(frames[0], owner)
                    ? owner with { Args = refs.SourceArgumentsOfPhysicalOwner(owner) } : frames[0];
                var frame = refs.SourceDeclarationArguments(application) ?? Array.Empty<TypeNode>();
                CloseResult(sourceResult, frame);
                call.BindOwner(slotOwner); call.Name = referenceSlot.Name;
                call.Parameters(referenceSlot.ParamTypeNodes, referenceSlot.SignatureParameters);
                if (arity != 0 && referenceSlot.DeclarationId != null)
                    state.SelectedMethodArgumentSlots[node] = (referenceSlot.SourceMethodDeclaration ?? id, referenceSlot.DeclarationId);
                MarkPhysicalPropertyCallSource(node, property, sourceProperty, accessor, referenceSlot.DeclarationId);
                return Align(refs.ProjectedInvocationResult(referenceSlot), sourceResult, frame);
            }
        }
        if (count == 0 && !call.Signature.HasValue) call.Signature = Array.Empty<TypeNode>();
        return node;
    }

    static string SourceSemanticMemberName(BirFunctionDeclaration declaration)
        => declaration.ExistentialSourceMember.OrDefault() ?? declaration.KotlinSourceMember.OrDefault()
            ?? declaration.Name.OrDefault();

    static bool MatchesSourceMember(BirFunctionDeclaration declaration, string member, string accessor)
        => KotlinPropertyAccessors.TryIdentity(declaration, out var property, out var kind)
            ? accessor != null && property == member && kind == accessor
            : accessor == null && SourceSemanticMemberName(declaration) == member;

    static (Owner Owner, SourceSlot Slot)? FindDeclaringSourceOwner(Owner start, string member, string accessor,
        int count, int arity, IReadOnlyList<TypeNode> signature, string identity, MethodDefinitionIdentity definition, CarrierDemandPlan context,
        SourceCarrierDeclarations declarations, string nativeIdentity = null)
    {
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
                                : definition != null ? row.Declaration.LocalMethodDefinition == definition
                                : MatchesSourceMember(row.Declaration, member, accessor))
                            && !row.Declaration.Static.OrDefault() && row.Declaration.Params.OrEmpty().Length == count
                            && row.Declaration.TypeParams.OrEmpty().Length == arity
                            && (nativeIdentity != null || identity != null || definition != null
                                || signature == null || row.FrozenSignature.SequenceEqual(signature))) matches.Add((owner, row));
            if (matches.Count == 1) return matches[0];
            if (matches.Count > 1) return null;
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

    static (Owner BridgeOwner, string Declaring, BirFunctionDeclaration Declaration)? FindInheritedSourceBaseMember(
        Owner start, string member, string accessor, int count, int arity, string identity, CarrierDemandPlan context)
    {
        var frontier = new List<Owner> { start };
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (frontier.Count != 0)
        {
            var matches = new List<(Owner, string, BirFunctionDeclaration)>();
            foreach (var owner in frontier)
                if (seen.Add(owner.Name))
                    foreach (var (declaring, method) in InheritedConcreteBaseMethodsSource(owner, context))
                        if ((identity != null ? method.DeclarationId.OrDefault() == identity : MatchesSourceMember(method, member, accessor))
                            && !method.Static.OrDefault() && method.Vis.OrDefault() != "private"
                            && method.Params.OrEmpty().Length == count && method.TypeParams.OrEmpty().Length == arity)
                            matches.Add((owner, declaring, method));
            if (matches.Count == 1) return matches[0];
            if (matches.Count > 1) return null;
            frontier = frontier.SelectMany(owner => SourceAncestors(owner, context.Owners)).ToList();
        }
        return null;
    }

    static IEnumerable<Owner> SourceAncestors(Owner owner, IReadOnlyDictionary<string, Owner> owners)
    {
        if (owner.BaseType is { } baseType && owners.TryGetValue(baseType.Name, out var baseOwner)) yield return baseOwner;
        foreach (var parent in owner.InterfaceTypes) if (owners.TryGetValue(parent.Name, out var ancestor)) yield return ancestor;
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
                if (context.Owners.TryGetValue(edge.Name, out var ancestor)
                    && SubstituteDeclarationTypeArguments(edge, current, Array.Empty<TypeNode>()) is TypeNode.Fqn projected)
                {
                    var values = projected.Args ?? Array.Empty<TypeNode>();
                    if (values.Length == ((IBirTypeDeclaration)ancestor.DefinitionBinding.Source).TypeParams.OrEmpty().Length) pending.Enqueue((ancestor, values, depth + 1));
                }
        }
        return matches.Count == 1 ? matches.Values.Single() : null;
    }
}
