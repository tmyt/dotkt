using System.Reflection;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using AccessorKind = TargetRuntimeCapabilities.AccessorKind;

static partial class UnsafeAccessorLowering
{
    // A read of the actual call record, not a declaration/selection catalog.
    sealed record SourceMethodEdge(TypeNode Owner, string Method, string Visibility, string Identity,
        BirTypeParameter[] OwnerParameters, BirTypeParameter[] MethodParameters, TypeNode[] MemberSignature,
        TypeNode MemberReturn, TypeNode[] Signature, OptionalField<TypeNode[]> TypeArgs,
        IBirExpression Receiver, IBirExpression[] Arguments, TypeNode DynamicReturn, TypeNode Return, TypeNode Stamp,
        bool Static, bool Super, bool ExactBridge, string PropertyName, string PropertyKind, string Prop,
        BirMemberReference Reference = null, string NativeKey = null);

    static (MethodInfo Method, BirMemberReference Reference, OptionalField<BirTypeParameter[]> MethodParameters)
        BindSourceNativeKey(ReferenceMetadataIndex refs, TypeNode.Fqn owner, int arity, bool instance, string key)
    {
        var open = ClrMemberResolution.ResolveOwnerType(owner, refs);
        var method = ClrDeclarationMatching.MethodForNativeKey(refs, open, arity, instance, key);
        var reference = ClrMemberReferences.MemberRefOf(refs, null, method, MemberRefNode.Kinds.Method, open, owner.Args);
        return (method, BirMemberReference.FromPhysical(reference),
            ClrMemberResolution.NativeResolvedMethodTypeParameters(method, arity, refs));
    }
    static SourceMethodEdge SourceMethodEdgeOf(BirGraphValue node) => node switch {
        BirNativeInstance c => new(c.Type.OrDefault(), c.Method.OrDefault(), null, null, null,
            c._resolvedMethodTypeParams.OrDefault(), c.ResolvedMemberParams.OrDefault(), c.ResolvedMemberReturn.OrDefault(),
            c.ArgTypes.OrDefault() ?? c.Sig.OrEmpty(), c.TypeArgs, c.Recv.OrDefault(), c.Args.OrEmpty(),
            null, c.Ret.OrDefault(), c.Sty.OrDefault(), false, c.Super.OrDefault(), false, null, null, null,
            c.MemberRef.OrDefault(), c.NativeMethodKey.OrDefault()),
        BirGenericInstance c => new(c.Type.OrDefault(), c.Method.OrDefault(), null, null, null,
            c._resolvedMethodTypeParams.OrDefault(), c.ResolvedMemberParams.OrDefault(), c.ResolvedMemberReturn.OrDefault(),
            c.ResolvedMemberParams.OrEmpty(), c.TypeArgs, c.Recv.OrDefault(), c.Args.OrEmpty(),
            null, c.Ret.OrDefault(), c.Sty.OrDefault(), false, c.Super.OrDefault(), false, null, null, null,
            c.MemberRef.OrDefault(), c.NativeMethodKey.OrDefault()),
        BirPropertyGet c => new(c.Type.OrDefault(), c.Name.OrDefault(), null, c.DeclarationId.OrDefault(), null, null,
            null, null, [], default, c.Recv.OrDefault(), [], null, c.Ret.OrDefault(), c.Sty.OrDefault(),
            c.Static.OrDefault(), c.Super.OrDefault(), false, c.PropertyName.OrDefault(), "get", null, c.MemberRef.OrDefault()),
        BirPropertySet c => new(c.Type.OrDefault(), c.Name.OrDefault(), null, c.DeclarationId.OrDefault(), null, null,
            null, new TypeNode.Fqn("kotlin.Unit"), c.Sig.OrEmpty(), default,
            c.Recv.OrDefault(), [c.Value.OrDefault()], null, null, c.Sty.OrDefault(),
            c.Static.OrDefault(), c.Super.OrDefault(), false, c.PropertyName.OrDefault(), "set", null, c.MemberRef.OrDefault()),
        BirCallInstance c => new(c.OwnerType.OrDefault(), c.Method.OrDefault(), c.MemberVisibility.OrDefault(), c.DeclarationId.OrDefault(),
            c.MemberOwnerTypeParams.OrDefault(), c.MemberMethodTypeParams.OrDefault(), c.MemberSignature.OrDefault(), c.MemberReturnType.OrDefault(),
            c.Sig.OrDefault() ?? c.ShapeTypes.OrDefault() ?? c.ArgTypes.OrEmpty(), c.TypeArgs, c.Recv.OrDefault(), c.Args.OrEmpty(),
            c.DynRet.OrDefault(), c.Ret.OrDefault(), c.Sty.OrDefault(), false, c.Super.OrDefault(), c._exactExistentialBridgeOwnerCall.OrDefault(),
            c.PropertyName.OrDefault(), c.PropertyAccessor.OrDefault(), c.Prop.OrDefault(),
            c.MemberRef.OrDefault(), c.NativeMethodKey.OrDefault()),
        BirCallStatic c => new(c.OwnerType.OrDefault() ?? c.Owner.OrDefault() ?? c.CalleeOwner.OrDefault(), c.Method.OrDefault(), c.MemberVisibility.OrDefault(), c.DeclarationId.OrDefault(),
            c.MemberOwnerTypeParams.OrDefault(), c.MemberMethodTypeParams.OrDefault(), c.MemberSignature.OrDefault(), c.MemberReturnType.OrDefault(),
            c.Sig.OrDefault() ?? c.ShapeTypes.OrDefault() ?? c.ArgTypes.OrEmpty(), c.TypeArgs, null, c.Args.OrEmpty(),
            c.DynRet.OrDefault(), c.Ret.OrDefault(), c.Sty.OrDefault(), true, false, false,
            c.PropertyName.OrDefault(), c.PropertyAccessor.OrDefault(), c.Prop.OrDefault(),
            c.MemberRef.OrDefault(), c.NativeMethodKey.OrDefault()),
        BirConstrainedCall c => new(c.Iface.OrDefault(), c.Method.OrDefault(), c.MemberVisibility.OrDefault(), c.DeclarationId.OrDefault(),
            c.MemberOwnerTypeParams.OrDefault(), c.MemberMethodTypeParams.OrDefault(), c.MemberSignature.OrDefault(), c.MemberReturnType.OrDefault(),
            c.Sig.OrDefault() ?? c.ShapeTypes.OrDefault() ?? c.ArgTypes.OrEmpty(), c.TypeArgs, c.Recv.OrDefault(), c.Args.OrEmpty(),
            null, c.Ret.OrDefault(), c.Sty.OrDefault(), false, c.Super.OrDefault(), c._exactExistentialBridgeOwnerCall.OrDefault(),
            c.PropertyName.OrDefault(), c.PropertyAccessor.OrDefault(), c.Prop.OrDefault(),
            c.MemberRef.OrDefault(), c.NativeMethodKey.OrDefault()),
        _ => throw new InvalidOperationException("not an UnsafeAccessor method edge"),
    };

    static BirGraphValue RewriteSourceMethod(BirGraphValue node, SourceHost caller, SourceAccessContext context,
        IReadOnlyDictionary<BirLocalBinding, TypeNode> scope)
    {
        var edge = SourceMethodEdgeOf(node);
        // Exact carrier bridges already own their dispatch; visibility
        // rewriting must not turn them into ordinary accessor candidates.
        if (edge.ExactBridge) return node;
        DropSourceMemberFacts(node);
        // Selected native owner is authoritative even after a value-view cast.
        var native = edge.Reference;
        var selectedOwner = ClrMemberResolution.ExactDeclaringOwner(native);
        if (selectedOwner != null)
        {
            if (node is BirCallInstance instance) instance.Target = instance.Target.WithOwnerType(CopySourceType(selectedOwner));
            else if (node is BirCallStatic statik) statik.Target = statik.Target.WithOwnerType(CopySourceType(selectedOwner));
            if (node is not BirConstrainedCall) edge = edge with { Owner = selectedOwner };
        }
        context.CheckConstruction(caller, selectedOwner ?? edge.Owner, edge.TypeArgs.OrDefault());
        if (edge.Super)
        {
            // A lexical this keeps its normal base dispatch. A relocated
            // receiver needs the original host's nonvirtual forwarder instead.
            if (edge.Receiver is BirThis) return node;
            return RewriteSourceSuper(node, edge, caller, context);
        }
        if (node is BirCallInstance use
            && ExistentialReceiverBinding.BindProducerPrivateAccess(use, context.PrivateCarrierSlots) is { } privateAccess)
            return privateAccess;
        if (edge.Owner is not TypeNode.Fqn owner || edge.Method == null) return node;
        var targetHost = owner.DeclarationAssembly == null ? context.Hosts.GetValueOrDefault(owner.Name) : null;
        if (targetHost != null && SourcePrivateAccess(caller.Name, targetHost.Name, context.Hosts)) return node;
        var signature = edge.Signature;
        var arity = edge.TypeArgs.OrEmpty().Length;
        var id = edge.Identity;
        var checkTypeAccess = id != null || native != null || node is BirCallInstance { Overrides.HasValue: true };
        var needsTypeAccess = checkTypeAccess && context.NeedsReferencedTypeAccess(caller, owner);
        if (needsTypeAccess && id == null && native == null && node is BirCallInstance inherited)
        {
            id = ClrMemberResolution.PublishedInheritedCallIdentity(inherited, context.References);
            needsTypeAccess = id != null;
        }
        BirFunctionDeclaration target = null;
        if (targetHost != null)
        {
            target = SelectedSourceMethod(node, targetHost, id);
            if (target == null)
            {
                if (edge.Visibility is "private" or "protected") throw new InvalidOperationException(
                    $"UnsafeAccessor target '{owner.Name}.{edge.Method}' has no selected local MethodDef");
                return node;
            }
            if (target.Static.OrDefault() != edge.Static || target.Params.OrEmpty().Length != signature.Length
                || target.TypeParams.OrEmpty().Length != arity)
                throw new InvalidOperationException($"UnsafeAccessor target declaration identity '{id}' disagrees with its call shape");
            if (target.Vis.OrDefault() is not ("private" or "protected")) return node;
        }
        else if (!needsTypeAccess && edge.Visibility is not ("private" or "protected" or "internal")) return node;
        var targetName = target == null ? edge.Method : target.Name.OrDefault()
            ?? throw new InvalidOperationException("private Kotlin accessor has no physical method name");
        if (target != null) id = target.DeclarationId.OrDefault();
        var referenced = native != null ? null : SourceReferencedMethod(target, id, owner, targetName, arity, edge.Static,
            context.References);
        var nativeKey = ClrMemberResolution.NativeSelectionKey(context.References, edge.Identity, edge.NativeKey);
        BirMemberReference keyedReference = null;
        if (nativeKey != null && native == null && targetHost == null)
        {
            var refs = context.References;
            var (method, physical, methodParameters) = BindSourceNativeKey(refs, owner, arity, !edge.Static, nativeKey);
            keyedReference = native = physical;
            owner = ClrMemberResolution.ExactDeclaringOwner(physical);
            referenced = new(method.Name, physical.ParameterTypes.Value, physical.ReturnType.Value,
                methodParameters.OrDefault(), null,
                method.IsPublic || method.IsAssembly && refs.GrantsInternals(method.Module.Assembly));
        }
        if (referenced?.MemberAccessible == true && !needsTypeAccess) return node;
        if (target == null && referenced == null && native == null)
            throw new InvalidOperationException($"UnsafeAccessor target '{owner.Name}.{edge.Method}' has no selected referenced MethodDef");
        if (native != null) targetName = native.Name.Value;
        else if (referenced != null) targetName = referenced.PhysicalMember;
        var declaredReturn = native?.ReturnType.OrDefault() ?? referenced?.Return ?? target?.Ret.OrDefault() ?? edge.MemberReturn
            ?? edge.DynamicReturn ?? edge.Stamp ?? edge.Return ?? new TypeNode.Fqn("kotlin.Unit");
        var result = edge.DynamicReturn ?? edge.Stamp ?? edge.Return
            ?? (owner.Args is { Length: > 0 } ? SubstituteOwnerSlots(declaredReturn, owner.Args) : declaredReturn);
        // The helper declares the selected method in its open owner frame.
        // Keep the original closed signature for the use site only.
        if (native != null) signature = native.ParameterTypes.Value;
        else if (referenced != null) signature = referenced.Parameters;
        else if (target?.Params.HasValue == true) signature = target.Params.Value.Select(FunctionSignatureIdentity.SignatureType).ToArray();
        if (context.Allows(caller, edge.Receiver, owner, target?.Vis.OrDefault() ?? edge.Visibility,
            edge.Static, scope, signature.Append(declaredReturn))) return node;
        if (NeedsSourceMethodRelay(target, targetHost, context))
            return RewriteSourceMethodRelay(node, edge, owner, targetHost, target, result, context);
        var key = $"{caller.Name}|method|{SourceOpenOwnerKey(owner)}|{targetName}|{edge.Static}|{arity}|"
            + string.Join(";", signature.Select(SourceTypeKey)) + "|" + SourceTypeKey(declaredReturn) + "|declaration:" + id;
        var definition = EnsureSourceAccessor(caller, context, key, targetName, edge.Static ? AccessorKind.StaticMethod : AccessorKind.Method, owner,
            SourceOwnerParameters(targetHost, edge.OwnerParameters, owner, context.References),
            referenced?.TypeParams ?? SourceMethodParameters(target, edge.MethodParameters), declaredReturn, signature, true,
            target != null || referenced != null ? id : null,
            referenced?.NullableGenericReturn ?? target?.NullableGenericRet.OrDefault(), target != null || referenced != null,
            shareGenericEntry: targetHost == null && id == null, localTarget: target != null,
            targetDefinition: id == null ? target?.LocalMethodDefinition : null);
        var arguments = new IBirExpression[edge.Arguments.Length + 1];
        arguments[0] = edge.Static ? new BirDefaultValue { Type = CopySourceType(owner) } : edge.Receiver;
        Array.Copy(edge.Arguments, 0, arguments, 1, edge.Arguments.Length);
        var replacement = SourceAccessorCall(caller, definition, owner, arguments, result);
        if (keyedReference != null)
            ClrMemberResolution.MarkFunctionParameters(replacement, new TypeNode[] { owner }.Concat(edge.Signature).ToArray());
        // The accessor changes how we reach the method, not which MethodDef
        // supplies its generic constraints at a projected call site.
        if (arity != 0 && targetHost == null && id == null && native != null)
            replacement.NativeAccessorTarget = (native, edge.Static);
        if (edge.TypeArgs.HasValue) {
            replacement.TypeArgs = CopySourceTypes(edge.TypeArgs.Value);
            replacement.MethodWitnessFacts = node.MethodWitnessFacts;
            replacement.MaterialMethodArguments = node.MaterialMethodArguments;
            replacement.ClosedNativeConstructionViews = node.ClosedNativeConstructionViews;
        }
        replacement.Sty = CopySourceType(result);
        return replacement;
    }

    static BirGraphValue RewriteSourceBound(BirNewBoundDelegate access, SourceHost caller,
        SourceAccessContext context, IReadOnlyDictionary<BirLocalBinding, TypeNode> scope)
    {
        var visibility = access.MemberVisibility.OrDefault();
        var ownerParameters = access.MemberOwnerTypeParams.OrDefault();
        var methodParameters = access.MemberMethodTypeParams.OrDefault();
        var memberReturn = access.MemberReturnType.OrDefault();
        DropSourceMemberFacts(access);
        var native = access.MemberRef.OrDefault();
        if ((ClrMemberResolution.ExactDeclaringOwner(native) ?? access.OwnerType.OrDefault()) is not TypeNode.Fqn owner || !access.Method.HasValue)
            return access;
        var host = owner.DeclarationAssembly == null ? context.Hosts.GetValueOrDefault(owner.Name) : null;
        context.CheckConstruction(caller, owner, access.TypeArgs.OrDefault());
        if (host != null && SourcePrivateAccess(caller.Name, host.Name, context.Hosts)) return access;
        var id = access.DeclarationId.OrDefault();
        var name = native?.Name.OrDefault() ?? access.Method.Value;
        var signature = native?.ParameterTypes.OrDefault() ?? access.Sig.OrDefault() ?? access.ArgTypes.OrEmpty();
        var arity = access.TypeArgs.OrEmpty().Length;
        var needsTypeAccess = (id != null || native != null) && context.NeedsReferencedTypeAccess(caller, owner);
        BirFunctionDeclaration target = null;
        if (host != null)
        {
            target = SelectedSourceMethod(access, host, id);
            if (target == null && visibility is "private" or "protected")
                throw new InvalidOperationException($"UnsafeAccessor delegate '{owner.Name}.{name}' has no selected local MethodDef");
            if (target == null || target.Vis.OrDefault() is not ("private" or "protected")) return access;
            if (target.Static.OrDefault() || target.Params.OrEmpty().Length != signature.Length || target.TypeParams.OrEmpty().Length != arity)
                throw new InvalidOperationException($"UnsafeAccessor delegate '{owner.Name}.{name}' disagrees with its selected MethodDef");
        }
        else if (!needsTypeAccess && visibility is not ("private" or "protected" or "internal")) return access;
        if (target != null) id = target.DeclarationId.OrDefault();
        var referenced = native != null ? null : SourceReferencedMethod(target, id, owner, name, arity, false, context.References);
        if (referenced?.MemberAccessible == true && !needsTypeAccess) return access;
        if (target == null && referenced == null && native == null)
            throw new InvalidOperationException($"UnsafeAccessor delegate '{owner.Name}.{name}' has no selected referenced MethodDef");
        if (referenced != null) { name = referenced.PhysicalMember; signature = referenced.Parameters; }
        if (target != null)
        {
            name = target.Name.Value;
            signature = target.Params.OrEmpty().Select(FunctionSignatureIdentity.SignatureType).ToArray();
        }
        var result = native?.ReturnType.OrDefault() ?? referenced?.Return ?? target?.Ret.OrDefault() ?? memberReturn
            ?? (access.FuncType.OrDefault() is TypeNode.Fn fn ? fn.Ret : new TypeNode.Fqn("kotlin.Unit"));
        if (context.Allows(caller, access.Recv.OrDefault(), owner, target?.Vis.OrDefault() ?? visibility,
            false, scope, signature.Append(result))) return access;
        if (NeedsSourceMethodRelay(target, host, context))
        {
            var relay = EnsureSourceMethodRelay(host, target, access.Virtual.OrDefault(), context);
            return access with {
                OwnerType = CopySourceType(owner), CalleeOwner = CopySourceType(owner),
                Method = relay.Name, DeclarationId = relay.DeclarationId, Virtual = false,
                Sig = CopySourceTypes(relay.Params.Value.Select(FunctionSignatureIdentity.SignatureType)),
                LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(relay),
                SelectedGenericCallable = relay.LocalBodyEntry?.Id,
            };
        }
        var key = $"{caller.Name}|bound|{SourceOpenOwnerKey(owner)}|{name}|{arity}|{id}|"
            + string.Join(";", signature.Select(SourceTypeKey)) + "|" + SourceTypeKey(result);
        var definition = EnsureSourceAccessor(caller, context, key, name, AccessorKind.Method, owner,
            SourceOwnerParameters(host, ownerParameters, owner, context.References),
            referenced?.TypeParams ?? SourceMethodParameters(target, methodParameters), result, signature, true,
            target != null || referenced != null ? id : null, localTarget: target != null,
            targetDefinition: id == null ? target?.LocalMethodDefinition : null);
        var callOwner = SourceCallOwner(caller, definition, owner);
        var replacement = new BirNewBoundDelegate { OwnerType = CopySourceType(callOwner), CalleeOwner = CopySourceType(callOwner),
            Method = definition.EntryName, DeclarationId = definition.Identity, Sig = CopySourceTypes(definition.Signature),
            Virtual = false, Recv = access.Recv, FuncType = access.FuncType.HasValue ? CopySourceType(access.FuncType.Value) : OptionalField<TypeNode>.Null };
        if (access.TypeArgs.HasValue) {
            replacement.TypeArgs = CopySourceTypes(access.TypeArgs.Value);
            replacement.MethodWitnessFacts = access.MethodWitnessFacts;
            replacement.MaterialMethodArguments = access.MaterialMethodArguments;
            replacement.ClosedNativeConstructionViews = access.ClosedNativeConstructionViews;
        }
        return replacement;
    }

    static BirGraphValue RewriteSourceConstructor(BirNew access, SourceHost caller, SourceAccessContext context)
    {
        var visibility = access.MemberVisibility.OrDefault();
        var ownerParameters = access.MemberOwnerTypeParams.OrDefault();
        var native = access.MemberRef.OrDefault();
        TypeNode[] signature;
        // Constructor selected signatures remain live for the later constructor binder.
        access.MemberVisibility = default; access.MemberOwnerTypeParams = default; access.MemberMethodTypeParams = default;
        if ((ClrMemberResolution.ExactDeclaringOwner(native) ?? access.Type.OrDefault()) is not TypeNode.Fqn owner) return access;
        context.CheckConstruction(caller, owner);
        var host = owner.DeclarationAssembly == null ? context.Hosts.GetValueOrDefault(owner.Name) : null;
        if (host != null && SourcePrivateAccess(caller.Name, host.Name, context.Hosts)) return access;
        var id = access.ConstructorDeclarationId.OrDefault();
        var needsTypeAccess = (id != null || native != null) && context.NeedsReferencedTypeAccess(caller, owner);
        if (host != null)
        {
            var relayNeeded = NeedsGenericRelay(host, context, AccessorKind.Constructor, named: false);
            var selectedHost = relayNeeded ? SourceConstructorHost(host, id, access.LocalCtorIndex) : host;
            if (selectedHost?.Type == null
                || ClrMemberResolution.SelectedLocalConstructorIndex(selectedHost.Type, id, access.LocalCtorIndex) is not int ordinal)
            {
                if (visibility is "private" or "protected")
                    throw new InvalidOperationException($"UnsafeAccessor constructor on '{owner.Name}' has no selected local MethodDef");
                return access;
            }
            var target = selectedHost.Constructors[ordinal];
            if (target.Vis.OrDefault() is not ("private" or "protected")) return access;
            if (relayNeeded)
                return SourceConstructorRelayCall(selectedHost, target, ordinal, owner, access.Args.OrEmpty(), context);
            id = target.DeclarationId.OrDefault();
            signature = target.Params.OrEmpty().Select(FunctionSignatureIdentity.SignatureType).ToArray();
        }
        else if (!needsTypeAccess && visibility is not ("private" or "protected" or "internal")) return access;
        else if (native != null) signature = native.ParameterTypes.Value;
        else
        {
            var references = context.References;
            var referenced = id != null ? references.SelectedReferenceConstructor(owner, id)
                : access.ConstructorNativeKey.HasValue
                    ? references.SelectedNativeConstructor(ClrMemberResolution.ResolveOwnerType(owner, references), access.ConstructorNativeKey.Value)
                    : throw new InvalidOperationException($"UnsafeAccessor constructor on '{owner.Name}' has no selected referenced MethodDef");
            if (!needsTypeAccess && references.ConstructorAccessible(referenced)) return access;
            signature = referenced.GetParameters().Select(context.References.DeclarationSignatureSlot).ToArray();
        }
        var frame = SourceOwnerParameters(host, ownerParameters, owner, context.References);
        var key = $"{caller.Name}|ctor|{SourceOpenOwnerKey(owner)}|" + string.Join(";", signature.Select(SourceTypeKey)) + "|declaration:" + id;
        var definition = EnsureSourceAccessor(caller, context, key, null, AccessorKind.Constructor, owner, frame, null,
            OpenSourceOwner(owner, frame?.Length ?? 0), signature, false, host != null ? id : null, localTarget: host != null);
        return SourceAccessorCall(caller, definition, owner, access.Args.OrEmpty(), owner);
    }

    static SourceHost SourceConstructorHost(SourceHost host, string id, OptionalField<int> index)
    {
        if (id == null && !index.HasValue) return null;
        // A source ID identifies the occurrence that owns this declaration.
        // An ordinal alone describes a slot on an already selected owner.
        var candidates = host.Occurrences.Where(occurrence => occurrence.Type != null && occurrence.Constructors.Length != 0);
        if (id != null)
            candidates = candidates.Where(occurrence => occurrence.Constructors.Any(ctor => ctor.DeclarationId.OrDefault() == id));
        return candidates.SingleOrDefault();
    }

    static BirCallStatic SourceConstructorRelayCall(SourceHost host, BirConstructor constructor, int ordinal,
        TypeNode.Fqn owner, IBirExpression[] arguments, SourceAccessContext context)
    {
        if (!context.ConstructorRelays.TryGetValue(constructor, out var relay))
        {
            var constructed = SourceSelfType(host);
            var parameters = SourceRelayParameters(constructor.Params.OrEmpty());
            var allocation = new BirNew {
                Type = constructed, Args = parameters.Select(parameter => (IBirExpression)SourceLocal(parameter)).ToArray(),
                ArgTypes = CopySourceTypes(parameters.Select(FunctionSignatureIdentity.SignatureType)),
                ConstructorDeclarationId = constructor.DeclarationId, LocalCtorIndex = ordinal,
            };
            relay = SourceRelayDeclaration(host, context, null, isStatic: true, parameters, constructed, allocation);
            relay.UnsafeSignatureTargetDeclarationId = constructor.DeclarationId;
            StampSourceNullableOwnership(relay, nullableReturn: null, known: true);
            host.Append(relay, context.Transitions);
            context.ConstructorRelays.Add(constructor, relay);
        }
        return LocalRelayStaticCall(owner, relay, arguments,
            CopySourceTypes(relay.Params.Value.Select(FunctionSignatureIdentity.SignatureType)), owner);
    }
}
