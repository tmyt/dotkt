using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class FunctionValueRepresentation
{
    // Declaration records and child vectors retain their actual identity. Only
    // a value-producing invocation needs a new owning expression around it.
    public static BirGraphValue Apply(BirGraphValue root, ValueTypeOracle isByRefLike, ReferenceMetadataIndex refs = null)
    {
        FunctionSignatureIdentity.Capture(root);
        if (refs != null) LowerWideValueEdges(root, refs);
        return WalkSource(root, isByRefLike, refs);
    }

    static BirGraphValue WalkSource(BirGraphValue node, ValueTypeOracle isByRefLike, ReferenceMetadataIndex refs)
    {
        if (node is IBirExecutablePayload) return node;
        CaptureCallSignature(node);
        if (node is BirSamConversion or BirNewClosure or BirNewDelegate or BirNewBoundDelegate or BirBoundClrDelegate or BirClrStaticDelegate
            && node.FunctionTypeStamp is TypeNode.Fn functionType)
        {
            if (node is BirSamConversion sam && functionType.Clr == null)
                sam.KotlinSourceView = true;
            node.SourceFunctionResult = ClrMemberResolution.ReturnedFunctionType(functionType);
            if (functionType.Ret is TypeNode.Fqn { Args: null } result)
                node.ClosedCallbackResult ??= result;
            if (refs != null && functionType is { Suspend: false, Clr: null } && node.UnsignedArrayCallable == null)
            {
                var resultView = refs.UnsignedView(functionType.Ret);
                var parameterViews = functionType.DelegateParams.Select(refs.UnsignedView).ToArray();
                if (resultView != null || parameterViews.Any(view => view != null))
                    node.UnsignedArrayCallable = new(resultView, parameterViews);
            }
        }
        else if (node is IBirExpression && ClrMemberResolution.FunctionTypeOf(node.ResultTypeStamp) is {} produced
            && ClrMemberResolution.ReturnedFunctionType(produced) is { Suspend: false })
            node.ProjectedFunctionResult = ProjectedCallableShape(produced);
        var invocationResult = node is BirDelegateInvoke { FuncType.HasValue: true } invoke
            && invoke.FuncType.Value is TypeNode.Fn { Suspend: false, Clr: null } function
                ? function.Ret : null;
        var declaredDelegate = node.HasDeclaredDelegateSlot;
        // A native declaration is not Kotlin function-value storage. Its open
        // parameter types are still needed for exact member selection.
        var nativeMethod = node.SourceClrBoundary && node is BirNativeStatic or BirNativeInstance or BirGenericStatic or BirGenericInstance;
        node.RewriteOwnTypeFieldsInPlace((field, _, type) =>
            PreserveField(field) || field == "funcType" && declaredDelegate ||
            field == "resolvedMemberParams" && nativeMethod ? type : RepresentType(type, isByRefLike));
        node.VisitOwnChildSlots((field, _, slot) => {
            if (PreserveField(field)) return;
            var child = slot.Value;
            var replacement = WalkSource(child, isByRefLike, refs);
            if (!ReferenceEquals(child, replacement)) slot.Replace(replacement);
        });
        // Do not visit this freshly-created cast again in this pass. Its inner
        // invocation is the same evaluated occurrence, not a duplicated call.
        if (invocationResult == null) return refs == null ? node : LowerWideTypeOperation(node, refs);
        if (node is BirDelegateInvoke wide && BirTypeLowering.IsWideFunction(wide.FuncType.Value))
        {
            var slot = refs.CompilerRuntimeInstanceSlot(BirTypeLowering.WideFunction, "Invoke", 1);
            node = slot.Call(wide.Recv.Value, [new TypeNode.Array(Object)],
                [new BirNewArray { Elem = Object, Elems = wide.Args }], Object);
        }
        return RestoreFunctionSlot((IBirExpression)node, RepresentType(invocationResult, isByRefLike), refs);
    }

    internal static BirGraphValue RestoreFunctionSlot(IBirExpression value, TypeNode type, ReferenceMetadataIndex refs)
    {
        var restoration = new BirCast {
            Type = type,
            _exactBridgeCast = true, FunctionValueRestoration = true,
            E = OptionalField<IBirExpression>.Of(value),
        };
        return refs == null ? restoration : LowerWideTypeOperation(restoration, refs);
    }

    // Keep only which Invoke results are Kotlin functions, not a generic frame
    // that will become invalid if the producing expression moves into a machine.
    // Concrete slots (including byref-like slots) come from the bound CLR member.
    static TypeNode.Fn ProjectedCallableShape(TypeNode type)
    {
        if (ClrMemberResolution.FunctionTypeOf(type) is not { Suspend: false } fn) return null;
        return new(false, (TypeNode)ProjectedCallableShape(fn.Ret) ?? Object,
            Enumerable.Repeat(Object, fn.DelegateParams.Length).ToArray());
    }

    static bool PreserveField(string field) => field is
        DeclarationIdentityBinding.SemanticSignatureKey or FunctionSignatureIdentity.Key or FunctionSignatureIdentity.CallKey
        or "memberSignature" or "delegationSig" or "inheritedClassMethods" or "attrs" or "retAttrs";

    static void CaptureCallSignature(BirGraphValue node)
    {
        void Capture(OptionalField<TypeNode[]> signature, OptionalField<TypeNode[]> previous,
            Action<OptionalField<TypeNode[]>> assign)
        {
            if (!previous.HasValue && signature.HasValue && signature.Value.Any(ContainsOrdinaryFunction))
                assign(signature.Value.Select(BirGraphValue.CopyType).ToArray());
        }
        switch (node)
        {
            case BirCallStatic call: Capture(call.Sig, call.FunctionCallSignature, value => call.FunctionCallSignature = value); break;
            case BirCallInstance call: Capture(call.Sig, call.FunctionCallSignature, value => call.FunctionCallSignature = value); break;
            case BirConstrainedCall call: Capture(call.Sig, call.FunctionCallSignature, value => call.FunctionCallSignature = value); break;
        }
    }
}
