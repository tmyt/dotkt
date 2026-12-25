using System.Security.Cryptography;
using System.Text;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// A default that names an inaccessible TypeDef must execute in its defining
// assembly: even a caller-side UnsafeAccessor cannot use that TypeDef in a
// verifiable signature. The omission planner still owns argument evaluation.
static class DefaultEvaluatorPublishing
{
    internal static void ApplyAll(IReadOnlyList<BirFileDeclaration> files, ReferenceMetadataIndex refs, LocalClassifierNames classifiers)
    {
        var scopes = files.SelectMany(file => file.Types.OrEmpty()).ToDictionary(type => type.Name.Value,
            PublishedApiTypeVisibilityLowering.SourceScope, StringComparer.Ordinal);
        bool NeedsEvaluator(BirGraphValue body)
        {
            bool result = false;
            body.Visit(node => {
                if (result) return;
                node.VisitOwnTypeFields((_, type) => BirGraphNameFields.VisitTypeNodes(type, child => {
                    if (result || child is not TypeNode.Fqn head) return;
                    var name = classifiers.Binding(head.Name);
                    result = head.DeclarationAssembly == null && scopes.ContainsKey(name)
                        ? PublishedApiTypeVisibilityLowering.IsNonPublicSourceType(name, scopes)
                        : head.DeclarationAssembly != null && refs.PhysicalOwnerDefinition(head) is { IsVisible: false };
                }));
            });
            return result;
        }
        foreach (var file in files) Apply(file, NeedsEvaluator, classifiers.BindNode);
    }

    static void Apply(BirFileDeclaration file, Func<BirGraphValue, bool> needsEvaluator, Action<BirGraphValue> bindLocal)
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
                if (constructor.DeclarationId.OrDefault() is { } identity && Exportable(constructor.Vis.OrDefault()))
                    AddEvaluators(type, identity, constructor.Params.OrEmpty(), [], false, methods);
            if (methods.Count != 0) type.Methods = type.Methods.OrEmpty().Concat(methods).ToArray();
        }
        if (fileMethods.Count != 0 || lifts.Count != 0)
            file.Methods = file.Methods.OrEmpty().Concat(fileMethods).Concat(lifts).ToArray();

        void AddMethodEvaluators(IBirTypeDeclaration owner, BirFunctionDeclaration method, List<BirFunctionDeclaration> output)
        {
            if (method.DeclarationId.OrDefault() is not { } identity || !Exportable(method.Vis.OrDefault())
                || method.Mods.OrDefault()?.Inline.OrDefault() == true) return;
            AddEvaluators(owner, identity, method.Params.OrEmpty(), method.TypeParams.OrEmpty(), !method.Static.OrDefault(), output);
        }

        void AddEvaluators(IBirTypeDeclaration owner, string identity, BirParameter[] parameters,
            BirTypeParameter[] typeParameters, bool dispatch, List<BirFunctionDeclaration> output)
        {
            foreach (var parameter in parameters)
            {
                if (parameter.DefaultBir.OrDefault() is not { } source || !source.Body.HasValue
                    || parameter.Default.HasValue || !needsEvaluator((BirGraphValue)source.Body.Value)) continue;
                var ownerArity = owner == null ? 0 : TypeParameterFrame.Count(owner);
                var ownerType = new TypeNode.Fqn(owner?.Name.Value ?? facade,
                    ownerArity == 0 ? null : Enumerable.Range(0, ownerArity).Select(i => (TypeNode)new TypeNode.Tv("type", i)).ToArray());
                var methodArguments = Enumerable.Range(0, typeParameters.Length).Select(i => (TypeNode)new TypeNode.Tv("method", i)).ToArray();
                var body = DefaultArgSplice.MaterializeDefault(source.Body.Value, lifts, facade);
                var inputs = new List<(TypeNode Type, IBirExpression Token, string Name)>();
                var reads = new Dictionary<(string Kind, int Position), BirLocal>();
                BirGraphValue BindInputs(BirGraphValue node)
                {
                    var key = node switch {
                        BirDefaultParameter read => ("argument", read.Idx.Value),
                        BirDefaultReceiver read => (read.Kind.Value, -1),
                        _ => default,
                    };
                    if (key.Item1 == null) return node.RewriteChildren(BindInputs);
                    if (!reads.TryGetValue(key, out var local))
                    {
                        var name = "dotkt$defaultInput$" + inputs.Count;
                        var type = key.Item1 switch {
                            "argument" => parameters[key.Item2].Type.Value,
                            "dispatch" when dispatch => ownerType,
                            "extension" or "enclosing" => parameters[0].Type.Value,
                            _ => throw new InvalidOperationException($"invalid receiver of default evaluator: {key.Item1}"),
                        };
                        inputs.Add((type, (IBirExpression)node, name));
                        reads.Add(key, local = new BirLocal { Name = name, Sty = type });
                    }
                    return local.DeepClone();
                }
                body = (IBirExpression)BindInputs((BirGraphValue)body);
                bindLocal((BirGraphValue)body);
                var result = parameter.Type.Value;
                var evaluatorId = "dotkt-default-evaluator-v1:" + identity + ":" + source.Index.Value;
                var name = "dotkt$default$" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(evaluatorId)))[..16];
                var value = OptionalField<IBirExpression>.Of(body);
                var evaluator = new BirFunctionDeclaration {
                    Name = name, Generated = true, GeneratedNameCanMove = true, Static = true, Vis = "public",
                    Params = inputs.Select(input => new BirParameter { Name = input.Name, Type = input.Type }).ToArray(),
                    Ret = result,
                    Body = SignatureValueTypes.IsUnitOrVoid(result)
                        ? new IBirStatement[] { new BirExpressionStatement { Expr = value }, new BirReturn() }
                        : new IBirStatement[] { new BirReturn { Value = value } },
                };
                RoundtripMetadata.PublishPhysicalDeclaration(evaluator, evaluatorId);
                if (typeParameters.Length != 0) evaluator.TypeParams = typeParameters.Select(type => (BirTypeParameter)type.DeepClone()).ToArray();
                output.Add(evaluator);
                var call = new BirCallStatic {
                    Target = owner == null ? BirStaticTarget.Kotlin(evaluatorId, owner: OptionalField<TypeNode>.Null, calleeOwner: ownerType)
                        : BirStaticTarget.Kotlin(evaluatorId, ownerType: ownerType),
                    Method = name,
                    Sig = inputs.Select(input => input.Type).ToArray(), Ret = result, Sty = result,
                    Args = inputs.Select(input => input.Token).ToArray(),
                };
                if (methodArguments.Length != 0) call.TypeArgs = methodArguments;
                source.Body = call;
            }
        }
        foreach (var lift in lifts) bindLocal(lift);
    }

    static bool Exportable(string visibility) => visibility is null or "public" or "protected";
}
