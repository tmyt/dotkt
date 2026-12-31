using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Source slots at and after CapturedOwnerStart belong to the lexical
// TypeDef. A lifted body binds them on a method, but callers cannot choose
// independent witnesses for an already constructed receiver.
internal readonly record struct LocalBodyBinding(string Id, NullableRepresentationFrame Frame, int? CapturedOwnerStart = null);

static partial class NullableBodyDispatch
{
    internal static void Build(NullableRepresentationViews.Owner owner, BirFunctionDeclaration source, BirFunctionDeclaration entry,
        NullableRepresentationTypes mapping,
        NullableRepresentationDemand.Variables bodyDemand, Action<BirFunctionDeclaration, NullableRepresentationFrame> prepare,
        ReferenceMetadataIndex references, Action<Action> finishStorage = null)
    {
        var ownerFrame = mapping.OwnerFrame;
        var entryFrame = mapping.MethodFrame;
        var roles = Enum.GetValues<NullableRepresentationFrame.Role>().Where(role => role != NullableRepresentationFrame.Role.Ordinary);
        // Hoist the whole lexical owner frame if the body needs an extra
        // owner companion. A receiver and its invariant arguments must use
        // the same binder; a constraint between two binders is not identity.
        var ownerSlots = bodyDemand.Type.Except(ownerFrame.NullableIndices).Order().ToArray();
        var lift = ownerSlots.Length != 0;
        var inputs = lift ? entryFrame.Concat(ownerFrame) : entryFrame;
        var indices = roles.ToDictionary(role => role, role => inputs.Companions
            .Where(slot => slot.Representation == role).Select(slot => slot.SourceIndex).ToList());
        var missing = roles.SelectMany(role => bodyDemand.For("method", role).Except(indices[role])
            .OrderBy(index => index).Select(index => (Index: index, Role: role)))
            .Concat(ownerSlots.Select(i => (Index: entryFrame.SourceArity + i, Role: NullableRepresentationFrame.Role.Nullable)))
            .ToArray();
        if (missing.Length == 0) return;
        // The body moves through a chain of private helpers. Suspension belongs
        // to that body and must cross every generated forwarding edge.
        var suspend = source.Mods.OrDefault()?.Suspend.OrDefault() == true;
        var addReceiver = lift && !source.Static.OrDefault();
        var isStatic = lift || owner.Node is BirFileDeclaration || source.Static.OrDefault();
        var openParameters = lift ? source.TypeParams.OrEmpty().Select(p => (BirTypeParameter)p.DeepClone()).ToArray() : null;
        if (lift) LiftOwner(source, owner, mapping, addReceiver);
        // Receiverless Kotlin statics and their bodies move together to
        // the non-generic carrier. Their calls never close over the owner.
        var ownerType = new TypeNode.Fqn(owner.Name, source.KotlinStatic.OrDefault() || ownerFrame.PhysicalArity == 0 ? null
            : Enumerable.Range(0, ownerFrame.PhysicalArity).Select(index => {
                // Arguments are still in application order; each operand
                // names its slot in the lexical owner's declaration frame.
                var slot = mapping.ApplicationOwnerFrame.PhysicalSlot(index);
                return (TypeNode)mapping.DispatchOwnerFrame.Variable(new TypeNode.Tv("type", slot.SourceIndex), slot.Representation);
            }).ToArray());
        var methods = owner.Methods.Value.ToList();
        var names = methods.Select(method => method.Name.OrDefault()).ToHashSet(StringComparer.Ordinal);
        var chain = new List<(BirFunctionDeclaration Method, NullableRepresentationFrame Frame)> { (entry, entryFrame) };
        foreach (var demand in missing)
        {
            indices[demand.Role].Add(demand.Index);
            var frame = new NullableRepresentationFrame(inputs.SourceArity, indices[NullableRepresentationFrame.Role.Nullable].OrderBy(index => index),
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
            prepare(helper, frame);
            if (lift)
            {
                // An owner-dependent bound remains projected in the forwarding
                // entry. Moving its owner to a method slot must not turn it
                // into a stronger CLR constraint on the private implementation.
                var ownerArgs = Enumerable.Range(0, ownerFrame.SourceArity)
                    .Select(i => (TypeNode)new TypeNode.Tv("method", frame.SourcePosition(entryFrame.SourceArity + i))).ToArray();
                OwnerConstrainedMethodLowering.RecordOverride(helper, openParameters, ownerArgs,
                    owner.Parameters.OrEmpty(), sourceParameters: true);
            }
            helper.LocalBodyEntry = new(helper.DeclarationId.Value, frame, lift ? entryFrame.SourceArity : null);
            methods.Add(helper);
            chain.Add((helper, frame));
        }
        if (source.Mods.OrDefault()?.Inline.OrDefault() == true)
            entry.InlineImplementation = chain[^1].Item1;
        chain[^1].Item1.HostedSourceOrigin = source.HostedSourceOrigin;
        HostedDefinitionOrigins.Forward(entry);
        owner.Methods = methods.ToArray();
        for (var step = 0; step < missing.Length; step++)
        {
            var (current, currentFrame) = chain[step];
            var (target, targetFrame) = chain[step + 1];
            var (index, role) = missing[step];
            TypeNode Supply(int sourceIndex, NullableRepresentationFrame.Role representation) =>
                sourceIndex < currentFrame.SourceArity
                    ? currentFrame.Variable(new TypeNode.Tv("method", sourceIndex), representation)
                    : ownerFrame.Variable(new TypeNode.Tv("type", sourceIndex - entryFrame.SourceArity), representation);
            IBirExpression Call(TypeNode chosen)
            {
                var arguments = Enumerable.Range(0, targetFrame.PhysicalArity).Select(position => {
                    var slot = targetFrame.PhysicalSlot(position);
                    return slot.SourceIndex == index && slot.Representation == role
                        ? chosen : Supply(slot.SourceIndex, slot.Representation);
                }).ToArray();
                var signature = target.Params.Value.Select(parameter => parameter.Type.Value).ToArray();
                var values = current.Params.Value.Select(parameter => (IBirExpression)new BirLocal {
                    Binding = parameter.Binding, Outer = parameter.Outer,
                }).ToArray();
                if (addReceiver && step == 0) values = [new BirThis { Outer = true }, .. values];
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
                var ordinary = Supply(index, NullableRepresentationFrame.Role.Ordinary);
                IBirExpression representation;
                if (role is NullableRepresentationFrame.Role.NonNullElement && currentFrame.ElementIndices.Contains(index)
                    && currentFrame.NonNullIndices.Contains(index))
                {
                    // For T = Int? recover Int32, not the boxed T. For a
                    // constructed reference retain the caller's element face.
                    var qualified = Supply(index, NullableRepresentationFrame.Role.NonNull);
                    representation = ValueOrReference(references, current.Ret.Value, qualified,
                        Call(qualified), Call(Supply(index, NullableRepresentationFrame.Role.Element)));
                }
                else if (role is NullableRepresentationFrame.Role.NullableElement && currentFrame.ElementIndices.Contains(index))
                    representation = SelectRepresentation(references, NullableRepresentationFrame.Role.Nullable,
                        Supply(index, NullableRepresentationFrame.Role.Element), current.Ret.Value, Call);
                else representation = SelectRepresentation(references, role, ordinary, current.Ret.Value, Call);
                current.Body = new IBirStatement[] { new BirReturn {
                    Value = OptionalField<IBirExpression>.Of(representation),
                } };
            }
        }
    }

    static void LiftOwner(BirFunctionDeclaration body, NullableRepresentationViews.Owner owner, NullableRepresentationTypes mapping, bool addReceiver)
    {
        var offset = mapping.MethodFrame.SourceArity;
        var parameters = owner.Parameters.OrEmpty();
        body.TypeParams = body.TypeParams.OrEmpty().Concat(parameters.Select(p => (BirTypeParameter)p.DeepClone())).ToArray();
        StaticBodyLift.RewriteLexicalTypes(body, type => TypedExecutableFrames.RewriteType(type, variable =>
            variable.Scope == "type" ? variable with { Scope = "method", I = offset + variable.I } : null));
        if (!addReceiver) return;
        // This is the exact lexical receiver, not an arbitrary K<T> value
        // that could be published through its existential interface.
        var receiver = new BirParameter { Name = "$receiver", Outer = true, Type = new TypeNode.Fqn(owner.Name,
            // An inner application lists its own arguments first. Match the
            // declaration and application through their shared physical slots.
            Enumerable.Range(0, parameters.Length).Select(i => {
                var position = mapping.DispatchOwnerFrame.SourcePosition(i);
                return (TypeNode)new TypeNode.Tv("method", offset + mapping.OwnerFrame.PhysicalSlot(position).SourceIndex);
            }).ToArray()) };
        body.Params = new[] { receiver }.Concat(body.Params.OrEmpty()).ToArray();
        foreach (var statement in body.Body.OrEmpty())
            StaticBodyLift.RewriteThis((BirGraphValue)statement, receiver);
    }

    static IBirExpression ValueOrReference(ReferenceMetadataIndex references, TypeNode result, TypeNode token, IBirExpression value, IBirExpression reference) =>
        new BirConditional {
            Type = result, Cond = OptionalField<IBirExpression>.Of(ClrMemberResolution.Authored(references, new BirPropertyGet {
                Type = ClrMemberResolution.CoreOwner(references, "System.Type"), Name = "IsValueType", Static = false, Ret = new TypeNode.Fqn("kotlin.Boolean"),
                Recv = new BirClassReference { Type = token },
            })),
            Then = OptionalField<IBirExpression>.Of(value), Else = OptionalField<IBirExpression>.Of(reference),
        };

    internal static IBirExpression SelectRepresentation(ReferenceMetadataIndex references, NullableRepresentationFrame.Role role,
        TypeNode ordinary, TypeNode result, Func<TypeNode, IBirExpression> call)
    {
        if (role == NullableRepresentationFrame.Role.Nullable)
            return ValueOrReference(references, result, ordinary, call(new TypeNode.Fqn("object")), call(ordinary));
        var token = new BirClassReference { Type = ordinary };
        var boolean = new TypeNode.Fqn("kotlin.Boolean");
        IBirExpression box = LocalRuntimeStaticCalls.KotlinCall("DotKt.Runtime.CompilerServices.EnumRuntimeKt", "kotlinNeedsErasedListElement",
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
