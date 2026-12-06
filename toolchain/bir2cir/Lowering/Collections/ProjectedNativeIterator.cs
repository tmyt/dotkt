using System.Reflection;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Consume an imported iteration view. In particular, finding IEnumerable on
// the receiver is not evidence that that interface supplied iterator().
static class ProjectedNativeIterator
{
    const string CursorField = "_cursor";
    const string HelperOwner = "kotlin.collections.ClrIteratorBridgeKt";
    sealed record AdapterKey(TypeNode.Fqn Declaration, NativeIteratorProtocol Protocol);
    internal static string Selection(BirCallInstance call) =>
        call.ExternalMember.OrDefault()?.IteratorProtocol.OrDefault();

    internal static IEnumerable<string> ApplyAll(IReadOnlyList<BirFileDeclaration> roots,
        ReferenceMetadataIndex refs, SourceHelperBinder helpers)
    {
        var adapters = new Dictionary<AdapterKey, BirClassDefinition>();
        var generated = new List<BirClassDefinition>();
        foreach (var root in roots)
        {
            generated.Clear();
            Walk(root);
            if (generated.Count != 0) root.Types = root.Types.OrEmpty().Concat(generated).ToArray();
        }
        return adapters.Values.Select(adapter => adapter.Name.Value);

        BirGraphValue Walk(BirGraphValue node)
        {
            if (node == null || node is IBirExecutablePayload or BirAttribute or BirOverride) return node;
            // Only the authored iterator initializer owns the choice. Do not
            // inspect an iterator call in the body to select the outer loop.
            if (node is BirForIn loop && SelectedLoopFallback(loop) is { } fallback)
                return Walk(fallback);
            node.VisitChildSlots(slot => slot.Replace(Walk(slot.Value)));
            if (node is not BirCallInstance call || Selection(call) is not { } selection) return node;
            var bound = Lower(call, selection, refs, adapters, generated);
            var declaration = helpers.Select(HelperOwner, bound.Method.Value, bound.TypeArgs.Value.Length, bound.Sig.Value);
            bound.DeclarationId = declaration.Identity;
            bound.Ret = bound.Sty = OptionalField<TypeNode>.Of(call.Sty.OrDefault() ?? call.Ret.OrDefault());
            return bound;
        }
    }

    static BirBlock SelectedLoopFallback(BirForIn loop)
    {
        if (loop.Fallback.OrDefault() is not BirBlock fallback ||
            fallback.Body.OrEmpty().FirstOrDefault() is not BirVariable variable) return null;
        IBirExpression initializer = variable.Init.OrDefault();
        while (initializer is BirCallEvaluation evaluation) initializer = evaluation.Expr.OrDefault();
        return initializer is BirCallInstance call && Selection(call) != null ? fallback : null;
    }

    internal sealed record Slot(MethodInfo Definition, TypeNode.Fqn Owner, MemberRefNode Reference, TypeNode Result)
    {
        internal IBirExpression Invoke(IBirExpression receiver, TypeNode.Fqn receiverType, ReferenceMetadataIndex refs,
            bool super = false)
        {
            // Keep the original receiver location. Casting a mutating struct
            // cursor here would make MoveNext act on a copy.
            var reference = BirMemberReference.FromPhysical(Reference);
            if (refs.IsValueType(receiverType) && Definition.DeclaringType.IsInterface)
                return new BirConstrainedCall {
                    Iface = Owner, RecvType = receiverType, Method = Reference.Name, Recv = E(receiver),
                    Args = Array.Empty<IBirExpression>(),
                    Ret = Result, Sty = Result, MemberRef = reference, Sig = Reference.ParameterTypes,
                    CalleeParams = Reference.ParameterTypes, CalleeRet = Reference.ReturnType,
                };
            return new BirNativeInstance {
                Type = Owner, Method = Reference.Name, Recv = E(receiver), Args = Array.Empty<IBirExpression>(),
                Ret = Result, Sty = Result,
                MemberRef = reference, Sig = Reference.ParameterTypes, CalleeParams = Reference.ParameterTypes,
                ResolvedMemberReturn = Reference.ReturnType,
                Dispatch = super || Definition.DeclaringType.IsValueType ? "call" : "callvirt",
            };
        }
    }

    internal sealed record Protocol(Slot Factory, Slot Advance, Slot Current)
    {
        internal static Protocol Bind(ReferenceMetadataIndex refs, NativeIteratorProtocol selection, TypeNode[] arguments)
        {
            Slot Resolve(NativeIteratorSlot slot)
            {
                var owner = (TypeNode.Fqn)SupertypeGraph.SubstOwnerTvs(slot.Owner, arguments);
                var definition = refs.ResolveSelectedType(slot.Owner);
                var ownerArgs = owner.Args ?? [];
                if (definition.GetGenericArguments().Length != ownerArgs.Length)
                    throw new InvalidOperationException($"Invalid declaring frame for the selected CLR iterator slot '{owner.Name}.{slot.Member}'");
                var method = definition.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                    .SingleOrDefault(method => method.Name == slot.Member && !method.IsGenericMethod &&
                        method.GetParameters().Length == 0 && refs.MatchesNativeMethod(method, slot.MethodKey))
                    ?? throw new InvalidOperationException($"Missing selected CLR iterator declaration '{owner.Name}.{slot.Member}'");
                var reference = ClrMemberReferences.MemberRefOf(refs, null, method, MemberRefNode.Kinds.Method,
                    definition, ownerArgs, exactSignature: true);
                return new Slot(method, ClrMemberResolution.ExactDeclaringOwner(reference), reference,
                    SupertypeGraph.SubstOwnerTvs(reference.ReturnType, ownerArgs));
            }
            return new Protocol(Resolve(selection.Factory), Resolve(selection.Advance), Resolve(selection.Current));
        }
    }

    static BirCallStatic Lower(BirCallInstance call, string selection, ReferenceMetadataIndex refs,
        Dictionary<AdapterKey, BirClassDefinition> adapters, List<BirClassDefinition> generated)
    {
        if (call.OwnerType.OrDefault() is not TypeNode.Fqn owner || call.Recv.OrDefault() is not { } receiver)
            throw new InvalidOperationException("Selected CLR iterator has no receiver declaration frame");
        var sourceArgs = owner.Args ?? [];
        var external = call.ExternalMember.Value;
        if (external.Owner.Value.Type is not TypeNode.Fqn factoryOwner)
            throw new InvalidOperationException("Selected CLR iterator has no factory declaration owner");
        var descriptor = NativeIteratorProtocol.Decode(factoryOwner, external.Member.Value, selection);
        var closed = Protocol.Bind(refs, descriptor, sourceArgs);
        if (closed.Factory.Result is not TypeNode.Fqn cursor || refs.IsByRefLikeFqn(cursor))
            throw new InvalidOperationException($"CLR iterator '{owner.Name}' cannot store its cursor in a Kotlin Iterator");
        var result = IterationValue(closed.Current.Result);
        if (result is TypeNode.Ptr or TypeNode.FnPtr ||
            result is TypeNode.Fqn named && refs.IsByRefLikeFqn(named))
            throw new InvalidOperationException($"CLR iterator '{owner.Name}' yields a value that cannot be boxed by a Kotlin Iterator");
        var factory = closed.Factory.Invoke(receiver, owner, refs, call.Super.OrDefault());

        // Use the existing adapter contract (including repeated hasNext and
        // past-end next). The generated IEnumerator transfers only the exact
        // cursor and its Current/MoveNext slots, never a fresh factory choice.
        var key = new AdapterKey(owner with { Args = null }, descriptor);
        if (!adapters.TryGetValue(key, out var adapter))
        {
            var parameters = refs.SelectedOwnerTypeParametersInPhysicalFrame(owner, nativeNames: true, scopedConstraints: true);
            var openArgs = Enumerable.Range(0, parameters.Length).Select(i => (TypeNode)new TypeNode.Tv("type", i)).ToArray();
            var open = Protocol.Bind(refs, descriptor, openArgs);
            var name = "dotkt$StructuralIterator$" + (adapters.Count + 1);
            adapter = Adapter(name, parameters, openArgs, open, refs);
            adapters.Add(key, adapter);
            generated.Add(adapter);
        }
        return new BirCallStatic {
            Owner = new TypeNode.Fqn(HelperOwner), Method = "iteratorOverRawEnumerator",
            TypeArgs = Array.Empty<TypeNode>(), Sig = new TypeNode[] { new TypeNode.Fqn("kotlin.Any") },
            Args = new IBirExpression[] { new BirNew {
                Type = Constructed(adapter.Name.Value, sourceArgs), Args = new[] { factory },
                ArgTypes = new TypeNode[] { cursor }, LocalCtorIndex = 0,
            } },
        };
    }

    // The selected getter's managed-reference return is read as a value
    // (the normal imported property contract). Its element must still be
    // representable in the adapter's erased Current slot.
    static TypeNode IterationValue(TypeNode type) => type switch {
        TypeNode.Mod modifier => IterationValue(modifier.Of),
        TypeNode.ByRef reference => IterationValue(reference.Of),
        _ => type,
    };

    static OptionalField<IBirExpression> E(IBirExpression expression) => OptionalField<IBirExpression>.Of(expression);

    static TypeNode.Fqn Constructed(string name, TypeNode[] arguments) =>
        new(name, arguments.Length > 0 ? arguments : null);

    static BirClassDefinition Adapter(string name, BirTypeParameter[] parameters, TypeNode[] arguments,
        Protocol protocol, ReferenceMetadataIndex refs)
    {
        var definition = refs.CoreCollectionType("System.Collections.IEnumerator")
            ?? throw new InvalidOperationException("Missing CLR iterator interface in the target framework");
        var raw = ReferenceMetadataIndex.ClrDefinitionType(definition);
        var boolean = new TypeNode.Fqn("System.Boolean");
        var reference = new TypeNode.Fqn("System.Object");
        var none = new TypeNode.Fqn("void");
        var cursor = (TypeNode.Fqn)protocol.Factory.Result;
        var self = Constructed(name, arguments);
        BirFieldGet Cursor() => new() { OwnerType = self, Recv = E(new BirThis()), Name = CursorField, Ret = cursor };
        BirFunctionDeclaration Slot(string member, TypeNode result, IBirStatement statement) => new() {
            Name = member, Params = Array.Empty<BirParameter>(), Ret = result, Body = new[] { statement },
            Vis = "public", Virtual = true,
            Generated = true, BodyTerminates = true, SpecialName = member == "get_Current",
            ClrInterfaceImpls = new[] { new BirMethodImpl {
                Owner = raw, Member = member, Arity = 0, Params = Array.Empty<TypeNode>(), Ret = result,
            } },
        };
        return new BirClassDefinition {
            Name = name, Kind = "class", Generated = true, Final = true, Vis = "internal", BeforeFieldInit = true,
            TypeParams = parameters, Base = OptionalField<TypeNode>.Null, Interfaces = new TypeNode[] { raw },
            Fields = new[] { new BirFieldDeclaration { Name = CursorField, Type = cursor, Vis = "private" } },
            Ctors = new[] { new BirConstructor {
                Params = new[] { new BirParameter { Name = "cursor", Type = cursor } }, Vis = "public",
                BaseArgs = OptionalField<IBirExpression[]>.Null, ThisArgs = OptionalField<IBirExpression[]>.Null,
                Body = new IBirStatement[] { new BirSetField { OwnerType = self, Recv = E(new BirThis()), Name = CursorField,
                    Value = E(new BirLocal { Name = "cursor" }) } },
            } },
            Methods = new[] {
                Slot("MoveNext", boolean, new BirReturn { Value = E(protocol.Advance.Invoke(Cursor(), cursor, refs)) }),
                Slot("get_Current", reference, new BirReturn { Value = E(protocol.Current.Invoke(Cursor(), cursor, refs)) }),
                Slot("Reset", none, new BirThrow { Value = E(new BirNew {
                    Type = new TypeNode.Fqn("System.NotSupportedException"),
                    Args = Array.Empty<IBirExpression>(), ArgTypes = Array.Empty<TypeNode>(),
                }) }),
            },
        };
    }
}
