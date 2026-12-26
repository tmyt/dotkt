using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

sealed partial class InlineExpansion
{
    InlineMaterialization MaterializeSuspendCarrier(BirInlineLambda carrier, TypeNode.Fn function,
        BirValueBlock work, List<IBirStatement> prefixStatements)
    {
        var identity = Pass.NextSpliceIdentity();
        var invoke = CarrierInvokeBody(work, function.Ret);
        if (HasNonAppLocalDelegate(invoke)) return InlineMaterialization.Refused("MSC:non-applocal-delegate");
        var parameters = carrier.Params.OrEmpty();
        var captures = new List<BirCaptureDescriptor>();
        var values = new List<IBirExpression>();
        var storageNames = new HashSet<string>(parameters.Select(parameter => parameter.Name.OrDefault()), StringComparer.Ordinal);
        var renames = new Dictionary<BirLocalBinding, IBirExpression>();
        var outerCaptured = false;
        foreach (var capture in carrier.Captures.OrEmpty())
        {
            if (!capture.Type.HasValue) return InlineMaterialization.Refused("MSC:capture-no-type");
            var name = capture.Name.OrDefault() ?? "capture";
            var type = capture.Type.Value;
            var outer = DispatchCapture(capture);
            if (outer)
            {
                if (outerCaptured) return InlineMaterialization.Refused("MSC:duplicate-outer-capture");
                outerCaptured = true;
            }
            var storage = CaptureFieldName(storageNames, outer ? "cap$__outer" : "cap$" + name);
            var descriptor = new BirCaptureDescriptor { Name = storage, Type = type };
            if (!outer) descriptor.Binding = new BirLocalBinding();
            if (!outer && capture.SharedCellType.HasValue)
            {
                descriptor.Type = capture.SharedCellType;
                var selected = RequestBox(capture, capture.Value.Value, descriptor, capture.SharedCellType.Value, type);
                invoke = (BirValueBlock)BoxVarInBody(invoke, capture.Binding.Value, capture.SharedCellType.Value, type, selected);
            }
            if (outer) descriptor.Outer = true;
            captures.Add(descriptor);
            if (!outer) renames.Add(capture.Binding.Value, new BirLocal { Binding = descriptor.Binding });
            values.Add(Copy(capture.Value.Value));
        }
        if (renames.Count != 0) invoke = (BirValueBlock)RewriteLocalRefs(invoke, renames);

        var captureBindings = captures.Where(value => value.Binding.HasValue).Select(value => value.Binding.Value).ToHashSet();
        var written = new HashSet<BirLocalBinding>();
        CollectWrittenCaptures(invoke, captureBindings, written);
        if (written.Count != 0) return InlineMaterialization.Refused("MSC:written-capture");

        var invokeParameters = parameters.Select(value => (BirLambdaParameter)value.DeepClone()).ToArray();
        var returnType = function.Ret ?? new TypeNode.Fqn("kotlin.Unit");
        var keys = new SortedSet<(string scope, int i)>();
        CollectTvKeys(invoke, keys);
        foreach (var parameter in invokeParameters) CollectTvKeys(parameter, keys);
        CollectTvKeys(returnType, keys);
        foreach (var capture in captures) CollectTvKeys(capture, keys);
        var constraints = CapturedConstraints(carrier, keys);
        var remap = new Dictionary<(string, int), int>();
        var typeArguments = new List<TypeNode>();
        var typeParameters = new List<BirTypeParameter>();
        foreach (var key in keys)
        {
            var index = remap.Count;
            remap[key] = index;
            typeArguments.Add(new TypeNode.Tv(key.scope, key.i));
            typeParameters.Add(CaptureTypeParameter("Tsm" + index, key, constraints));
        }
        foreach (var nested in FirstLevelNestedSuspendLambdas(invoke))
            if (nested.TypeParams.OrEmpty().Length != 0 && !nested.TypeArgs.HasValue)
                return InlineMaterialization.Refused("MSC:nested-sm-missing-typeargs");
        if (remap.Count != 0)
        {
            RenumberTvs(invoke, remap);
            foreach (var parameter in invokeParameters) RenumberTvs(parameter, remap);
            returnType = RemapCallerType(returnType, remap);
            foreach (var capture in captures) RenumberTvs(capture, remap);
            foreach (var parameter in typeParameters) RenumberTvs(parameter, remap);
        }
        var construction = new BirNewSuspendLambda {
            TypeFrame = "dense", Arity = parameters.Length, Captures = captures.ToArray(), CapValues = values.ToArray(), Params = invokeParameters,
            SuspendRet = returnType, TypeParams = typeParameters.ToArray(), Body = invoke.Stmts.OrEmpty(), FuncType = function,
        };
        if (typeArguments.Count != 0)
        {
            construction.TypeArgs = typeArguments.ToArray();
            construction._suspendDeclarationTypeArgs = typeArguments.Select(CopyType).ToArray();
        }
        var temporary = Spliced(new BirVariable { Name = "__inlmat" + identity, Type = function,
            Init = OptionalField<IBirExpression>.Of(construction) });
        prefixStatements.Add(temporary);
        return InlineMaterialization.Success(temporary.Binding.Value);
    }
}
