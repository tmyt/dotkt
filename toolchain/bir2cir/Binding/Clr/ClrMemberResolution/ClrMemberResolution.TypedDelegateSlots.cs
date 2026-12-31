using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ClrMemberResolution
{
    // The final construction owner runs after all member/interface resolution.
    // Pending owning slots are captured before appending adapter declarations:
    // newly authored adapters are final, not additional materialization inputs.
    public static void MaterializeDelegateSlots(PhysicalDelegateDeclarations declarations, BirFileDeclaration document, ReferenceMetadataIndex refs,
        IReadOnlySet<string> localTypes, Func<BirStaticFieldGet> unitValue, IReadOnlyDictionary<string, string> localCarriers = null, bool metadataBuild = false)
    {
        localTypes = localTypes ?? new HashSet<string>();
        var adapters = new TypedPhysicalDelegateAdapter(localTypes, refs, unitValue, declarations);
        var pending = new List<BirGraphSlot>();
        Collect(document);
        foreach (var slot in pending)
        {
            var original = slot.Read();
            var replacement = Materialize(localTypes, original, document, refs, adapters, localCarriers, metadataBuild);
            if (!ReferenceEquals(original, replacement)) slot.Replace(replacement);
        }

        void Collect(BirGraphValue value)
        {
            if (value is IBirExecutablePayload) return;
            value.VisitChildSlots(slot => {
                var child = slot.Read();
                Collect(child);
                if (child is BirSamConversion || Construction(child)?.Slot.IsPresent == true)
                    pending.Add(slot);
            });
        }
    }

    static BirGraphValue Materialize(IReadOnlySet<string> bindingLocalTypes, BirGraphValue value, BirFileDeclaration document,
        ReferenceMetadataIndex refs, TypedPhysicalDelegateAdapter adapters, IReadOnlyDictionary<string, string> localCarriers, bool metadataBuild)
    {
        if (value is BirSamConversion conversion)
        {
            if (conversion.Type.OrDefault() is not TypeNode.Fqn slot) return conversion;
            if (conversion.KotlinSourceView && conversion.FuncType.OrDefault() is TypeNode.Fqn stored
                && refs.CompilerRuntimePhysicalDeclaration(BirTypeLowering.WideFunction) is { } carrier
                && refs.SameNominalTypeDefinition(stored, carrier))
            {
                // The conversion already selects this CLR TypeDef. Read its
                // exact rows once and close the signature from that Invoke link.
                var invoke = PhysicalDelegateMember(bindingLocalTypes, refs, slot, constructor: false);
                var constructor = PhysicalDelegateMember(bindingLocalTypes, refs, slot, constructor: true);
                var ownerArguments = ((TypeNode.Fqn)invoke.DeclaringType.Value).Args ?? [];
                TypeNode Close(TypeNode type) => CloseDelegateArgumentSlot(type, ownerArguments, []);
                var shape = new TypeNode.Fn(false, Close(invoke.ReturnType.Value), invoke.ParameterTypes.Value.Select(Close).ToArray());
                var runtime = refs.CompilerRuntimeInstanceSlot(BirTypeLowering.WideFunction, "Invoke", 1).Reference
                    ?? throw new InvalidOperationException("Wide SAM conversion requires the linked Kotlin vector Invoke slot");
                var vectorInvoke = BirMemberReference.FromPhysical(ClrMemberReferences.MethodOnPhysicalOwner(
                    refs, bindingLocalTypes, runtime, runtime.DeclaringType, []));
                return (BirGraphValue)adapters.AdaptWideFunctionView(document, conversion.E.Value, carrier,
                    slot, constructor, shape, vectorInvoke, nativeExport: !metadataBuild);
            }
            if (conversion.FuncType.OrDefault() is not TypeNode.Fn function
                || PhysicalFunctionShape(refs, slot, includeNominal: true) is not TypeNode.Fn signature)
                throw new InvalidOperationException("CLR delegate SAM conversion has no physical Invoke signature");
            // A function-bounded source TV is a generic value, so the declared
            // function view is crossed explicitly before natural delegate storage.
            var captured = new BirCast { Type = function, E = conversion.E };
            if (!metadataBuild && conversion.KotlinSourceView)
            {
                // SAM construction and late value-flow conversion publish the
                // same CLR view of the evaluated Kotlin delegate. In particular
                // re-creating a selected reference can remove its native handler.
                // Its lowered CLR family no longer describes its source origin.
                var selected = conversion.SourceFunctionResult is { } functionResult ? function with { Ret = functionResult } : function;
                return (BirGraphValue)adapters.AdaptFunctionView(document, captured, selected, slot, function, nativeExport: true);
            }
            return Adapt(captured, slot, ReturnedFunctionPlan(refs, conversion.SourceFunctionResult, function, signature)
                ?? BoxedDelegateAdapterPlan(function, signature, refs) with {
                PublishReturn = TypedPhysicalValueCoercion.MayHoldArray(signature.Ret, refs) }, alwaysArguments: true);
        }

        var construction = Construction(value);
        if (construction == null) return value;
        var target = construction.Slot.OrDefault() as TypeNode.Fqn;
        construction.Clear();
        if (target == null || construction.Natural is not TypeNode.Fn natural) return value;
        var naturalDelegate = BirTypeLowering.SelectedDelegateCarrier(natural, refs);
        if (naturalDelegate == null) return value;
        // Metadata keeps declaration arrays; native-result publication belongs
        // to the runtime representation, just like the later value-flow pass.
        if (!metadataBuild && value.SourceClrBoundary && PhysicalFunctionShape(refs, target, includeNominal: true) is { } callback
            && TypedPhysicalValueCoercion.MayHoldArray(callback.Ret, refs)
            && TypedPhysicalValueCoercion.MayHoldArray(natural.Ret, refs))
            return Adapt((IBirExpression)value, target,
                BoxedDelegateAdapterPlan(natural, callback, refs) with { PublishReturn = true }, alwaysArguments: true);
        if (SameDelegate(naturalDelegate, target, refs))
        {
            // The selected metadata parameter owns this exact final slot.
            if (metadataBuild)
            {
                construction.SetType(target);
                construction.SetConstructor(DelegateConstructorReference(bindingLocalTypes, refs, target));
            }
            return value;
        }
        if (ClrDeclarationMatching.IsVoidNode(natural.Ret) && SlotInvokeReturn(refs, target) is TypeNode result && !ClrDeclarationMatching.IsVoidNode(result))
            return Adapt((IBirExpression)value, target, KotlinBoundary(VoidDelegateAdapterPlan(refs, localCarriers, natural, target, result),
                PhysicalFunctionShape(refs, target, includeNominal: true)), alwaysArguments: false);
        if (PhysicalFunctionShape(refs, target, includeNominal: true) is TypeNode.Fn signatureType
            && NeedsSlotAdapter(refs, localCarriers, natural, signatureType))
            return Adapt((IBirExpression)value, target, KotlinBoundary(
                ReturnedFunctionPlan(refs, value.SourceFunctionResult, natural, signatureType)
                    ?? BoxedDelegateAdapterPlan(natural, signatureType, refs), signatureType), alwaysArguments: true);

        DelegateAdapterPlan KotlinBoundary(DelegateAdapterPlan plan, TypeNode.Fn signature) => !metadataBuild && !value.SourceClrBoundary
            ? plan with { UnsignedArrayBoundary = SelectUnsignedArrayCallbackBoundary(refs, value.UnsignedArrayCallable, natural, signature) }
            : plan;

        // Only the constructor binding follows this retarget operation. Target
        // method/Invoke facts already selected for the natural callable stay intact.
        construction.SetType(target);
        construction.SetConstructor(DelegateConstructorReference(bindingLocalTypes, refs, target));
        return value;

        BirNewClosure Adapt(IBirExpression captured, TypeNode.Fqn slot, DelegateAdapterPlan plan, bool alwaysArguments)
        {
            var adapter = adapters.AdapterClass(document, plan);
            var closure = new BirNewClosure {
                ClosureType = new TypeNode.Fqn(adapter.Name.Value), Method = "invoke",
                LocalMethodDefinition = adapter.ClosureInvokeDefinition,
                Captures = new[] { captured }, FuncType = slot,
                DelegateCtorRef = DelegateConstructorReference(bindingLocalTypes, refs, slot),
            };
            if (alwaysArguments || plan.Parameters != null || plan.Arguments.Length != 0)
                closure.TypeArgs = plan.Arguments.ToArray();
            return closure;
        }
    }

    // The supported construction variants expose the same authored fact, but
    // their member bindings remain their own typed properties, never a key bag.
    sealed record DelegateConstruction(OptionalField<TypeNode> Slot, TypeNode Natural,
        Action Clear, Action<TypeNode> SetType, Action<BirMemberReference> SetConstructor);

    static DelegateConstruction Construction(BirGraphValue node) => node switch {
        BirNewClosure n => new(n.DotktDelegateSlot, n.FuncType.OrDefault(),
            () => n.DotktDelegateSlot = default, t => n.FuncType = t, c => n.DelegateCtorRef = c),
        BirNewDelegate n => new(n.DotktDelegateSlot, n.FuncType.OrDefault(),
            () => n.DotktDelegateSlot = default, t => n.FuncType = t, c => n.DelegateCtorRef = c),
        BirNewBoundDelegate n => new(n.DotktDelegateSlot, n.FuncType.OrDefault(),
            () => n.DotktDelegateSlot = default, t => n.FuncType = t, c => n.DelegateCtorRef = c),
        BirBoundClrDelegate n => new(n.DotktDelegateSlot, n.FuncType.OrDefault(),
            () => n.DotktDelegateSlot = default, t => n.FuncType = t, c => n.DelegateCtorRef = c),
        BirClrStaticDelegate n => new(n.DotktDelegateSlot, n.FuncType.OrDefault(),
            () => n.DotktDelegateSlot = default, t => n.FuncType = t, c => n.DelegateCtorRef = c),
        _ => null,
    };
}
