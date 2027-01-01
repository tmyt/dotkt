using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

sealed partial class ClrGenericScalarFacades
{
    sealed record CompanionMethods(SelectedMethod Marker, SelectedMethod Wrapper, int ReceiverArity);

    static IReadOnlyDictionary<string, CompanionMethods> CompanionSignatures(IReadOnlyList<SelectedMethod> methods,
        IReadOnlyList<CompanionExtensionBinding.StaticMethodPair> staticExtensions)
    {
        var definitions = staticExtensions.SelectMany(pair => pair.Wrapper == null ? new[] { pair.Signature }
            : new[] { pair.Signature, pair.Wrapper }).ToHashSet();
        var signatures = methods.Where(row => row.Method.LocalMethodDefinition is { } identity && definitions.Contains(identity))
            .ToDictionary(row => row.Method.LocalMethodDefinition);
        return staticExtensions.ToDictionary(pair => pair.ImplementationId, pair => new CompanionMethods(
            signatures[pair.Signature], pair.Wrapper == null ? null : signatures[pair.Wrapper], pair.ReceiverArity), StringComparer.Ordinal);
    }

    static void ApplyCompanionSignature(BirFunctionDeclaration signature, BirFunctionDeclaration implementation)
    {
        // Keep the actual marker declaration and its group, marker attribute,
        // signature-only body, allocation identity, and selected MethodDef.
        var fresh = ExecutableLocalBindings.Instantiate(new BirFunctionDeclaration {
            Params = implementation.Params, Ret = implementation.Ret,
            RetNullableFlags = implementation.RetNullableFlags, TypeParams = implementation.TypeParams,
        });
        signature.Params = fresh.Params;
        signature.Ret = fresh.Ret;
        signature.RetNullableFlags = fresh.RetNullableFlags;
        signature.TypeParams = fresh.TypeParams;
    }

    static void SelectCompanionCore(BirCallStatic call, SelectedMethod core)
    {
        call.Method = core.Name;
        // These are the selected MethodDef's open slots, not the enclosing
        // wrapper's flattened binders. Its TypeArgs instantiate them once.
        var signature = core.Method.Params.OrEmpty().Select(FunctionSignatureIdentity.SignatureType).ToArray();
        call.Sig = signature;
        call.CalleeParams = signature;
        call.CalleeRet = core.Method.Ret;
    }

    static BirFunctionDeclaration RebaseCompanionWrapper(CompanionMethods companion, SelectedMethod core, FacadeDraft draft)
    {
        if (draft.Forwarder is BirCallStatic call) SelectCompanionCore(call, core);
        var wrapper = ExecutableLocalBindings.Instantiate(draft.Method);
        wrapper.Name = companion.Wrapper.Name;
        var ownArity = wrapper.TypeParams.OrEmpty().Length;
        var receiver = Enumerable.Range(0, companion.ReceiverArity).Select(i => (TypeNode)new TypeNode.Tv("method", i)).ToArray();
        var own = Enumerable.Range(companion.ReceiverArity, ownArity).Select(i => (TypeNode)new TypeNode.Tv("method", i)).ToArray();
        TypedExecutableFrames.SubstituteInPlace(wrapper, own, ownArity, receiver);
        wrapper.TypeParams = companion.Wrapper.Method.TypeParams.OrEmpty().Take(companion.ReceiverArity)
            .Concat(wrapper.TypeParams.OrEmpty()).ToArray();
        return wrapper;
    }

    static void PublishCompanionWrapper(CompanionMethods companion, BirFunctionDeclaration signature, BirFunctionDeclaration draft)
    {
        var marker = companion.Marker.Method;
        ApplyCompanionSignature(marker, signature);
        marker.Attrs = marker.Attrs.OrEmpty().Concat(SurfaceAttributes(signature.Attrs).OrEmpty()).ToArray();
        marker.RetAttrs = SurfaceAttributes(signature.RetAttrs);

        // Replace the shape/body of the already admitted MethodDefs. The marker
        // keeps its marker attribute and neither row loses its physical identity.
        var wrapper = companion.Wrapper.Method;
        wrapper.Params = draft.Params;
        wrapper.Ret = draft.Ret;
        wrapper.RetNullableFlags = draft.RetNullableFlags;
        wrapper.TypeParams = draft.TypeParams;
        wrapper.Attrs = draft.Attrs;
        wrapper.RetAttrs = draft.RetAttrs;
        wrapper.Body = draft.Body;
        wrapper.SourceClrBoundary = true;
    }
}
