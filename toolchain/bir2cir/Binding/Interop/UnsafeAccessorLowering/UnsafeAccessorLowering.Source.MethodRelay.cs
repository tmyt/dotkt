using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using AccessorKind = TargetRuntimeCapabilities.AccessorKind;

static partial class UnsafeAccessorLowering
{
    static bool NeedsSourceMethodRelay(BirFunctionDeclaration target, SourceHost host, SourceAccessContext context) =>
        target != null && (target.TypeParams.OrEmpty().Length != 0 || host.Type != null && TypeParameterFrame.Count(host.Type) != 0)
        && !context.References.RuntimeCapabilities.SupportsGenericUnsafeAccessor(
            target.Static.OrDefault() ? AccessorKind.StaticMethod : AccessorKind.Method, named: true);

    static BirCallStatic LocalRelayStaticCall(TypeNode owner, BirFunctionDeclaration selected,
        IBirExpression[] arguments, TypeNode[] signature, TypeNode result) => new() {
        Target = selected.DeclarationId.HasValue
            ? BirStaticTarget.Kotlin(selected.DeclarationId, owner: CopySourceType(owner))
            : BirStaticTarget.Lowered(owner: CopySourceType(owner)),
        LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(selected), Method = selected.Name,
        Args = arguments, Sig = signature, Ret = CopySourceType(result),
    };

    static BirFunctionDeclaration EnsureSourceMethodRelay(SourceHost selectedHost, BirFunctionDeclaration target,
        bool virtualDispatch, SourceAccessContext context)
    {
        var key = (RuntimeMethodDefinitions.IdentityOf(target), virtualDispatch);
        if (context.MethodRelays.TryGetValue(key, out var existing)) return existing;
        // Duplicate physical hosts share lookup snapshots. Attach to the occurrence
        // that owns the selected MethodDef, not the first file with that type name.
        var host = selectedHost.Occurrences.Single(candidate => candidate.Methods.Any(method => ReferenceEquals(method, target)));
        var openOwner = SourceSelfType(host);
        // Forward the already supplied operands, never clone a default evaluator.
        var parameters = target.Params.OrEmpty().Select(p => ExecutableLocalBindings.Instantiate(p with {
            Default = default, DefaultBir = default,
            Attrs = p.Attrs.HasValue ? p.Attrs.Value.Where(attribute => !DefaultBirCarrier.IsDefault(attribute)).ToArray() : p.Attrs,
        })).ToArray();
        var arguments = parameters.Select(p => (IBirExpression)SourceLocal(p)).ToArray();
        var signature = CopySourceTypes(target.Params.OrEmpty().Select(FunctionSignatureIdentity.SignatureType));
        var result = target.Ret.Value;
        BirGraphValue call = target.Static.OrDefault()
            ? LocalRelayStaticCall(openOwner, target, arguments, signature, result)
            : ClrMemberResolution.LocalForwardingCall(openOwner, target, virtualDispatch, arguments, signature, CopySourceType(result));
        var methodFrame = CopySourceParameters(target.TypeParams.OrDefault());
        if (methodFrame is { Length: > 0 })
        {
            call.ApplicationTypeArguments = Enumerable.Range(0, methodFrame.Length)
                .Select(i => (TypeNode)new TypeNode.Tv("method", i)).ToArray();
            call.SelectedGenericCallable = target.LocalBodyEntry?.Id ?? target.DeclarationId.OrDefault();
        }
        var name = AccessorName(target.Name.OrDefault()) + "$relay";
        var identity = DeclarationIdentityBinding.PhysicalOnlyId(host.Name, "access-relay:" + name);
        var relay = new BirFunctionDeclaration {
            Name = name, Generated = true, GeneratedNameCanMove = true, Static = target.Static.OrDefault(), Vis = "internal",
            Override = false, Virtual = false, Abstract = false, DeclarationId = identity,
            Params = parameters, Ret = CopySourceType(result), DotktValueReturn = target.DotktValueReturn,
            Body = SourceReturningBody((IBirExpression)call, result, target.DotktValueReturn.OrDefault()),
            UnsafeSignatureTargetDeclarationId = target.DeclarationId,
        };
        if (methodFrame != null) relay.TypeParams = methodFrame;
        if (methodFrame is { Length: > 0 })
            relay.LocalBodyEntry = (identity, target.LocalBodyEntry?.Frame ?? target.ColdRepresentation?.Frame
                ?? target.NullableRepresentationFrame.OrDefault() ?? target.RoundtripDeclarationIdentity.OrDefault()?.NullableRepresentationFrame.OrDefault());
        StampSourceNullableOwnership(relay, target.NullableGenericRet.OrDefault(), known: true);
        host.Append(relay, context.Transitions);
        context.MethodRelays.Add(key, relay);
        return relay;
    }

    static BirGraphValue RewriteSourceMethodRelay(BirGraphValue original, SourceMethodEdge edge, TypeNode.Fqn owner,
        SourceHost host, BirFunctionDeclaration target, TypeNode result, SourceAccessContext context)
    {
        var virtualDispatch = original switch {
            BirCallInstance instance => instance.Virtual.OrDefault(),
            BirConstrainedCall => true,
            _ => false,
        };
        var relay = EnsureSourceMethodRelay(host, target, virtualDispatch, context);
        var signature = CopySourceTypes(relay.Params.Value.Select(FunctionSignatureIdentity.SignatureType));
        BirGraphValue replacement = original switch {
            BirCallStatic => LocalRelayStaticCall(owner, relay, edge.Arguments, signature, result) with { Sty = CopySourceType(result) },
            BirCallInstance instance => ClrMemberResolution.SelectedPhysicalInstanceCall(owner, relay, edge.Receiver,
                edge.Arguments, signature, CopySourceType(result), retainDeclaration: true) with {
                    Virtual = virtualDispatch, Sty = CopySourceType(result), ClrOwnerResolved = true,
                    SelectedOwnerUppers = instance.SelectedOwnerUppers,
                },
            BirConstrainedCall constrained => new BirConstrainedCall {
                Target = BirConstrainedTarget.Local(CopySourceType(owner), RuntimeMethodDefinitions.IdentityOf(relay)),
                Method = relay.Name, Virtual = constrained.Virtual, RecvType = CopySourceType(constrained.RecvType.Value),
                Recv = constrained.Recv, Args = edge.Arguments, Sig = signature,
                Ret = CopySourceType(result), Sty = CopySourceType(result),
            },
            _ => throw new InvalidOperationException("Unsupported local method relay call"),
        };
        replacement.SelectedGenericCallable = relay.LocalBodyEntry?.Id;
        if (edge.TypeArgs.HasValue) replacement.ApplicationTypeArguments = CopySourceTypes(edge.TypeArgs.Value);
        replacement.MethodWitnessFacts = original.MethodWitnessFacts;
        replacement.MaterialMethodArguments = original.MaterialMethodArguments;
        replacement.LocationOperandFacts = original.LocationOperandFacts;
        if (original.SuspendFunctionReturnFact is { IsPresent: true } suspendReturn)
            replacement.SuspendFunctionReturnFact = suspendReturn;
        // The argument positions and expressions have not changed. The
        // original declaration still owns the capture witnesses; the relay
        // owns the MethodDef invoked once that application has been closed.
        switch (original, replacement)
        {
            case (BirCallStatic source, BirCallStatic relayCall):
                relayCall._capturedGenericArgument = source._capturedGenericArgument;
                relayCall._capturedGenericResult = source._capturedGenericResult;
                relayCall._capturedGenericTarget = source._capturedGenericTarget;
                break;
            case (BirCallInstance source, BirCallInstance relayCall):
                relayCall._capturedGenericArgument = source._capturedGenericArgument;
                relayCall._capturedGenericResult = source._capturedGenericResult;
                relayCall._capturedGenericTarget = source._capturedGenericTarget;
                break;
        }
        replacement.SourceClrBoundary = original.SourceClrBoundary;
        return replacement;
    }
}
