using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ClrEventImplBinding
{
    // Both the source owner application and the event declaration have
    // already been selected. The EventDef owns the actual accessor MethodDefs.
    internal static void BindLocalSubscriptionsAll(IReadOnlyList<BirFileDeclaration> roots)
    {
        var events = new Dictionary<(string Owner, string Id), (IBirTypeDeclaration Type, BirClrEventBacking Event)>();
        foreach (var type in roots.SelectMany(root => root.Types.OrEmpty()))
            foreach (var declaration in type.ClrEvents.OrEmpty())
                if (declaration.EventDeclarationId.OrDefault() is { } id)
                {
                    events.Add((type.Name.Value, id), (type, declaration));
                    declaration.EventDeclarationId = default;
                }

        foreach (var root in roots) root.VisitChildSlots(Stamp);

        void Stamp(BirGraphSlot slot)
        {
            var node = slot.Value;
            if (node == null || node is IBirExecutablePayload) return;
            var (owner, id) = node switch {
                BirEventAdd value => (value.Type.OrDefault() as TypeNode.Fqn, value.EventDeclarationId.OrDefault()),
                BirEventRemove value => (value.Type.OrDefault() as TypeNode.Fqn, value.EventDeclarationId.OrDefault()),
                _ => default,
            };
            if (id != null && owner is not { KotlinAssembly: not null })
            {
                if (owner is not { DeclarationAssembly: null } || !events.TryGetValue((owner.Name, id), out var source))
                    throw new InvalidOperationException($"bir2cir: local event '{id}' has no selected declaration on '{owner?.Name}'");
                var arguments = SupertypeGraph.EffectiveArgs(owner, TypeParameterFrame.Count(source.Type))
                    ?? throw new InvalidOperationException($"bir2cir: selected local event '{id}' has no complete application of '{owner.Name}'");
                var definition = node is BirEventAdd ? source.Event.SelectedEventAccessors?.Add : source.Event.SelectedEventAccessors?.Remove;
                var accessor = definition == null ? null : source.Type.Methods.OrEmpty().SingleOrDefault(method => method.LocalMethodDefinition == definition);
                if (accessor == null)
                    throw new InvalidOperationException($"bir2cir: local event '{id}' has no selected accessor MethodDef");
                node = BindSourceSubscription(node, owner,
                    SupertypeGraph.SubstOwnerTvs(source.Event.DelegateType.Value, arguments), accessor);
                slot.Replace(node);
            }
            node.VisitChildSlots(Stamp);
        }
    }

    static BirGraphValue BindSourceSubscription(BirGraphValue node, TypeNode.Fqn owner,
        TypeNode delegateType, BirFunctionDeclaration selected)
    {
        var (receiver, handler) = node switch {
            BirEventAdd value => (value.Recv, value.Handler),
            BirEventRemove value => (value.Recv, value.Handler),
            _ => throw new InvalidOperationException("Not an event subscription"),
        };
        var accessor = selected.Name.Value;
        var identity = selected.DeclarationId.Value;
        var signature = selected.Params.Value.Select(FunctionSignatureIdentity.SignatureType).Select(Copy).ToArray();
        var cast = new BirCast { Type = Copy(delegateType), E = handler.IsPresent ? handler : OptionalField<IBirExpression>.Null };
        // Once the accessor is selected, event subscription is a call to that
        // declaration. Keep the handler's nominal conversion before the call
        // and let the ordinary method pipeline carry the selected operand.
        var arguments = new IBirExpression[] { cast };
        var result = new TypeNode.Fqn("kotlin.Unit");
        if (selected.Static.OrDefault()) return new BirCallStatic { Owner = Copy(owner), Method = accessor,
            DeclarationId = identity, Sig = signature, Args = arguments, Virtual = false, Ret = result, Sty = Copy(result) };
        // Keep ordinary dispatch until the receiver's physical constraints are
        // available; its selected declaration can move to an existential slot.
        return new BirCallInstance { OwnerType = Copy(owner), Method = accessor, DeclarationId = identity,
            Sig = signature, Recv = receiver.IsPresent ? receiver : OptionalField<IBirExpression>.Null,
            Args = arguments, Virtual = true, Ret = result, Sty = Copy(result) };
    }

    // Resolve cross-file raises after all synthesized raise methods exist. Copy the
    // exact selected signature; ilemit links it without selecting by name/arity.
    internal static void BindRaisesAll(IEnumerable<BirFileDeclaration> roots, ReferenceMetadataIndex refs)
    {
        var files = roots.ToArray();
        var signatures = new Dictionary<(string Owner, string Declaration), RaiseBinding>();
        foreach (var owner in files.SelectMany(file => file.Types.OrEmpty()))
        {
            if (!owner.Name.HasValue || !owner.Methods.HasValue) continue;
            foreach (var declaration in owner.ClrEvents.OrEmpty())
            {
                if (!declaration.EventRaiseDeclarationId.HasValue) continue;
                var identity = declaration.EventRaiseDeclarationId.Value;
                var method = owner.Methods.Value.Single(candidate => candidate.DeclarationId.OrDefault() == identity);
                signatures.Add((owner.Name.Value, identity), new RaiseBinding(method.Name.OrDefault(),
                    method.Params.Value.Select(FunctionSignatureIdentity.SignatureType).ToArray(), identity, method.Static.OrDefault()));
                declaration.EventRaiseDeclarationId = default;
            }
        }
        foreach (var file in files)
        {
            var names = new BirTemporaryNames(file);
            file.VisitChildSlots(slot => BindSourceRaise(slot, refs, signatures, names));
        }
    }

    static void BindSourceRaise(BirGraphSlot slot, ReferenceMetadataIndex refs,
        IReadOnlyDictionary<(string Owner, string Declaration), RaiseBinding> signatures, BirTemporaryNames names)
    {
        var node = slot.Value;
        if (node == null || node is IBirExecutablePayload) return;
        node.VisitChildSlots(child => BindSourceRaise(child, refs, signatures, names));
        if (node is not BirEventRaise raise) return;
        var owner = raise.Type.OrDefault() as TypeNode.Fqn
            ?? throw new InvalidOperationException("bir2cir: event raise has no declaring owner type");
        var name = raise.Event.OrDefault();
        var prelude = new List<IBirStatement>();
        var receiver = raise.Recv;
        IBirExpression[] Arguments(int expected)
        {
            var element = new TypeNode.Nullable(new TypeNode.Fqn("kotlin.Any"));
            if (!raise.PackedArgs.HasValue)
            {
                var direct = raise.Args.Value;
                if (direct.Length != expected)
                    throw new InvalidOperationException($"event raise '{owner.Name}.{name}' expects {expected} argument(s), got {direct.Length}");
                // Direct operands are the scalar form of vararg Any?. Keep that
                // value boundary even when there is no packed array to read.
                return direct.Select(value => (IBirExpression)new BirCast {
                    Type = element, E = OptionalField<IBirExpression>.Of(value),
                }).ToArray();
            }

            IBirExpression Bind(string stem, TypeNode type, IBirExpression value)
            {
                var id = names.Next(stem);
                prelude.Add(new BirVariable { Name = id, Type = Copy(type), Init = OptionalField<IBirExpression>.Of(value) });
                return new BirLocal { Name = id, Sty = Copy(type) };
            }
            if (receiver.HasValue && receiver.Value is not BirThis)
                receiver = OptionalField<IBirExpression>.Of(Bind("dotkt$eventReceiver",
                    ((BirGraphValue)receiver.Value).ResultTypeStamp ?? owner, receiver.Value));
            var packed = Bind("dotkt$eventArgs", new TypeNode.Array(element), raise.PackedArgs.Value);
            BirLocal Read() => (BirLocal)((BirGraphValue)packed).DeepClone();
            BirConstant Int(int n) => new() { Type = new TypeNode.Fqn("kotlin.Int"), Value = new BirLiteral.IntegerLiteral(n) };
            prelude.Add(new BirIf { Branches = new[] { new BirBranch {
                Cond = new BirBinaryOperation { Op = "!=", Lhs = new BirArrayLength { Array = Read() }, Rhs = Int(expected) },
                Body = new IBirStatement[] { new BirThrow { Value = new BirNew {
                    Type = new TypeNode.Fqn("System.ArgumentException"), Args = Array.Empty<IBirExpression>(), ArgTypes = Array.Empty<TypeNode>(),
                } } },
            } } });
            return Enumerable.Range(0, expected).Select(i => (IBirExpression)new BirArrayGet {
                Array = Read(), Index = Int(i), Elem = element,
            }).ToArray();
        }

        BirGraphValue call;
        if (owner.DeclarationAssembly == null && raise.EventDeclarationId.OrDefault() is { } selectedId)
        {
            if (!signatures.TryGetValue((owner.Name, RaiseIdentity(selectedId)), out var local))
                throw new InvalidOperationException($"bir2cir: selected Kotlin event '{owner.Name}.{name}' has no local raise accessor");
            var arguments = Arguments(local.Signature.Length);
            call = local.IsStatic
                ? new BirCallStatic { Owner = Copy(owner), Method = local.Name, Sig = local.Signature.Select(Copy).ToArray(),
                    DeclarationId = local.DeclarationId, Virtual = false, Args = arguments }
                : new BirCallInstance { OwnerType = Copy(owner), Method = local.Name, Sig = local.Signature.Select(Copy).ToArray(),
                    DeclarationId = local.DeclarationId, Virtual = true, Recv = receiver.IsPresent ? receiver : OptionalField<IBirExpression>.Null,
                    Args = arguments };
        }
        else
        {
            TypeNode.Fqn declaring;
            System.Reflection.MethodInfo method;
            if (owner.KotlinAssembly != null && raise.EventDeclarationId.OrDefault() is { } published)
            {
                declaring = owner;
                method = refs.ReadPublishedMethodDefinition(owner, RaiseIdentity(published));
            }
            else
            {
                if (raise.NativeEvent.OrDefault() is not { RaiseKey.HasValue: true } native)
                    throw new InvalidOperationException($"bir2cir: cannot raise the .NET event '{name}' on '{owner.Name}' — you can only raise an "
                        + "event you DECLARE in Kotlin (`override val E by clrEvent()`), not a consumed foreign .NET event");
                declaring = ApplySelectedEventOwner(owner, native);
                var isInstance = DotKt.Toolchain.RawSignatureTypeProvider<object>.MethodKeyIsInstance(native.RaiseKey.Value);
                (_, method) = ClrMemberResolution.SelectedEventAccessor(refs, declaring, !isInstance, native.RaiseKey.Value);
            }
            var arguments = Arguments(method.GetParameters().Length);
            // The MethodDef identifies the raise accessor, not necessarily the final
            // dispatch slot. Its projected bridge may accept object rather than T.
            const ClrMemberResolution.OperandBinding operands = ClrMemberResolution.OperandBinding.FinalSlot;
            call = method.IsStatic
                ? ClrMemberResolution.ExactStaticCall(null, refs, method, declaring, arguments, operands)
                : ClrMemberResolution.ExactInstanceCall(null, refs, method, declaring, receiver.OrDefault(), arguments, operands);
            // A Kotlin-compiled raise accessor keeps the identity its MethodDef publishes. A receiver
            // later erased to an existential carrier re-targets the call to the slot of exactly that
            // declaration; the accessor name never selects one.
            if (ReferenceMetadataReader.ReadMethodDefinitionId(method) is { } selectedRaise)
                switch (call)
                {
                    case BirCallInstance exact: exact.DeclarationId = selectedRaise; break;
                    case BirCallStatic invocation: invocation.DeclarationId = selectedRaise; break;
                }
        }
        // Kotlin super access is an instance declaration access. Restore the
        // original derived this instead of the exact binder's base cast.
        if (raise.Super.OrDefault() && call is BirCallInstance instance)
        { instance.Super = true; instance.Virtual = false; instance.Recv = receiver.IsPresent ? receiver : OptionalField<IBirExpression>.Null; }
        slot.Replace(prelude.Count == 0 ? call : new BirValueBlock { Stmts = prelude.ToArray(),
            Result = OptionalField<IBirExpression>.Of((IBirExpression)call), Sty = new TypeNode.Fqn("kotlin.Unit") });
    }
}
