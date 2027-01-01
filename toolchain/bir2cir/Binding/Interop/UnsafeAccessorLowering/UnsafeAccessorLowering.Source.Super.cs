using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using AccessorKind = TargetRuntimeCapabilities.AccessorKind;

static partial class UnsafeAccessorLowering
{
    static SourceMethodEdge SourceSuperEdgeOf(BirGraphValue node)
    {
        var super = node switch {
            BirCallInstance call => call.Super.OrDefault(),
            BirNativeInstance call => call.Super.OrDefault(),
            BirGenericInstance call => call.Super.OrDefault(),
            BirPropertyGet call => call.Super.OrDefault(),
            BirPropertySet call => call.Super.OrDefault(),
            _ => false,
        };
        return super && SourceMethodEdgeOf(node) is { ExactBridge: false } edge ? edge : null;
    }

    // Keep access to a protected field on the authorized receiver. The
    // exported site supplies the constructed owner; the body uses its open
    // frame. In particular an address must still denote the original field.
    static BirGraphValue PublishInlineField(BirGraphValue node, SourceFieldEdge edge, SourceHost host,
        TypeNode.Fqn receiver, SourceAccessContext context, string identity, bool addressed)
    {
        var owner = (TypeNode.Fqn)edge.Owner;
        var declaration = SourceConstructedAncestor(host, owner with { Args = null }, context) ?? owner;
        var field = SubstituteOwnerSlots(edge.MemberType, context.SourceOrder.DeclarationArguments(declaration) ?? []);
        var write = edge.Value != null;
        var result = write ? new TypeNode.Fqn("kotlin.Unit") : addressed ? new TypeNode.ByRef(field) : field;
        var self = OptionalField<IBirExpression>.Of(new BirThis());
        var parameters = write ? new[] { SourceParameter("value", field) } : [];
        IBirStatement[] body;
        if (node is BirFieldGet get)
        {
            var read = get with { Recv = self, OwnerType = declaration, Ret = field, Sty = field };
            body = SourceReturningBody(addressed ? new BirByRefOf { Inner = read } : read, result);
        }
        else
        {
            var value = new BirLocal { Binding = parameters[0].Binding, Sty = field };
            body = node is BirSetField set
                ? [set with { Recv = self, OwnerType = declaration, Value = value }, new BirReturn()]
                : SourceReturningBody(((BirFieldSetExpression)node) with {
                    Recv = self, OwnerType = declaration, Value = value }, result);
        }
        var bridge = new BirFunctionDeclaration {
            Name = context.Names.Accessor(edge.Name), Generated = true, GeneratedNameCanMove = true,
            Static = false, Virtual = false, Vis = "public", Params = parameters, Ret = result, Body = body,
            Attrs = Array.Empty<BirAttribute>(),
        };
        RoundtripMetadata.PublishPhysicalDeclaration(bridge, identity);
        host.Append(bridge, context.Transitions);
        var applied = edge.Return ?? result;
        var callResult = addressed ? new TypeNode.ByRef(applied) : applied;
        TypeNode[] signature = write ? [field] : [];
        var call = ClrMemberResolution.SelectedPhysicalInstanceCall(receiver, bridge, edge.Receiver,
            write ? [edge.Value] : [], signature, callResult, retainDeclaration: true) with {
            Virtual = true, Sty = callResult, MemberVisibility = "public",
            MemberOwnerTypeParams = TypeParameterFrame.Declarations(host.Type).ToArray(),
            MemberSignature = signature, MemberReturnType = result,
        };
        if (addressed) return new BirByRefLoad { Ptr = call, Elem = applied, ReplayableFieldAddress = true };
        return node is BirSetField ? new BirExpressionStatement { Expr = call } : call;
    }

    // A protected operand may be another instance, including a type
    // parameter constrained to a subclass of the lexical owner. Carry that
    // application into the call instead of borrowing the caller's 'this'.
    static TypeNode.Fqn InlineReceiver(IBirExpression operand, SourceHost host,
        BirFunctionDeclaration method, SourceAccessContext context, BirCallBinding[] bindings)
    {
        if (operand is BirThis or BirDefaultReceiver { Kind.Value: "dispatch" }) return InlineSelf(host, context);
        TypeNode.Fqn selected = null;
        void Bind(TypeNode.Fqn type)
        {
            if (type.DeclarationAssembly != null) return;
            if (type.Name == host.Name) selected = type;
            else if (context.Hosts.TryGetValue(type.Name, out var derived)
                && SourceConstructedAncestor(derived, SourceSelfType(host) with { Args = null }, context) is { } parent)
                selected = (TypeNode.Fqn)SubstituteOwnerSlots(parent, context.SourceOrder.DeclarationArguments(type) ?? []);
        }
        var applied = SignatureValueTypes.Of(operand switch {
            BirDefaultParameter parameter => method.Params.Value[parameter.Idx.Value].Type.Value,
            BirDefaultReceiver { Kind.Value: "extension" } => method.Params.Value[0].Type.Value,
            BirBindingReference token => bindings?.SingleOrDefault(b => b.Id.Value == token.Id.Value)?.Type.OrDefault(),
            _ => BirNodeType.Of((BirGraphNode)operand),
        });
        if (applied is TypeNode.Fqn named) Bind(named);
        if (applied is TypeNode.Tv variable)
            FBoundStarProjectionErasure.VisitConstraintBounds(variable, TypeParameterFrame.Declarations(host.Type).ToArray(),
                method.TypeParams.OrEmpty(), Bind);
        return selected;
    }

    // Bind a super call while 'this' still belongs to the inline declaration.
    // The same private nonvirtual forwarder is used by its local and exported
    // inline bodies; normal lexical-access lowering handles relocated callers.
    internal static void PrepareInlineSuper(IReadOnlyList<BirFileDeclaration> roots, ReferenceMetadataIndex refs,
        ModuleNames names, Action<BirGraphValue> bindLocalDefaultFields = null)
    {
        SourceAccessContext context = null;
        Dictionary<string, BirFunctionDeclaration> lifts = null;
        foreach (var file in roots)
        foreach (var type in file.Types.OrEmpty())
        foreach (var method in type.Methods.OrEmpty())
        {
            if (method.Mods.OrDefault()?.Inline.OrDefault() != true) continue;
            var site = 0;
            var export = method.Vis.OrDefault() is "public" or "protected";
            var fields = export && !refs.RuntimeCapabilities.SupportsGenericUnsafeAccessor(AccessorKind.Field, named: true);
            var calls = export && !refs.RuntimeCapabilities.SupportsGenericUnsafeAccessor(AccessorKind.Method, named: true);
            var addresses = fields ? new HashSet<BirGraphValue>(ReferenceEqualityComparer.Instance) : null;
            void RecordAddress(BirGraphValue field) => addresses.Add(field);
            SourceHost LexicalHost()
            {
                if (context == null)
                {
                    CollectSourceHosts(roots, out var hosts);
                    context = new(roots, hosts, refs, null, names, sourceFrames: true);
                }
                return context.Hosts[type.Name.Value];
            }
            BirGraphValue Walk(BirGraphValue node, bool lexicalThis = true, BirCallBinding[] bindings = null)
            {
                if (node is IBirExecutablePayload) return node;
                lexicalThis &= node is not IBirTypeDeclaration;
                // Publication follows these same selected lift edges. A
                // nested body's own this is unrelated, but explicit operands
                // still carry the constructed lexical receiver.
                if ((fields || calls) && LexicalDeclarationIds.LocalLiftTarget(node) is { } id
                    && (lifts ??= InlineBirIndex.PayloadLifts(roots)).Remove(id, out var lift))
                    Walk(lift, lexicalThis: false);
                if (fields) GenericRepresentationPolicy.VisitAddressedFields(node, refs, RecordAddress);
                if (node is BirCallEvaluation plan) bindings = plan.Bindings.OrEmpty();
                node.VisitChildSlots(slot => slot.Replace(Walk(slot.Value, lexicalThis, bindings)));

                if (fields && node is (BirFieldGet or BirSetField or BirFieldSetExpression)
                    && SourceFieldEdgeOf(node) is { Visibility: "protected", Owner: TypeNode.Fqn { Args.Length: > 0 } } field
                    && (lexicalThis || field.Receiver is not BirThis)
                    && InlineReceiver(field.Receiver, LexicalHost(), method, context, bindings) is { } fieldReceiver)
                    return PublishInlineField(node, field, LexicalHost(), fieldReceiver, context,
                        method.DeclarationId.Value + "|inline-access:" + site++, addresses.Contains(node));

                if (calls && node is BirCallInstance call
                    && SourceMethodEdgeOf(node) is { Visibility: "protected", Super: false, Owner: TypeNode.Fqn target } access
                    && (lexicalThis || access.Receiver is not BirThis)
                    && (target.Args is { Length: > 0 } || access.TypeArgs.OrEmpty().Length != 0
                        || SelectedSourceOwner(call, access.Identity)?.Args is { Length: > 0 })
                    && InlineReceiver(access.Receiver, LexicalHost(), method, context, bindings) is { } methodReceiver)
                {
                    // An implicit provider denotes the original selection, not
                    // the relay about to replace it. Keep inherited providers.
                    foreach (var argument in access.Arguments)
                    {
                        var value = argument is BirBindingReference read
                            ? bindings?.SingleOrDefault(b => b.Id.Value == read.Id.Value)?.Expr.OrDefault() : argument;
                        if (value is not BirDefaultArgument omitted || omitted.OwnerType.HasValue) continue;
                        if (access.Identity != null) omitted.DeclarationId = access.Identity;
                        if (access.NativeKey != null) omitted.NativeMethodKey = access.NativeKey;
                        omitted.OwnerType = target;
                    }
                    return BuildSourceSuper(node, access with { Owner = target with { Args = null } }, LexicalHost(), methodReceiver,
                        context, method.DeclarationId.Value + "|inline-access:" + site++, expose: true);
                }

                var edge = SourceSuperEdgeOf(node);
                var sourceReceiver = node is BirEventRaise e && e.Super.OrDefault() ? e.Recv.OrDefault() : edge?.Receiver;
                if (sourceReceiver == null) return node;
                var host = LexicalHost();
                var receiver = sourceReceiver is BirThis or BirDefaultReceiver { Kind: { HasValue: true, Value: "dispatch" } }
                    ? (lexicalThis ? InlineSelf(host, context) : null)
                    : sourceReceiver is BirGraphNode expression ? BirNodeType.Of(expression) as TypeNode.Fqn : null;
                if (receiver == null || SourceEnclosingHost(host, receiver.Name, context.Hosts, source: true) is not { } lexicalHost)
                    return node;
                var identity = method.DeclarationId.Value + "|inline-super:" + site++;
                return node is BirEventRaise raise ? PrepareSuperRaise(raise, lexicalHost, receiver, identity, context)
                    : BuildSourceSuper(node, edge, lexicalHost, receiver, context, identity);
            }
            foreach (var statement in method.Body.OrEmpty()) Walk((BirGraphValue)statement);
            foreach (var parameter in method.Params.OrEmpty())
            foreach (var attribute in parameter.Attrs.OrEmpty())
                if (DefaultBirCarrier.IsDefault(attribute))
                    DefaultBirCarrier.Rewrite(attribute, expression => {
                        // A field moved into a relay leaves the serialized
                        // default before the normal default preparation pass.
                        if (fields) bindLocalDefaultFields?.Invoke((BirGraphValue)expression);
                        return (IBirExpression)Walk((BirGraphValue)expression);
                    });
        }
    }

    // Keep the raise in its lexical host. The event binder still selects its
    // accessor and performs the vararg length/element checks at its usual phase.
    static BirCallInstance PrepareSuperRaise(BirEventRaise raise, SourceHost host, TypeNode.Fqn receiver, string identity,
        SourceAccessContext context)
    {
        var unit = new TypeNode.Fqn("kotlin.Unit");
        var element = new TypeNode.Nullable(new TypeNode.Fqn("kotlin.Any"));
        var args = raise.PackedArgs.HasValue ? new[] { raise.PackedArgs.Value } : raise.Args.Value;
        var parameters = args.Select((_, i) => SourceParameter("arg" + i,
            raise.PackedArgs.HasValue ? new TypeNode.Array(element) : element)).ToArray();
        var reads = parameters.Select(p => (IBirExpression)new BirLocal { Binding = p.Binding, Sty = p.Type }).ToArray();
        var body = raise with { Recv = OptionalField<IBirExpression>.Of(new BirThis()) };
        if (raise.PackedArgs.HasValue) body.PackedArgs = OptionalField<IBirExpression>.Of(reads[0]);
        else body.Args = reads;
        var name = context.Names.SuperForwarder("raise");
        host.Append(new BirFunctionDeclaration {
            Name = name, DeclarationId = identity, Generated = true, Static = false, Virtual = false, Vis = "private",
            Params = parameters, Ret = unit, Body = SourceReturningBody(body, unit), Attrs = Array.Empty<BirAttribute>(),
        }, null);
        var signature = parameters.Select(p => p.Type.Value).ToArray();
        return new SelectedKotlinInstance(receiver, identity, name)
            .Call(raise.Recv, signature, args, unit, virtualDispatch: false) with {
            Sty = unit, MemberVisibility = "private", MemberReturnType = unit,
            MemberSignature = CopySourceTypes(signature), MemberOwnerTypeParams = TypeParameterFrame.Declarations(host.Type).ToArray(),
        };
    }

    static SourceHost SourceEnclosingHost(SourceHost caller, string name, IReadOnlyDictionary<string, SourceHost> hosts,
        bool source = false)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (caller != null && seen.Add(caller.Name))
        {
            if (caller.Name == name) return caller;
            var owner = source ? caller.Type?.SemanticOwner.OrDefault() : caller.NestedIn;
            caller = owner != null && hosts.TryGetValue(owner, out var parent) ? parent : null;
        }
        return null;
    }
    static TypeNode.Fqn InlineSelf(SourceHost host, SourceAccessContext context)
    {
        var self = SourceSelfType(host);
        return context.SourceOrder == null ? self : self with { Args = context.SourceOrder.SemanticArguments(self) };
    }
    static TypeNode.Fqn SourceConstructedAncestor(SourceHost start, TypeNode.Fqn target, SourceAccessContext context)
    {
        var reachedDefinition = false;
        TypeNode.Fqn selected = null;
        var queue = new Queue<TypeNode.Fqn>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        queue.Enqueue(InlineSelf(start, context));
        while (queue.TryDequeue(out var current))
        {
            if (!seen.Add(SourceTypeKey(current))) continue;
            if (target.DeclarationAssembly == null
                ? current.DeclarationAssembly == null && current.Name == target.Name
                : current.DeclarationAssembly != null && (context.References?.SameNominalTypeDefinition(current, target)
                    ?? (current.Name == target.Name && current.DeclarationAssembly == target.DeclarationAssembly)))
            {
                reachedDefinition = true;
                if (!InheritedMemberOwnerBinding.FitsSelectedFrame(target, current)) continue;
                if (selected != null && !(selected.Args ?? []).SequenceEqual(current.Args ?? []))
                    throw new InvalidOperationException($"Multiple declaring applications for super target '{target.Name}'");
                selected = target with { Args = current.Args };
                continue;
            }
            if (current.DeclarationAssembly != null)
            {
                // Referenced source shapes already use application-order TVs.
                if (target.DeclarationAssembly != null && context.SourceOrder != null
                    && context.References.TryReferenceSourceTypeShape(current, out _, out var parent, out var interfaces))
                {
                    if (parent != null) queue.Enqueue((TypeNode.Fqn)SubstituteOwnerSlots(parent, current.Args ?? []));
                    foreach (var edge in interfaces)
                        queue.Enqueue((TypeNode.Fqn)SubstituteOwnerSlots(edge, current.Args ?? []));
                }
                continue;
            }
            if (!context.Hosts.TryGetValue(current.Name, out var host) || host.Type == null) continue;
            var arguments = context.SourceOrder?.DeclarationArguments(current) ?? current.Args ?? [];
            void Enqueue(TypeNode type) { if (type is TypeNode.Fqn ancestor) queue.Enqueue((TypeNode.Fqn)SubstituteOwnerSlots(ancestor, arguments)); }
            Enqueue(host.Type.Base.OrDefault());
            foreach (var edge in host.Type.Interfaces.OrEmpty()) Enqueue(edge);
        }
        if (reachedDefinition && selected == null)
            throw new InvalidOperationException($"Inconsistent declaring application for super target '{target.Name}'");
        return selected;
    }

    static TypeNode.Fqn PhysicalSuperOwner(SourceHost host, TypeNode.Fqn receiver, TypeNode.Fqn selected,
        SourceAccessContext context, bool native)
    {
        var refs = context.References;
        var local = selected.DeclarationAssembly == null ? context.Hierarchy.GetValueOrDefault(selected.Name) : null;
        var definition = local != null ? null : refs.LinkedSlotType(refs.LinkedSlotDefinition(selected));
        bool IsSelected(TypeNode.Fqn reached) => local != null
            ? reached.DeclarationAssembly == null && reached.Name == selected.Name
            : definition != null
                && (reached.DeclarationAssembly != null || !context.Hierarchy.ContainsKey(reached.Name))
                && refs.LinkedSlotType(refs.LinkedSlotDefinition(reached)) == definition;
        var direct = new SupertypeGraph.Def {
            Base = host.Type?.Base.OrDefault() as TypeNode.Fqn,
            Interfaces = host.Type?.Interfaces.OrEmpty().OfType<TypeNode.Fqn>().ToArray() ?? [],
        };
        var candidates = SupertypeGraph.Reachable(direct, context.Hierarchy, refs,
                linkedDefinitions: true, includeInterfaces: local?.Kind == "interface" || definition?.IsInterface == true)
            .Select(edge => edge.spec).Where(IsSelected).Select(reached => selected with { Args = reached.Args }).Distinct();
        // Compare applications in the moved call's frame using the explicit
        // receiver construction. This can distinguish different constructions
        // of an interface without reselecting the member or solving for its arguments.
        var receiverArgs = receiver.Args ?? [];
        // A native key can carry Kotlin type vocabulary and a linked reference
        // already carries CLR types. Use the same owner projection for both and
        // keep the physical graph's original application for the lexical caller.
        TypeNode[] Key(TypeNode[] arguments) => (native
                ? ClrMemberReferences.PhysicalOwnerArguments(refs, null, definition, arguments) : arguments ?? [])
            .Select(type => ClrMemberResolution.SelectedPhysicalSlotKey(type, refs, linkedDefinition: true)).ToArray();
        var selectedArguments = Key(selected.Args);
        var applications = candidates.Where(candidate => Key(candidate.Args?
                .Select(arg => SubstituteOwnerSlots(arg, receiverArgs)).ToArray()).SequenceEqual(selectedArguments))
            .DistinctBy(candidate => native ? candidate with { Args = Key(candidate.Args) } : candidate).ToArray();
        return applications is [var owner] ? owner : throw new InvalidOperationException(
            $"bir2cir: selected super declaration '{selected.Name}' has {applications.Length} matching physical applications on '{host.Name}'");
    }

    static BirGraphValue RewriteSourceSuper(BirGraphValue node, SourceMethodEdge edge, SourceHost caller, SourceAccessContext context)
    {
        if (edge.Receiver is not BirGraphNode receiver
            || BirNodeType.Of(receiver) is not TypeNode.Fqn receiverType)
            throw new InvalidOperationException("Nested Kotlin super call is missing its receiver/target facts");
        var host = SourceEnclosingHost(caller, receiverType.Name, context.Hosts)
            ?? throw new InvalidOperationException($"Nested Kotlin super receiver '{receiverType.Name}' is not an enclosing physical owner of '{caller.Name}'");
        return BuildSourceSuper(node, edge, host, receiverType, context, null);
    }
    static TypeNode.Fqn SelectedSourceOwner(BirCallInstance call, string identity)
    {
        if (identity == null) return null;
        var owners = call.Overrides.OrEmpty().Where(row => row.DeclarationId.OrDefault() == identity)
            .Select(row => row.Owner.OrDefault()).Distinct().ToArray();
        if (owners.Length > 1)
            throw new InvalidOperationException($"Multiple declaring applications for super target '{identity}'");
        return owners is [TypeNode.Fqn owner] ? owner : null;
    }
    static BirGraphValue BuildSourceSuper(BirGraphValue node, SourceMethodEdge edge, SourceHost host,
        TypeNode.Fqn receiverType, SourceAccessContext context, string publishedIdentity, bool expose = false)
    {
        var nativeTarget = edge.Reference;
        var nativeKey = ClrMemberResolution.NativeSelectionKey(context.References, edge.Identity, edge.NativeKey);
        if ((ClrMemberResolution.ExactDeclaringOwner(nativeTarget) ?? edge.Owner) is not TypeNode.Fqn targetOwner || edge.Method == null)
            throw new InvalidOperationException("Kotlin super call is missing its target");
        // A super qualifier may inherit the selected declaration without
        // declaring it. Use the override row selected by the frontend, not
        // another class or interface that happens to declare the same name.
        if (nativeTarget == null && nativeKey == null && publishedIdentity != null && node is BirCallInstance inherited && edge.Identity != null)
        {
            if (SelectedSourceOwner(inherited, edge.Identity) is { } selectedOwner)
                targetOwner = expose ? selectedOwner with { Args = null } : selectedOwner;
        }
        var suspends = publishedIdentity != null && (node is BirCallInstance c && c.SuspendCall.OrDefault()
            || node is BirNativeInstance n && n.SuspendCall.OrDefault() || node is BirGenericInstance g && g.SuspendCall.OrDefault());
        // The selected owner application belongs to the old caller's frame
        // whether or not this operand has been linked yet. Move only that
        // application to the lexical host, not the declaration or its header.
        var relocate = context.SourceOrder == null && targetOwner.Args is { Length: > 0 }
            && receiverType.Args is { Length: > 0 } receiverFrame
            && (nativeTarget != null || nativeKey != null || edge.Identity != null || node.LocalMethodDefinition != null)
            && !receiverFrame.SequenceEqual(SourceSelfType(host).Args ?? []);
        var resolvedOwner = relocate ? PhysicalSuperOwner(host, receiverType, targetOwner, context, nativeTarget != null || nativeKey != null)
            : nativeTarget != null ? targetOwner : SourceConstructedAncestor(host, targetOwner, context) ?? targetOwner;
        var arity = edge.TypeArgs.OrEmpty().Length;
        var relocatedReference = relocate ? nativeTarget : null;
        var selectedNative = relocate && nativeTarget == null && nativeKey != null
            ? BindSourceNativeKey(context.References, resolvedOwner, arity, instance: true, nativeKey) : default;
        if (relocatedReference != null)
        {
            var declaring = (TypeNode.Fqn)relocatedReference.DeclaringType.Value;
            var refs = context.References;
            relocatedReference = (BirMemberReference)relocatedReference.DeepClone();
            relocatedReference.DeclaringType = declaring with { Args = ClrMemberReferences.PhysicalOwnerArguments(
                refs, null, refs.LinkedSlotDefinition(resolvedOwner), resolvedOwner.Args) };
        }
        // A selected key can supply the forwarder's declaration header
        // without doing the normal call-specific binding ahead of its pass.
        var physicalHeader = relocatedReference ?? selectedNative.Reference;
        var ownerArgs = physicalHeader?.DeclaringType.OrDefault() is TypeNode.Fqn physicalOwner
            ? physicalOwner.Args ?? [] : context.SourceOrder?.DeclarationArguments(resolvedOwner) ?? resolvedOwner.Args ?? [];
        var declarationSignature = physicalHeader?.ParameterTypes.OrDefault() ?? edge.MemberSignature
            ?? (edge.Signature.Length == edge.Arguments.Length ? edge.Signature : nativeTarget?.ParameterTypes.OrDefault())
            ?? throw new InvalidOperationException("Kotlin super call is missing its declaration signature");
        BirFunctionDeclaration target = null;
        if (nativeTarget == null && nativeKey == null && targetOwner.DeclarationAssembly == null
            && context.Hosts.TryGetValue(targetOwner.Name, out var targetHost))
        {
            target = SelectedSourceMethod(node, targetHost, edge.Identity);
            if (target == null || target.Static.OrDefault() || target.TypeParams.OrEmpty().Length != arity
                || target.Params.OrEmpty().Length != declarationSignature.Length)
                throw new InvalidOperationException($"Nested Kotlin super target '{targetOwner.Name}.{edge.Method}' has no matching selected MethodDef");
        }
        var referenced = nativeTarget != null || nativeKey != null || edge.PropertyKind != null && node is (BirPropertyGet or BirPropertySet)
            ? null : SourceReferencedMethod(target, edge.Identity, resolvedOwner, edge.Method, arity, false, context.References);
        // Normal property calls can carry the signature of a substituted
        // receiver view. Close the selected declaration exactly once, in
        // the open host, never in the caller's constructed receiver frame.
        if (expose && (target != null || referenced != null))
        {
            var semantic = target == null ? context.References.KotlinValueSignature(edge.Identity) : default;
            declarationSignature = target?.Params.OrEmpty().Select(p => p.Type.Value).ToArray()
                ?? semantic.Parameters ?? referenced.Parameters;
            edge = edge with { MemberReturn = target?.Ret.OrDefault() ?? semantic.Return ?? referenced?.Return };
        }
        var signature = declarationSignature.Select(type => SubstituteOwnerSlots(type
            ?? throw new InvalidOperationException($"Kotlin super call '{edge.Method}' has an untyped parameter"), ownerArgs)).ToArray();
        var declarationReturn = physicalHeader?.ReturnType.OrDefault()
            ?? edge.MemberReturn ?? edge.DynamicReturn ?? edge.Return ?? edge.Stamp ?? new TypeNode.Fqn("kotlin.Unit");
        var result = SubstituteOwnerSlots(declarationReturn, ownerArgs);
        if (physicalHeader != null)
        {
            signature = signature.Select(SignatureValueTypes.Of).ToArray();
            result = SignatureValueTypes.Of(result);
        }
        var parametersOfTarget = selectedNative.MethodParameters.OrDefault() ?? referenced?.TypeParams ?? SourceMethodParameters(target, edge.MethodParameters);
        if (arity != 0 && parametersOfTarget == null && nativeKey != null && selectedNative.Method == null)
        {
            // The key already selects the open MethodDef. Read its constraints
            // without resolving the overload again from applied argument types.
            var open = ClrMemberResolution.ResolveOwnerType(resolvedOwner, refs: context.References);
            var selected = ClrDeclarationMatching.MethodForNativeKey(context.References, open, arity, true, nativeKey);
            parametersOfTarget = ClrMemberResolution.NativeResolvedMethodTypeParameters(selected, arity, context.References).OrDefault();
        }
        var frame = CopySourceParameters(parametersOfTarget, ownerArgs: ownerArgs);
        if ((frame?.Length ?? 0) != arity) throw new InvalidOperationException(
            $"Kotlin super call '{targetOwner.Name}.{edge.Method}' has {arity} method arguments but {frame?.Length ?? 0} declaration parameters");
        // Two different open CLR signatures can become identical after closing
        // the declaring type. The forwarder calls the open MethodDef, not that
        // coincidentally identical applied signature.
        var targetId = target == null ? edge.Identity : target.DeclarationId.OrDefault();
        var targetSignature = nativeTarget != null
            ? $"{nativeTarget.CallingConvention.OrDefault()}|{string.Join(";", nativeTarget.ParameterTypes.OrEmpty().Select(SourceTypeKey))}|{SourceTypeKey(nativeTarget.ReturnType.OrDefault())}"
            : nativeKey ?? targetId ?? (target == null ? string.Join(";", declarationSignature.Select(SourceTypeKey)) : "");
        var key = publishedIdentity ?? $"{host.Name}|super|{SourceTypeKey(resolvedOwner)}|{nativeTarget?.Name.OrDefault() ?? edge.Method}|{edge.PropertyKind ?? edge.Prop}|{arity}|{targetSignature}|"
            + string.Join(";", signature.Select(SourceTypeKey)) + "|" + SourceTypeKey(result);
        // A nested super call goes through a method on the enclosing receiver.
        // Its private body is projectable; its call to the base must stay nonvirtual.
        var localEntry = publishedIdentity == null && arity != 0 ? DeclarationIdentityBinding.PhysicalOnlyId(key, "super-forwarder") : null;
        var cacheKey = (key, targetId == null ? target?.LocalMethodDefinition : null);
        if (!context.SuperForwarders.TryGetValue(cacheKey, out var forwarder))
        {
            var name = context.Names.SuperForwarder(edge.Method);
            var parameters = signature.Select((type, index) => SourceParameter("arg" + index, type)).ToArray();
            // Copy only the call header. Original executable operands move to
            // the continuing outer call; the forwarder gets fresh this/locals.
            var self = OptionalField<IBirExpression>.Of(new BirThis());
            var args = parameters.Select(p => (IBirExpression)SourceLocal(p)).ToArray();
            var typeArgs = arity == 0 ? default : OptionalField<TypeNode[]>.Of(Enumerable.Range(0, arity)
                .Select(i => (TypeNode)new TypeNode.Tv("method", i)).ToArray());
            var bound = relocatedReference ?? nativeTarget;
            var targetRef = bound != null ? OptionalField<BirMemberReference>.Of((BirMemberReference)bound.DeepClone()) : default;
            IBirExpression targetCall = node switch {
                BirNativeInstance native => native with {
                    Recv = self, Type = CopySourceType(resolvedOwner), Args = args, TypeArgs = typeArgs,
                    Ret = CopySourceType(result), Sty = CopySourceType(result), MemberRef = targetRef,
                    ResolvedMemberReturn = selectedNative.Method == null ? native.ResolvedMemberReturn : default,
                },
                BirGenericInstance native => native with {
                    Recv = self, Type = CopySourceType(resolvedOwner), Args = args, TypeArgs = typeArgs,
                    Ret = CopySourceType(result), Sty = CopySourceType(result), MemberRef = targetRef,
                    ResolvedMemberReturn = selectedNative.Method == null ? native.ResolvedMemberReturn : default,
                },
                BirPropertyGet property => property with {
                    Recv = self, Type = CopySourceType(resolvedOwner), Ret = CopySourceType(result), Sty = CopySourceType(result),
                    MemberRef = targetRef,
                },
                BirPropertySet property => property with {
                    Recv = self, Type = CopySourceType(resolvedOwner), Value = OptionalField<IBirExpression>.Of(args[0]),
                    MemberRef = targetRef,
                },
                BirCallInstance original => original with {
                    Recv = self, Target = original.Target.WithOwnerType(CopySourceType(resolvedOwner)), Args = args, TypeArgs = typeArgs,
                    Sig = CopySourceTypes(declarationSignature), Ret = CopySourceType(result),
                    DynRet = CopySourceType(result), Sty = CopySourceType(result), MemberRef = targetRef,
                },
                _ => throw new InvalidOperationException("Unsupported nested super call"),
            };
            if (targetCall is BirCallInstance local && target != null)
                local.LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(target);
            // The exposed relay itself owns the access. Its target is the
            // selected declaration, not the substituted view at the inline
            // use site (which can even have a different owner arity).
            if (publishedIdentity == null || expose) DropSourceMemberFacts((BirGraphValue)targetCall);
            if (localEntry != null) ((BirGraphValue)targetCall).MethodWitnessFacts = default;
            forwarder = new BirFunctionDeclaration {
                Name = name, Generated = true, Static = false, Override = false, Virtual = false,
                Abstract = false, Vis = "private", Params = parameters,
                Ret = CopySourceType(result), Body = SourceReturningBody(targetCall, result), Attrs = Array.Empty<BirAttribute>(),
            };
            if (frame != null) forwarder.TypeParams = frame;
            if (localEntry != null) forwarder.LocalBodyEntry = new(localEntry, null);
            if (expose)
            {
                forwarder.Vis = "public";
                forwarder.GeneratedNameCanMove = true;
                RoundtripMetadata.PublishPhysicalDeclaration(forwarder, publishedIdentity);
            }
            else if (publishedIdentity != null) forwarder.DeclarationId = publishedIdentity;
            if (suspends)
            {
                forwarder.Mods = new BirModifiers { Suspend = true };
                forwarder.SuspendRet = CopySourceType(result);
                forwarder.DeclarationSourceName = name;
            }
            host.Append(forwarder, context.Transitions);
            context.SuperForwarders.Add(cacheKey, forwarder);
        }
        var callResult = edge.Stamp ?? edge.DynamicReturn ?? edge.Return ?? result;
        var replacement = ClrMemberResolution.SelectedPhysicalInstanceCall(receiverType, forwarder, edge.Receiver,
            edge.Arguments, CopySourceTypes(signature), CopySourceType(callResult), retainDeclaration: true) with {
            Virtual = expose, Sty = CopySourceType(callResult),
        };
        if (edge.TypeArgs.HasValue) replacement.TypeArgs = CopySourceTypes(edge.TypeArgs.Value);
        if (localEntry != null)
        {
            replacement.SelectedGenericCallable = localEntry;
            replacement.MethodWitnessFacts = node.MethodWitnessFacts;
            replacement.MaterialMethodArguments = node.MaterialMethodArguments;
            replacement.ClosedNativeConstructionViews = node.ClosedNativeConstructionViews;
        }
        if (publishedIdentity != null)
        {
            if (suspends) replacement.SuspendCall = true;
            replacement.MemberVisibility = forwarder.Vis;
            replacement.MemberOwnerTypeParams = TypeParameterFrame.Declarations(host.Type).ToArray();
            if (frame != null) replacement.MemberMethodTypeParams = frame;
            replacement.MemberSignature = CopySourceTypes(signature);
            replacement.MemberReturnType = CopySourceType(result);
        }
        return replacement;
    }
}
