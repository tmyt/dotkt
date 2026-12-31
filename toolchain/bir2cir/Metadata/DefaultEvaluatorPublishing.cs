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
    internal static void ApplyAll(IReadOnlyList<BirFileDeclaration> files, ReferenceMetadataIndex refs)
    {
        var order = new InnerApplicationOrder(files, null);
        foreach (var file in files) Apply(file, order, refs);
    }

    // A variant input cannot also be a typed virtual result. Erase the
    // whole value, not the arguments of a CLR construction. Addresses and
    // ref structs require the original typed slot in both directions.
    static bool NeedsNeutralResult(IBirTypeDeclaration owner, TypeNode type, ReferenceMetadataIndex refs)
    {
        if (type is TypeNode.Nullable n) return NeedsNeutralResult(owner, n.Of, refs);
        if (type is TypeNode.Oblivious o) return NeedsNeutralResult(owner, o.Of, refs);
        if (type is not (TypeNode.Tv or TypeNode.Fqn or TypeNode.Fn or TypeNode.Array)) return false;
        return TypeParameterFrame.Declarations(owner).Where((p, i) =>
            p.Variance.OrDefault() is "in" or "out" && ClrTypeVariance.Mentions(type, i)
            && !(type is TypeNode.Tv && p.SpecialConstraints.OrEmpty().Contains("allowsRefStruct"))).Any()
            && !(type is TypeNode.Fqn named && refs.IsByRefLikeFqn(named));
    }

    static void Apply(BirFileDeclaration file, InnerApplicationOrder order, ReferenceMetadataIndex refs)
    {
        var facade = file.FileClass.OrDefault();
        if (facade == null) return;
        var lifts = new List<BirFunctionDeclaration>();
        var fileMethods = new List<BirFunctionDeclaration>();
        var additions = new Dictionary<IBirTypeDeclaration, List<BirFunctionDeclaration>>(ReferenceEqualityComparer.Instance);
        var types = file.Types.OrEmpty();
        var lexicalOwners = types.Where(type => type.Name.HasValue)
            .ToDictionary(type => type.Name.Value, StringComparer.Ordinal);
        foreach (var method in file.Methods.OrEmpty())
            AddMethodEvaluators(null, method);
        foreach (var type in types)
        {
            foreach (var method in type.Methods.OrEmpty())
                AddMethodEvaluators(type, method);
            foreach (var constructor in type.Ctors.OrEmpty())
                if (constructor.DeclarationId.OrDefault() is { } identity)
                    AddEvaluators(type, identity, constructor.Params.OrEmpty(), [], false, false,
                        inner: type.Mods.OrDefault()?.Inner.OrDefault() == true);
        }
        foreach (var (owner, methods) in additions)
            owner.Methods = owner.Methods.OrEmpty().Concat(methods).ToArray();
        if (fileMethods.Count != 0 || lifts.Count != 0)
            file.Methods = file.Methods.OrEmpty().Concat(fileMethods).Concat(lifts).ToArray();

        List<BirFunctionDeclaration> AddedMethods(IBirTypeDeclaration owner)
        {
            if (owner == null) return fileMethods;
            if (!additions.TryGetValue(owner, out var methods))
                additions.Add(owner, methods = new());
            return methods;
        }

        void AddMethodEvaluators(IBirTypeDeclaration owner, BirFunctionDeclaration method)
        {
            if (method.DeclarationId.OrDefault() is not { } identity) return;
            AddEvaluators(owner, identity, method.Params.OrEmpty(), method.TypeParams.OrEmpty(), !method.Static.OrDefault(),
                method.KotlinStatic.OrDefault());
        }

        void AddEvaluators(IBirTypeDeclaration owner, string identity, BirParameter[] parameters,
            BirTypeParameter[] typeParameters, bool dispatch, bool kotlinStatic, bool inner = false)
        {
            if (!parameters.Any(parameter => parameter.DefaultBir.OrDefault()?.DeclarationOwned.OrDefault() == true)) return;

            var evaluatorOwner = owner;
            var receiver = dispatch && owner is (BirClassDefinition or BirInterfaceDefinition) ? "dispatch" : null;
            var ownerArity = owner == null || kotlinStatic ? 0 : TypeParameterFrame.Count(owner);
            var ownerType = new TypeNode.Fqn(owner?.Name.Value ?? facade,
                ownerArity == 0 ? null : Enumerable.Range(0, ownerArity).Select(i => (TypeNode)new TypeNode.Tv("type", i)).ToArray());
            ownerType = ownerType with { Args = order.SemanticArguments(ownerType) };
            var sourceOwnerType = ownerType;
            var methodArguments = Enumerable.Range(0, typeParameters.Length).Select(i => (TypeNode)new TypeNode.Tv("method", i)).ToArray();
            TypeNode[] evaluatorFrame = null;
            BirParameter enclosing = null;
            if (inner)
            {
                // The actual enclosing object owns the captured frame, just
                // as for projected inner construction. Do not pass it to a
                // static evaluator closed over the caller's requested view.
                receiver = "enclosing";
                enclosing = parameters.Single(parameter => parameter.Outer.OrDefault());
                if (owner.SemanticOwner.OrDefault() is not { } lexicalOwner ||
                    !lexicalOwners.TryGetValue(lexicalOwner, out evaluatorOwner))
                    throw new InvalidOperationException("An inner default evaluator has no selected lexical owner");
                ownerType = new TypeNode.Fqn(lexicalOwner, ((TypeNode.Fqn)enclosing.Type.Value).Args);
                var declaration = TypeParameterFrame.Declarations(owner).ToArray();
                var captures = order.DeclarationArguments(ownerType) ?? [];
                if (captures.Length != TypeParameterFrame.Count(evaluatorOwner))
                    throw new InvalidOperationException("An inner default evaluator has an incomplete enclosing frame");
                evaluatorFrame = new TypeNode[declaration.Length];
                for (var i = 0; i < captures.Length; i++)
                {
                    if (captures[i] is not TypeNode.Tv { Scope: "type", I: var original } ||
                        original < 0 || original >= declaration.Length || evaluatorFrame[original] != null)
                        throw new InvalidOperationException("An inner default evaluator has an invalid selected capture");
                    evaluatorFrame[original] = new TypeNode.Tv("type", i);
                }
                var own = Enumerable.Range(0, declaration.Length).Where(i => evaluatorFrame[i] == null).ToArray();
                for (var i = 0; i < own.Length; i++) evaluatorFrame[own[i]] = new TypeNode.Tv("method", i);
                methodArguments = own.Select(i => (TypeNode)new TypeNode.Tv("type", i)).ToArray();
                typeParameters = own.Select(i => (BirTypeParameter)declaration[i].DeepClone()).ToArray();
                foreach (var parameter in typeParameters)
                {
                    parameter.Variance = default;
                    parameter.RewriteTypeFieldsInPlace(ReframeType);
                }
            }
            TypeNode ReframeType(TypeNode type) => evaluatorFrame == null ? type :
                TypedExecutableFrames.SubstituteType(type, [], 0, evaluatorFrame, typeScope: true);

            var output = AddedMethods(evaluatorOwner);
            var instance = receiver != null;
            // Interface evaluators need their own dispatch slot, including on
            // the projected carrier, so this is the actual closed receiver.
            var interfaceSlot = instance && evaluatorOwner is BirInterfaceDefinition;
            foreach (var parameter in parameters)
            {
                if (parameter.DefaultBir.OrDefault() is not { DeclarationOwned.HasValue: true, DeclarationOwned.Value: true } source) continue;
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
                // The evaluator is an external entry point. Allocate its operands from
                // the declaration before visiting the expression: even two identical
                // CLR types have distinct roles, and an unused input still has a slot.
                var inputs = new List<(BirParameter Slot, IBirExpression Token)>();
                var reads = new Dictionary<(string Kind, int Position), BirLocal>();
                void AddInput(IBirExpression token, TypeNode type, OptionalField<bool> outer = default)
                {
                    var input = new BirParameter { Name = "dotkt$defaultInput$" + inputs.Count, Type = type, Outer = outer };
                    inputs.Add((input, token));
                    reads.Add(InputKey(token), new BirLocal { Binding = input.Binding, Sty = type, Outer = outer });
                }
                if (dispatch && !instance)
                    AddInput(new BirDefaultReceiver { Kind = "dispatch" }, ownerType);
                for (var i = 0; i < source.Index.Value; i++)
                {
                    var slot = parameters[i];
                    IBirExpression token = slot.Outer.OrDefault() ? new BirDefaultReceiver { Kind = "enclosing" }
                        : slot.Mods.OrDefault()?.ExtensionReceiver.OrDefault() == true ? new BirDefaultReceiver { Kind = "extension" }
                        : new BirDefaultParameter { Idx = i };
                    AddInput(token, slot.Type.Value, slot.Outer);
                }
                static (string Kind, int Position) InputKey(IBirExpression token) => token switch {
                    BirDefaultParameter read => ("argument", read.Idx.Value),
                    BirDefaultReceiver read => (read.Kind.Value, -1),
                    _ => throw new InvalidOperationException("Expected a default operand"),
                };
                BirGraphValue BindInputs(BirGraphValue node)
                {
                    if (node is not (BirDefaultParameter or BirDefaultReceiver)) return node.RewriteChildren(BindInputs);
                    var key = InputKey((IBirExpression)node);
                    if (!inner && key.Kind == receiver) return new BirThis();
                    return reads[key].DeepClone();
                }
                body = (IBirExpression)BindInputs((BirGraphValue)body);
                var result = parameter.Type.Value;
                IBirStatement[] ReturnDefault(IBirExpression expression)
                {
                    var value = OptionalField<IBirExpression>.Of(expression);
                    return BirTypeLowering.IsKotlinUnitToken(result)
                        ? new IBirStatement[] { new BirExpressionStatement { Expr = value }, new BirReturn() }
                        : new IBirStatement[] { new BirReturn { Value = value } };
                }
                var evaluatorId = "dotkt-default-evaluator-v1:" + identity + ":" + source.Index.Value;
                var name = "dotkt$default$" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(evaluatorId)))[..16];
                var entryParameters = new List<BirParameter>();
                var entryArguments = new List<IBirExpression>();
                var forwardingArguments = inner ? new List<IBirExpression>() : null;
                foreach (var (slot, token) in inputs)
                {
                    if (inner && token is BirDefaultReceiver read && read.Kind.Value == receiver)
                    {
                        forwardingArguments.Add(new BirThis { Outer = slot.Outer });
                        continue;
                    }
                    var entry = inner ? new BirParameter { Name = slot.Name, Type = ReframeType(slot.Type.Value), Outer = slot.Outer } : slot;
                    entryParameters.Add(entry);
                    entryArguments.Add(token);
                    forwardingArguments?.Add(new BirLocal { Binding = entry.Binding, Sty = entry.Type, Outer = entry.Outer });
                }
                if (inner)
                {
                    // The dispatch entry owns the enclosing application's
                    // actual generic frame, but only the inner type owns
                    // the default's lexical access (e.g. to a base family).
                    var bodyId = evaluatorId + ":body";
                    var bodyName = name + "$body";
                    AddedMethods(owner).Add(new BirFunctionDeclaration {
                        Name = bodyName, DeclarationId = bodyId, Generated = true, GeneratedNameCanMove = true,
                        Static = true, Vis = "internal", Params = inputs.Select(input => input.Slot).ToArray(),
                        Ret = result, Body = ReturnDefault(body),
                    });
                    body = new BirCallStatic {
                        Target = BirStaticTarget.Kotlin(bodyId, ownerType: ReframeType(sourceOwnerType)),
                        Method = bodyName, Sig = inputs.Select(input => input.Slot.Type.Value).ToArray(),
                        Ret = ReframeType(result), Sty = ReframeType(result),
                        Args = forwardingArguments.ToArray(),
                    };
                }
                var variantResult = interfaceSlot && NeedsNeutralResult(evaluatorOwner, result, refs);
                TypeNode entryResult = variantResult ? new TypeNode.Nullable(new TypeNode.Fqn("kotlin.Any")) : ReframeType(result);
                var evaluator = new BirFunctionDeclaration {
                    Name = name, Generated = true, GeneratedNameCanMove = true, Static = !instance, Vis = "public",
                    Params = entryParameters.ToArray(),
                    Ret = entryResult, Body = ReturnDefault(body),
                };
                if (interfaceSlot)
                {
                    evaluator.Virtual = true;
                    evaluator.Abstract = false;
                }
                if (kotlinStatic) evaluator.KotlinStatic = true;
                RoundtripMetadata.PublishPhysicalDeclaration(evaluator, evaluatorId);
                if (typeParameters.Length != 0) evaluator.TypeParams = typeParameters.Select(type => (BirTypeParameter)type.DeepClone()).ToArray();
                output.Add(evaluator);
                // This descriptor is open in the selected evaluator's frame.
                // Its application arguments (and the result at the use) still
                // belong to the original constructor default's scope.
                var signature = evaluator.Params.Value.Select(input => input.Type.Value).ToArray();
                // CLR optional constants can still be read directly. Keep their
                // evaluator for callers compiled against a non-constant default.
                if (parameter.Default.HasValue) continue;
                var arguments = entryArguments.ToArray();
                if (instance)
                {
                    var use = new BirCallInstance {
                        Target = BirInstanceTarget.Kotlin(ownerType, evaluatorId), Method = name, Virtual = interfaceSlot,
                        Sig = signature, Ret = result, Sty = result, Args = arguments,
                        Recv = new BirDefaultReceiver { Kind = receiver },
                    };
                    if (methodArguments.Length != 0) use.TypeArgs = methodArguments;
                    source.Body = OptionalField<IBirExpression>.Of(variantResult
                        ? FBoundStarProjectionErasure.AlignCallResultSource(use, entryResult, protectExactCast: true)
                        : use);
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
