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
    const string TypedEnumerable = "System.Collections.Generic.IEnumerable`1";
    const string RawEnumerable = "System.Collections.IEnumerable";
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
            Walk(root, new BirTemporaryNames(root), null, null);
            if (generated.Count != 0) root.Types = root.Types.OrEmpty().Concat(generated).ToArray();
        }
        return adapters.Values.Select(adapter => adapter.Name.Value);

        BirGraphValue Walk(BirGraphValue node, BirTemporaryNames names,
            IBirTypeDeclaration lexicalType, BirFunctionDeclaration lexicalMethod)
        {
            if (node == null || node is IBirExecutablePayload or BirAttribute or BirOverride) return node;
            if (node is IBirTypeDeclaration type) (lexicalType, lexicalMethod) = (type, null);
            if (node is BirFunctionDeclaration method) lexicalMethod = method;
            // Only the authored iterator initializer owns the choice. Do not
            // inspect an iterator call in the body to select the outer loop.
            if (node is BirForIn loop && SelectedLoopFallback(loop) is { } selected)
            {
                var (fallback, iterator, direct) = selected;
                // A suspend-spanning body already has the owning CFG used by
                // cold lowering. Keep that graph and bind its iterator call.
                if (direct && !SuspendColdLowering.HasOwnSuspensionSource(loop.Body.OrEmpty()) &&
                    BindInvocation(iterator, Selection(iterator), refs, lexicalType, lexicalMethod) is { Core: true } binding)
                    return Walk(LowerLoop(loop, iterator, binding, refs, names), names, lexicalType, lexicalMethod);
                return Walk(fallback, names, lexicalType, lexicalMethod);
            }
            node.VisitChildSlots(slot => slot.Replace(Walk(slot.Value, names, lexicalType, lexicalMethod)));
            if (node is not BirCallInstance call || Selection(call) is not { } selection) return node;
            var bound = Lower(call, selection, refs, adapters, generated, lexicalType, lexicalMethod);
            var result = OptionalField<TypeNode>.Of(call.Sty.OrDefault() ?? call.Ret.OrDefault());
            return helpers.Create(bound) with { Ret = result, Sty = result };
        }
    }

    static (BirBlock Fallback, BirCallInstance Iterator, bool Direct)? SelectedLoopFallback(BirForIn loop)
    {
        if (loop.Fallback.OrDefault() is not BirBlock fallback ||
            fallback.Body.OrEmpty().FirstOrDefault() is not BirVariable variable) return null;
        IBirExpression initializer = variable.Init.OrDefault();
        var direct = initializer is BirCallInstance;
        while (initializer is BirCallEvaluation evaluation) initializer = evaluation.Expr.OrDefault();
        return initializer is BirCallInstance call && Selection(call) != null ? (fallback, call, direct) : null;
    }

    internal sealed record Slot(MethodInfo Definition, TypeNode.Fqn Owner, MemberRefNode Reference, TypeNode Result)
    {
        internal IBirExpression Invoke(IBirExpression receiver, TypeNode.Fqn receiverType, ReferenceMetadataIndex refs,
            bool super = false)
        {
            if (super && Definition.IsAbstract)
                throw new InvalidOperationException($"super.iterator() on '{receiverType.Name}' has no concrete selected CLR factory");
            // Keep the original receiver location. Casting a mutating struct
            // cursor here would make MoveNext act on a copy.
            var reference = BirMemberReference.FromPhysical(Reference);
            if (refs.IsValueType(receiverType) && Definition.DeclaringType.IsInterface)
                return new BirConstrainedCall {
                    Target = BirConstrainedTarget.External(reference), RecvType = receiverType, Method = Reference.Name, Recv = E(receiver),
                    Args = Array.Empty<IBirExpression>(),
                    Ret = Result, Sty = Result, Sig = Reference.ParameterTypes,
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
                var owner = slot.Owner;
                var definition = refs.ResolveSelectedType(owner);
                // Link the types named by the metadata template before adding the caller's source types.
                var ownerArgs = owner.Args?.Select(argument =>
                    SupertypeGraph.SubstOwnerTvs(refs.LinkMetadataSignatureType(argument), arguments)).ToArray() ?? [];
                if (definition.GetGenericArguments().Length != ownerArgs.Length)
                    throw new InvalidOperationException($"Invalid declaring frame for the selected CLR iterator slot '{owner.Name}.{slot.Member}'");
                var method = definition.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                    .SingleOrDefault(method => !method.IsGenericMethod &&
                        method.GetParameters().Length == 0 && refs.MatchesNativeMethod(method, slot.MethodKey))
                    ?? throw new InvalidOperationException($"Missing selected CLR iterator declaration '{owner.Name}.{slot.Member}'");
                var reference = ClrMemberReferences.MemberRefOf(refs, null, method, MemberRefNode.Kinds.Method,
                    definition, ownerArgs);
                return new Slot(method, ClrMemberResolution.ExactDeclaringOwner(reference), reference,
                    SupertypeGraph.SubstOwnerTvs(reference.ReturnType, ownerArgs));
            }
            return new Protocol(Resolve(selection.Factory), Resolve(selection.Advance), Resolve(selection.Current));
        }
    }

    sealed record Invocation(TypeNode.Fqn Owner, TypeNode[] Args, NativeIteratorProtocol Descriptor, Protocol Closed,
        TypeNode.Fqn Cursor, bool TypedCore, bool RawCore)
    {
        internal bool Core => TypedCore || RawCore;
    }

    static Invocation BindInvocation(BirCallInstance call, string selection, ReferenceMetadataIndex refs,
        IBirTypeDeclaration lexicalType, BirFunctionDeclaration lexicalMethod)
    {
        if (call.OwnerType.OrDefault() is not TypeNode.Fqn owner || call.Recv.OrDefault() == null)
            throw new InvalidOperationException("Selected CLR iterator has no receiver declaration frame");
        var sourceArgs = owner.Args ?? [];
        var external = call.ExternalMember.Value;
        if (external.Owner.Value.Type is not TypeNode.Fqn factoryOwner)
            throw new InvalidOperationException("Selected CLR iterator has no factory declaration owner");
        var descriptor = NativeIteratorProtocol.Decode(factoryOwner, external.Member.Value, selection);
        var closed = Protocol.Bind(refs, descriptor, sourceArgs);
        if (SignatureValueTypes.Of(closed.Factory.Result) is not TypeNode.Fqn cursor || refs.IsByRefLikeFqn(cursor))
            throw new InvalidOperationException($"CLR iterator '{owner.Name}' cannot store its cursor in a Kotlin Iterator");
        var result = IterationValue(closed.Current.Result);
        if (result is TypeNode.Ptr or TypeNode.FnPtr ||
            result is TypeNode.Fqn named && refs.IsByRefLikeFqn(named) ||
            result is TypeNode.Tv variable && MayBeRefLike(variable, lexicalType, lexicalMethod, refs))
            throw new InvalidOperationException($"CLR iterator '{owner.Name}' yields a value that cannot be boxed by a Kotlin Iterator");
        var factoryOwnerType = closed.Factory.Definition.DeclaringType;
        if (call.Super.OrDefault() && factoryOwnerType.IsInterface
            && ClrMemberResolution.ResolveOwnerType(owner, refs) is { IsInterface: false })
        {
            // 'super' invokes the body backing this selected declaration in
            // the base application, not the virtual interface call on this.
            var target = refs.BindNativeInterfaceSlot(closed.Factory.Owner, closed.Factory.Definition);
            if (target is not { } slot || refs.NativeInterfaceBaseTarget(owner, slot) is not { } body)
            {
                var contract = $"{closed.Factory.Owner.Name}.{closed.Factory.Reference.Name}()";
                if (factoryOwnerType == refs.CoreType(RawEnumerable))
                    contract = "IEnumerable.GetEnumerator()";
                throw new InvalidOperationException($"super.iterator() on '{owner.Name}' has no accessible concrete base implementation of {contract}");
            }
            var reference = ClrMemberReferences.MethodOnPhysicalOwner(refs, null, body.Method,
                body.Owner.Definition, body.Owner.Owner.Args ?? []);
            closed = closed with { Factory = new Slot(body.Method, ClrMemberResolution.ExactDeclaringOwner(reference),
                reference, SupertypeGraph.SubstOwnerTvs(reference.ReturnType, body.Owner.Owner.Args ?? [])) };
        }
        else if (!call.Super.OrDefault())
            closed = closed with { Factory = EquivalentInterfaceFactory(closed.Factory, owner, cursor, refs) };
        return new(owner, sourceArgs, descriptor, closed, cursor,
            factoryOwnerType == refs.CoreType(TypedEnumerable),
            factoryOwnerType == refs.CoreType(RawEnumerable));
    }

    static BirBlock LowerLoop(BirForIn loop, BirCallInstance iterator, Invocation binding, ReferenceMetadataIndex refs,
        BirTemporaryNames names)
    {
        var cursor = names.Next("$selectedIterator$");
        BirLocal Local() => new() { Name = cursor, Sty = binding.Cursor };
        var protocol = binding.Closed;
        var current = protocol.Current.Invoke(Local(), binding.Cursor, refs);
        // The original receiver is evaluated once, and the same selected
        // factory/advance/current slots are used as in the unoptimized call.
        // Do not ask ilemit to choose another enumeration interface.
        return new BirBlock { Body = new IBirStatement[] {
            new BirVariable {
                Name = cursor, Type = binding.Cursor,
                Init = E(protocol.Factory.Invoke(iterator.Recv.Value, binding.Owner, refs, iterator.Super.OrDefault())),
            },
            new BirWhile {
                Label = loop.Label, Cond = E(protocol.Advance.Invoke(Local(), binding.Cursor, refs)),
                Body = new IBirStatement[] {
                    new BirVariable { Name = loop.Var, Type = loop.Elem, Init = E(current) },
                }.Concat(loop.Body.OrEmpty()).ToArray(),
            },
        } };
    }

    static SourceHelperCall Lower(BirCallInstance call, string selection, ReferenceMetadataIndex refs,
        Dictionary<AdapterKey, BirClassDefinition> adapters, List<BirClassDefinition> generated,
        IBirTypeDeclaration lexicalType, BirFunctionDeclaration lexicalMethod)
    {
        var binding = BindInvocation(call, selection, refs, lexicalType, lexicalMethod);
        var (owner, sourceArgs, descriptor, closed, cursor, typedCore, rawCore) = binding;
        var factory = closed.Factory.Invoke(call.Recv.Value, owner, refs, call.Super.OrDefault());
        if (typedCore)
        {
            var element = SourceHelperBinder.SourceArgument(cursor.Args![0]);
            if (!FBoundStarProjectionErasure.ContainsExistentialProjection(cursor))
            {
                // The selected native factory already returns IEnumerator<T>.
                // Don't ask the receiver for another view or treat a CLR
                // Current as the logical payload of a projected Kotlin read.
                var any = new TypeNode.Fqn("kotlin.Any");
                return new(HelperOwner, "iteratorOverSelectedEnumerator", [any, any],
                    [factory, new BirClassReference { Type = BirGraphValue.CopyType(element) }], null, [element]);
            }
            return new(HelperOwner, "iteratorOverEnumerator",
                MemberCallSubstitution.CollectionOperationTypes(new(HelperOwner, "iteratorOverEnumerator", element)),
                [factory], null, [element]);
        }
        if (rawCore) return WrapRaw(factory);

        // Use the existing adapter contract (including repeated hasNext and
        // past-end next). The generated IEnumerator transfers only the exact
        // cursor and its Current/MoveNext slots, never a fresh factory choice.
        var key = new AdapterKey(owner with { Args = null }, descriptor);
        if (!adapters.TryGetValue(key, out var adapter))
        {
            var parameters = refs.SelectedOwnerTypeParametersInPhysicalFrame(owner);
            var openArgs = Enumerable.Range(0, parameters.Length).Select(i => (TypeNode)new TypeNode.Tv("type", i)).ToArray();
            var open = Protocol.Bind(refs, descriptor, openArgs);
            // Current returns through an object slot. The generated body
            // must be boxable for every valid construction of this adapter.
            if (IterationValue(open.Current.Result) is TypeNode.Tv { Scope: "type", I: var boxed } &&
                parameters[boxed].SpecialConstraints.OrEmpty().Contains("allowsRefStruct"))
                parameters[boxed].SpecialConstraints = parameters[boxed].SpecialConstraints.OrEmpty()
                    .Where(constraint => constraint != "allowsRefStruct").ToArray();
            var name = "dotkt$StructuralIterator$" + (adapters.Count + 1);
            adapter = Adapter(name, parameters, openArgs, open, refs);
            adapters.Add(key, adapter);
            generated.Add(adapter);
        }
        return WrapRaw(new BirNew {
            Type = Constructed(adapter.Name.Value, sourceArgs), Args = new[] { factory },
            ArgTypes = new TypeNode[] { cursor }, LocalCtorIndex = 0,
        });

        static SourceHelperCall WrapRaw(IBirExpression value) => new(HelperOwner,
            "iteratorOverRawEnumerator", [new TypeNode.Fqn("kotlin.Any")], [value], null, []);
    }

    // The selected getter's managed-reference return is read as a value
    // (the normal imported property contract). Its element must still be
    // representable in the adapter's erased Current slot.
    static TypeNode IterationValue(TypeNode type) => type switch {
        TypeNode.Mod modifier => IterationValue(modifier.Of),
        TypeNode.ByRef reference => IterationValue(reference.Of),
        _ => type,
    };

    static bool MayBeRefLike(TypeNode.Tv variable, IBirTypeDeclaration lexicalType,
        BirFunctionDeclaration lexicalMethod, ReferenceMetadataIndex refs)
    {
        var parameters = variable.Scope == "method" ? lexicalMethod?.TypeParams.OrEmpty() :
            lexicalType == null ? null : TypeParameterFrame.Declarations(lexicalType).ToArray();
        if (parameters == null || (uint)variable.I >= (uint)parameters.Length) return true;
        if (parameters[variable.I].SpecialConstraints.OrEmpty().Contains("allowsRefStruct")) return true;
        // This pass precedes final CLR override constraint allocation, so
        // consult only MethodDefs already selected by the override binder.
        if (variable.Scope != "method") return false;
        int? source = lexicalMethod.NullableRepresentationFrame.OrDefault() is { } frame
            ? frame.SourceIndex(variable.I) : variable.I;
        return source is int index && lexicalMethod.Overrides.OrEmpty().Any(edge =>
            edge.NativeMethodKey.OrDefault() is { } key && edge.Owner.OrDefault() is TypeNode.Fqn selected &&
            ClrDeclarationMatching.GenericRowsForNativeKey(refs, refs.ResolveSelectedType(selected), key)
                .ElementAtOrDefault(index) is { } parameter &&
            (parameter.GenericParameterAttributes & GenericParameterAttributes.AllowByRefLike) != 0);
    }

    static Slot EquivalentInterfaceFactory(Slot factory, TypeNode.Fqn owner, TypeNode.Fqn cursor, ReferenceMetadataIndex refs)
    {
        // Kotlin's reverse iterator bridge overrides the CLR interface entry
        // point. Use that entry point only when the native map proves it is
        // the very same selected factory, not an independent explicit slot.
        if (owner.Assembly == null || factory.Definition.DeclaringType.IsInterface || !factory.Definition.IsVirtual)
            return factory;
        var result = factory.Definition.ReturnType;
        var definition = result.IsGenericType ? result.GetGenericTypeDefinition() : result;
        var face = definition == refs.CoreType("System.Collections.Generic.IEnumerator`1") && cursor.Args is { Length: 1 }
            ? refs.CoreType("System.Collections.Generic.IEnumerable`1")
            : definition == refs.CoreType("System.Collections.IEnumerator")
                ? refs.CoreType("System.Collections.IEnumerable") : null;
        if (face == null) return factory;
        var method = face.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Single(m => m.Name == "GetEnumerator" && !m.IsGenericMethod && m.GetParameters().Length == 0);
        var arguments = cursor.Args ?? [];
        var reference = ClrMemberReferences.MemberRefOf(refs, null, method, MemberRefNode.Kinds.Method,
            face, arguments);
        var exactFace = ClrMemberResolution.ExactDeclaringOwner(reference);
        if (!refs.NativeInterfaceMapsTo(owner, method, exactFace, factory.Definition, factory.Owner))
            return factory;
        return new Slot(method, exactFace, reference, SupertypeGraph.SubstOwnerTvs(reference.ReturnType, arguments));
    }

    static OptionalField<IBirExpression> E(IBirExpression expression) => OptionalField<IBirExpression>.Of(expression);

    static TypeNode.Fqn Constructed(string name, TypeNode[] arguments) =>
        new(name, arguments.Length > 0 ? arguments : null);

    static BirClassDefinition Adapter(string name, BirTypeParameter[] parameters, TypeNode[] arguments,
        Protocol protocol, ReferenceMetadataIndex refs)
    {
        var definition = refs.CoreType("System.Collections.IEnumerator")
            ?? throw new InvalidOperationException("Missing CLR iterator interface in the target framework");
        var raw = ReferenceMetadataIndex.ClrDefinitionType(definition);
        var boolean = new TypeNode.Fqn("System.Boolean");
        var reference = new TypeNode.Fqn("System.Object");
        var none = new TypeNode.Fqn("void");
        var cursor = (TypeNode.Fqn)SignatureValueTypes.Of(protocol.Factory.Result);
        var self = Constructed(name, arguments);
        var storage = new BirFieldDeclaration { Name = CursorField, Type = cursor, Vis = "private" };
        BirFieldGet Cursor() => LocalFieldDefinitions.Select(
            new BirFieldGet { OwnerType = self, Recv = E(new BirThis()), Name = storage.Name, Ret = cursor }, storage);
        BirFunctionDeclaration Slot(string member, TypeNode result, IBirStatement statement) => new() {
            Name = member, Params = Array.Empty<BirParameter>(), Ret = result, Body = new[] { statement },
            Vis = "public", Virtual = true,
            Generated = true, BodyTerminates = true, SpecialName = member == "get_Current",
            ClrInterfaceImpls = new[] { ClrMemberResolution.CompilerCoreNullaryInterfaceSlot(refs, raw, member, result) },
        };
        return new BirClassDefinition {
            Name = name, Kind = "class", Generated = true, Final = true, Vis = "internal", BeforeFieldInit = true,
            TypeParams = parameters, Base = OptionalField<TypeNode>.Null, Interfaces = new TypeNode[] { raw },
            Fields = new[] { storage },
            Ctors = new[] { new BirConstructor {
                Params = new[] { new BirParameter { Name = "cursor", Type = cursor } }, Vis = "public",
                BaseArgs = OptionalField<IBirExpression[]>.Null, ThisArgs = OptionalField<IBirExpression[]>.Null,
                Body = new IBirStatement[] { LocalFieldDefinitions.Select(new BirSetField { OwnerType = self,
                    Recv = E(new BirThis()), Name = storage.Name, Value = E(new BirLocal { Name = "cursor" }) }, storage) },
            } },
            Methods = new[] {
                Slot("MoveNext", boolean, new BirReturn { Value = E(protocol.Advance.Invoke(Cursor(), cursor, refs)) }),
                Slot("get_Current", reference, new BirReturn { Value = E(protocol.Current.Invoke(Cursor(), cursor, refs)) }),
                Slot("Reset", none, new BirThrow { Value = E(ClrMemberResolution.CoreConstruction(refs, "System.NotSupportedException",
                    Array.Empty<TypeNode>(), Array.Empty<IBirExpression>())) }),
            },
        };
    }
}
