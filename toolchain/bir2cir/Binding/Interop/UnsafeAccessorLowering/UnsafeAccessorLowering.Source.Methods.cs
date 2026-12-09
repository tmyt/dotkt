using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class UnsafeAccessorLowering
{
    // A read of the actual call record, not a declaration/selection catalog.
    sealed record SourceMethodEdge(TypeNode Owner, string Method, string Visibility, string Identity,
        BirTypeParameter[] OwnerParameters, BirTypeParameter[] MethodParameters, TypeNode[] MemberSignature,
        TypeNode MemberReturn, TypeNode[] Signature, OptionalField<TypeNode[]> TypeArgs,
        IBirExpression Receiver, IBirExpression[] Arguments, TypeNode DynamicReturn, TypeNode Return, TypeNode Stamp,
        bool Static, bool Super, bool ExactBridge, string PropertyName, string PropertyKind, string Prop,
        BirMemberReference Reference = null, string NativeKey = null);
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
        IReadOnlyDictionary<string, TypeNode> scope)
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
            if (node is BirCallInstance instance) instance.OwnerType = CopySourceType(selectedOwner);
            else if (node is BirCallStatic statik) statik.OwnerType = CopySourceType(selectedOwner);
            if (node is not BirConstrainedCall) edge = edge with { Owner = selectedOwner };
        }
        if (edge.Super)
        {
            // A lexical this keeps its normal base dispatch. A relocated
            // receiver needs the original host's nonvirtual forwarder instead.
            if (edge.Receiver is BirThis) return node;
            return RewriteSourceSuper(node, edge, caller, context);
        }
        if (edge.Owner is not TypeNode.Fqn owner || edge.Method == null) return node;
        KotlinPropertyAccessors.TryCallIdentity(edge.PropertyName, edge.PropertyKind, edge.Method, edge.Prop,
            out var propertyName, out var propertyKind);
        var targetHost = owner.DeclarationAssembly == null ? context.Hosts.GetValueOrDefault(owner.Name) : null;
        if (targetHost != null && SourcePrivateAccess(caller.Name, targetHost.Name, context.Hosts)) return node;
        var signature = edge.Signature;
        var arity = edge.TypeArgs.OrEmpty().Length;
        var id = edge.Identity;
        BirFunctionDeclaration target = null;
        if (targetHost != null)
        {
            var candidates = targetHost.LookupMethods.Where(method => !KotlinPropertyAccessors.IsPhysicalSlotBridge(method)
                && (id != null ? method.DeclarationId.OrDefault() == id
                    : (propertyKind != null ? KotlinPropertyAccessors.TryIdentity(method, out var candidateName, out var candidateKind)
                            && candidateName == propertyName && candidateKind == propertyKind
                        : method.Name.OrDefault() == edge.Method && !KotlinPropertyAccessors.TryIdentity(method, out _, out _))
                        && method.Static.OrDefault() == edge.Static && method.Params.OrEmpty().Length == signature.Length
                        && method.TypeParams.OrEmpty().Length == arity)).ToArray();
            if (id != null && candidates.Length == 0 && edge.Visibility is not ("private" or "protected" or "internal")) return node;
            if (id != null && candidates.Length != 1) throw new InvalidOperationException(
                $"UnsafeAccessor target '{owner.Name}.{edge.Method}' has no unique local MethodDef for declaration identity '{id}'");
            target = id != null ? candidates[0] : SelectSourceMethod(candidates, signature, owner.Args, m => m.Params.OrEmpty());
            if (id != null && (target.Static.OrDefault() != edge.Static || target.Params.OrEmpty().Length != signature.Length
                || target.TypeParams.OrEmpty().Length != arity))
                throw new InvalidOperationException($"UnsafeAccessor target declaration identity '{id}' disagrees with its call shape");
            if (target == null || target.Vis.OrDefault() is not ("private" or "protected")) return node;
        }
        else if (edge.Visibility is not ("private" or "protected" or "internal")) return node;
        var targetName = target == null ? edge.Method : target.Name.OrDefault()
            ?? throw new InvalidOperationException("private Kotlin accessor has no physical method name");
        id = target?.DeclarationId.OrDefault() ?? id;
        var referenced = native != null ? null : SourceReferencedMethod(target, id, owner, targetName, arity, edge.Static,
            signature, edge.MemberReturn, edge.MethodParameters, propertyKind != null, context.References);
        var nativeKey = edge.NativeKey;
        BirMemberReference keyedReference = null;
        if (nativeKey != null && native == null && targetHost == null)
        {
            var refs = context.References;
            var open = ClrMemberResolution.ResolveOwnerType(owner, refs);
            var method = ClrDeclarationMatching.MethodForNativeKey(refs, open, targetName, arity, !edge.Static, nativeKey);
            var physical = ClrMemberResolution.MemberRefOf(null, refs, method, "method", open, owner.Args);
            keyedReference = native = BirMemberReference.FromPhysical(physical);
            owner = ClrMemberResolution.ExactDeclaringOwner(physical);
            referenced = new(method.Name, physical.ParameterTypes, physical.ReturnType,
                ClrMemberResolution.NativeResolvedMethodTypeParameters(method, arity).OrDefault(), null, method.IsPublic);
        }
        if (referenced?.IsPublic == true) return node;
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
        else if (target?.Params.HasValue == true) signature = target.Params.Value.Select(p => p.Type.OrDefault()
            ?? throw new InvalidOperationException($"UnsafeAccessor target '{owner.Name}.{targetName}' has an untyped parameter")).ToArray();
        if (context.Allows(caller, edge.Receiver, owner, target?.Vis.OrDefault() ?? edge.Visibility,
            edge.Static, scope, signature.Append(declaredReturn))) return node;
        var key = $"{caller.Name}|method|{SourceOpenOwnerKey(owner)}|{targetName}|{edge.Static}|{arity}|"
            + string.Join(";", signature.Select(SourceTypeKey)) + "|" + SourceTypeKey(declaredReturn) + "|declaration:" + id;
        var definition = EnsureSourceAccessor(caller, context, key, targetName, edge.Static ? 2 : 1, owner,
            SourceOwnerParameters(targetHost, edge.OwnerParameters, owner, context.References),
            referenced?.TypeParams ?? SourceMethodParameters(target, edge.MethodParameters), declaredReturn, signature, true,
            target != null || referenced != null ? id : null,
            referenced?.NullableGenericReturn ?? target?.NullableGenericRet.OrDefault(), target != null || referenced != null,
            shareGenericEntry: targetHost == null && id == null, localTarget: target != null);
        var arguments = new IBirExpression[edge.Arguments.Length + 1];
        arguments[0] = edge.Static ? new BirDefaultValue { Type = CopySourceType(owner) } : edge.Receiver;
        Array.Copy(edge.Arguments, 0, arguments, 1, edge.Arguments.Length);
        var replacement = SourceAccessorCall(caller, definition, owner, arguments, result);
        if (keyedReference != null)
            ClrMemberResolution.MarkFunctionParameters(replacement, new TypeNode[] { owner }.Concat(edge.Signature).ToArray());
        // The accessor changes how we reach the method, not which MethodDef
        // supplies its generic constraints at a projected call site.
        if (arity != 0 && targetHost == null && id == null)
        {
            if (native == null && context.References != null && edge.MemberSignature is { } selectedSignature &&
                context.References.TryResolveStaticMemberSignature(owner, targetName, arity, edge.Static, selectedSignature,
                    out var selected, out var declaring))
                native = BirMemberReference.FromPhysical(ClrMemberReferences.MemberRefOf(context.References, null,
                    selected, MemberRefNode.Kinds.Method, declaring, owner.Args, useSelectedDeclaringView: true));
            if (native != null) replacement.NativeAccessorTarget = (native, edge.Static);
        }
        if (edge.TypeArgs.HasValue) {
            replacement.TypeArgs = CopySourceTypes(edge.TypeArgs.Value);
            replacement.MethodWitnessFacts = node.MethodWitnessFacts;
            replacement.MaterialMethodArguments = node.MaterialMethodArguments;
        }
        replacement.Sty = CopySourceType(result);
        return replacement;
    }

    static BirGraphValue RewriteSourceBound(BirNewBoundDelegate access, SourceHost caller,
        SourceAccessContext context, IReadOnlyDictionary<string, TypeNode> scope)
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
        if (host != null && SourcePrivateAccess(caller.Name, host.Name, context.Hosts)) return access;
        var id = access.DeclarationId.OrDefault();
        var name = native?.Name.OrDefault() ?? access.Method.Value;
        var signature = native?.ParameterTypes.OrDefault() ?? access.Sig.OrDefault() ?? access.ArgTypes.OrEmpty();
        var arity = access.TypeArgs.OrEmpty().Length;
        BirFunctionDeclaration target = null;
        if (host != null)
        {
            var candidates = host.LookupMethods.Where(m => !m.Static.OrDefault()
                && m.Params.OrEmpty().Length == signature.Length && m.TypeParams.OrEmpty().Length == arity
                && (id != null ? m.DeclarationId.OrDefault() == id : m.Name.OrDefault() == name)).ToArray();
            target = id != null ? candidates.SingleOrDefault() : SelectSourceMethod(candidates, signature, owner.Args, m => m.Params.OrEmpty());
            if (id != null && target == null && visibility is "private" or "protected" or "internal")
                throw new InvalidOperationException($"UnsafeAccessor delegate '{owner.Name}.{name}' has no selected local MethodDef for '{id}'");
            if (target == null || target.Vis.OrDefault() is not ("private" or "protected")) return access;
        }
        else if (visibility is not ("private" or "protected" or "internal")) return access;
        id = target?.DeclarationId.OrDefault() ?? id;
        var referenced = native != null ? null : SourceReferencedMethod(target, id, owner, name, arity, false, signature, memberReturn,
            methodParameters, false, context.References);
        if (referenced?.IsPublic == true) return access;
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
        var key = $"{caller.Name}|bound|{SourceOpenOwnerKey(owner)}|{name}|{arity}|{id}|"
            + string.Join(";", signature.Select(SourceTypeKey)) + "|" + SourceTypeKey(result);
        var definition = EnsureSourceAccessor(caller, context, key, name, 1, owner,
            SourceOwnerParameters(host, ownerParameters, owner, context.References),
            referenced?.TypeParams ?? SourceMethodParameters(target, methodParameters), result, signature, true,
            target != null || referenced != null ? id : null, localTarget: target != null);
        var callOwner = SourceCallOwner(caller, definition, owner);
        var replacement = new BirNewBoundDelegate { OwnerType = CopySourceType(callOwner), CalleeOwner = CopySourceType(callOwner),
            Method = definition.EntryName, DeclarationId = definition.Identity, Sig = CopySourceTypes(definition.Signature),
            Virtual = false, Recv = access.Recv, FuncType = access.FuncType.HasValue ? CopySourceType(access.FuncType.Value) : OptionalField<TypeNode>.Null };
        if (access.TypeArgs.HasValue) {
            replacement.TypeArgs = CopySourceTypes(access.TypeArgs.Value);
            replacement.MethodWitnessFacts = access.MethodWitnessFacts;
            replacement.MaterialMethodArguments = access.MaterialMethodArguments;
        }
        return replacement;
    }

    static BirGraphValue RewriteSourceConstructor(BirNew access, SourceHost caller, SourceAccessContext context)
    {
        var visibility = access.MemberVisibility.OrDefault();
        var ownerParameters = access.MemberOwnerTypeParams.OrDefault();
        var native = access.MemberRef.OrDefault();
        var signature = native?.ParameterTypes.OrDefault() ?? access.MemberSignature.OrDefault() ?? access.ArgTypes.OrEmpty();
        // Constructor selected signatures remain live for the later constructor binder.
        access.MemberVisibility = default; access.MemberOwnerTypeParams = default; access.MemberMethodTypeParams = default;
        if ((ClrMemberResolution.ExactDeclaringOwner(native) ?? access.Type.OrDefault()) is not TypeNode.Fqn owner) return access;
        var host = owner.DeclarationAssembly == null ? context.Hosts.GetValueOrDefault(owner.Name) : null;
        if (host != null && SourcePrivateAccess(caller.Name, host.Name, context.Hosts)) return access;
        var id = access.ConstructorDeclarationId.OrDefault();
        BirConstructor target = null;
        if (host != null)
        {
            target = id != null ? host.LookupConstructors.SingleOrDefault(c => c.DeclarationId.OrDefault() == id)
                : access.LocalCtorIndex.HasValue ? host.LookupConstructors[access.LocalCtorIndex.Value]
                : SelectSourceMethod(host.LookupConstructors.Where(c => c.Params.OrEmpty().Length == signature.Length
                    && c.Vis.OrDefault() is "private" or "protected").ToArray(), signature, owner.Args, c => c.Params.OrEmpty());
            if (target == null || target.Vis.OrDefault() is not ("private" or "protected")) return access;
            signature = target.Params.OrEmpty().Select(FunctionSignatureIdentity.SignatureType).ToArray();
        }
        else if (visibility is not ("private" or "protected" or "internal")) return access;
        id = target?.DeclarationId.OrDefault() ?? id;
        if (target == null && native == null && (id != null || access.ConstructorNativeKey.HasValue))
        {
            var references = context.References;
            var referenced = id != null ? references.SelectedReferenceConstructor(owner, id)
                : references.SelectedNativeConstructor(ClrMemberResolution.ResolveOwnerType(owner, references), access.ConstructorNativeKey.Value);
            if (referenced.IsPublic) return access;
            signature = referenced.GetParameters().Select(context.References.DeclarationSignatureSlot).ToArray();
        }
        var frame = SourceOwnerParameters(host, ownerParameters, owner, context.References);
        var key = $"{caller.Name}|ctor|{SourceOpenOwnerKey(owner)}|" + string.Join(";", signature.Select(SourceTypeKey)) + "|declaration:" + id;
        var definition = EnsureSourceAccessor(caller, context, key, null, 0, owner, frame, null,
            OpenSourceOwner(owner, frame?.Length ?? 0), signature, false, target != null ? id : null, localTarget: target != null);
        return SourceAccessorCall(caller, definition, owner, access.Args.OrEmpty(), owner);
    }
}
