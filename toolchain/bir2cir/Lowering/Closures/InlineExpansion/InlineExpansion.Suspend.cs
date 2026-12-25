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
        var innerScope = InlineLambdaParamNames(carrier);
        CollectDeclaredLocals(invoke, innerScope);
        var storageNames = new HashSet<string>(innerScope, StringComparer.Ordinal);
        string FreshStorage(string stem)
        {
            var candidate = stem;
            for (var suffix = 1; !storageNames.Add(candidate); suffix++) candidate = stem + "$" + suffix;
            return candidate;
        }
        var renames = new Dictionary<string, IBirExpression>(StringComparer.Ordinal);
        var ordinaryNames = new HashSet<string>(StringComparer.Ordinal);
        var outerCaptured = false;
        foreach (var capture in carrier.Captures.OrEmpty())
        {
            if (!capture.Name.HasValue || !capture.Type.HasValue) return InlineMaterialization.Refused("MSC:capture-no-name-type");
            var name = capture.Name.Value;
            var type = capture.Type.Value;
            var outer = capture.Outer.OrDefault();
            if (outer)
            {
                if (outerCaptured) return InlineMaterialization.Refused("MSC:duplicate-outer-capture");
                outerCaptured = true;
            }
            else if (!ordinaryNames.Add(name)) return InlineMaterialization.Refused("MSC:duplicate-capture");
            var storage = outer ? FreshStorage("cap$__outer") : storageNames.Add(name) ? name : FreshStorage("cap$" + name);
            var descriptor = new BirCaptureDescriptor { Name = storage, Type = type };
            if (!outer && capture.SharedCellType.HasValue)
            {
                descriptor.Type = capture.SharedCellType;
                var selected = RequestBox(capture, capture.Value.Value, descriptor, capture.SharedCellType.Value, type);
                invoke = (BirValueBlock)BoxVarInBody(invoke, name, capture.SharedCellType.Value, type, selected);
            }
            if (outer) descriptor.Outer = true;
            captures.Add(descriptor);
            if (!outer && storage != name) renames.Add(name, new BirLocal { Name = storage });
            values.Add(Copy(capture.Value.Value));
        }
        if (renames.Count != 0) invoke = (BirValueBlock)RewriteLocalRefs(invoke, renames);

        var captureNames = captures.Where(value => value.Name.HasValue).Select(value => value.Name.Value).ToHashSet(StringComparer.Ordinal);
        var written = new HashSet<string>(StringComparer.Ordinal);
        CollectWrittenCaptures(invoke, captureNames, written);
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
        var temporary = "__inlmat" + identity;
        prefixStatements.Add(new BirVariable { Name = temporary, Type = function, Init = OptionalField<IBirExpression>.Of(construction) });
        return InlineMaterialization.Success(temporary);
    }
}
