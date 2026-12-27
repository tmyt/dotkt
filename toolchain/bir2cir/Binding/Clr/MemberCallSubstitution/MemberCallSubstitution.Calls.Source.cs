using System.IO;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class MemberCallSubstitution
{
    // A view of the two owning semantic call records, not a copied executable graph.
    sealed class SourceCall
    {
        internal readonly BirCallStatic Static;
        internal readonly BirCallInstance Instance;
        readonly IReadOnlyDictionary<string, SupertypeGraph.Def> hierarchy;
        internal BirGraphValue Graph => (BirGraphValue)Static ?? Instance;
        internal SourceCall(BirCallStatic call) { Static = call; }
        internal SourceCall(BirCallInstance call, IReadOnlyDictionary<string, SupertypeGraph.Def> hierarchy = null)
        { Instance = call; this.hierarchy = hierarchy; }
        internal OptionalField<string> Method { get => Static != null ? Static.Method : Instance.Method; set { if (Static != null) Static.Method = value; else Instance.Method = value; } }
        internal OptionalField<string> Prop { get => Static != null ? Static.Prop : Instance.Prop; set { if (Static != null) Static.Prop = value; else Instance.Prop = value; } }
        internal OptionalField<TypeNode[]> Sig { get => Static != null ? Static.Sig : Instance.Sig; set { if (Static != null) Static.Sig = value; else Instance.Sig = value; } }
        internal OptionalField<TypeNode[]> TypeArgs { get => Static != null ? Static.TypeArgs : Instance.TypeArgs; set { if (Static != null) Static.TypeArgs = value; else Instance.TypeArgs = value; } }
        internal OptionalField<TypeNode[]> ShapeTypes { get => Static != null ? Static.ShapeTypes : Instance.ShapeTypes; set { if (Static != null) Static.ShapeTypes = value; else Instance.ShapeTypes = value; } }
        internal OptionalField<TypeNode[]> ArgTypes { get => Static != null ? Static.ArgTypes : Instance.ArgTypes; set { if (Static != null) Static.ArgTypes = value; else Instance.ArgTypes = value; } }
        internal OptionalField<TypeNode> Ret { get => Static != null ? Static.Ret : Instance.Ret; set { if (Static != null) Static.Ret = value; else Instance.Ret = value; } }
        internal OptionalField<TypeNode> DynRet { get => Static != null ? Static.DynRet : Instance.DynRet; set { if (Static != null) Static.DynRet = value; else Instance.DynRet = value; } }
        internal OptionalField<TypeNode> Sty { get => Static != null ? Static.Sty : Instance.Sty; set { if (Static != null) Static.Sty = value; else Instance.Sty = value; } }
        internal OptionalField<string> DeclarationId { get => Static != null ? Static.DeclarationId : Instance.DeclarationId; set { if (Static != null) Static.Target = Static.Target.WithDeclarationId(value); else Instance.Target = Instance.Target.WithDeclarationId(value); } }
        internal OptionalField<string> PropertyName { get => Static != null ? Static.PropertyName : Instance.PropertyName; set { if (Static != null) Static.PropertyName = value; else Instance.PropertyName = value; } }
        internal OptionalField<string> PropertyAccessor { get => Static != null ? Static.PropertyAccessor : Instance.PropertyAccessor; set { if (Static != null) Static.PropertyAccessor = value; else Instance.PropertyAccessor = value; } }
        internal OptionalField<bool> Virtual { get => Static != null ? Static.Virtual : Instance.Virtual; set { if (Static != null) Static.Virtual = value; else Instance.Virtual = value; } }
        internal OptionalField<TypeNode> Owner { get => Static != null ? Static.Owner : Instance.OwnerType; set { if (Static != null) Static.Target = Static.Target.WithOwner(value); else Instance.Target = Instance.Target.WithOwnerType(value); } }
        internal OptionalField<IBirExpression> Receiver { get => Instance?.Recv ?? default; set { if (Instance != null) Instance.Recv = value; } }
        internal OptionalField<IBirExpression[]> Args => Static != null ? Static.Args : Instance.Args;
        internal BirOverride[] Overrides => Instance?.Overrides.OrEmpty() ?? Array.Empty<BirOverride>();
        internal OptionalField<bool> Super => Instance?.Super ?? default;
        internal TypeNode.Fqn ReferencedSuperQualifier(ReferenceMetadataIndex refs)
        {
            var qualifier = Instance?.SuperQualifier.OrDefault() as TypeNode.Fqn;
            // Local authored overrides still call their selected Kotlin declaration. If the
            // selection instead mapped to CLR storage, pass the first referenced class frame
            // to the native slot walk. A local interface has no such class frame.
            while (qualifier != null && qualifier.DeclarationAssembly == null && !refs.IsAliasedOwner(qualifier))
            {
                if (hierarchy?.GetValueOrDefault(qualifier.Name) is not { Kind: "class", Base: { } parent } local)
                    return null;
                var args = SupertypeGraph.EffectiveArgs(qualifier, local.Arity)
                    ?? throw new InvalidOperationException($"Super qualifier '{qualifier.Name}' has no constructed application");
                qualifier = (TypeNode.Fqn)SupertypeGraph.SubstOwnerTvs(parent, args);
            }
            return qualifier;
        }
        internal bool HasIdentity(out string name, out string kind) => KotlinPropertyAccessors.TryCallIdentity(
            PropertyName.OrDefault(), PropertyAccessor.OrDefault(), Method.OrDefault(), Prop.OrDefault(), out name, out kind);
        internal void PreserveIdentity(string name, string kind)
        {
            if (!KotlinPropertyAccessors.HasIdentity(name, kind)) throw new InvalidOperationException("incomplete Kotlin property call identity");
            PropertyName = name; PropertyAccessor = kind;
        }
    }

    internal static BirGraphValue TransformCall(BirCallStatic node, ReferenceMetadataIndex refs,
        CollectionHelperBinding.CollectionSourceContext context, IReadOnlyDictionary<string, LocalIntrinsic> localIntrinsics = null)
        => TransformCall(new SourceCall(node), refs, false, context, localIntrinsics);
    internal static BirGraphValue TransformCall(BirCallInstance node, ReferenceMetadataIndex refs,
        CollectionHelperBinding.CollectionSourceContext context, IReadOnlyDictionary<string, SupertypeGraph.Def> hierarchy = null)
    {
        var selected = node.DeclarationId.OrDefault();
        var result = TransformCall(new SourceCall(node, hierarchy), refs, true, context);
        // The native declaration is selected here, but its physical dispatch
        // is stamped later. The publication pass consumes only virtual calls.
        if (result is BirNativeInstance native && refs.SelectsVirtualArrayPublication(selected))
            native.VirtualArrayPublication = true;
        return result;
    }

    static BirOverride[] SelectedInheritedAliasEdges(BirOverride[] edges)
    {
        var explicitSelection = edges.Where(edge => edge.SelectedPublicDeclaration.OrDefault()).ToArray();
        return explicitSelection.Length != 0 ? explicitSelection : edges;
    }

    internal static (TypeNode Receiver, ExactClrMemberBinding Binding)? SelectedInheritedAliasIntrinsic(
        BirCallInstance call, ReferenceMetadataIndex refs)
    {
        if (call.DeclarationId.HasValue || call.NativeMethodKey.HasValue || call.MemberRef.HasValue || call.Super.OrDefault()
            || call.OwnerType.OrDefault() is not TypeNode.Fqn owner
            || owner.KotlinAssembly == null
            || KotlinPropertyAccessors.TryCallIdentity(call.PropertyName.OrDefault(), call.PropertyAccessor.OrDefault(),
                call.Method.OrDefault(), call.Prop.OrDefault(), out _, out _)) return null;
        var representation = refs.SelectedKotlinType(owner);
        if (representation.Alias == null) return null;
        var frame = representation.Frame;
        refs.DeclaredClrAlias(owner, out var arity);
        if (refs.DeclaredAliasDefinition(owner.Name, representation.AliasBinding, arity) is not { IsInterface: true }) return null;
        ExactClrMemberBinding selected = null;
        (string Declaration, TypeNode.Fqn Owner) selectedSlot = default;
        foreach (var edge in SelectedInheritedAliasEdges(call.Overrides.OrEmpty()))
        {
            if (edge.Kind.OrDefault() != "method"
                || edge.Owner.OrDefault() is not TypeNode.Fqn declaringOwner
                || edge.DeclarationId.OrDefault() is not { } declaration
                || !refs.TryDeclarationClrBinding(declaration, declaringOwner, out var binding)
                || binding.Intrinsic == null) continue;
            var slot = (declaration, declaringOwner);
            if (selected == null) { selected = binding; selectedSlot = slot; continue; }
            if (selectedSlot != slot)
                throw new InvalidOperationException($"bir2cir: inherited call '{owner.Name}.{call.Method.OrDefault()}' has distinct exact slot bindings");
        }
        if (selected == null) return null;
        // The edge owns the binding; the exact classifier of the caller's
        // receiver separately owns its constructed CLR view.
        var receiver = AliasVarianceRepresentation.RequiresErasure(owner, refs) ? owner : refs.BindAliasTarget(
            BirTypeLowering.PhysicalHead(owner.Name, representation.Alias, owner.Args,
                selectedFrame: owner.Args?.Length == frame?.PhysicalArity ? frame : null, references: refs), representation.AliasBinding);
        return (receiver, selected);
    }

    internal static bool IsSelectedAuthoredDeclaration(string selectedId, int methodArity,
        ReferenceMetadataIndex refs, IReadOnlySet<string> localDeclarationIds)
    {
        if (selectedId == null) return false;
        if (localDeclarationIds?.Contains(selectedId) == true) return true;
        return refs != null && refs.TryDeclarationIdentity(selectedId, out _, out var declaringOwner, out _, out _)
            && !refs.TryDeclarationClrBinding(selectedId, out _)
            && refs.DeclarationIdentityReturn(selectedId, declaringOwner, methodArity, false) != null
            // A logical stdlib reference row alone is not a physical authored
            // MethodDef when the shipped twin is not in this compile set.
            && refs.SelectedPhysicalMethod(selectedId) != null;
    }

    static BirGraphValue TransformCall(SourceCall node, ReferenceMetadataIndex refs, bool instance,
        CollectionHelperBinding.CollectionSourceContext context, IReadOnlyDictionary<string, LocalIntrinsic> localIntrinsics = null)
    {
        var owner = node.Owner.OrDefault() as TypeNode.Fqn;
        var ownerToken = owner?.Name;
        if (string.IsNullOrEmpty(ownerToken))
        {
            var call = node.Static;
            var member = node.Method.OrDefault();
            if (instance || string.IsNullOrEmpty(member)) return null;
            if (!call.DeclarationId.HasValue && call.NativeMethodKey.HasValue && node.Prop.OrDefault() is ("get" or "set") and var injectedKind
                && call.OwnerType.OrDefault() is TypeNode.Fqn injectedOwner
                && !call.MemberRef.IsPresent)
            {
                var targetOwner = refs.TryGenericStaticCarrier(injectedOwner, out var staticCarrier) ? staticCarrier : injectedOwner;
                var definition = refs.DefinitionOf(targetOwner);
                var accessor = refs.SelectedNativePropertyAccessor(definition, injectedKind, call.NativeMethodKey.Value,
                    out var property, isStatic: true);
                var application = (TypeNode.Fqn)NetInteropBinding.CloseStaticOwner(targetOwner, definition);
                var operands = node.Args.OrEmpty();
                if (property.GetIndexParameters().Length != 0 || operands.Length != (injectedKind == "set" ? 1 : 0))
                    throw new InvalidOperationException("bir2cir: injected CLR property has an inconsistent accessor application");
                var result = injectedKind == "get"
                    ? (BirGraphValue)new BirPropertyGet { Name = property.Name, Static = true, Ret = CopyCallType(node.Ret) }
                    : new BirPropertySet { Name = property.Name, Static = true, Value = CopyCallExpression(operands[0]) };
                ClrMemberResolution.LinkSelectedNativeProperty(refs, result, application, accessor);
                return result;
            }
            var propertyKind = node.Prop.OrDefault();
            var exactFactory = call.DeclarationReferencedFactory.OrDefault();
            if (TryFactorySubst(call, refs, context) is { } factory) return (BirGraphValue)factory;
            if (exactFactory) return null;
            var args = node.Args.OrEmpty();
            var signature = node.Sig.OrEmpty().ToList();
            var id = node.DeclarationId.OrDefault();
            var localIntrinsic = id == null ? null : localIntrinsics?.GetValueOrDefault(id);
            if (id != null && (localIntrinsic != null || call.DeclarationReferencedIntrinsic.OrDefault()))
            {
                var intrinsic = localIntrinsic?.Target;
                var byref = localIntrinsic?.ByRefParameters;
                if (localIntrinsic == null && (!refs.TryDeclarationIdentity(id, out _, out _, out intrinsic, out byref)
                    || string.IsNullOrEmpty(intrinsic)))
                    throw new InvalidOperationException($"bir2cir: selected referenced declaration identity '{id}' lost its intrinsic binding");
                if (intrinsic == "dotkt.boxPhysical")
                    return new BirCast { E = OptionalField<IBirExpression>.Of(args.Single()), Type = new TypeNode.Fqn("System.Object"), BoxPhysical = true };
                if (intrinsic == "dotkt.newVectorLike")
                    return NewVectorLike(node, args, refs);
                if (CompilerMetadataIntrinsicValue(intrinsic, refs) is { } metadata) return (BirGraphValue)metadata;
                var dot = intrinsic.LastIndexOf('.');
                if (dot > 0) return ClrCallNode(node, new TypeNode.Fqn(intrinsic[..dot]), intrinsic[(dot + 1)..],
                    intrinsic[(dot + 1)..], args, refs, false, byref);
                if (signature.Count >= 1)
                    return TopLevelExtensionInstance(node, refs, intrinsic, args, signature, context)
                        ?? throw new InvalidOperationException($"bir2cir: selected intrinsic declaration '{id}' has no extension receiver");
                throw new InvalidOperationException($"bir2cir: selected intrinsic declaration '{id}' has unsupported binding '{intrinsic}'");
            }
            // Preserve an explicit owner. Ordinary top-level calls already carry their
            // selected declaration; only its binding can request intrinsic substitution.
            if (propertyKind is not ("get" or "set") && call.OwnerType.OrDefault() is TypeNode.Fqn staticOwner)
            {
                node.Owner = CopyCallType(staticOwner);
                PromoteGenericShapeToSig(call);
                if (!call.Sig.HasValue && call.ArgTypes.HasValue)
                    call.Sig = call.ArgTypes.Value.Select(CopyCallType).ToArray();
                return call;
            }
            if (propertyKind is "get" or "set")
                node.PreserveIdentity(member, propertyKind);
            return null;
        }

        var memberOwner = owner;
        var companionMember = node.Method.OrDefault();
        var companionArguments = node.Args.OrEmpty();
        var methodArity = node.TypeArgs.OrEmpty().Length;
        if (node.Instance != null && SelectedInheritedAliasIntrinsic(node.Instance, refs) is { } inheritedIntrinsic)
            return ExactIntrinsicCall(node, inheritedIntrinsic.Receiver, companionMember, companionArguments, true,
                inheritedIntrinsic.Binding, refs, context, owner);
        IReadOnlyList<TypeNode> declarationSignature = node.ArgTypes.OrDefault() ?? node.ShapeTypes.OrDefault() ?? node.Sig.OrDefault();
        if (declarationSignature?.Any(type => type == null) == true) declarationSignature = null;
        if (declarationSignature == null && companionArguments.Length == 0) declarationSignature = Array.Empty<TypeNode>();
        var carrier = refs.TryCompanionPhysicalOwner(owner, out var mappedCarrier) ? mappedCarrier : owner;
        var companionOwner = ReferenceMetadataIndex.BareOwnerFqn(carrier.Name);
        var selectedId = node.DeclarationId.OrDefault();
        var hasCompanionBinding = refs.TryDeclarationClrBinding(selectedId, out var companionBinding);
        ExactClrMemberBinding inheritedBinding = null;
        IBirExpression mappedReceiver = null;
        if (instance && hasCompanionBinding && refs.TryCompanionSemanticOwner(carrier, out var semanticOwner)
            && refs.TryResolveClrOwner(semanticOwner, out _, out _))
        {
            mappedReceiver = CloneCallExpression(node.Receiver.OrDefault());
            ownerToken = semanticOwner.Name;
            owner = semanticOwner with { Args = owner.Args };
            instance = false;
        }
        // The inherited interface's exact slot, closed in the direct owner's frame, owns this call.
        if (instance && !node.Super.HasValue && !refs.TryResolveClrOwner(owner, out _, out _)
            && node.Instance.Overrides.HasValue && !node.HasIdentity(out _, out _))
        {
            var renamed = node.Method.OrDefault();
            var directArguments = owner.Args ?? Array.Empty<TypeNode>();
            var inheritedSignature = (refs.DeclarationOverrideParameters(selectedId) ?? declarationSignature)?
                .Select(type => SupertypeGraph.SubstOwnerTvs(type, directArguments)).ToArray();
            var inherited = new List<(TypeNode.Fqn Owner, string Declaration, string Member, ExactClrMemberBinding Binding)>();
            foreach (var candidate in SelectedInheritedAliasEdges(node.Instance.Overrides.OrEmpty()))
            {
                if (candidate.Kind.OrDefault() != "method" || candidate.Owner.OrDefault() is not TypeNode.Fqn candidateOwner
                    || candidate.DeclarationId.OrDefault() is not { } declaration
                    || !candidate.Member.HasValue || !candidate.Arity.HasValue || candidate.Arity.Value != companionArguments.Length) continue;
                var constructed = candidate.SelectedPublicDeclaration.OrDefault() ? candidateOwner : candidateOwner with {
                    Args = candidateOwner.Args?.Select(type => SupertypeGraph.SubstOwnerTvs(type, directArguments)).ToArray(),
                };
                if (!refs.TryResolveClrOwner(constructed, out _, out var candidateKind) || candidateKind != "interface"
                    || !refs.TryDeclarationClrBinding(declaration, constructed, out var binding)
                    || binding.Intrinsic == null || binding.Intrinsic != renamed) continue;
                inherited.Add((constructed, declaration, candidate.Member.Value, binding));
            }
            // Adapter settings are not a declaration identity. The same CLR name
            // can occur on several declarations or several closed applications.
            var distinct = inherited.DistinctBy(candidate => (candidate.Declaration, candidate.Owner)).ToList();
            // An authored callable owns this operation regardless of how many
            // native obligations appear in its ancestors.
            if (distinct.Count != 0 && IsSelectedAuthoredDeclaration(selectedId, methodArity, refs, _localDeclarationIds))
                return null;
            if (distinct.Count > 1)
                throw new InvalidOperationException($"bir2cir: inherited CLR interface call '{ownerToken}.{renamed}' has "
                    + $"{distinct.Count} distinct exact slot bindings: " + string.Join(", ", distinct.Select(candidate =>
                        $"{SupertypeGraph.TypeKey(candidate.Owner)}.{candidate.Member}->{candidate.Binding.Intrinsic}")));
            if (distinct.Count == 1)
            {
                var chosen = distinct[0];
                owner = chosen.Owner with { Args = chosen.Owner.Args?.Select(type => NullableGenericErasure.EraseArgument(type, _isValue)).ToArray() };
                ownerToken = owner.Name;
                memberOwner = owner;
                node.Method = chosen.Member;
                inheritedBinding = chosen.Binding;
                declarationSignature = inheritedSignature;
                if (inheritedSignature != null) node.Sig = inheritedSignature.Select(BirTypeLowering.CanonicalPhysicalSlotType).ToArray();
            }
        }
        if (instance && !refs.TryResolveClrOwner(owner, out _, out _)
            && node.HasIdentity(out var localProperty, out var localKind))
        {
            // A call selecting a declaration emitted in this module (directly, or through the declarations a fake
            // override reaches) is recognized before any external ancestor PropertyInfo is considered, notably a
            // Kotlin newslot overriding a non-virtual CLR property. Its physical name is consumed only after the
            // declaration rename passes have run.
            if (node.Instance.LocalMethodDefinition != null
                || ReferenceMetadataIndex.DeclaredPropertyChain(selectedId, node.Overrides, localKind == "set" ? "setter" : "getter")
                    .Any(_localPropertyAccessors.ContainsKey))
                return null;
            if (selectedId == null && owner.KotlinAssembly != null && !node.Instance.NativeMethodKey.HasValue
                && !node.Instance.MemberRef.HasValue && node.Instance.LocalMethodDefinition == null)
            {
                // An inherited view can own a physical MethodDef without
                // owning a Kotlin declaration. Bind the projection published
                // on this exact TypeDef for the selected source lineage.
                var role = localKind == "get" ? "getter" : "setter";
                var selectedSlots = node.Overrides.Where(edge => edge.Kind.OrDefault() == role)
                    .Select(edge => edge.DeclarationId.OrDefault()).OfType<string>().ToArray();
                if (refs.PublishedInheritedProjection(owner, selectedSlots) is { } entry)
                {
                    node.DeclarationId = entry;
                    return null;
                }
            }
        }
        {
            var propertyMember = node.Method.OrDefault();
            node.HasIdentity(out var property, out var kind);
            var directProperty = instance && !string.IsNullOrEmpty(propertyMember)
                && refs.TryResolveClrOwner(owner, out _, out _) && property != null
                && refs.TryDeclaredPropertyAccessor(memberOwner, owner.Args ?? Array.Empty<TypeNode>(),
                    ReferenceMetadataIndex.DeclaredPropertyChain(selectedId, node.Overrides, kind == "set" ? "setter" : "getter"),
                    kind, out _, out _, out _);
            if (instance && !directProperty && property != null && !string.IsNullOrEmpty(propertyMember))
            {
                var access = kind == "set" ? ClrPropWrite : ClrPropRead;
                var role = kind == "set" ? "setter" : "getter";
                if (refs.TryDeclarationClrBinding(selectedId, out var selected)
                    && (selected.PropertyName ?? selected.Intrinsic) is { } mappedProperty
                    && (selected.PropertyName == null || (selected.PropertyAccess & access) != 0))
                {
                    // A semantic declaration can be in the current stdlib
                    // module and still own an explicit CLR property mapping.
                    // Only the selected override edge supplies its owner.
                    foreach (var candidate in node.Overrides)
                        if (candidate.DeclarationId.OrDefault() == selectedId && candidate.Kind.OrDefault() == role
                            && candidate.Owner.OrDefault() is TypeNode.Fqn propertyOwner)
                        {
                            var application = (TypeNode.Fqn)SupertypeGraph.SubstOwnerTvs(propertyOwner, owner.Args ?? []);
                            if (SelectedPropertyMappingOwner(refs, application) is { } mappedOwner)
                                return SelectedProperty(node, mappedOwner, mappedProperty, access,
                                    propertyMember, companionArguments, kind, refs);
                        }
                }
                // An override contract is not a replacement for a selected
                // authored accessor; a projected receiver may not implement
                // that native view at all.
                else if (!IsSelectedAuthoredDeclaration(selectedId, methodArity, refs, _localDeclarationIds))
                    // Each edge is this accessor's own override closure. A declaration emitted in this module keeps
                    // its local call; an external one states its CLR Property itself.
                    foreach (var candidate in node.Overrides)
                        if (candidate.Owner.OrDefault() is TypeNode.Fqn propertyOwner && candidate.Kind.OrDefault() == role
                            && ReferenceMetadataIndex.DeclaredPropertyChain(candidate) is { Length: > 0 } edgeChain
                            && !edgeChain.Any(_localPropertyAccessors.ContainsKey)
                            && refs.TryDeclaredPropertyAccessor(propertyOwner, Array.Empty<TypeNode>(), edgeChain, kind,
                                out var bclPropertyOwner, out var physicalProperty, out var accessor))
                        {
                            return SelectedProperty(node, bclPropertyOwner, physicalProperty, access,
                                propertyMember, companionArguments, kind, refs, accessor, bclPropertyOwner);
                        }
            }
        }
        if (instance && BirTypeLowering.UsesCompilerVocabulary(owner) && AliasHelperHoist.IsNativeArrayOwner(owner.Name))
        {
            if (AliasHelperHoist.UsesNativeArrayObjectSlot(owner.Name, node.Instance.AnySlot.OrDefault()))
                return new BirObjectMethod { Method = node.Method, Recv = CopyCallExpression(node.Receiver.OrDefault()),
                    Arg = companionArguments.Length == 1 ? CopyCallExpression(companionArguments[0]) : default };
            if (refs.TryRule3Declaration(selectedId, owner, out var nativeHelper))
                return Rule3HelperCall(node, refs, owner, nativeHelper, companionArguments, true);
        }
        if (!refs.TryResolveClrOwner(owner, out _, out var ownerKind))
        {
            if (node.Prop.OrDefault() is ("get" or "set") and var propertyKind && node.Method.HasValue)
            {
                node.PreserveIdentity(node.Method.Value, propertyKind);
                node.Prop = default;
                node.Method = KotlinPropertyAccessors.PhysicalName(node.Method.Value, propertyKind);
            }
            return null;
        }
        var name = node.Method.OrDefault();
        if (string.IsNullOrEmpty(name)) return null;
        var ownerName = ReferenceMetadataIndex.BareOwnerFqn(memberOwner.Name);
        var arguments = node.Args.OrEmpty();
        var staticProperty = !instance ? node.Prop.OrDefault() : null;
        if (staticProperty != null) { node.PreserveIdentity(name, staticProperty); node.Prop = default; }
        var bindingExact = inheritedBinding;
        var hasExact = bindingExact != null || refs.TryDeclarationClrBinding(selectedId, out bindingExact);
        node.HasIdentity(out var inlineProperty, out var inlineKind);
        var inlineConversion = instance
            ? refs.InlineFieldGetterConversion(memberOwner, selectedId, inlineProperty, inlineKind, arguments.Length) : null;
        if (instance && arguments.Length == 0 && hasExact && bindingExact.Conv && bindingExact.ConvTo != null)
            // A conversion consumes the value in the selected receiver's
            // domain. An inline expression may still produce boxed storage.
            return new BirConvert { To = CopyCallType(bindingExact.ConvTo),
                E = new BirCast { Type = CopyCallType(memberOwner), E = CopyCallExpression(node.Receiver.OrDefault()) } };
        if (inlineConversion != null)
            return new BirConvert { To = new TypeNode.Fqn(inlineConversion), E = CopyCallExpression(node.Receiver.OrDefault()) };
        if (instance && CollectionCall(node, owner, refs, context, CollectionCallKind.Static) is { } collection)
            return collection;
        var clrOwner = instance ? ClrValueOwnerType(refs, owner) : ClrOwnerType(refs, owner);
        BirGraphValue PreserveMapped(BirGraphValue result, string site) => (BirGraphValue)TypedCallEvalLowering.PreserveUnreadValueBefore(
            mappedReceiver, (IBirExpression)result, site);
        if (mappedReceiver != null && companionBinding.PropertyName != null)
        {
            var marker = staticProperty;
            if (marker == null)
            {
                var read = (companionBinding.PropertyAccess & ClrPropRead) != 0;
                var write = (companionBinding.PropertyAccess & ClrPropWrite) != 0;
                marker = write && (!read || arguments.Length == 1) ? "set" : "get";
            }
            return PreserveMapped(SelectedProperty(node, clrOwner, companionBinding.PropertyName, companionBinding.PropertyAccess,
                name, arguments, marker, refs, forceStatic: true), $"mapped companion property '{companionOwner}.{name}'");
        }
        var semanticProperty = node.HasIdentity(out var sourceProperty, out var sourceKind);
        if (semanticProperty && refs.TryDeclaredPropertyAccessor(memberOwner, owner.Args ?? Array.Empty<TypeNode>(),
            ReferenceMetadataIndex.DeclaredPropertyChain(selectedId, node.Overrides, sourceKind == "set" ? "setter" : "getter"),
            sourceKind, out var selectedPropertyOwner, out var physical, out var selectedPropertyAccessor))
            return PreserveMapped(SelectedProperty(node, selectedPropertyOwner, physical,
                sourceKind == "set" ? ClrPropWrite : ClrPropRead, name, arguments, sourceKind, refs,
                selectedPropertyAccessor, selectedPropertyOwner, mappedReceiver != null), $"mapped companion property '{companionOwner}.{name}'");
        if (!semanticProperty && (instance || staticProperty is "get" or "set") && hasExact && bindingExact.PropertyName != null)
            return PreserveMapped(SelectedProperty(node, clrOwner, bindingExact.PropertyName, bindingExact.PropertyAccess,
                name, arguments, staticProperty, refs, forceStatic: mappedReceiver != null), $"mapped companion property '{companionOwner}.{name}'");
        if (instance && ownerKind == "interface" && CollectionCall(node, owner, refs, context, CollectionCallKind.Mutation) is { } mutation)
            return mutation;
        if (mappedReceiver != null && companionBinding.Intrinsic != null)
            return PreserveMapped(ExactIntrinsicCall(node, clrOwner, name, arguments, false, companionBinding, refs, context, owner),
                $"mapped companion intrinsic '{companionOwner}.{name}'");
        if (hasExact && bindingExact.Intrinsic != null)
            return PreserveMapped(ExactIntrinsicCall(node, clrOwner, name, arguments, instance, bindingExact, refs, context, owner),
                $"mapped companion intrinsic '{companionOwner}.{name}'");
        // The selected declaration, or the nearest class declaration it overrides, owns the rule-3 role.
        if (ownerKind != "interface" && refs.TryRule3Declaration(selectedId, owner, out var helperMember))
            return Rule3HelperCall(node, refs, owner, helperMember, arguments, instance);
        if (ownerKind != "interface" && instance
            && !IsSelectedAuthoredDeclaration(selectedId, methodArity, refs, _localDeclarationIds))
        {
            var inheritedHelpers = new HashSet<(TypeNode.Fqn Owner, string Id, string Member)>();
            foreach (var candidate in SelectedInheritedAliasEdges(node.Instance.Overrides.OrEmpty()))
            {
                if (candidate.Owner.OrDefault() is not TypeNode.Fqn ancestor
                    || candidate.DeclarationId.OrDefault() is not { } id) continue;
                var application = candidate.SelectedPublicDeclaration.OrDefault() ? ancestor
                    : ancestor with { Args = ancestor.Args?.Select(type =>
                        SupertypeGraph.SubstOwnerTvs(type, owner.Args ?? [])).ToArray() };
                if (refs.TryResolveClrOwner(application, out _, out var ancestorKind) && ancestorKind != "interface"
                    && refs.TryRule3Declaration(id, application, out var inheritedMember))
                    inheritedHelpers.Add((application, id, inheritedMember));
            }
            if (inheritedHelpers.Count > 1)
                throw new InvalidOperationException($"bir2cir: '{owner.Name}.{name}' has multiple selected alias-helper applications");
            if (inheritedHelpers.Count == 1)
            {
                var selected = inheritedHelpers.Single();
                return Rule3HelperCall(node, refs, selected.Owner, selected.Member, arguments, true, selected.Id);
            }
        }
        if (instance && ownerKind == "interface" && ownerName is "kotlin.collections.Map" or "kotlin.collections.MutableMap")
        {
            var member = context.SelectedMember(node.Instance, owner);
            var helper = member == null ? null : MapDefaultHelper(member, node.PropertyAccessor.OrDefault() ?? node.Prop.OrDefault(), arguments.Length,
                ownerName == "kotlin.collections.MutableMap");
            if (helper != null) return MapDefaultCall(node, helper, owner, arguments, refs, context);
        }
        else if (instance && ownerKind == "interface" && (ownerName.StartsWith("kotlin.collections.", StringComparison.Ordinal)
            || ownerName == "kotlin.sequences.Sequence") && CollectionCall(node, owner, refs, context, CollectionCallKind.Default) is { } defaults)
            return defaults;
        if (semanticProperty) throw new InvalidOperationException($"bir2cir: unresolved CLR property accessor '{ownerName}.{sourceProperty}' ({sourceKind}) — "
            + "the frontend-resolved property has no exact CLR property, intrinsic, or helper binding");
        if (instance && ownerKind == "interface") AssertInterfaceMemberRouted(ownerName, owner, name, refs);
        if (instance && ownerKind != "interface" && !string.IsNullOrEmpty(name)
            && refs.TryDeclaresAccessibleInstanceMethod(owner, name, out var declared) && !declared)
            throw new InvalidOperationException($"bir2cir: unresolved CLR member '{ownerName}.{name}' — the CLR-bound "
                + $"{ownerKind} owner '{ownerToken}' has no @ClrIntrinsic/@ClrProperty/rule-3 binding and is not a BCL member "
                + "declared by that exact name. This is a routing MISS: fix the stdlib binding or the owner alias, "
                + "do not let it fall to a silent runtime dynamic-dispatch NRE.");
        return Constrainify(ClrCallNode(node, clrOwner, name, name, arguments, refs, instance), node, refs, context, owner);
    }

    static TypeNode CopyCallType(TypeNode type) => BirGraphValue.CopyType(type);
    static OptionalField<TypeNode> CopyCallType(OptionalField<TypeNode> type) => type.HasValue
        ? OptionalField<TypeNode>.Of(CopyCallType(type.Value)) : type;
    static IBirExpression CloneCallExpression(IBirExpression value) => value == null ? null
        : (IBirExpression)((BirGraphValue)value).DeepClone();
    static OptionalField<IBirExpression> CopyCallExpression(IBirExpression value) => value == null ? default
        : OptionalField<IBirExpression>.Of(CloneCallExpression(value));
    static IBirExpression[] CloneCallExpressions(IEnumerable<IBirExpression> expressions) => expressions.Select(CloneCallExpression).ToArray();
    static bool IsSourceProperty(SourceCall call, string name, string kind) =>
        call.PropertyName.OrDefault() == name && call.PropertyAccessor.OrDefault() == kind
        || call.Method.OrDefault() == name && call.Prop.OrDefault() == kind;

    // These are the original own-slot priorities, not expression inference or Sty fallback.
    internal static TypeNode InferArgType(IBirExpression expression)
    {
        TypeNode type = null, result = null, suspendResult = null, dynamicResult = null;
        (expression as BirGraphValue)?.VisitOwnTypeFields((field, value) => {
            switch (field) {
                case "type": type = value; break;
                case "ret": result = value; break;
                case "suspendRet": suspendResult = value; break;
                case "dynRet": dynamicResult = value; break;
            }
        });
        return CopyCallType(type ?? result ?? suspendResult ?? dynamicResult ?? ObjType);
    }
    internal static TypeNode RetToken(BirGraphValue node) => node switch {
        BirCallStatic value => CopyCallType(value.DynRet.OrDefault() ?? value.Ret.OrDefault()),
        BirCallInstance value => CopyCallType(value.DynRet.OrDefault() ?? value.Ret.OrDefault()),
        _ => null,
    };
    static TypeNode RetToken(SourceCall node) => RetToken(node.Graph);
    static TypeNode[] InferArgTypes(SourceCall node, IBirExpression[] arguments) =>
        node.Sig.HasValue && node.Sig.Value.Length > 0 && node.Sig.Value.Length == arguments.Length
            ? node.Sig.Value.Select(CopyCallType).ToArray() : arguments.Select(InferArgType).ToArray();
    static void PromoteGenericShapeToSig(BirCallStatic node)
    {
        if (node.Sig.HasValue || !node.ShapeTypes.HasValue) return;
        node.Sig = node.ShapeTypes.Value.Select(CopyCallType).ToArray();
        node.ArgTypes = node.ShapeTypes.Value.Select(type => SubstMethodTv(type, node.TypeArgs.OrDefault())).ToArray();
        node.ShapeTypes = default;
    }

    static BirGraphValue Constrainify(BirGraphValue built, SourceCall source, ReferenceMetadataIndex refs,
        CollectionHelperBinding.CollectionSourceContext context, TypeNode.Fqn sourceOwner)
    {
        if (context == null || built is not BirNativeInstance call || !source.Receiver.HasValue) return built;
        var receiver = context.Receiver(source.Receiver.Value);
        if (receiver is not TypeNode.Tv variable
            || !refs.TryResolveClrOwner(sourceOwner, out _, out var kind) || kind != "interface") return built;
        var declarations = ConstrainedReceiverPolicy.ConstraintDeclarations(variable,
            slot => (context.Constraints.GetValueOrDefault(slot.Scope + ":" + slot.I), null));
        if (ConstrainedReceiverPolicy.SelectOwner(declarations, sourceOwner, refs).Application is not { } application) return built;
        return new BirConstrainedCall {
            Target = BirConstrainedTarget.Native(CopyCallType(ProjectAliasApplication(refs, application)), call.NativeMethodKey),
            RecvType = CopyCallType(receiver),
            Method = call.Method, Recv = CopyCallExpression(call.Recv.OrDefault()), Args = CloneCallExpressions(call.Args.OrEmpty()),
            ArgTypes = call.ArgTypes.HasValue ? OptionalField<TypeNode[]>.Of(call.ArgTypes.Value.Select(CopyCallType).ToArray()) : call.ArgTypes,
            Ret = CopyCallType(call.Ret),
        };
    }

    enum CollectionCallKind { Static, Mutation, Default }
    static BirCallStatic CollectionCall(SourceCall node, TypeNode.Fqn owner, ReferenceMetadataIndex refs,
        CollectionHelperBinding.CollectionSourceContext context, CollectionCallKind kind)
    {
        var member = context.SelectedMember(node.Instance, owner);
        if (member == null) return null;
        var receiver = context?.Receiver(node.Receiver.OrDefault());
        var element = CollectionElement(owner, receiver, context?.Constraints, refs);
        var projectedLocal = node.Receiver.OrDefault() is BirLocal { Binding.HasValue: true } local
            && context?.IsProjected(local.Binding.Value) == true;
        var projected = ProjectedCollectionReceiver(owner, receiver, projectedLocal, context?.Constraints, refs);
        var preferred = context.PreferredView(node.Receiver.OrDefault(), owner, refs);
        var plan = kind switch {
            CollectionCallKind.Static => SelectStaticCollectionOperation(member, node.Prop.OrDefault(),
                node.Args.OrEmpty().Length, node.Receiver.HasValue, owner, element, preferred),
            CollectionCallKind.Mutation => SelectCollectionMutation(member, node.Args.OrEmpty().Length,
                owner, element, projected, preferred, RetToken(node)),
            _ => SelectCollectionDefault(member, node.Prop.OrDefault(), node.Args.OrEmpty().Length,
                node.Receiver.HasValue, owner, element, projected, preferred),
        };
        return plan == null ? null : CollectionHelperBinding.CreatePhysicalCollectionOperation(plan, node.Instance, refs, context);
    }

    static BirCallStatic MapDefaultCall(SourceCall node, string helper, TypeNode.Fqn owner, IBirExpression[] arguments,
        ReferenceMetadataIndex refs, CollectionHelperBinding.CollectionSourceContext context)
    {
        var operands = new List<IBirExpression>();
        if (node.Receiver.HasValue) operands.Add(CloneCallExpression(node.Receiver.Value));
        operands.AddRange(CloneCallExpressions(arguments));
        var (key, value) = MapTypeArguments(owner, context?.Receiver(node.Receiver.OrDefault()), context?.Constraints, refs);
        operands.Add(StaticMapPreferenceValue(new TypeNode.Fqn(owner.Name, new[] { key, value }), refs));
        if (helper == "clrMapPutAll")
        {
            var source = CollectionMapBound(context?.Receiver(arguments[0]), context?.Constraints);
            operands.Add(source != null ? StaticMapPreferenceValue(source, refs)
                : new BirConstant { Type = new TypeNode.Nullable(ObjType), Value = new BirLiteral.NullLiteral() });
        }
        var call = CreatePhysicalHelper(new("kotlin.collections.ClrMapDefaultsKt", helper,
            MapHelperTypes(helper), operands.ToArray(), null, [key, value]), refs, context);
        if (RetToken(node) is { } result && result is not TypeNode.Tv) call.Ret = result;
        return call;
    }

    static BirCallStatic Rule3HelperCall(SourceCall node, ReferenceMetadataIndex refs, TypeNode.Fqn owner,
        string member, IBirExpression[] arguments, bool instance, string selectedId = null)
    {
        var operands = new List<IBirExpression>();
        if (instance && node.Receiver.HasValue) operands.Add(CloneCallExpression(node.Receiver.Value));
        operands.AddRange(CloneCallExpressions(arguments));
        var knownReturn = RetToken(node);
        var projectedReturn = knownReturn;
        if (instance && ForeignStarProjectionBinding.IsForeignStarType(owner, refs))
            projectedReturn ??= BirNodeType.Of(node.Graph as BirGraphNode);
        var plan = PlanRule3Helper(refs, owner, member, selectedId ?? node.DeclarationId.OrDefault(), instance, node.Receiver.HasValue,
            arguments.Length, node.Sig.OrDefault(), node.TypeArgs.OrDefault(), knownReturn, projectedReturn,
            _localDeclarationIds, _representations);
        return RenderRule3HelperCall(plan, operands.ToArray(), refs);
    }

    internal static BirCallStatic RenderRule3HelperCall(Rule3HelperPlan plan, IBirExpression[] operands, ReferenceMetadataIndex refs)
    {
        var call = new BirCallStatic {
            Target = plan.MemberRef != null
                ? BirStaticTarget.Lowered(CopyCallType(plan.Owner)).Bound(BirMemberReference.FromPhysical(plan.MemberRef))
                : BirStaticTarget.Kotlin(plan.DeclarationId, owner: CopyCallType(plan.Owner)),
            Method = plan.Method, Args = operands,
            TypeArgs = plan.TypeArgs == null ? default : OptionalField<TypeNode[]>.Of(plan.TypeArgs.Select(CopyCallType).ToArray()),
            Sig = plan.Signature == null ? default : OptionalField<TypeNode[]>.Of(plan.Signature.Select(CopyCallType).ToArray()),
            CalleeParams = plan.CalleeParams == null ? default : OptionalField<TypeNode[]>.Of(plan.CalleeParams.Select(CopyCallType).ToArray()),
            CalleeRet = plan.CalleeReturn == null ? default : OptionalField<TypeNode>.Of(CopyCallType(plan.CalleeReturn)),
            Ret = plan.Return == null ? default : OptionalField<TypeNode>.Of(CopyCallType(plan.Return)),
            ProjectedHelperReceiver = plan.ProjectedHelperReceiver is int index ? OptionalField<int>.Of(index) : default,
        };
        if (plan.PhysicalHelper is { } helper)
        {
            // Match the final reference writer's handoff, but consume the MethodDef we already selected.
            ClrMemberResolution.MarkFunctionParameters(call, plan.Signature);
            // Source argument adaptation still needs the selected Kotlin slots
            // (including nullability). MemberRef already owns the CLR signature.
            call._resolvedMethodTypeParams = ClrMemberResolution.NativeResolvedMethodTypeParameters(helper, call.TypeArgs.OrEmpty().Length, refs);
            ClrMemberResolution.StampNativeDelegateArgumentTargets(null, refs, operands, call.TypeArgs.OrEmpty(), helper, []);
        }
        return call;
    }

    static TypeNode SelectedPropertyMappingOwner(ReferenceMetadataIndex refs, TypeNode.Fqn owner)
    {
        if (owner.Assembly != null) return owner;
        if (owner.KotlinAssembly == null) return ClrOwnerType(refs, owner);
        var selected = refs.SelectedKotlinType(owner);
        return selected.Alias == null ? null : refs.BindAliasTarget(
            BirTypeLowering.PhysicalHead(owner.Name, selected.Alias, owner.Args,
                selectedFrame: selected.Frame, references: refs), selected.AliasBinding);
    }

    static BirGraphValue SelectedProperty(SourceCall node, TypeNode owner, string property, int access, string member,
        IBirExpression[] arguments, string role, ReferenceMetadataIndex refs, System.Reflection.MethodInfo accessor = null,
        TypeNode.Fqn declaringOwner = null, bool forceStatic = false)
    {
        // A Kotlin mapping fixes the storage role, not the CLR slot on a
        // projected alias receiver. Its native view need not implement the
        // mapped Kotlin ancestor's CLR interface. Select on that view before
        // publishing a CLR reference; a supplied accessor already owns it.
        if (accessor == null && !forceStatic
            && node.Instance is { MemberRef.HasValue: false, NativeMethodKey.HasValue: false }
            && node.Receiver.OrDefault() is BirGraphNode receiver
            && UnwrapNullableOblivious(BirNodeType.Of(receiver)) is TypeNode.Fqn view
            && refs.DeclaredClrAlias(view) != null
            && ForeignStarProjectionBinding.IsForeignStarType(view, refs))
            owner = view;
        var result = ClrPropNode(node, owner, property, access, member, arguments, role, forceStatic);
        var qualifier = !forceStatic && node.Super.OrDefault() ? node.ReferencedSuperQualifier(refs) : null;
        if (accessor != null) ClrMemberResolution.LinkSelectedNativeProperty(refs, result, declaringOwner, accessor, qualifier);
        else ClrMemberResolution.SelectProjectedStorage(refs, result, qualifier);
        return result;
    }

    static BirGraphValue ClrPropNode(SourceCall node, TypeNode owner, string property, int access, string member,
        IBirExpression[] arguments, string marker = null, bool forceStatic = false)
    {
        var read = (access & ClrPropRead) != 0;
        var write = (access & ClrPropWrite) != 0;
        var explicitKind = marker;
        if (explicitKind == null && node.HasIdentity(out _, out var preservedKind)) explicitKind = preservedKind;
        var writes = explicitKind is "get" or "set" ? explicitKind == "set" : read && write ? arguments.Length == 1 : write;
        var staticAxis = forceStatic || node.Static != null;
        var extension = staticAxis && marker is ("get" or "set") && arguments.Length > (writes ? 1 : 0) ? arguments[0] : null;
        var isStatic = staticAxis && marker != null && extension == null;
        var receiver = !isStatic ? CopyCallExpression(extension ?? node.Receiver.OrDefault()) : default;
        var hasIdentity = node.HasIdentity(out var sourceProperty, out var sourceKind);
        var propertyName = hasIdentity ? OptionalField<string>.Of(sourceProperty) : default;
        var propertyAccessor = hasIdentity ? OptionalField<string>.Of(sourceKind) : default;
        var super = isStatic ? default : node.Super;
        // This is now a CLR property binding request. The Kotlin declaration
        // selected its mapping; its source ID does not name the CLR accessor.
        return writes
            ? new BirPropertySet { Type = CopyCallType(owner), Name = property, Static = isStatic, Recv = receiver,
                PropertyName = propertyName, PropertyAccessor = propertyAccessor,
                Value = arguments.Length > 0 ? CopyCallExpression(extension != null ? arguments[^1] : arguments[0]) : default, Super = super }
            : new BirPropertyGet { Type = CopyCallType(owner), Name = property, Static = isStatic, Recv = receiver,
                PropertyName = propertyName, PropertyAccessor = propertyAccessor,
                Ret = RetToken(node) is { } result ? OptionalField<TypeNode>.Of(result) : default, Sty = CopyCallType(node.Sty), Super = super };
    }

    static BirGraphValue ClrCallNode(SourceCall node, TypeNode owner, string intrinsic, string member, IBirExpression[] arguments,
        ReferenceMetadataIndex refs, bool instance, int[] byref = null, TypeNode[] exactTypes = null)
    {
        var types = exactTypes?.Select(CopyCallType).ToArray() ?? InferArgTypes(node, arguments);
        if (byref != null)
            foreach (var index in byref)
                if (index >= 0 && index < types.Length && types[index] is not TypeNode.ByRef && types[index] != null)
                    types[index] = new TypeNode.ByRef(types[index]);
        if (instance && node.HasIdentity(out _, out var accessor) && arguments.Length == (accessor == "set" ? 1 : 0))
            return SelectedProperty(node, owner, intrinsic, accessor == "set" ? ClrPropWrite : ClrPropRead, member, arguments, accessor, refs);
        var values = CloneCallExpressions(arguments);
        CoerceCharSeqArgsToString(types, values);
        var result = RetToken(node);
        var ret = result == null ? default : OptionalField<TypeNode>.Of(result);
        var typeArguments = default(OptionalField<TypeNode[]>);
        if (node.TypeArgs is { HasValue: true, Value.Length: > 0 })
        {
            var frame = refs.NullableMethodFrame(node.DeclarationId.OrDefault());
            typeArguments = (frame?.OrdinaryArguments(node.TypeArgs.Value) ?? node.TypeArgs.Value).Select(CopyCallType).ToArray();
        }
        // The binding names the CLR member; its declared Kotlin parameters select
        // the overload here, once, where the binding is applied.
        return instance
            ? ClrMemberResolution.Bound(refs, new BirNativeInstance { Type = CopyCallType(owner), Method = intrinsic, ArgTypes = types,
                Ret = ret, Sty = CopyCallType(node.Sty), Recv = CopyCallExpression(node.Receiver.OrDefault()),
                Args = values, Super = node.Super, TypeArgs = typeArguments })
            : ClrMemberResolution.Bound(refs, new BirNativeStatic { Type = CopyCallType(owner), Method = intrinsic, ArgTypes = types,
                Ret = ret, Sty = CopyCallType(node.Sty), Args = values, TypeArgs = typeArguments });
    }

    static void CoerceCharSeqArgsToString(TypeNode[] types, IBirExpression[] values)
    {
        if (types == null || values == null) return;
        for (var index = 0; index < types.Length && index < values.Length; index++)
            if (UnwrapNullableOblivious(types[index]) is TypeNode.Fqn selected
                && TypedCharSequenceIdentity.IsPhysicalCharSequence(selected) && values[index] != null)
            {
                values[index] = LogicalText.NativeString(CloneCallExpression(values[index]));
                types[index] = new TypeNode.Fqn("kotlin.String");
            }
    }

    static BirGraphValue TopLevelExtensionInstance(SourceCall node, ReferenceMetadataIndex refs, string intrinsic,
        IBirExpression[] arguments, List<TypeNode> signature, CollectionHelperBinding.CollectionSourceContext context)
    {
        if (arguments.Length == 0) return null;
        var first = signature.Count > 0 ? signature[0] : null;
        TypeNode receiverType = null;
        if (context?.Receiver(arguments[0], false) is TypeNode.Fqn structured && ClrOwnerType(refs, structured) is { } physical)
            receiverType = physical;
        else if (first is TypeNode.Fqn declared && ClrOwnerType(refs, declared) is { } projected)
            receiverType = projected;
        receiverType ??= first != null ? CopyCallType(first) : InferArgType(arguments[0]);
        var call = new BirNativeInstance {
            Type = CopyCallType(receiverType), Method = intrinsic, Sty = CopyCallType(node.Sty),
            ArgTypes = signature.Skip(1).Select(CopyCallType).ToArray(),
            Recv = CopyCallExpression(arguments[0]), Args = CloneCallExpressions(arguments.Skip(1)),
        };
        if (RetToken(node) is { } result) call.Ret = result;
        if (refs.DeclarationSourceParameters(node.DeclarationId.OrDefault()) is { Length: > 0 } source
            && source[0] is TypeNode.Fqn { Args.Length: > 0 } sourceReceiver
            && refs.DeclaredClrAlias(sourceReceiver) is { } sourceAlias
            && SubstMethodTv(first, node.TypeArgs.OrDefault()) is TypeNode.Fqn declaredReceiver
            && ClrOwnerType(refs, declaredReceiver) is TypeNode.Fqn physicalReceiver
            && ClrMemberResolution.TryResolveIntrinsicExtensionTarget(refs,
                ProjectAliasApplication(refs, sourceReceiver, sourceAlias),
                intrinsic, source.Skip(1).ToArray(), out var target))
        {
            var openOwner = ClrMemberResolution.ResolveOwnerType(physicalReceiver, refs);
            var targetOwner = ClrMemberResolution.DeclaringTypeRef(null, refs, target, openOwner, physicalReceiver.Args) as TypeNode.Fqn
                ?? throw new InvalidOperationException("Intrinsic extension has no constructed declaring owner");
            TypeNode Close(TypeNode type) => SupertypeGraph.SubstOwnerTvs(type, targetOwner.Args ?? Array.Empty<TypeNode>());
            var parameters = target.GetParameters().Select(parameter => Close(ClrDeclarationMatching.MemberSigOf(refs, parameter.ParameterType))).ToArray();
            call.Type = CopyCallType(physicalReceiver);
            call.ArgTypes = signature.Skip(1).Select(type => SubstMethodTv(type, node.TypeArgs.OrDefault())).ToArray();
            call.NativeMethodKey = refs.NativeMethodKeyOf(target);
            return (BirGraphValue)IntrinsicExtensionRepresentation.Adapt(call, parameters, Close(ClrDeclarationMatching.MemberSigOf(refs, target.ReturnType)));
        }
        return ClrMemberResolution.Bound(refs, call);
    }

    static BirGraphValue ExactIntrinsicCall(SourceCall node, TypeNode owner, string member, IBirExpression[] arguments,
        bool instance, ExactClrMemberBinding binding, ReferenceMetadataIndex refs,
        CollectionHelperBinding.CollectionSourceContext context, TypeNode.Fqn sourceOwner)
    {
        if (binding.Intrinsic == "dotkt.delegateSingleTarget")
            return DelegateSingleTarget(node, instance, arguments, refs);
        if (binding.CountStart < 0 && binding.CountEnd < 0)
            return Constrainify(ClrCallNode(node, owner, binding.Intrinsic, member, arguments, refs, instance,
                binding.ByrefPositions), node, refs, context, sourceOwner);
        if (binding.CountStart < 0 || binding.CountEnd <= binding.CountStart || binding.CountEnd >= arguments.Length)
            throw new InvalidDataException($"invalid CLR count adapter on {sourceOwner.Name}.{member}: start={binding.CountStart}, "
                + $"end={binding.CountEnd}, args={arguments.Length}");
        var bindings = new List<BirCallBinding>();
        BirBindingReference Bind(IBirExpression expression, TypeNode type, bool address = false)
        {
            var id = CallEvalLowering.FreshBindingId();
            bindings.Add(new BirCallBinding {
                Id = id, Expr = CopyCallExpression(expression),
                Stable = ValueStability.IsReReadable((expression as BirGraphNode)?.Tag,
                    expression is BirEnumValue { Underlying.HasValue: true, PhysicalValue.HasValue: true }),
                Kind = address ? OptionalField<string>.Of("address") : default,
                Type = type == null ? default : OptionalField<TypeNode>.Of(CopyCallType(type)),
            });
            return new BirBindingReference { Id = id };
        }
        var receiver = instance ? Bind(node.Receiver.OrDefault(), owner) : null;
        var exactTypes = InferArgTypes(node, arguments);
        var physicalArguments = CloneCallExpressions(arguments);
        CoerceCharSeqArgsToString(exactTypes, physicalArguments);
        var adapted = new IBirExpression[physicalArguments.Length];
        for (var index = 0; index < physicalArguments.Length; index++)
        {
            TypeNode actual = null;
            if (physicalArguments[index] is BirLocal { Binding.HasValue: true } local)
                actual = context?.LocalType(local.Binding.Value);
            actual ??= context?.Receiver(physicalArguments[index], true);
            actual ??= TypedCallEvalLowering.StaticTypeOf((BirGraphValue)physicalArguments[index]);
            adapted[index] = Bind(physicalArguments[index], index < exactTypes.Length ? exactTypes[index] : actual,
                binding.ByrefPositions.Contains(index));
        }
        adapted[binding.CountEnd] = new BirBinaryOperation {
            Op = "-", Lhs = CopyCallExpression(adapted[binding.CountEnd]), Rhs = CopyCallExpression(adapted[binding.CountStart]),
        };
        var source = node.Static != null ? new SourceCall((BirCallStatic)node.Static.DeepClone())
            : new SourceCall((BirCallInstance)node.Instance.DeepClone());
        if (instance) source.Receiver = receiver;
        var lowered = Constrainify(ClrCallNode(source, owner, binding.Intrinsic, member, adapted, refs, instance,
            binding.ByrefPositions, exactTypes), node, refs, context, sourceOwner);
        var (statements, replacements) = TypedCallEvalLowering.Materialise(bindings.ToArray(), new[] { lowered },
            $"@ClrCountFromExclusiveEnd call {sourceOwner.Name}.{member}", _isValue);
        var result = TypedCallEvalLowering.Substitute(lowered, replacements);
        AssertNoPlanVocabulary(result);
        if (statements.Length == 0) return result;
        var block = new BirValueBlock { Stmts = statements, Result = OptionalField<IBirExpression>.Of((IBirExpression)result) };
        if (RetToken(node) is { } returnType) block.Type = returnType;
        return block;
    }
}
