using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class NullableBodyDispatch
{
    internal static void Build(NullableRepresentationViews.Owner owner, BirFunctionDeclaration source, BirFunctionDeclaration entry,
        NullableRepresentationFrame ownerFrame, NullableRepresentationFrame entryFrame,
        NullableRepresentationDemand.Variables bodyDemand,
        Action<BirFunctionDeclaration, NullableRepresentationFrame, IReadOnlyDictionary<int, int>> prepare,
        ReferenceMetadataIndex references, Action<Action> finishStorage = null)
    {
        var roles = Enum.GetValues<NullableRepresentationFrame.Role>().Where(role => role != NullableRepresentationFrame.Role.Ordinary);
        IEnumerable<int> Declared(NullableRepresentationFrame.Role role) => role switch {
            NullableRepresentationFrame.Role.Nullable => entryFrame.NullableIndices,
            NullableRepresentationFrame.Role.Storage => entryFrame.StorageIndices, NullableRepresentationFrame.Role.NullableStorage => entryFrame.NullableStorageIndices,
            NullableRepresentationFrame.Role.Element => entryFrame.ElementIndices, NullableRepresentationFrame.Role.NullableElement => entryFrame.NullableElementIndices,
            NullableRepresentationFrame.Role.NonNullElement => entryFrame.NonNullElementIndices,
            NullableRepresentationFrame.Role.NonNull => entryFrame.NonNullIndices,
            _ => throw new InvalidOperationException("Unknown companion role"),
        };
        // Capture the ordinary binder as well as its nullable companion.
        // A constraint on !i cannot refer to a method variable; the private
        // helper proves !!captured : !i, !!nullable instead.
        var owners = bodyDemand.Type.Except(ownerFrame.NullableIndices).Order().ToArray();
        var missing = roles.SelectMany(role => bodyDemand.For("method", role).Except(Declared(role))
            .OrderBy(index => index).Select(index => (Index: index, Role: role)))
            .Concat(owners.Select((_, i) => (Index: entryFrame.SourceArity + i, Role: NullableRepresentationFrame.Role.Nullable)))
            .ToArray();
        if (missing.Length == 0) return;
        // The body moves through a chain of private helpers. Suspension belongs
        // to that body and must cross every generated forwarding edge.
        var suspend = source.Mods.OrDefault()?.Suspend.OrDefault() == true;
        var isStatic = owner.Node is BirFileDeclaration || source.Static.OrDefault();
        // Receiverless Kotlin statics and their bodies move together to
        // the non-generic carrier. Their calls never close over the owner.
        var ownerType = new TypeNode.Fqn(owner.Name, source.KotlinStatic.OrDefault() || ownerFrame.PhysicalArity == 0 ? null
            : Enumerable.Range(0, ownerFrame.PhysicalArity).Select(index => (TypeNode)new TypeNode.Tv("type", index)).ToArray());
        var methods = owner.Methods.Value.ToList();
        var names = methods.Select(method => method.Name.OrDefault()).ToHashSet(StringComparer.Ordinal);
        var chain = new List<(BirFunctionDeclaration Method, NullableRepresentationFrame Frame)> { (entry, entryFrame) };
        var indices = roles.ToDictionary(role => role, role => Declared(role).ToList());
        var captures = new Dictionary<int, int>();
        foreach (var demand in missing)
        {
            indices[demand.Role].Add(demand.Index);
            if (demand.Index >= entryFrame.SourceArity)
                captures.Add(owners[demand.Index - entryFrame.SourceArity], demand.Index);
            var frame = new NullableRepresentationFrame(entryFrame.SourceArity + captures.Count, indices[NullableRepresentationFrame.Role.Nullable].OrderBy(index => index),
                storageIndices: indices[NullableRepresentationFrame.Role.Storage].OrderBy(index => index),
                nullableStorageIndices: indices[NullableRepresentationFrame.Role.NullableStorage].OrderBy(index => index),
                elementIndices: indices[NullableRepresentationFrame.Role.Element].OrderBy(index => index),
                nullableElementIndices: indices[NullableRepresentationFrame.Role.NullableElement].OrderBy(index => index),
                nonNullElementIndices: indices[NullableRepresentationFrame.Role.NonNullElement].OrderBy(index => index),
                nonNullIndices: indices[NullableRepresentationFrame.Role.NonNull].OrderBy(index => index));
            var suffix = 0;
            string name;
            do { name = "$nullableBody$" + suffix++; } while (!names.Add(name));
            var helper = new BirFunctionDeclaration {
                Name = name, Vis = "private", Static = isStatic, KotlinStatic = source.KotlinStatic,
                Virtual = false, Override = false, Abstract = false,
                Params = source.Params.HasValue ? source.Params.Value.Select(parameter => (BirParameter)parameter.DeepClone()).ToArray() : source.Params,
                Ret = source.Ret, TypeParams = source.TypeParams.HasValue
                    ? source.TypeParams.Value.Select(parameter => (BirTypeParameter)parameter.DeepClone()).ToArray() : source.TypeParams,
                Attrs = Array.Empty<BirAttribute>(), Body = demand == missing[^1] ? source.Body.OrEmpty() : Array.Empty<IBirStatement>(),
                DeclarationId = DeclarationIdentityBinding.PhysicalOnlyId(source.DeclarationId.OrDefault() ?? "nullable-body:" + owner.Name, name),
                SuspendRet = source.SuspendRet, SuspendResult = source.SuspendResult,
            };
            if (suspend)
            {
                helper.Mods = new BirModifiers { Suspend = true };
                helper.DeclarationSourceName = source.DeclarationSourceName;
            }
            if (captures.Count > 0)
                helper.TypeParams = helper.TypeParams.OrEmpty().Concat(owners.Take(captures.Count)
                    .Select(index => new BirTypeParameter {
                        Name = "$capturedOwner" + index, Constraints = new TypeNode[] { new TypeNode.Tv("type", index) },
                    })).ToArray();
            prepare(helper, frame, captures);
            helper.LocalBodyEntry = (helper.DeclarationId.Value, frame);
            methods.Add(helper);
            chain.Add((helper, frame));
        }
        chain[^1].Item1.HostedSourceOrigin = source.HostedSourceOrigin;
        HostedDefinitionOrigins.Forward(entry);
        owner.Methods = methods.ToArray();
        for (var step = 0; step < missing.Length; step++)
        {
            var (current, currentFrame) = chain[step];
            var (target, targetFrame) = chain[step + 1];
            var (index, role) = missing[step];
            TypeNode.Tv Ordinary(int slot) => slot < currentFrame.SourceArity
                ? currentFrame.Variable(new TypeNode.Tv("method", slot), NullableRepresentationFrame.Role.Ordinary)
                : ownerFrame.Variable(new TypeNode.Tv("type", owners[slot - entryFrame.SourceArity]), NullableRepresentationFrame.Role.Ordinary);
            IBirExpression Call(TypeNode chosen)
            {
                var sources = Enumerable.Range(0, targetFrame.SourceArity).Select(index => (TypeNode)new TypeNode.Tv("method", index)).ToArray();
                var arguments = targetFrame.Close(sources,
                    type => Ordinary(((TypeNode.Tv)type).I),
                    type => Argument((TypeNode.Tv)type, NullableRepresentationFrame.Role.Nullable),
                    type => Argument((TypeNode.Tv)type, NullableRepresentationFrame.Role.Storage),
                    type => Argument((TypeNode.Tv)type, NullableRepresentationFrame.Role.NullableStorage),
                    type => Argument((TypeNode.Tv)type, NullableRepresentationFrame.Role.Element),
                    type => Argument((TypeNode.Tv)type, NullableRepresentationFrame.Role.NullableElement),
                    type => Argument((TypeNode.Tv)type, NullableRepresentationFrame.Role.NonNullElement),
                    type => Argument((TypeNode.Tv)type, NullableRepresentationFrame.Role.NonNull));
                TypeNode Argument(TypeNode.Tv variable, NullableRepresentationFrame.Role requested) => variable.I == index && requested == role
                    ? chosen : currentFrame.Variable(variable, requested);
                var signature = target.Params.Value.Select(parameter => parameter.Type.Value).ToArray();
                var values = current.Params.Value.Select(parameter => (IBirExpression)new BirLocal { Binding = parameter.Binding }).ToArray();
                if (isStatic)
                    return new BirCallStatic {
                        Target = BirStaticTarget.Kotlin(target.DeclarationId, owner: BirGraphValue.CopyType(ownerType)),
                        LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(target), Method = target.Name,
                        Sig = signature, Args = values, TypeArgs = arguments, DynRet = current.Ret,
                        SuspendCall = suspend ? OptionalField<bool>.Of(true) : default,
                    };
                var call = new SelectedKotlinInstance(ownerType, target.DeclarationId.Value, target.Name.Value)
                    .Call(new BirThis(), signature, values, virtualDispatch: false) with { TypeArgs = arguments, DynRet = current.Ret };
                if (suspend) call.SuspendCall = true;
                return call;
            }
            if (role is NullableRepresentationFrame.Role.Storage or NullableRepresentationFrame.Role.NullableStorage)
            {
                var call = Call(new TypeNode.Fqn("object"));
                if (role == NullableRepresentationFrame.Role.Storage && finishStorage != null)
                {
                    // A body-only slot defaults to erased storage. Use its ordinary
                    // witness only if the private helper actually needs a physical proof.
                    var variable = new TypeNode.Tv("method", index);
                    var slot = targetFrame.Variable(variable, role).I;
                    finishStorage(() => {
                        if (target.TypeParams.Value[slot].Constraints.OrEmpty().Length != 0)
                            ((BirGraphValue)call).ApplicationTypeArguments.Value[slot] = currentFrame.Variable(variable, NullableRepresentationFrame.Role.Ordinary);
                    });
                }
                current.Body = new IBirStatement[] { new BirReturn { Value = OptionalField<IBirExpression>.Of(call) } };
            }
            else
            {
                var ordinary = Ordinary(index);
                current.Body = new IBirStatement[] { new BirReturn {
                    Value = OptionalField<IBirExpression>.Of(SelectRepresentation(references, role, ordinary, current.Ret.Value, Call)),
                } };
            }
        }
    }

    internal static IBirExpression SelectRepresentation(ReferenceMetadataIndex references, NullableRepresentationFrame.Role role,
        TypeNode ordinary, TypeNode result, Func<TypeNode, IBirExpression> call)
    {
        var token = new BirClassReference { Type = ordinary };
        var boolean = new TypeNode.Fqn("kotlin.Boolean");
        IBirExpression box = role == NullableRepresentationFrame.Role.Nullable ? ClrMemberResolution.Authored(references, new BirPropertyGet {
            Type = ClrMemberResolution.CoreOwner(references, "System.Type"), Name = "IsValueType", Static = false, Ret = boolean,
            Recv = token,
        }) : LocalRuntimeStaticCalls.KotlinCall("DotKt.Runtime.CompilerServices.EnumRuntimeKt", "kotlinNeedsErasedListElement",
            new TypeNode.Fn(false, boolean, [new TypeNode.Fqn("kotlin.Any"), boolean]),
            new TypeNode.Fqn("System.Boolean"), [new TypeNode.Fqn("System.Object"), new TypeNode.Fqn("System.Boolean")],
            token, new BirConstant { Type = boolean,
                Value = new BirLiteral.BooleanLiteral(role == NullableRepresentationFrame.Role.NullableElement) });
        return new BirConditional {
            Type = result, Cond = OptionalField<IBirExpression>.Of(box),
            Then = OptionalField<IBirExpression>.Of(call(new TypeNode.Fqn("object"))),
            Else = OptionalField<IBirExpression>.Of(call(ordinary)),
        };
    }
}
