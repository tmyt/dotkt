using System.Reflection;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ClrEventImplBinding
{
    // Resolve the source event on its constructed inheritance edge. Its
    // EventDef already owns the accessor identities; never select them again.
    sealed class LocalEventResolver(
        IReadOnlyDictionary<string, SupertypeGraph.Def> definitions,
        IReadOnlyDictionary<string, IBirTypeDeclaration> owners)
    {
        static BirFunctionDeclaration Accessor(IBirTypeDeclaration owner, MethodDefinitionIdentity identity)
        {
            var selected = identity == null ? null : owner.Methods.OrEmpty().SingleOrDefault(method => method.LocalMethodDefinition == identity);
            return selected ?? throw new InvalidOperationException(
                $"bir2cir: local event on '{owner.Name.Value}' has no selected accessor declaration");
        }

        LocalEventBinding FromOwner(TypeNode.Fqn owner, string name)
        {
            if (owner.DeclarationAssembly != null || !definitions.ContainsKey(owner.Name)) return null;
            var pending = new Queue<TypeNode.Fqn>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            pending.Enqueue(owner);
            while (pending.Count != 0)
            {
                var count = pending.Count;
                var matches = new List<LocalEventBinding>();
                for (var index = 0; index < count; index++)
                {
                    var spec = pending.Dequeue();
                    if (spec.DeclarationAssembly != null || !seen.Add(SupertypeGraph.TypeKey(spec))
                        || !definitions.TryGetValue(spec.Name, out var definition)) continue;
                    var arguments = SupertypeGraph.EffectiveArgs(spec, definition.Arity);
                    if (arguments == null)
                        throw new InvalidOperationException($"bir2cir: local clrEvent owner '{spec.Name}' has {definition.Arity} type parameter(s), "
                            + "but the subscription owner does not carry that constructed argument vector");
                    var declaring = owners[definition.Name];
                    foreach (var declaration in declaring.ClrEvents.OrEmpty())
                    {
                        if (declaration.K.OrDefault() != "clrEventDecl" || declaration.Name.OrDefault() != name) continue;
                        var delegateType = declaration.DelegateType.OrDefault()
                            ?? throw new InvalidOperationException($"bir2cir: local clrEvent '{spec.Name}.{name}' has no concrete delegate type");
                        var accessors = declaration.SelectedEventAccessors;
                        matches.Add(new LocalEventBinding(SupertypeGraph.SubstOwnerTvs(delegateType, arguments), spec,
                            Accessor(declaring, accessors?.Add), Accessor(declaring, accessors?.Remove)));
                    }
                    foreach (var parent in definition.Interfaces)
                        if (SupertypeGraph.SubstOwnerTvs(parent, arguments) is TypeNode.Fqn constructed) pending.Enqueue(constructed);
                    if (definition.Base != null && SupertypeGraph.SubstOwnerTvs(definition.Base, arguments) is TypeNode.Fqn baseType)
                        pending.Enqueue(baseType);
                }
                if (matches.Count == 0) continue;
                var distinct = Distinct(matches);
                if (distinct.Length != 1)
                    throw new InvalidOperationException($"bir2cir: local clrEvent '{owner.Name}.{name}' resolves to {distinct.Length} "
                        + "different accessor declarations at the same inheritance depth");
                return distinct[0];
            }
            return null;
        }

        static LocalEventBinding[] Distinct(IEnumerable<LocalEventBinding> matches)
            => matches.GroupBy(match => SupertypeGraph.TypeKey(match.AccessorOwner), StringComparer.Ordinal).Select(group => group.First()).ToArray();

        internal LocalEventBinding Resolve(TypeNode owner, string name, Func<TypeNode.Tv, IEnumerable<TypeNode>> constraints)
        {
            if (name == null) return null;
            if (owner is TypeNode.Fqn named) return FromOwner(named, name);
            if (owner is not TypeNode.Tv variable || constraints(variable) is not { } bounds) return null;
            var matches = Distinct(bounds.OfType<TypeNode.Fqn>().Select(bound => FromOwner(bound, name)).Where(binding => binding != null));
            if (matches.Length > 1)
                throw new InvalidOperationException($"bir2cir: local clrEvent '{name}' on '{variable.Scope}' type parameter {variable.I} resolves to "
                    + $"{matches.Length} different accessor declarations");
            return matches.SingleOrDefault();
        }
    }

    // Bind cross-file local subscriptions after every event backing has its concrete
    // declaration. Referenced events remain for ClrMemberResolution's EventInfo path.
    internal static void BindLocalSubscriptionsAll(IReadOnlyList<BirFileDeclaration> roots)
    {
        var definitions = SupertypeGraph.CollectSource(roots);
        // These are the actual writers associated with CollectSource's last
        // declaration occurrence, not a second declaration-selection policy.
        var owners = new Dictionary<string, IBirTypeDeclaration>(StringComparer.Ordinal);
        foreach (var owner in roots.SelectMany(file => file.Types.OrEmpty()))
            if (owner.Name.HasValue) owners[owner.Name.Value] = owner;
        var resolver = new LocalEventResolver(definitions, owners);
        var empty = Array.Empty<BirTypeParameter>();
        var scopes = new Dictionary<BirGraphValue, (BirTypeParameter[] Owner, BirTypeParameter[] Method, string Assembly)>(ReferenceEqualityComparer.Instance);
        foreach (var root in roots)
        {
            var assembly = root.DeclarationAssembly.OrDefault();
            scopes[root] = (empty, empty, assembly);
            foreach (var method in root.Methods.OrEmpty()) scopes[method] = (empty, method.TypeParams.OrDefault() ?? empty, assembly);
            foreach (var owner in root.Types.OrEmpty())
            {
                var frame = TypeParameterFrame.CloneDeclarations(owner);
                scopes[(BirGraphValue)owner] = (frame, empty, assembly);
                foreach (var constructor in owner.Ctors.OrEmpty()) scopes[constructor] = (frame, empty, assembly);
                foreach (var method in owner.Methods.OrEmpty()) scopes[method] = (frame, method.TypeParams.OrDefault() ?? empty, assembly);
            }
        }
        foreach (var root in roots)
            root.VisitChildSlots(slot => Stamp(slot, empty, empty));

        void Stamp(BirGraphSlot slot, BirTypeParameter[] ownerParameters, BirTypeParameter[] methodParameters)
        {
            var node = slot.Value;
            if (node == null || node is IBirExecutablePayload) return;
            if (scopes.TryGetValue(node, out var scope)) (ownerParameters, methodParameters) = (scope.Owner, scope.Method);
            var (owner, name) = node switch {
                BirEventAdd value when !value.NativeMethodKey.HasValue => (value.Type.OrDefault(), value.Event.OrDefault()),
                BirEventRemove value when !value.NativeMethodKey.HasValue => (value.Type.OrDefault(), value.Event.OrDefault()),
                _ => ((TypeNode)null, (string)null),
            };
            var binding = resolver.Resolve(owner, name, variable => {
                var frame = variable.Scope == "type" ? ownerParameters : variable.Scope == "method" ? methodParameters : null;
                return frame != null && variable.I >= 0 && variable.I < frame.Length ? frame[variable.I].Constraints.OrDefault() : null;
            });
            if (binding != null)
            {
                var accessor = node is BirEventAdd ? binding.Add : binding.Remove;
                node = BindSourceSubscription(node, binding, accessor, scopes[accessor].Assembly);
                if (!ReferenceEquals(node, slot.Value)) slot.Replace(node);
            }
            node.VisitChildSlots(child => Stamp(child, ownerParameters, methodParameters));
        }
    }

    static BirGraphValue BindSourceSubscription(BirGraphValue node, LocalEventBinding binding,
        BirFunctionDeclaration selected, string declarationAssembly)
    {
        var (isStatic, receiver, handler) = node switch {
            BirEventAdd value => (value.Static.OrDefault(), value.Recv, value.Handler),
            BirEventRemove value => (value.Static.OrDefault(), value.Recv, value.Handler),
            _ => throw new InvalidOperationException("Not an event subscription"),
        };
        var accessor = selected.Name.Value;
        if (!selected.DeclarationId.HasValue)
            selected.DeclarationId = EventAccessorIdentity(declarationAssembly, binding.AccessorOwner.Name, accessor);
        var identity = selected.DeclarationId.Value;
        var signature = selected.Params.Value.Select(FunctionSignatureIdentity.SignatureType).Select(Copy).ToArray();
        var cast = new BirCast { Type = Copy(binding.DelegateType), E = handler.IsPresent ? handler : OptionalField<IBirExpression>.Null };
        // Once the accessor is selected, event subscription is a call to that
        // declaration. Keep the handler's nominal conversion before the call
        // and let the ordinary method pipeline carry the selected operand.
        var arguments = new IBirExpression[] { cast };
        var result = new TypeNode.Fqn("kotlin.Unit");
        if (isStatic) return new BirCallStatic { Owner = Copy(binding.AccessorOwner), Method = accessor,
            DeclarationId = identity, Sig = signature, Args = arguments, Virtual = false, Ret = result, Sty = Copy(result) };
        // Keep ordinary dispatch until the receiver's physical constraints are
        // available; its selected declaration can move to an existential slot.
        return new BirCallInstance { OwnerType = Copy(binding.AccessorOwner), Method = accessor, DeclarationId = identity,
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
            if (raise.NativeEvent.OrDefault() is not { RaiseKey.HasValue: true } native)
                throw new InvalidOperationException($"bir2cir: cannot raise the .NET event '{name}' on '{owner.Name}' — you can only raise an "
                    + "event you DECLARE in Kotlin (`override val E by clrEvent()`), not a consumed foreign .NET event");
            var declaring = ApplySelectedEventOwner(owner, native);
            var isInstance = DotKt.Toolchain.RawSignatureTypeProvider<object>.MethodKeyIsInstance(native.RaiseKey.Value);
            var (_, method) = ClrMemberResolution.SelectedEventAccessor(refs, declaring, !isInstance, native.RaiseKey.Value);
            var arguments = Arguments(method.GetParameters().Length);
            // The MethodDef identifies the raise accessor, not necessarily the final
            // dispatch slot. Its projected bridge may accept object rather than T.
            const ClrMemberResolution.OperandBinding operands = ClrMemberResolution.OperandBinding.FinalSlot;
            call = method.IsStatic
                ? ClrMemberResolution.ExactStaticCall(null, refs, method, declaring, arguments, operands)
                : ClrMemberResolution.ExactInstanceCall(null, refs, method, declaring, receiver.OrDefault(), arguments, operands);
        }
        // Kotlin super access is an instance declaration access. Restore the
        // original derived this instead of the exact binder's base cast.
        if (raise.Super.OrDefault() && call is BirCallInstance instance)
        { instance.Super = true; instance.Virtual = false; instance.Recv = receiver.IsPresent ? receiver : OptionalField<IBirExpression>.Null; }
        slot.Replace(prelude.Count == 0 ? call : new BirValueBlock { Stmts = prelude.ToArray(),
            Result = OptionalField<IBirExpression>.Of((IBirExpression)call), Sty = new TypeNode.Fqn("kotlin.Unit") });
    }
}
