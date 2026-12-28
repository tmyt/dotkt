using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class KotlinOverrideSlotBridge
{
    // Task and cold materializations share this adapter's original body selection.
    // Distinct adapter groups retain reference identity even when they forward to the same body.
    internal sealed class OverrideAdapterOrigin(string declaration)
    {
        internal string SourceDeclaration { get; } = SourceDeclarationId(declaration);
        internal (string SourceId, string Role)? HostedDefinition { get; init; }
        // The covariant producer proves this body passes the physical method
        // arguments directly to the selected virtual declaration.
        internal MethodDefinitionIdentity DirectCovariantTarget { get; init; }
    }

    static TypeNode.Fqn NativeCursorResult(TypeNode original, TypeNode actual, TypeNode required,
        ValueTypeOracle isValue, ReferenceMetadataIndex refs)
    {
        if (refs == null || required is not TypeNode.Fqn { Args.Length: 1 } cursor
            || ReferenceMetadataIndex.BareOwnerFqn(cursor.Name) != "System.Collections.Generic.IEnumerator"
            || original is not TypeNode.Fqn source || !LowersToObject(actual, refs)
            || !AliasVarianceRepresentation.RequiresErasure(source, refs)) return null;
        var bound = BirTypeLowering.LowerPhysicalType(source, new BirTypeLowering.PhysicalTypeContext(refs, isValue: isValue), typeArg: false);
        // The selected MethodDef states a scoped native return. The Kotlin
        // alias can supply the same TypeDef without a scope on its lowered
        // spelling. Compare the definitions, not those two spellings.
        return ClrMemberResolution.MethodImplComparisonType(bound, refs)
            == ClrMemberResolution.MethodImplComparisonType(required, refs) ? cursor : null;
    }

    static ForwardingTarget OwnTarget(IBirTypeDeclaration owner, BirFunctionDeclaration implementation)
    {
        var args = Enumerable.Range(0, TypeParameterFrame.Count(owner)).Select(i => (TypeNode)new TypeNode.Tv("type", i)).ToArray();
        return ForwardingTarget.Local(new TypeNode.Fqn(owner.Name.Value, args.Length == 0 ? null : args),
            implementation, implementation.Name.Value);
    }

    static BirFunctionDeclaration BuildBridgeSource(IBirTypeDeclaration owner,
        BirFunctionDeclaration implementation, TypeNode[] parameters, TypeNode result, string name,
        ValueTypeOracle isValue, ReferenceMetadataIndex refs, bool unitValueReturn = false,
        bool physicalImplementation = false, Action nativeCursor = null) => BuildBridgeSource(owner, SelectedMethodHeader.FromSource(implementation),
            OwnTarget(owner, implementation), parameters, result, name, isValue, refs, true, unitValueReturn, physicalImplementation, nativeCursor: nativeCursor);

    internal static BirFunctionDeclaration BuildBridgeSource(IBirTypeDeclaration owner,
        SelectedInheritedSourceMethod selected, TypeNode[] parameters, TypeNode result, string name,
        ValueTypeOracle isValue, ReferenceMetadataIndex refs, bool virtualCall = true, bool unitValueReturn = false,
        bool physicalImplementation = false, Action nativeCursor = null) => BuildBridgeSource(owner, selected.Method,
            selected.Target, parameters, result, name, isValue, refs, virtualCall,
            unitValueReturn, physicalImplementation, selected.DeclarationSignature, nativeCursor);

    static BirFunctionDeclaration BuildBridgeSource(IBirTypeDeclaration owner, SelectedMethodHeader implementation,
        ForwardingTarget target, TypeNode[] parameters, TypeNode result, string name, ValueTypeOracle isValue, ReferenceMetadataIndex refs,
        bool virtualCall = true, bool unitValueReturn = false, bool physicalImplementation = false,
        TypeNode[] declarationSignature = null, Action nativeCursor = null)
    {
        var declared = implementation.Params.OrEmpty();
        var bridgeParameters = new BirParameter[parameters.Length];
        var arguments = new IBirExpression[parameters.Length];
        for (var index = 0; index < parameters.Length; index++)
        {
            var parameter = declared[index];
            var parameterName = parameter.Name.OrDefault() ?? "p" + index;
            var physical = parameter.Type.OrDefault();
            var bridge = new BirParameter { Name = parameterName, Type = BirGraphValue.CopyType(parameters[index]) };
            // The selected slot owns the emitted signature. Its custom modifiers
            // do not change the value (or managed-reference location) forwarded.
            var incoming = SignatureValueTypes.Of(parameters[index]);
            IBirExpression argument = new BirLocal { Binding = bridge.Binding };
            if (physical != null && !SignatureValueTypes.Of(physical).Equals(incoming))
            {
                bridge.NullableGeneric = BirGraphValue.CopyType(physical);
                var shape = physical is TypeNode.Nullable ? new TypeNode.Nullable(incoming) : incoming;
                if (NullableFlags.ComputeValues(shape, isValue) is { } flags) bridge.NullableFlags = flags;
                argument = (IsNullableValueSlot(incoming, physical, refs, isValue, returnPosition: false)
                    && physical is TypeNode.Nullable nullable
                    ? new BirNullableWrap { Elem = BirGraphValue.CopyType(nullable.Of), E = OptionalField<IBirExpression>.Of(argument),
                        _physicalDeclarationSignature = physicalImplementation }
                    : new BirCast { Type = BirGraphValue.CopyType(physical), E = OptionalField<IBirExpression>.Of(argument),
                        _physicalDeclarationSignature = physicalImplementation });
            }
            bridgeParameters[index] = bridge;
            arguments[index] = argument;
        }
        var implementationReturn = implementation.Ret.OrDefault();
        var call = target.Call(declared.Select(parameter => BirGraphValue.CopyType(parameter.Type.OrDefault())).ToArray(),
            arguments, BirGraphValue.CopyType(implementationReturn), virtualCall);
        call._physicalDeclarationSignature = physicalImplementation;
        call.CalleeParams = (declarationSignature ?? declared.Select(parameter => FunctionSignatureIdentity.SignatureType(
            parameter.Type.OrDefault(), parameter.FunctionSignatureType.OrDefault())).ToArray()).Select(BirGraphValue.CopyType).ToArray();
        call.Sty = BirGraphValue.CopyType(implementationReturn);
        call.DynRet = BirGraphValue.CopyType(implementationReturn);
        var suspend = implementation.Mods.OrDefault()?.Suspend.OrDefault() == true;
        if (suspend) call.SuspendCall = true;
        var arity = implementation.TypeParams.OrEmpty().Length;
        if (arity > 0)
            call.TypeArgs = Enumerable.Range(0, arity).Select(index => (TypeNode)new TypeNode.Tv("method", index)).ToArray();
        var carried = false;
        IBirStatement statement;
        if (IsVoid(result) && !unitValueReturn) statement = new BirExpressionStatement { Expr = call };
        else
        {
            IBirExpression returned = call;
            if (implementationReturn != null && !implementationReturn.Equals(result))
            {
                returned = nativeCursor != null && NativeCursorResult(implementation.RetKotlinType.OrDefault(),
                    implementationReturn, result, isValue, refs) is { } cursor
                    ? ReverseEnumeratorBridgeSynthesis.AdaptNativeCursor(returned, cursor, nativeCursor, refs)
                    : IsNullableValueSlot(result, implementationReturn, refs, isValue, returnPosition: true)
                    && implementationReturn is TypeNode.Nullable nullable
                    ? new BirNullableValue { Elem = BirGraphValue.CopyType(nullable.Of), E = OptionalField<IBirExpression>.Of(returned),
                        _physicalDeclarationSignature = physicalImplementation }
                    : new BirCast { Type = BirGraphValue.CopyType(result), E = OptionalField<IBirExpression>.Of(returned),
                        _physicalDeclarationSignature = physicalImplementation };
                carried = true;
            }
            statement = new BirReturn { Value = OptionalField<IBirExpression>.Of(returned) };
        }
        var method = new BirFunctionDeclaration {
            Name = name, Static = false, Override = false, Virtual = true, Abstract = false,
            Vis = "private", Params = bridgeParameters, Ret = BirGraphValue.CopyType(result), Body = new[] { statement },
            Attrs = Array.Empty<BirAttribute>(), Generated = true, PhysicalSlotBridge = true,
            OverrideAdapterGroup = new OverrideAdapterOrigin(call.DeclarationId.OrDefault()) {
                HostedDefinition = HostedDefinitionOrigins.SelectedSource(implementation.Source, target.DeclarationId) is { } origin
                    ? (origin, "OverrideBridge") : null,
            },
            ClrInterfaceImpls = Array.Empty<BirMethodImpl>(), ClrBaseImpls = Array.Empty<BirMethodImpl>(),
        };
        // A final physical bridge implements the selected signature. Keep both the
        // entry point and its forwarding conversions in that frame, including DIM repairs.
        if (physicalImplementation) method._physicalDeclarationSignature = true;
        if (owner.Kind.OrDefault() == "interface") method.ClrInterfaceSlotBridge = true;
        if (unitValueReturn) method.DotktValueReturn = true;
        if (suspend)
        {
            method.Mods = new BirModifiers { Suspend = true };
            method.SuspendRet = BirGraphValue.CopyType(result);
            method.SuspendResult = BirGraphValue.CopyType(implementation.SuspendResult.OrDefault()
                ?? throw new InvalidOperationException("suspend slot bridge source has no logical result"));
        }
        if (carried && implementationReturn != null)
        {
            method.NullableGenericRet = BirGraphValue.CopyType(implementationReturn);
            var shape = implementationReturn is TypeNode.Nullable ? new TypeNode.Nullable(result) : result;
            if (NullableFlags.ComputeValues(shape, isValue) is { } flags) method.RetNullableFlags = flags;
        }
        if (implementation.TypeParams.HasValue)
            method.TypeParams = implementation.TypeParams.Value.Select(parameter => (BirTypeParameter)parameter.DeepClone()).ToArray();
        return MaterializedExecutable.NormalizeSource(method);
    }
}
