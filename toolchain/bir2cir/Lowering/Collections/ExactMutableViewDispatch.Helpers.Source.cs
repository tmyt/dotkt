using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ExactMutableViewDispatch
{
    // Use the same bounds contract as the erased path, only after choosing
    // native dispatch. The receiver and index here are already evaluated.
    static IBirExpression CheckedIndex(IBirExpression receiver, IBirExpression index, bool insertion = false)
    {
        var integer = new TypeNode.Fqn("System.Int32");
        return ForeignStarProjectionBinding.SourceCall("checkedListIndex", [Any, integer, Bool], integer,
            (IBirExpression)((BirGraphValue)receiver).DeepClone(), index,
            new BirConstant { Type = Bool, Value = new BirLiteral.BooleanLiteral(insertion) });
    }

    internal static bool TryFamilyOperation(BirCallStatic call, ReferenceMetadataIndex refs, ProjectedCollectionSlot operation,
        out IBirExpression rewritten)
    {
        rewritten = null;
        if (call.Args.OrDefault() is not [_, BirClassReference { Type.Value: TypeNode.Fqn view },
                BirConstant { Value.Value: BirLiteral.IntegerLiteral literal } familyOperand, ..] arguments) return false;
        var family = (int)literal.Value;
        if (operation.TypedDispatcher)
        {
            if (view.Args is not [var physical] || HasProjection(physical)) return false;
            // Dispatch inside the helper, after operand evaluation. Authored
            // slots and empty inputs may need no native view at all.
            var indexQuery = operation == ProjectedCollectionSlot.IndexOf || operation == ProjectedCollectionSlot.LastIndexOf;
            var obj = new TypeNode.Fqn("System.Object");
            var i32 = new TypeNode.Fqn("System.Int32");
            var intType = new TypeNode.Fqn("kotlin.Int");
            var boolean = new TypeNode.Fqn("System.Boolean");
            var sourceSignature = new List<TypeNode> { Any, Any, intType, Any, Any };
            var nativeSignature = new List<TypeNode> { obj, obj, i32, obj, obj };
            var operands = new List<IBirExpression>(arguments) { new BirClassReference { Type = BirGraphValue.CopyType(physical) } };
            if (indexQuery)
            {
                sourceSignature.Add(Bool);
                nativeSignature.Add(boolean);
                operands.Add(new BirConstant { Type = Bool,
                    Value = new BirLiteral.BooleanLiteral(operation == ProjectedCollectionSlot.LastIndexOf) });
            }
            rewritten = LocalRuntimeStaticCalls.KotlinGenericCall(operation.Owner, operation.Query,
                new TypeNode.Fn(false, indexQuery ? intType : Bool, sourceSignature.ToArray()),
                new TypeNode.Fn(false, indexQuery ? i32 : boolean, nativeSignature.ToArray()),
                // P precedes the original collection operand's entire frame.
                // A snapshot can require storage and array-element slots for T.
                operation.CollectionOperand ? [physical, .. call.TypeArgs.Value] : [physical], call.Ret.Value, operands.ToArray());
            return true;
        }
        if (operation == ProjectedCollectionSlot.Iterator)
        {
            if (family is < 0 or > 3 || view.Args is not [var item] || HasProjection(item)) return false;
            // The CLR enumerator closes over the physical view argument, not
            // the logical result of next() or the caller's iterator argument.
            var carrier = new TypeNode.Fqn("kotlin.collections.Iterator$star") { ProducerRelative = true };
            var obj = new TypeNode.Fqn("System.Object");
            var resultType = call.Ret.Value;
            rewritten = Wrap(refs, arguments[0], view, family, resultType,
                local => LocalRuntimeStaticCalls.KotlinGenericCall("kotlin.collections.ClrIteratorBridgeKt",
                    "iteratorOverExactView", new TypeNode.Fn(false, carrier, [Any, Any, new TypeNode.Fqn("kotlin.Int")]),
                    new TypeNode.Fn(false, carrier, [obj, obj, new TypeNode.Fqn("System.Int32")]),
                    [item, call.TypeArgs.Value.Single()], resultType, local, new BirClassReference { Type = BirGraphValue.CopyType(item) },
                    (BirConstant)familyOperand.DeepClone()),
                local => {
                    call.Args = new IBirExpression[] { local, arguments[1], arguments[2] };
                    return call;
                });
            return true;
        }
        if (family is 0 or 1 or 3)
        {
            if (view.Args is not [var element] || HasProjection(element)) return false;
        }
        else if (family is not (4 or 5 or 6) || !IsInvariant(view, refs))
            return false;
        var integer = new TypeNode.Fqn("System.Int32");
        if (!refs.TrySelectAuthoredForeignViewMethod(view, operation.Native, operation.HasIndex ? [integer] : [],
            out var declaring, out var method)) return false;
        var declaration = CloseDeclaring((TypeNode.Fqn)declaring, view.Args);
        // The native view closes the CLR getter, not the whole expression.
        // A Kotlin getter may return a value carried by a different storage type.
        var result = operation.HasIndex ? call.Ret.Value : operation == ProjectedCollectionSlot.Empty ? Bool : integer;
        var index = operation.HasIndex ? CallEvalLowering.FreshBindingId() : null;
        var block = Wrap(refs, arguments[0], view, family, result,
            local => {
                var native = ClrMemberResolution.ExactInstanceCall(null, refs, method, declaration, local,
                    index == null ? Array.Empty<IBirExpression>() : new IBirExpression[] { CheckedIndex(local, new BirLocal { Name = index }) });
                return operation == ProjectedCollectionSlot.Empty
                    ? new BirBinaryOperation { Op = "==", Lhs = native,
                        Rhs = new BirConstant { Type = integer, Value = new BirLiteral.IntegerLiteral(0) } }
                    : native;
            },
            local => {
                call.Args = index == null ? new IBirExpression[] { local, arguments[1], arguments[2] }
                    : new IBirExpression[] { local, arguments[1], arguments[2], new BirLocal { Name = index } };
                return call;
            }, operation.AuthoredSlot == null ? null : refs.CompilerRuntimePhysicalDeclaration(operation.AuthoredSlot));
        // Wrap captures the receiver first. Evaluate the index once before
        // testing eligibility, including when the fallback is selected.
        if (index != null)
            block.Stmts = block.Stmts.Value.Append(new BirVariable { Name = index,
                Type = integer, Init = OptionalField<IBirExpression>.Of(arguments[3]) }).ToArray();
        rewritten = block;
        return true;
    }

    internal static bool TryListMutation(BirCallStatic call, ReferenceMetadataIndex refs, ProjectedCollectionSlot operation,
        out IBirExpression rewritten)
    {
        rewritten = null;
        if (call.Args.OrDefault() is not { Length: >= 3 } arguments
            || arguments[1] is not BirClassReference { Type.Value: TypeNode.Fqn view }
            || !IsInvariant(view, refs)) return false;
        var hasIndex = operation.HasIndex;
        var hasElement = operation.HasElement;
        // A direct CLR call publishes array operands; the Kotlin collection
        // helper does not. Only specialize when that distinction cannot be observed.
        if (hasElement && TypedPhysicalValueCoercion.MayHoldArray(view.Args[0], refs)) return false;
        var indexType = new TypeNode.Fqn("System.Int32");
        var nativeName = operation.Native;
        var signature = (hasIndex ? new[] { indexType } : Array.Empty<TypeNode>())
            .Concat(hasElement ? view.Args : Array.Empty<TypeNode>()).ToArray();
        if (!refs.TrySelectAuthoredForeignViewMethod(view, nativeName, signature,
            out var declaring, out var mutation)) return false;
        var mutationOwner = CloseDeclaring((TypeNode.Fqn)declaring, view.Args);
        var queryName = operation.Query;
        var needsQuery = queryName != null;
        System.Reflection.MethodInfo query = null;
        TypeNode queryOwner = null;
        if (needsQuery && !refs.TrySelectAuthoredForeignViewMethod(view, queryName,
            hasIndex ? new[] { indexType } : Array.Empty<TypeNode>(),
            out queryOwner, out query)) return false;
        // This phase consumes a Kotlin target, before Bound replaces its ID.
        var helper = refs.SelectedReferenceMethod(call.DeclarationId.Value);
        if (helper == null) return false;
        var helperReturn = refs.EmittedMethodSignature(helper).Return;
        var helperArguments = call.TypeArgs.Value;
        TypeNode HelperSlot(TypeNode type) => type switch {
            TypeNode.Tv { Scope: "method" } variable => helperArguments[variable.I],
            TypeNode.Fqn { Args: { } nested } named => named with { Args = nested.Select(HelperSlot).ToArray() },
            TypeNode.Nullable n => new TypeNode.Nullable(HelperSlot(n.Of)),
            TypeNode.Oblivious o => new TypeNode.Oblivious(HelperSlot(o.Of)),
            TypeNode.Array a => new TypeNode.Array(HelperSlot(a.Elem), a.Rank, a.SzArray),
            _ => type,
        };
        // As in the original late owner, capture ALL supplied values before
        // any native getter/mutation. The cached guard is inside this prefix.
        var statements = new List<IBirStatement>();
        var captured = arguments.ToArray();
        for (var index = 0; index < arguments.Length; index++)
        {
            if (index == 1) continue; // immutable compiler-owned closed classRef.
            var name = CallEvalLowering.FreshBindingId();
            statements.Add(new BirVariable { Name = name, Type = HelperSlot(call.Sig.Value[index]),
                Init = E(arguments[index]) });
            captured[index] = new BirLocal { Name = name };
        }
        IBirExpression[] NativeArguments() => operation == ProjectedCollectionSlot.Insert
            ? [CheckedIndex(captured[0], CloneRead(captured[2]), insertion: true), CloneRead(captured[3])]
            : captured.Skip(2).Select(CloneRead).ToArray();
        IBirExpression Query(IBirExpression receiver) => ClrMemberResolution.ExactInstanceCall(null, refs, query,
            CloseDeclaring((TypeNode.Fqn)queryOwner, view.Args), receiver,
            hasIndex ? new[] { CheckedIndex(receiver, CloneRead(captured[2])) } : Array.Empty<IBirExpression>());
        var slotName = operation.AuthoredSlot;
        var helperResult = HelperSlot(SignatureValueTypes.Of(helperReturn));
        var resultType = SignatureValueTypes.IsVoid(helperResult)
            ? helperResult : call.Ret.OrDefault() ?? helperResult;
        var dispatch = Wrap(refs, captured[0], view, 6, resultType,
            receiver => {
                var native = ClrMemberResolution.ExactInstanceCall(null, refs, mutation, mutationOwner,
                    CloneRead(receiver), NativeArguments());
                if (!needsQuery)
                {
                    // The operands are already evaluated; the CLR branch may
                    // coerce the value only if the selected source slot declined.
                    var handled = ForeignStarProjectionBinding.SourceCall("trySourceListInsert",
                        [Any, Any, indexType, new TypeNode.Nullable(Any)], Bool,
                        CloneRead(receiver), CloneRead(arguments[1]), CloneRead(captured[2]), CloneRead(captured[3]));
                    return new BirValueBlock { Stmts = new IBirStatement[] { new BirIf { Branches = new[] {
                        new BirBranch { Cond = E(new BirUnaryOperation { Op = "!", E = E(handled) }),
                            Body = new IBirStatement[] { new BirExpressionStatement { Expr = E(native) } } },
                    } } }, Result = E(ClrMemberResolution.RequestUnitSingleton()) };
                }
                var old = CallEvalLowering.FreshBindingId();
                var isAppend = operation == ProjectedCollectionSlot.Append;
                return new BirValueBlock { Stmts = new IBirStatement[] {
                    new BirVariable { Name = old, Type = isAppend ? indexType : new TypeNode.Nullable(Any),
                        Init = E(Query(CloneRead(receiver))) },
                    new BirExpressionStatement { Expr = E(native) },
                }, Result = E(isAppend
                    ? new BirBinaryOperation { Op = "!=", Lhs = E(Query(CloneRead(receiver))), Rhs = E(new BirLocal { Name = old }) }
                    : new BirLocal { Name = old }) };
            }, receiver => {
                var fallback = captured.Select(CloneRead).ToArray();
                fallback[0] = receiver;
                call.Args = fallback;
                return call;
            }, slotName == null ? null : refs.CompilerRuntimePhysicalDeclaration(slotName));
        rewritten = new BirValueBlock { Stmts = statements.ToArray(), Result = E(dispatch) };
        return true;

        static OptionalField<IBirExpression> E(IBirExpression value) => OptionalField<IBirExpression>.Of(value);
        // Only newly authored local reads or the immutable classRef are copied;
        // side-effecting/registered supplied operands moved to the prefix above.
        static IBirExpression CloneRead(IBirExpression value) => (IBirExpression)((BirGraphValue)value).DeepClone();
    }
}
