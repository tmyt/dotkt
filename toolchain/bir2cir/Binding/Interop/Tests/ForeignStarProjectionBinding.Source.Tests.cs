using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ForeignStarProjectionBinding
{
    internal static void SelfTestSource()
    {
        static void Require(bool value, string message)
        { if (!value) throw new InvalidOperationException("Owning foreign projection: " + message); }
        var refs = ReferenceMetadataIndex.Build(new[] { typeof(object).Assembly.Location });
        var list = new TypeNode.Fqn("System.Collections.Generic.List", new TypeNode[] { new TypeNode.Star() });
        var exactList = new TypeNode.Fqn(list.Name, new[] { String });
        var actualReceiver = new BirCallStatic {
            Target = BirStaticTarget.Lowered(new TypeNode.Fqn("probe.Calls")),
            Method = "receiver",
            Sig = Array.Empty<TypeNode>(), Ret = AnyN, Args = Array.Empty<IBirExpression>() };
        var classifier = new BirIsInstance { Type = new TypeNode.Nullable(list), E = Expr(actualReceiver) };
        var input = new BirParameter { Name = "input", Type = AnyN };
        var preferred = new BirVariable { Name = "preferred", Type = list,
            Init = Expr(new BirCast { Type = exactList, E = Expr(new BirLocal { Binding = input.Binding }) }) };
        var countKey = refs.NativeMethodKeyOf(refs.PlatformDefinition("System.Collections.Generic.List`1").GetProperty("Count")!.GetMethod!);
        var count = new BirNativeInstance { Type = list, Method = "get_Count", Sig = Array.Empty<TypeNode>(), Ret = Int,
            NativeMethodKey = countKey, Recv = Expr(SourceLocal(preferred)) };
        var property = new BirPropertyGet { Type = list, Name = "Count", Ret = Int,
            Recv = Expr(SourceLocal(preferred)),
            _foreignDeclarationSignature = SourceTypeVector.Create(Array.Empty<TypeNode>()) };
        ClrMemberResolution.SelectProjectedStorage(refs, property);
        var methodProperty = new BirNativeInstance { Type = list, Method = "Count", Prop = "get", Ret = Int,
            NativeMethodKey = countKey, Sig = Array.Empty<TypeNode>(), Recv = Expr(SourceLocal(preferred)) };
        var statements = new IBirStatement[] {
            preferred,
            SourceStatement(classifier), SourceStatement(count), SourceStatement(property), SourceStatement(methodProperty),
        };
        var method = new BirFunctionDeclaration { Name = "foreign", Params = new[] { input },
            Ret = new TypeNode.Fqn("kotlin.Unit"), Body = statements };
        var file = new BirFileDeclaration { FileClass = "probe.Foreign", Methods = new[] { method }, Types = Array.Empty<IBirTypeDeclaration>() };
        var materializedCallbacks = 0;
        var appends = ApplyAll(new[] { file }, new Dictionary<string, string>(), refs, null, (type, _) => type, type => type,
            types => { materializedCallbacks++; Require(types.Count == 0, "ordinary reflection dispatch synthesized a delegate"); });
        Require(ReferenceEquals(file.Methods.Value[0], method) && ReferenceEquals(method.Body.Value, statements)
            && materializedCallbacks == 1 && appends.Count == 1 && ReferenceEquals(appends[0].File, file)
            && appends[0].AppendedTypes.Count == 0 && UsedRuntimeFallback,
            "initial mutation replaced a declaration/statement vector or failed its actual append handoff");
        var loweredClassifier = (BirValueBlock)((BirExpressionStatement)statements[1]).Expr.Value;
        Require(loweredClassifier.Stmts.Value is [BirVariable capture] && ReferenceEquals(capture.Init.Value, actualReceiver)
            && loweredClassifier.Result.Value is BirConditional { Then.Value: BirConstant { Value.Value: BirLiteral.BooleanLiteral { Value: true } } },
            "nullable classifier did not capture its original operand once before the null branch");
        var refused = false;
        try { RewriteSourceCall(count with { NativeMethodKey = default }, refs, new()); }
        catch (InvalidOperationException error) when (error.Message.Contains("has no selected declaration")) { refused = true; }
        Require(refused, "a source call reselected the framework Count by spelling");
        Require(refs.TrySelectAuthoredForeignViewMethod(list, "get_Count", Array.Empty<TypeNode>(),
            out _, out _), "actual framework Count was not selectable for a new CLR call");
        foreach (var element in new TypeNode[] { new TypeNode.Nullable(String), new TypeNode.Nullable(Int) })
        {
            var collection = new TypeNode.Fqn("System.Collections.Generic.ICollection", new[] { element });
            foreach (var member in new[] { "Remove", "Contains" })
            {
                Require(refs.TrySelectAuthoredForeignViewMethod(collection, member, new[] { element },
                    out _, out var selected)
                    && selected.Name == member, "closed nullable owner slot was peeled before substitution");
                Require(!refs.TrySelectAuthoredForeignViewMethod(collection, member,
                    new TypeNode[] { new TypeNode.Fqn("System.Guid") }, out _, out _),
                    "nullable owner substitution admitted an unrelated parameter type");
            }
        }
        var annotatedOwnerSlot = new TypeNode.Nullable(new TypeNode.Tv("type", 0));
        foreach (var argument in new TypeNode[] { new TypeNode.Star(), new TypeNode.Projection("in", String) })
            Require(refs.TrySelectAuthoredForeignViewMethod(new TypeNode.Fqn("System.Collections.Generic.IEqualityComparer", new[] { argument }),
                "Equals", new TypeNode[] { annotatedOwnerSlot, annotatedOwnerSlot }, out _, out _),
                "nullable annotation hid the authored owner's matching slot");
        Require(!refs.TrySelectAuthoredForeignViewMethod(new TypeNode.Fqn("System.Collections.Generic.IDictionary", new TypeNode[] { String, Int }),
            "ContainsKey", new TypeNode[] { new TypeNode.Nullable(new TypeNode.Tv("type", 1)) }, out _, out _),
            "annotated distinct owner slots were conflated");
        Require(!refs.TrySelectAuthoredForeignViewMethod(new TypeNode.Fqn("System.Collections.Generic.ICollection", new TypeNode[] { new TypeNode.Nullable(Int) }),
            "Remove", new[] { Int }, out _, out _),
            "nullable value construction was conflated with its nonnullable argument");
        foreach (var statement in statements.Skip(2))
        {
            var expression = ((BirExpressionStatement)statement).Expr.Value;
            var runtime = (BirCallStatic)((BirCast)expression).E.Value;
            Require(runtime.Method.Value == "starProjectionInvoke" && runtime.Sig.Value.Length == 5
                && runtime.Args.Value is [_, BirClassReference {
                    Type.Value: TypeNode.Fqn { Args: [TypeNode.Fqn { Name: "kotlin.String" }] } }, _, _,
                    BirMethodDefinition {
                        MemberRef.Value: { Name: "get_Count", DeclaringType: TypeNode.Fqn {
                            Name: "System.Collections.Generic.List`1", Args: [TypeNode.Tv { Scope: "type", I: 0 }] } },
                        FromHandleRef.Value.Name: "GetMethodFromHandle",
                    }],
                "reflection descriptor lost its open MethodDef or exact preferred view");
            var platformType = refs.PlatformTypeNode("System.Type");
            Require(runtime.RuntimeStaticSlot.Parameters[1] == platformType
                && runtime.RuntimeStaticSlot.Parameters[2] is TypeNode.Array { Elem: TypeNode.Fqn element } && element == platformType
                && runtime.Args.Value[2] is BirNewArray { Elem.Value: TypeNode.Fqn storage } && storage == platformType
                && runtime.RuntimeStaticSlot.ReferenceSignature.Params[1] is TypeNode.Fqn {
                    Name: "DotKt.Runtime.CompilerServices.StarProjectionType"
                },
                "reflection operands or helper signature lost the selected runtime TypeDef or its reference view");
        }
        Require(!_bindProjectedHelpers, "initial binding enabled late-only helper binding");

        // One name, several declarations: across files, across functions, and in sibling or nested blocks of one
        // function. Every read keeps the facts of its own declaration.
        BirConstant Input() => SourceConstant(AnyN, new BirLiteral.NullLiteral());
        BirVariable Declare(TypeNode type, TypeNode initial) => new() { Name = "repeated", Type = type,
            Init = Expr(new BirCast { Type = initial, E = Expr(Input()) }) };
        BirExpressionStatement Count(BirVariable variable) => SourceStatement(count with { Recv = Expr(SourceLocal(variable)) });
        BirFileDeclaration Repeating(params IBirStatement[][] bodies) => new() { FileClass = "probe.Repeated",
            Types = Array.Empty<IBirTypeDeclaration>(), Methods = bodies.Select((body, index) => new BirFunctionDeclaration {
                Name = "f" + index, Params = Array.Empty<BirParameter>(), Ret = new TypeNode.Fqn("kotlin.Unit"), Body = body,
            }).ToArray() };
        var intList = exactList with { Args = [Int] };
        var outer = Declare(list, exactList);
        var nestedLocal = Declare(String, String);
        var sibling = Declare(list, intList);
        var changed = Declare(list, exactList);
        var separate = Declare(list, intList);
        BirExpressionStatement first = Count(outer), second = Count(sibling), after = Count(outer), mutated = Count(changed), other = Count(separate);
        var parameter = new BirParameter { Name = "repeated", Type = String };
        BirLocal nestedRead = new() { Binding = nestedLocal.Binding, Sty = String }, parameterRead = new() { Binding = parameter.Binding, Sty = String };
        var parameterized = Repeating([SourceStatement(parameterRead)]);
        parameterized.Methods.Value[0].Params = new[] { parameter };
        ApplyAll(new[] {
            Repeating([outer, first, SourceStatement(SourceBlock([nestedLocal], nestedRead)), after],
                [new BirBlock { Body = new IBirStatement[] { Declare(list, exactList) } },
                    new BirBlock { Body = new IBirStatement[] { sibling, second } }],
                [changed, new BirSetLocal { Binding = changed.Binding, Value = Expr(Input()) }, mutated]),
            Repeating([separate, other]), parameterized,
        }, new Dictionary<string, string>(), refs, null, (type, _) => type, type => type, _ => { });
        TypeNode PreferredView(BirExpressionStatement statement) =>
            ((BirCallStatic)((BirCast)statement.Expr.Value).E.Value).Args.Value[1] is BirClassReference { Type.Value: TypeNode.Fqn view }
                ? view.Args[0] : null;
        Require(PreferredView(first) == String && PreferredView(after) == String && PreferredView(second) == Int
            && PreferredView(other) == Int && PreferredView(mutated) == null,
            "a local took its preferred view, or its mutability, from another declaration of the same name");
        // Equal records are still two declarations: only the inner one is assigned.
        var innerTwinLocal = Declare(list, exactList);
        var outerTwinLocal = Declare(list, exactList);
        BirExpressionStatement innerTwin = Count(innerTwinLocal), outerTwin = Count(outerTwinLocal);
        ApplyAll(new[] { Repeating([outerTwinLocal, new BirBlock { Body = new IBirStatement[] { innerTwinLocal,
            new BirSetLocal { Binding = innerTwinLocal.Binding, Value = Expr(Input()) }, innerTwin } }, outerTwin]) },
            new Dictionary<string, string>(), refs, null, (type, _) => type, type => type, _ => { });
        Require(PreferredView(innerTwin) == null && PreferredView(outerTwin) == String,
            "an assignment reached another declaration with the same contents");
        // The variable of a loop hides the outer local.
        foreach (var hiding in new Func<BirLocalBinding, IBirStatement[], IBirStatement>[] {
            (binding, body) => new BirForIn { Var = "repeated", Binding = binding, Body = body },
            (binding, body) => new BirForArray { Var = "repeated", Binding = binding, Body = body },
            (binding, body) => new BirFor { Var = "repeated", Binding = binding, Body = body },
            (binding, body) => new BirForRange { Var = "repeated", Binding = binding, Body = body },
        }) {
            var loop = new BirLocalBinding();
            BirLocal loopRead = new() { Binding = loop, Sty = Int };
            var local = Declare(list, exactList);
            var afterLoop = Count(local);
            ApplyAll(new[] { Repeating([local, hiding(loop, [SourceStatement(loopRead)]), afterLoop]) },
                new Dictionary<string, string>(), refs, null, (type, _) => type, type => type, _ => { });
            Require(loopRead.Sty.Value == Int && PreferredView(afterLoop) == String, "a loop variable took the facts of an outer local");
        }
        // The delegation arguments and the body of a constructor read the locals of its prologue.
        foreach (var toBase in new[] { true, false }) {
            var local = Declare(list, exactList);
            BirExpressionStatement argument = Count(local), body = Count(local);
            var constructor = new BirConstructor { Params = Array.Empty<BirParameter>(), Body = new IBirStatement[] { body }, PreStmts = new IBirStatement[] { local } };
            if (toBase) constructor.BaseArgs = new[] { argument.Expr.Value }; else constructor.ThisArgs = new[] { argument.Expr.Value };
            ApplyAll(new[] { new BirFileDeclaration { FileClass = "probe.Delegating", Methods = Array.Empty<BirFunctionDeclaration>(),
                Types = new IBirTypeDeclaration[] { new BirClassDefinition { Name = "probe.Delegating.Type", Kind = "class", Ctors = new[] { constructor } } } } },
                new Dictionary<string, string>(), refs, null, (type, _) => type, type => type, _ => { });
            Require(PreferredView(SourceStatement((toBase ? constructor.BaseArgs : constructor.ThisArgs).Value[0])) == String
                && PreferredView(body) == String, "a constructor prologue hid its local from the delegation call or the body");
        }
        Require(nestedRead.Sty.Value == String && parameterRead.Sty.Value == String,
            "a local took its type from another declaration of the same name");

        // Verify the pointer/clone/write-back order directly using the actual
        // public field of a shipped CLR generic value type.
        var tupleDefinition = refs.CoreType("System.ValueTuple`1");
        var tuple = ReferenceMetadataIndex.ClrDefinitionType(tupleDefinition) with { Args = [new TypeNode.Star()] };
        var fieldReceiver = new BirLocal { Binding = new BirLocalBinding(), Sty = tuple };
        var fieldValue = new BirConstant { Type = String, Value = new BirLiteral.TextLiteral("updated") };
        var reference = ClrMemberReferences.FieldRefOf(refs, null, tupleDefinition.GetField("Item1"),
            tupleDefinition, tuple.Args);
        var field = new BirFieldSetExpression { OwnerType = tuple, Name = "not-the-selected-field",
            Recv = Expr(fieldReceiver), Value = Expr(fieldValue), MemberRef = BirMemberReference.FromPhysical(reference) };
        var loweredField = (BirValueBlock)RewriteSourceCall(field, refs, new(ReferenceEqualityComparer.Instance));
        Require(loweredField.Stmts.Value is [BirVariable pointer, BirVariable box, BirExpressionStatement write, BirExpressionStatement store]
            && pointer.Init.Value is BirByRefOf address && ReferenceEquals(address.Inner.Value, fieldReceiver)
            && box.Init.Value is BirCallStatic { Method.Value: "starProjectionCloneValue",
                Args.Value: [BirByRefLoad { Ptr.Value: BirLocal pointerRead }] } && pointerRead.Binding == pointer.Binding
            && write.Expr.Value is BirCallStatic set && set.Method.Value == "starProjectionSetField"
            && ReferenceEquals(set.Args.Value[3], fieldValue)
            && store.Expr.Value is BirByRefStore { Ptr.Value: BirLocal pointerWrite, Value.Value: BirLocal boxRead }
            && pointerWrite.Binding == pointer.Binding && boxRead.Binding == box.Binding,
            "value receiver field-set lost address capture/clone/mutate/write-back order or operand identity");

        // Adapter builder operands and their enclosing frame stay owned. The
        // current typed materializer consumes the exact construction slot.
        var target = new TypeNode.Fn(false, String, new TypeNode[] { new TypeNode.Tv("method", 0) });
        var adapters = new HashSet<BirClosureDefinition>(ReferenceEqualityComparer.Instance);
        var foreignDelegate = new BirParameter { Name = "foreignDelegate", Type = AnyN };
        var delegateValue = new BirLocal { Binding = foreignDelegate.Binding };
        var adapter = SourceDelegateAdapter(delegateValue, target, adapters);
        var ingredients = adapter.SynthClass.Value;
        Require(ReferenceEquals(adapter.Captures.Value.Single(), delegateValue)
            && adapter.TypeArgs.Value is [TypeNode.Tv { Scope: "method", I: 0 }]
            && ingredients.TypeParams.Value is [BirTypeParameter { Name.Value: "T0" }]
            && ingredients.Params.Value.Single().Type.Value is TypeNode.Tv { Scope: "method", I: 0 }
            && adapters.Contains(ingredients), "delegate adapter lost caller-frame correspondence or capture ownership");
        var holder = SourceStatement(adapter);
        var adapterFile = new BirFileDeclaration { Methods = new[] { new BirFunctionDeclaration { Name = "adapt",
            TypeParams = new[] { new BirTypeParameter { Name = "T" } },
            Params = new[] { foreignDelegate },
            Ret = new TypeNode.Fqn("kotlin.Unit"), Body = new IBirStatement[] { holder } } },
            Types = Array.Empty<IBirTypeDeclaration>() };
        var materialized = ClosureSynthesis.ApplyMaterialized(adapterFile, new[] {
            new ClosureSynthesis.MaterializedOccurrence(new BirGraphSlot(() => (BirGraphValue)holder.Expr.Value,
                value => holder.Expr = Expr((IBirExpression)value)), new("adapt", null, null)),
        }, refs);
        Require(materialized.AppendedTypes.Count == 1 && ReferenceEquals(adapterFile.Types.Value.Single(), materialized.AppendedTypes[0])
            && ReferenceEquals(holder.Expr.Value, adapter) && !adapter.SynthClass.IsPresent,
            "materialized delegate did not append its actual class or update its actual owning occurrence");

        var nullableDelegate = new BirLocal { Binding = new BirLocalBinding() };
        var nullableTarget = new TypeNode.Nullable(target);
        var nullableAdapter = (BirValueBlock)SourceDelegateResult(nullableDelegate, nullableTarget, target, adapters);
        Require(nullableAdapter.Stmts.Value is [BirVariable nullableCapture]
            && ReferenceEquals(nullableCapture.Init.Value, nullableDelegate)
            && nullableAdapter.Result.Value is BirConditional conditional
            && conditional.Then.Value is BirConstant { Type.Value: TypeNode.Nullable { Of: TypeNode.Fn } }
            && conditional.Else.Value is BirNewClosure nullChecked
            && nullChecked.Captures.Value.Single() is BirLocal read && read.Binding == nullableCapture.Binding,
            "nullable delegate adaptation duplicated its operand or discarded its nullable function surface");

        // Initial reset and late continuation are the same shared state policy.
        var adapterNumber = _nextDelegateAdapter;
        BeginBinding(null, resetUsage: false);
        Require(UsedRuntimeFallback && _nextDelegateAdapter == adapterNumber && _bindProjectedHelpers,
            "late entry reset initial runtime usage or adapter-name allocation");
        BeginBinding(null, resetUsage: true);
        Require(!UsedRuntimeFallback && _nextDelegateAdapter == 0 && !_bindProjectedHelpers,
            "a new initial entry retained preceding module usage/counters");
        Console.WriteLine("[owning foreign projection] self-test OK (exact native tokens/hints, nullable identity, value write-back, typed adapter materialization, reset/late clock)");
    }
}
