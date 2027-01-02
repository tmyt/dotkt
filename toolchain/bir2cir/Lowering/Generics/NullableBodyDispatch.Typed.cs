using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using Role = DotKt.Bir.NullableRepresentationFrame.Role;

// Source slots at and after CapturedOwnerStart belong to the lexical
// TypeDef. A lifted body binds them on a method, but callers cannot choose
// independent witnesses for an already constructed receiver.
internal readonly record struct LocalBodyBinding(string Id, NullableRepresentationFrame Frame, int? CapturedOwnerStart = null);

static partial class NullableBodyDispatch
{
    // The terminal helper and its executable payload share one binder layout.
    // Physical variables are in declaration order; a receiver expression (in
    // particular an inner type) supplies arguments in application order.
    internal static NullableRepresentationFrame BodyFrame(NullableRepresentationFrame inputs,
        IEnumerable<(int Index, Role Role)> extra)
    {
        var slots = inputs.Companions.Concat(extra.Select(s => new NullableRepresentationFrame.Slot(s.Index, s.Role))).ToArray();
        IEnumerable<int> Indices(Role role) => slots.Where(s => s.Representation == role).Select(s => s.SourceIndex).Order();
        return new(inputs.SourceArity, Indices(Role.Nullable), storageIndices: Indices(Role.Storage),
            nullableStorageIndices: Indices(Role.NullableStorage), elementIndices: Indices(Role.Element),
            nullableElementIndices: Indices(Role.NullableElement), nonNullElementIndices: Indices(Role.NonNullElement),
            nonNullIndices: Indices(Role.NonNull));
    }

    internal static NullableRepresentationFrame ForExpansion(NullableRepresentationFrame body, int start,
        NullableRepresentationFrame owner, NullableRepresentationFrame dispatch)
    {
        var sources = Enumerable.Range(0, start).Concat(Enumerable.Range(0, owner.SourceArity)
            .Select(i => start + owner.PhysicalSlot(dispatch.SourcePosition(i)).SourceIndex)).ToArray();
        return body.ForApplication(sources, Enumerable.Range(0, body.PhysicalArity).ToArray());
    }

    internal static void Build(NullableRepresentationViews.Owner owner, BirFunctionDeclaration source, BirFunctionDeclaration entry,
        NullableRepresentationTypes mapping,
        NullableRepresentationDemand.Variables bodyDemand, Action<BirFunctionDeclaration, NullableRepresentationFrame> prepare,
        ReferenceMetadataIndex references, Action<Action> finishStorage = null)
    {
        var ownerFrame = mapping.OwnerFrame;
        var entryFrame = mapping.MethodFrame;
        // Hoist the whole lexical owner frame if the body needs an extra
        // owner companion. A receiver and its invariant arguments must use
        // the same binder; a constraint between two binders is not identity.
        var ownerSlots = bodyDemand.Missing("type", ownerFrame).ToArray();
        var aliasHost = !source.Static.OrDefault() && owner.Node is BirClassDefinition
            && references != null && AliasHelperHoist.IsAliasTypeDef(owner.Name, references, out var alias)
                ? ReferenceMetadataIndex.HelperTypeName(alias) : null;
        var lift = ownerSlots.Length != 0 || aliasHost != null;
        var inputs = lift ? entryFrame.Concat(ownerFrame) : entryFrame;
        var missing = bodyDemand.Missing("method", entryFrame)
            .Select(slot => (Index: slot.SourceIndex, Role: slot.Representation))
            .Concat(ownerSlots.Select(slot => (Index: entryFrame.SourceArity + slot.SourceIndex, Role: slot.Representation)))
            .ToArray();
        if (missing.Length == 0) return;
        // The body moves through a chain of private helpers. Suspension belongs
        // to that body and must cross every generated forwarding edge.
        var suspend = source.Mods.OrDefault()?.Suspend.OrDefault() == true;
        var addReceiver = lift && !source.Static.OrDefault();
        var isStatic = lift || owner.Node is BirFileDeclaration || source.Static.OrDefault();
        var openParameters = lift ? source.TypeParams.OrEmpty().Select(p => (BirTypeParameter)p.DeepClone()).ToArray() : null;
        // The owner's constraints have already been projected. The helper
        // gets its own frame and must start with the source bounds, just
        // like the entry's method parameters.
        var ownerParameters = lift ? owner.Parameters.OrEmpty().Select((parameter, index) =>
            owner.Facts?.Bounds.TryGetValue(index, out var bounds) == true
                ? parameter with { Constraints = bounds } : parameter).ToArray() : null;
        if (lift) LiftOwner(source, owner, mapping, addReceiver, aliasHost, ownerParameters);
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
        for (int step = 0; step < missing.Length; step++)
        {
            var frame = BodyFrame(inputs, missing.Take(step + 1));
            var suffix = 0;
            string name;
            do { name = "$nullableBody$" + suffix++; } while (!names.Add(name));
            var helper = new BirFunctionDeclaration {
                Name = name, Vis = "private", Static = isStatic, KotlinStatic = source.KotlinStatic,
                Virtual = false, Override = false, Abstract = false,
                Params = source.Params.HasValue ? source.Params.Value.Select(BodyParameter).ToArray() : source.Params,
                Ret = source.Ret, TypeParams = source.TypeParams.HasValue
                    ? source.TypeParams.Value.Select(parameter => (BirTypeParameter)parameter.DeepClone()).ToArray() : source.TypeParams,
                Attrs = Array.Empty<BirAttribute>(), Body = step == missing.Length - 1 ? source.Body.OrEmpty() : Array.Empty<IBirStatement>(),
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
                    ownerParameters, sourceParameters: true);
            }
            helper.LocalBodyEntry = new(helper.DeclarationId.Value, frame, lift ? entryFrame.SourceArity : null);
            methods.Add(helper);
            chain.Add((helper, frame));
        }
        if (source.Mods.OrDefault()?.Inline.OrDefault() == true)
        {
            var (implementation, bodyFrame) = chain[^1];
            entry.InlineImplementation = (implementation, addReceiver
                ? ForExpansion(bodyFrame, entryFrame.SourceArity, ownerFrame, mapping.DispatchOwnerFrame) : bodyFrame);
        }
        chain[^1].Item1.HostedSourceOrigin = source.HostedSourceOrigin;
        HostedDefinitionOrigins.Forward(entry);
        owner.Methods = methods.ToArray();
        for (var step = 0; step < missing.Length; step++)
        {
            var (current, currentFrame) = chain[step];
            var (target, targetFrame) = chain[step + 1];
            var (index, role) = missing[step];
            // Once lifted, even the declaring TypeSpec of a static call lives
            // in the current helper's method frame. Its physical order can
            // change at each edge as new representation arguments are added.
            var declaringType = lift && step != 0
                ? TypedExecutableFrames.RewriteType(ownerType, variable => {
                    var slot = ownerFrame.PhysicalSlot(variable.I);
                    return currentFrame.Variable(new TypeNode.Tv("method", entryFrame.SourceArity + slot.SourceIndex),
                        slot.Representation);
                })
                : ownerType;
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
                        Target = BirStaticTarget.Kotlin(target.DeclarationId, owner: BirGraphValue.CopyType(declaringType)),
                        LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(target), Method = target.Name,
                        Sig = signature, Args = values, TypeArgs = arguments, DynRet = current.Ret,
                        SuspendCall = suspend ? OptionalField<bool>.Of(true) : default,
                    };
                var call = new SelectedKotlinInstance(ownerType, target.DeclarationId.Value, target.Name.Value)
                    .Call(new BirThis(), signature, values, virtualDispatch: false) with { TypeArgs = arguments, DynRet = current.Ret };
                if (suspend) call.SuspendCall = true;
                return call;
            }
            bool Declared(Role representation) => inputs.Companions.Contains(new(index, representation));
            if (role == Role.NullableStorage && Declared(Role.Storage))
            {
                current.Body = new IBirStatement[] { new BirReturn { Value = OptionalField<IBirExpression>.Of(
                    SelectRepresentation(references, Role.Nullable, Supply(index, Role.Storage), current.Ret.Value, Call)) } };
            }
            else if (role is Role.Storage or Role.NullableStorage)
            {
                var call = Call(new TypeNode.Fqn("object"));
                if (role == NullableRepresentationFrame.Role.Storage && finishStorage != null)
                {
                    // A body-only slot defaults to erased storage. Use its ordinary
                    // witness only if the private helper actually needs a physical proof.
                    var variable = new TypeNode.Tv("method", index);
                    var slot = targetFrame.Variable(variable, role).I;
                    var ordinary = Supply(index, Role.Ordinary);
                    finishStorage(() => {
                        if (target.TypeParams.Value[slot].Constraints.OrEmpty().Length != 0)
                            ((BirGraphValue)call).ApplicationTypeArguments.Value[slot] = ordinary;
                    });
                }
                current.Body = new IBirStatement[] { new BirReturn { Value = OptionalField<IBirExpression>.Of(call) } };
            }
            else
            {
                var ordinary = Supply(index, Role.Ordinary);
                var qualifiedFromElement = role == Role.NonNullElement && Declared(Role.Element);
                var qualified = role == Role.NonNullElement && Declared(Role.NonNull)
                    ? Supply(index, Role.NonNull) : ordinary;
                var nullableFromElement = role == Role.NullableElement && Declared(Role.Element);
                var witness = nullableFromElement ? Supply(index, Role.Element) : qualified;
                var erased = !nullableFromElement && role is (Role.Element or Role.NullableElement or Role.NonNullElement) && Declared(Role.Storage)
                    ? Supply(index, Role.Storage) : null;
                current.Body = new IBirStatement[] { new BirReturn {
                    // Reified declarations carry the qualified value component.
                    // Otherwise an erased non-reified binder stays erased. An
                    // element on a constructed reference keeps its selected face.
                    Value = OptionalField<IBirExpression>.Of(qualifiedFromElement
                        ? ValueOrReference(references, current.Ret.Value, qualified,
                            Call(qualified), Call(Supply(index, Role.Element)))
                        : SelectRepresentation(references, nullableFromElement ? Role.Nullable : role,
                            witness, current.Ret.Value, Call, erased)),
                } };
            }
        }
    }

    // The helper receives the implementation's values, not a second
    // declaration of the Kotlin API. Only the selected entry owns receiver
    // and context roles, defaults, annotations and the source signature.
    // The executable still needs the logical origin of erased parameters.
    static BirParameter BodyParameter(BirParameter parameter) => (BirParameter)new BirParameter {
        Binding = parameter.Binding, Name = parameter.Name, Type = parameter.Type, Outer = parameter.Outer,
        SharedCellType = parameter.SharedCellType, SuspendFnTypePre = parameter.SuspendFnTypePre,
        FunctionSignatureType = parameter.FunctionSignatureType, KotlinType = parameter.KotlinType,
    }.DeepClone();

    static void LiftOwner(BirFunctionDeclaration body, NullableRepresentationViews.Owner owner, NullableRepresentationTypes mapping,
        bool addReceiver, string aliasHost, BirTypeParameter[] parameters)
    {
        var offset = mapping.MethodFrame.SourceArity;
        body.TypeParams = body.TypeParams.OrEmpty().Concat(parameters.Select(p => (BirTypeParameter)p.DeepClone())).ToArray();
        TypeNode Rebase(TypeNode type) => TypedExecutableFrames.RewriteType(type, variable =>
            variable.Scope == "type" ? variable with { Scope = "method", I = offset + variable.I } : null);
        StaticBodyLift.RewriteLexicalTypes(body, Rebase);
        // This parameter fact is frozen for declaration-signature rewriting,
        // but the moved body uses it to track erased values in its own frame.
        foreach (var parameter in body.Params.OrEmpty())
            if (parameter.KotlinType.HasValue) parameter.KotlinType = Rebase(parameter.KotlinType.Value);
        if (!addReceiver) return;
        // Only a real instance body owns the exact lexical receiver. An alias
        // is moved to a static helper whose receiver is a value parameter.
        var receiver = new BirParameter { Name = "$receiver", Type = new TypeNode.Fqn(owner.Name,
            // An inner application lists its own arguments first. Match the
            // declaration and application through their shared physical slots.
            parameters.Length == 0 ? null : Enumerable.Range(0, parameters.Length).Select(i => {
                var position = mapping.DispatchOwnerFrame.SourcePosition(i);
                return (TypeNode)new TypeNode.Tv("method", offset + mapping.OwnerFrame.PhysicalSlot(position).SourceIndex);
            }).ToArray()) };
        if (aliasHost == null) receiver.Outer = true;
        else AliasHelperHoist.PlaceSyntheticReceivers(body, owner.Name, aliasHost);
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
        TypeNode ordinary, TypeNode result, Func<TypeNode, IBirExpression> call, TypeNode erased = null)
    {
        BirClassReference Token() => new() { Type = ordinary };
        var boolean = new TypeNode.Fqn("kotlin.Boolean");
        IBirExpression NeedsErasure(bool nullable) => LocalRuntimeStaticCalls.KotlinCall("DotKt.Runtime.CompilerServices.EnumRuntimeKt", "kotlinNeedsErasedListElement",
            new TypeNode.Fn(false, boolean, [new TypeNode.Fqn("kotlin.Any"), boolean]),
            new TypeNode.Fqn("System.Boolean"), [new TypeNode.Fqn("System.Object"), new TypeNode.Fqn("System.Boolean")],
            Token(), new BirConstant { Type = boolean, Value = new BirLiteral.BooleanLiteral(nullable) });
        BirConditional Choose(IBirExpression test, IBirExpression yes, IBirExpression no) => new() {
            Type = result, Cond = OptionalField<IBirExpression>.Of(test),
            Then = OptionalField<IBirExpression>.Of(yes), Else = OptionalField<IBirExpression>.Of(no),
        };
        var obj = new TypeNode.Fqn("object");
        if (role == Role.Nullable) return ValueOrReference(references, result, ordinary, call(obj), call(ordinary));
        // A declared storage witness supplies Kotlin constructed references.
        // A nullable value element still boxes, even if that witness is a value type.
        if (role == Role.NullableElement && erased != null)
            return Choose(NeedsErasure(false), call(erased), ValueOrReference(references, result, ordinary, call(obj), call(ordinary)));
        return Choose(NeedsErasure(role == Role.NullableElement), call(erased ?? obj), call(ordinary));
    }
}
