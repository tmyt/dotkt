using System.Security.Cryptography;
using System.Text;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Turn a declaration-owned default into an ordinary lexical method before
// body lowering. The existing default carrier holds its selected invocation;
// local and imported uses share the same caller-side evaluation planner.
static class DefaultEvaluatorPublishing
{
    internal static void ApplyAll(IReadOnlyList<BirFileDeclaration> files)
    {
        var order = new InnerApplicationOrder(files, null);
        foreach (var file in files) Apply(file, order);
    }

    static void Apply(BirFileDeclaration file, InnerApplicationOrder order)
    {
        var facade = file.FileClass.OrDefault();
        if (facade == null) return;
        var lifts = new List<BirFunctionDeclaration>();
        var fileMethods = new List<BirFunctionDeclaration>();
        foreach (var method in file.Methods.OrEmpty())
            AddMethodEvaluators(null, method, fileMethods);
        foreach (var type in file.Types.OrEmpty())
        {
            var methods = new List<BirFunctionDeclaration>();
            foreach (var method in type.Methods.OrEmpty())
                AddMethodEvaluators(type, method, methods);
            foreach (var constructor in type.Ctors.OrEmpty())
                if (constructor.DeclarationId.OrDefault() is { } identity)
                    AddEvaluators(type, identity, constructor.Params.OrEmpty(), [], false, false, methods);
            if (methods.Count != 0) type.Methods = type.Methods.OrEmpty().Concat(methods).ToArray();
        }
        if (fileMethods.Count != 0 || lifts.Count != 0)
            file.Methods = file.Methods.OrEmpty().Concat(fileMethods).Concat(lifts).ToArray();

        void AddMethodEvaluators(IBirTypeDeclaration owner, BirFunctionDeclaration method, List<BirFunctionDeclaration> output)
        {
            if (method.DeclarationId.OrDefault() is not { } identity) return;
            AddEvaluators(owner, identity, method.Params.OrEmpty(), method.TypeParams.OrEmpty(), !method.Static.OrDefault(),
                method.KotlinStatic.OrDefault(), output);
        }

        void AddEvaluators(IBirTypeDeclaration owner, string identity, BirParameter[] parameters,
            BirTypeParameter[] typeParameters, bool dispatch, bool kotlinStatic, List<BirFunctionDeclaration> output)
        {
            // Keep a class member's real lexical `this` in its original
            // frame. An ordinary parameter could acquire an erased view
            // where a private field or enclosing-instance read needs `this`.
            var instance = dispatch && owner is BirClassDefinition;
            foreach (var parameter in parameters)
            {
                if (parameter.DefaultBir.OrDefault() is not { DeclarationOwned.HasValue: true, DeclarationOwned.Value: true } source) continue;
                var ownerArity = owner == null || kotlinStatic ? 0 : TypeParameterFrame.Count(owner);
                var ownerType = new TypeNode.Fqn(owner?.Name.Value ?? facade,
                    ownerArity == 0 ? null : Enumerable.Range(0, ownerArity).Select(i => (TypeNode)new TypeNode.Tv("type", i)).ToArray());
                ownerType = ownerType with { Args = order.SemanticArguments(ownerType) };
                var methodArguments = Enumerable.Range(0, typeParameters.Length).Select(i => (TypeNode)new TypeNode.Tv("method", i)).ToArray();
                var body = source.Body.Value;
                if (body is BirDefaultCarrier carrier)
                {
                    // These original lifts were already authored in the
                    // producer's lexical scope. Do not relocate them as imports.
                    body = carrier.Expr.Value;
                    foreach (var lift in carrier.Lifted.OrEmpty())
                    {
                        lift.GeneratedNameCanMove = true;
                        lifts.Add(lift);
                    }
                }
                var inputs = new List<(BirParameter Slot, IBirExpression Token)>();
                var reads = new Dictionary<(string Kind, int Position), BirLocal>();
                BirGraphValue BindInputs(BirGraphValue node)
                {
                    var key = node switch {
                        BirDefaultParameter read => ("argument", read.Idx.Value),
                        BirDefaultReceiver read => (read.Kind.Value, -1),
                        _ => default,
                    };
                    if (key.Item1 == null) return node.RewriteChildren(BindInputs);
                    if (key.Item1 == "dispatch" && instance) return new BirThis();
                    if (!reads.TryGetValue(key, out var local))
                    {
                        var name = "dotkt$defaultInput$" + inputs.Count;
                        var selected = key.Item1 switch {
                            "argument" => parameters[key.Item2],
                            "extension" or "enclosing" => parameters[0],
                            "dispatch" when dispatch => null,
                            _ => throw new InvalidOperationException($"invalid receiver of default evaluator: {key.Item1}"),
                        };
                        var type = selected?.Type.Value ?? ownerType;
                        // The enclosing instance uses the constructor's exact lexical ABI,
                        // including across a nested generic head that has an erased view.
                        var outer = selected?.Outer ?? default;
                        inputs.Add((new BirParameter { Name = name, Type = type, Outer = outer }, (IBirExpression)node));
                        reads.Add(key, local = new BirLocal { Name = name, Sty = type, Outer = outer });
                    }
                    return local.DeepClone();
                }
                body = (IBirExpression)BindInputs((BirGraphValue)body);
                var result = parameter.Type.Value;
                var evaluatorId = "dotkt-default-evaluator-v1:" + identity + ":" + source.Index.Value;
                var name = "dotkt$default$" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(evaluatorId)))[..16];
                var value = OptionalField<IBirExpression>.Of(body);
                var evaluator = new BirFunctionDeclaration {
                    Name = name, Generated = true, GeneratedNameCanMove = true, Static = !instance, Vis = "public",
                    Params = inputs.Select(input => input.Slot).ToArray(),
                    Ret = result,
                    Body = SignatureValueTypes.IsUnitOrVoid(result)
                        ? new IBirStatement[] { new BirExpressionStatement { Expr = value }, new BirReturn() }
                        : new IBirStatement[] { new BirReturn { Value = value } },
                };
                if (kotlinStatic) evaluator.KotlinStatic = true;
                RoundtripMetadata.PublishPhysicalDeclaration(evaluator, evaluatorId);
                if (typeParameters.Length != 0) evaluator.TypeParams = typeParameters.Select(type => (BirTypeParameter)type.DeepClone()).ToArray();
                output.Add(evaluator);
                var signature = inputs.Select(input => input.Slot.Type.Value).ToArray();
                var arguments = inputs.Select(input => input.Token).ToArray();
                if (instance)
                {
                    var use = new BirCallInstance {
                        Target = BirInstanceTarget.Kotlin(ownerType, evaluatorId), Method = name, Virtual = false,
                        Sig = signature, Ret = result, Sty = result, Args = arguments,
                        Recv = new BirDefaultReceiver { Kind = "dispatch" },
                    };
                    if (methodArguments.Length != 0) use.TypeArgs = methodArguments;
                    source.Body = use;
                    continue;
                }
                var call = new BirCallStatic {
                    Target = owner == null ? BirStaticTarget.Kotlin(evaluatorId, owner: OptionalField<TypeNode>.Null, calleeOwner: ownerType)
                        : BirStaticTarget.Kotlin(evaluatorId, ownerType: ownerType),
                    Method = name,
                    Sig = signature, Ret = result, Sty = result, Args = arguments,
                };
                if (methodArguments.Length != 0) call.TypeArgs = methodArguments;
                source.Body = call;
            }
        }
    }
}
