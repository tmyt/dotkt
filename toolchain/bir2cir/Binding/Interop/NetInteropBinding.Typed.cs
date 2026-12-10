using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class NetInteropBinding
{
    internal static BirFileDeclaration Apply(BirFileDeclaration file, ReferenceMetadataIndex references, bool preserveKotlinAbi = false)
    {
        int comparisonSite = 0;
        BirGraphValue Walk(BirGraphValue node)
        {
            if (node == null || node is IBirExecutablePayload) return node;
            node.VisitChildSlots(slot => slot.Replace(Walk(slot.Value)));
            if (BindProjectedField(node, references) || preserveKotlinAbi) return node;
            var result = node switch {
                BirCallStatic call when call.ExternalMember.OrDefault()?.ConversionTarget.OrDefault() == true
                    => LowerProjectedConversion(call, references),
                BirCallStatic call when call.ExternalMember.OrDefault()?.PairedMethodKey.HasValue == true
                    => LowerProjectedComparison(call, references, ++comparisonSite),
                BirCallStatic call when !call.ClrAwaitBridge.OrDefault() => LowerCall(new(call), references),
                BirCallInstance call when !call.ClrAwaitBridge.OrDefault() => LowerCall(new(call), references),
                BirFieldGet accessor when accessor.MemberRef.OrDefault()?.Kind.OrDefault() == "propertyAccessor" => new BirPropertyGet {
                    Type = accessor.OwnerType, Static = false, Name = accessor.Name, Member = "accessor",
                    Accessor = accessor.MemberRef.Value.Name, Dispatch = accessor.Dispatch, Recv = accessor.Recv,
                    MemberRef = accessor.MemberRef, AccessorOwner = accessor.AccessorOwner, Volatile = accessor.Volatile,
                    Sig = accessor.Sig, CalleeParams = accessor.CalleeParams,
                    ResolvedMemberParams = accessor.ResolvedMemberParams, Ret = accessor.Ret, Sty = accessor.Sty,
                    ResolvedMemberReturn = accessor.ResolvedMemberReturn.HasValue ? accessor.ResolvedMemberReturn
                        : OptionalField<TypeNode>.Of(BirGraphValue.CopyType(accessor.MemberRef.Value.ReturnType.Value)),
                },
                BirFieldGet field when !field.MemberRef.HasValue => LowerField(field, field.OwnerType, field.Name, field.Recv, default,
                    field.CompanionCall.OrDefault(), field.MemberVisibility.OrDefault(), field.Sty, field.Ret, references),
                BirStaticFieldGet field when !field.FieldRef.HasValue && !field.ObjectValue.OrDefault() => LowerField(field, field.OwnerType, field.Name, default, default,
                    field.CompanionCall.OrDefault(), field.MemberVisibility.OrDefault(), field.Sty, field.Ret, references),
                BirFieldSetExpression field when !field.MemberRef.HasValue => LowerField(field, field.OwnerType, field.Name, field.Recv, field.Value,
                    field.CompanionCall.OrDefault(), field.MemberVisibility.OrDefault(), default, default, references, write: true),
                BirStaticFieldSet field when !field.FieldRef.HasValue => LowerField(field, field.OwnerType, field.Name, default, field.Value,
                    field.CompanionCall.OrDefault(), field.MemberVisibility.OrDefault(), default, default, references, write: true),
                BirSetField field when !field.MemberRef.HasValue => LowerField(field, field.OwnerType, field.Name, field.Recv, field.Value,
                    false, field.MemberVisibility.OrDefault(), default, default, references, write: true),
                BirEventGet handle => LowerEvent(handle, references),
                BirNewSuspendLambda lambda => LowerSuspend(lambda, references),
                _ => node,
            };
            if (!ReferenceEquals(result, node) && result is BirNativeStatic or BirNativeInstance or BirGenericStatic or BirGenericInstance
                or BirPropertySet or BirConstrainedCall)
                result.SourceClrBoundary = true;
            if (!ReferenceEquals(result, node) && result is BirExpressionStatement { Expr.HasValue: true } statement && statement.Expr.Value is BirPropertySet setter)
                setter.SourceClrBoundary = true;
            if (node is BirFunctionDeclaration method && method.Overrides.OrEmpty().Any(o =>
                o.Owner.OrDefault() is TypeNode.Fqn owner && references.ResolveForeignProjectionType(owner) != null))
                method.SourceClrBoundary = true;
            // Classification is consumed even when a genuine Kotlin carrier
            // keeps its ordinary shape. No payload is entered to clear it.
            switch (node)
            {
                case BirCallStatic value: value.CompanionCall = default; break;
                case BirCallInstance value: value.CompanionCall = default; break;
                case BirFieldGet value: value.CompanionCall = default; break;
                case BirStaticFieldGet value: value.CompanionCall = default; break;
                case BirFieldSetExpression value: value.CompanionCall = default; break;
                case BirStaticFieldSet value: value.CompanionCall = default; break;
                case BirEventGet value: value.CompanionCall = default; break;
            }
            return result;
        }
        Walk(file);
        return file;
    }

    sealed class SourceCall
    {
        internal BirGraphNode Node;
        internal OptionalField<TypeNode> Owner, Ret, Sty;
        internal OptionalField<string> Method, Property, NativeMethodKey, DeclarationId;
        internal string Visibility;
        internal bool Static, Companion;
        internal OptionalField<TypeNode[]> Signature, Shapes, ArgumentTypes, TypeArguments;
        internal OptionalField<IBirExpression> Receiver;
        internal OptionalField<IBirExpression[]> Arguments;
        internal OptionalField<bool> Super, Suspend;
        internal OptionalField<CapturedGenericArgument[]> CapturedArguments;
        internal OptionalField<TypeNode> CapturedResult;
        internal OptionalField<BirExternalMemberBinding> ExternalMember;

        internal SourceCall(BirCallStatic call)
        {
            NativeMethodKey = call.NativeMethodKey;
            DeclarationId = call.DeclarationId;
            Node = call; Static = true; Owner = call.OwnerType; Ret = call.Ret; Sty = call.Sty;
            Method = call.Method; Property = call.Prop; Visibility = call.MemberVisibility.OrDefault(); Companion = call.CompanionCall.OrDefault();
            Signature = call.Sig; Shapes = call.ShapeTypes; ArgumentTypes = call.ArgTypes; TypeArguments = call.TypeArgs;
            Arguments = call.Args; Suspend = call.SuspendCall; CapturedArguments = call._capturedGenericArgument; CapturedResult = call._capturedGenericResult;
            ExternalMember = call.ExternalMember;
        }
        internal SourceCall(BirCallInstance call)
        {
            NativeMethodKey = call.NativeMethodKey;
            DeclarationId = call.DeclarationId;
            Node = call; Owner = call.OwnerType; Ret = call.Ret; Sty = call.Sty;
            Method = call.Method; Property = call.Prop; Visibility = call.MemberVisibility.OrDefault(); Companion = call.CompanionCall.OrDefault();
            Signature = call.Sig; Shapes = call.ShapeTypes; ArgumentTypes = call.ArgTypes; TypeArguments = call.TypeArgs;
            Receiver = call.Recv; Arguments = call.Args; Super = call.Super; Suspend = call.SuspendCall;
            CapturedArguments = call._capturedGenericArgument; CapturedResult = call._capturedGenericResult;
            ExternalMember = call.ExternalMember;
        }
        internal void Retain(CallSelection plan)
        {
            switch (Node)
            {
                case BirCallStatic call:
                    call.Method = plan.Method;
                    if (plan.ClearProperty) call.Prop = default;
                    if (plan.Static) call.OwnerType = plan.Owner;
                    break;
                case BirCallInstance call:
                    call.Method = plan.Method;
                    if (plan.ClearProperty) call.Prop = default;
                    if (plan.Static) call.OwnerType = plan.Owner;
                    break;
            }
        }
    }

    static OptionalField<T> ValueOnly<T>(OptionalField<T> value) => value.HasValue ? value : default;
    static OptionalField<SourceTypeVector> ForeignSignature(SourceCall call, bool isStatic)
        => !isStatic && call.Signature.HasValue ? OptionalField<SourceTypeVector>.Of(SourceTypeVector.Create(call.Signature.Value)) : default;
    static void MarkSourceReferenceOperands(IBirExpression[] operands, TypeNode[] signature)
    {
        if (operands.Length == signature.Length)
            for (int i = 0; i < operands.Length; i++)
                if (operands[i] is BirArrayGet indexed && SignatureValueTypes.Of(signature[i]) is TypeNode.ByRef)
                    indexed.SourceClrBoundary = true;
    }

    static BirGraphValue LowerCall(SourceCall call, ReferenceMetadataIndex refs)
    {
        if (call.Arguments.OrDefault() is { } operands && (call.Signature.OrDefault() ?? call.Shapes.OrDefault()) is { } signatureBeforeBinding)
            MarkSourceReferenceOperands(operands, signatureBeforeBinding);
        if (call.ExternalMember.HasValue)
        {
            if (call.Static) BindProjectedStaticFrame(call);
            else if (BindProjectedInstanceFrame(call, refs) is { } constrained) return constrained;
        }
        var args = call.Arguments.OrEmpty();
        var signatures = SelectSignatures(call.ArgumentTypes.OrDefault(), call.Shapes.OrDefault(), call.Signature.OrDefault());
        var plan = SelectCall(refs, call.Owner.OrDefault(), call.Method.OrDefault(), call.Static, call.Companion,
            call.Property.OrDefault(), call.Visibility, args.Length, call.TypeArguments.OrEmpty().Length > 0,
            signatures.Declaration, signatures.Declared, call.DeclarationId.OrDefault(), call.NativeMethodKey.OrDefault());
        if (plan == null) return call.Node;
        if (plan.EnumApi is { } enumApi)
            return ClrMemberResolution.ExactStaticCall(null, refs, enumApi, UnwrapFqn(plan.Owner), args);
        if (plan.Kind == NativeCallKind.Restricted) { call.Retain(plan); return call.Node; }
        var receiver = ValueOnly(call.Receiver);
        if (plan.Kind == NativeCallKind.EnumName)
            return new BirObjectMethod { Method = "ToString", Recv = receiver };
        if (plan.Kind == NativeCallKind.EnumOrdinal)
            return EnumValueLowering.ReferencedOrdinal(receiver.OrDefault(), plan.Owner, refs);
        if (plan.Kind == NativeCallKind.EnumCompare)
            return new BirBinaryOperation { Op = "-",
                Lhs = EnumValueLowering.ReferencedOrdinal(receiver.OrDefault(), plan.Owner, refs),
                Rhs = EnumValueLowering.ReferencedOrdinal(args[0], plan.Owner, refs) };
        var foreign = ForeignSignature(call, plan.Static);
        var sty = ValueOnly(call.Sty);
        var captured = ValueOnly(call.CapturedArguments);
        var capturedResult = ValueOnly(call.CapturedResult);
        var suspend = ValueOnly(call.Suspend);
        var super = ValueOnly(call.Super);
        if (plan.Kind == NativeCallKind.Generic)
        {
            var signature = NormalizeSignature(signatures.Generic, plan.NativeType);
            return plan.Static ? new BirGenericStatic {
                NativeMethodKey = call.NativeMethodKey,
                Type = plan.Owner, Method = plan.Method, TypeArgs = call.TypeArguments, ResolvedMemberParams = signature,
                Ret = ValueOnly(call.Ret), Args = args, Sty = sty, SuspendCall = suspend,
                _capturedGenericArgument = captured, _capturedGenericResult = capturedResult,
            } : new BirGenericInstance {
                NativeMethodKey = call.NativeMethodKey,
                Type = plan.Owner, Method = plan.Method, TypeArgs = call.TypeArguments, ResolvedMemberParams = signature,
                Ret = ValueOnly(call.Ret), Recv = receiver, Args = args, Sty = sty, SuspendCall = suspend, Super = super,
                _capturedGenericArgument = captured, _capturedGenericResult = capturedResult, _foreignDeclarationSignature = foreign,
            };
        }
        if (plan.Kind == NativeCallKind.PropertyGet)
            return new BirPropertyGet { Type = plan.Owner, Name = plan.Method, Static = plan.Static,
                Ret = call.Ret, Recv = plan.Static ? default : receiver, Sty = sty, Super = plan.Static ? default : super,
                _capturedGenericArgument = captured, _capturedGenericResult = capturedResult, _foreignDeclarationSignature = foreign };
        if (plan.Kind == NativeCallKind.PropertySet)
            return new BirPropertySet { Type = plan.Owner, Name = plan.Method, Static = plan.Static,
                Sig = call.Signature,
                Recv = plan.Static ? default : receiver, Value = args.Length == 0 ? default : OptionalField<IBirExpression>.Of(args[0]),
                Sty = sty, Super = plan.Static ? default : super,
                _capturedGenericArgument = captured, _capturedGenericResult = capturedResult, _foreignDeclarationSignature = foreign };
        if (plan.Kind == NativeCallKind.ReceiverAsArgument)
            return new BirNativeStatic { Type = plan.Owner, Method = plan.Method,
                NativeMethodKey = call.NativeMethodKey,
                ArgTypes = new[] { BirGraphValue.CopyType(plan.Owner) }.Concat(signatures.Operator).ToArray(),
                Args = new[] { call.Receiver.OrDefault() }.Concat(args).ToArray(), Ret = call.Ret, Sty = sty, SuspendCall = suspend,
                _capturedGenericArgument = captured, _capturedGenericResult = capturedResult, _foreignDeclarationSignature = foreign };
        var argumentTypes = signatures.Declared;
        OptionalField<TypeNode[]> resolved = call.Signature.HasValue ? NormalizeSignature(call.Signature.Value, plan.NativeType) : default;
        return plan.Static ? new BirNativeStatic {
            NativeMethodKey = call.NativeMethodKey,
            Type = plan.Owner, Method = plan.Method, ArgTypes = argumentTypes, ResolvedMemberParams = resolved,
            Ret = call.Ret, Args = args, Sty = sty, SuspendCall = suspend,
            _capturedGenericArgument = captured, _capturedGenericResult = capturedResult,
        } : new BirNativeInstance {
            NativeMethodKey = call.NativeMethodKey,
            Type = plan.Owner, Method = plan.Method, ArgTypes = argumentTypes, ResolvedMemberParams = resolved,
            Ret = call.Ret, Recv = receiver, Args = args, Sty = sty, SuspendCall = suspend, Super = super,
            _capturedGenericArgument = captured, _capturedGenericResult = capturedResult, _foreignDeclarationSignature = foreign,
        };
    }

    static BirGraphValue LowerField(BirGraphNode field, OptionalField<TypeNode> owner, OptionalField<string> name,
        OptionalField<IBirExpression> receiver, OptionalField<IBirExpression> value, bool companion,
        string visibility, OptionalField<TypeNode> sty, OptionalField<TypeNode> ret, ReferenceMetadataIndex refs, bool write = false)
    {
        if (UnwrapFqn(owner.OrDefault()) is { Assembly: not null } scoped && refs.ResolveForeignProjectionType(scoped) != null)
            throw new InvalidOperationException($"Projected CLR field '{scoped.Name}.{name.OrDefault()}' has no selected declaration");
        var plan = SelectField(refs, owner.OrDefault(), name.OrDefault(), null, companion, visibility);
        if (plan == null) return field;
        if (plan.EnumEntry is { } entry)
        {
            if (write) throw new InvalidOperationException("A rich enum entry is not writable");
            return new BirStaticFieldGet { OwnerType = plan.Owner, Name = entry.Name, Sty = ValueOnly(sty),
                Ret = ret.HasValue ? ret : BirGraphValue.CopyType(plan.Owner),
                FieldRef = BirMemberReference.FromPhysical(refs.RichEnumFieldReference(entry)) };
        }
        if (plan.Restricted)
        {
            switch (field)
            {
                case BirFieldGet node: node.Name = plan.Name; if (plan.Static) node.OwnerType = plan.Owner; break;
                case BirStaticFieldGet node: node.Name = plan.Name; if (plan.Static) node.OwnerType = plan.Owner; break;
                case BirFieldSetExpression node: node.Name = plan.Name; if (plan.Static) node.OwnerType = plan.Owner; break;
                case BirStaticFieldSet node: node.Name = plan.Name; if (plan.Static) node.OwnerType = plan.Owner; break;
                case BirSetField node: node.Name = plan.Name; if (plan.Static) node.OwnerType = plan.Owner; break;
            }
            return field;
        }
        var recv = plan.Static ? default : ValueOnly(receiver);
        if (!write) return new BirPropertyGet { Type = plan.Owner, Name = plan.Name, Static = plan.Static,
            Recv = recv, Sty = ValueOnly(sty), Ret = ValueOnly(ret) };
        var lowered = new BirPropertySet { Type = plan.Owner, Name = plan.Name, Static = plan.Static, Recv = recv, Value = value };
        return field is IBirStatement ? new BirExpressionStatement { Expr = lowered } : lowered;
    }

    static BirGraphValue LowerEvent(BirEventGet handle, ReferenceMetadataIndex refs)
    {
        if (handle.NativeEvent.HasValue)
        {
            var selection = handle.NativeEvent.Value;
            var instance = DotKt.Toolchain.RawSignatureTypeProvider<object>.MethodKeyIsInstance(selection.AddKey.Value);
            if (instance != DotKt.Toolchain.RawSignatureTypeProvider<object>.MethodKeyIsInstance(selection.RemoveKey.Value))
                throw new InvalidOperationException("bir2cir: selected CLR event accessors disagree about staticness");
            handle.Static = !instance;
            if (!instance)
            {
                handle.Recv = default;
                // A receiverless foreign generic retains the existing static
                // construction policy, but only on the selected definition.
                if (handle.Type.OrDefault() is TypeNode.Fqn { DeclarationAssembly: not null } owner)
                    handle.Type = CloseStaticOwner(owner, ClrMemberResolution.ResolveOwnerType(owner, refs));
            }
        }
        else if (handle.CompanionCall.OrDefault())
        {
            handle.Static = CompanionEventStatic(refs, handle.Type.OrDefault());
            if (handle.Static.Value) handle.Recv = default;
        }
        return handle;
    }

    static BirGraphValue LowerSuspend(BirNewSuspendLambda lambda, ReferenceMetadataIndex refs)
    {
        if (lambda.ExternalCompanionOwner.HasValue)
        {
            var owner = lambda.ExternalCompanionOwner.Value;
            lambda.ExternalCompanionOwner = default;
            ValidateSuspendCompanion(refs, owner);
        }
        return lambda;
    }
}
