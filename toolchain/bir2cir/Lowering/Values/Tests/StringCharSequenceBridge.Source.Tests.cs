using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class StringCharSequenceBridge
{
    internal static void SelfTestSource()
    {
        using var refs = ReferenceMetadataIndex.Build(new[] { typeof(object).Assembly.Location });
        var saved = (_physicalWrapDefinition, _fired, _retLambdas, _counter, _delegateAdapterCounter);
        try { Run(); }
        finally { (_physicalWrapDefinition, _fired, _retLambdas, _counter, _delegateAdapterCounter) = saved; }

        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Owning String/CharSequence bridge: " + message);
        }
        static TypeNode T(string name) => new TypeNode.Fqn(name);
        static BirLocal Local(string name) => new() { Name = name };
        static BirConstant Text(string text) => new() { Type = T("kotlin.String"), Value = new BirLiteral.TextLiteral(text) };
        static BirExpressionStatement Statement(IBirExpression value) => new() { Expr = OptionalField<IBirExpression>.Of(value) };
        static BirCallStatic Call(IBirExpression value, TypeNode target) => new() {
            Method = "consume", Sig = new[] { target }, Args = new[] { value },
        };
        static bool Adapted(IBirExpression value) => value is BirNew { Type.Value: TypeNode.Fqn { Name: Adapter },
            LocalCtorIndex: { HasValue: true, Value: 0 }, Args.Value: [_] };

        void Run()
        {
            _physicalWrapDefinition = null;
            SelectedFieldOwnsStringView(refs);
            _physicalWrapDefinition = null;
            var original = Text("first");
            var first = new BirVariable { Name = "text", Type = T("kotlin.String"), Init = original };
            var after = Call(Local("text"), T(CharSeq));
            var before = Call(Local("later"), T(CharSeq));
            var late = new BirVariable { Name = "later", Type = T("kotlin.String"), Init = Text("later") };
            var resultCall = Call(Local("inner"), T(CharSeq));
            var block = new BirValueBlock { Stmts = new IBirStatement[] {
                new BirVariable { Name = "inner", Type = T("kotlin.String"), Init = Text("inside") },
            }, Result = resultCall };
            var nullableValue = new BirCallStatic { Method = "readNullable", Ret = new TypeNode.Nullable(T("kotlin.String")), Args = Array.Empty<IBirExpression>() };
            var nullable = Call(nullableValue, new TypeNode.Nullable(T(CharSeq)));
            var custom = Local("custom");
            var join = new BirConditional { Type = T(CharSeq), Cond = new BirConstant { Type = T("kotlin.Boolean"), Value = new BirLiteral.BooleanLiteral(true) },
                Then = Text("string"), Else = custom };
            var physicalValue = Text("physical");
            var physical = new BirCallStatic { Method = "physical", Sig = new[] { T("kotlin.String") }, ShapeTypes = new[] { T(CharSeq) }, Args = new IBirExpression[] { physicalValue } };
            var shape = new[] { T(CharSeq) };
            var witness = Local("witness");
            var source = new BirCallStatic { Method = "source", ShapeTypes = shape, Target = BirStaticTarget.Kotlin("selected"),
                Args = new IBirExpression[] { Text("source"), witness } };
            var store = new BirSetLocal { Name = "sequence", Value = Text("stored") };
            var boxed = Local("boxed");
            var restore = new BirCast { Type = T(CharSeq), E = boxed, FunctionValueRestoration = true };
            var arrayCast = new BirCast { Type = new TypeNode.Array(T(CharSeq)), E = Local("boxed") };
            var parameters = new[] {
                new BirParameter { Name = "sequence", Type = T(CharSeq) }, new BirParameter { Name = "custom", Type = T(CharSeq) },
                new BirParameter { Name = "boxed", Type = T("object") },
            };
            var method = new BirFunctionDeclaration { Name = "owner", Params = parameters, Ret = T("object"), Body = new IBirStatement[] {
                first, Statement(after), Statement(before), late, Statement(block), Statement(nullable), Statement(join),
                Statement(physical), Statement(source), store, Statement(restore), Statement(arrayCast),
            } };
            var root = new BirFileDeclaration { Methods = new[] { method }, Types = Array.Empty<IBirTypeDeclaration>() };
            var result = Apply(root, refs, null, null);
            Require(ReferenceEquals(root.Methods.Value[0], method) && ReferenceEquals(method.Params.Value, parameters)
                && ReferenceEquals(method.Body.Value[0], first) && ReferenceEquals(first.Init.Value, original), "declaration/parameter/local identity changed");
            Require(Adapted(after.Args.Value[0]) && before.Args.Value[0] is BirLocal,
                "statement scope must see preceding locals only");
            Require(Adapted(resultCall.Args.Value[0]) && ReferenceEquals(block.Result.Value, resultCall), "valueBlock result scope/identity");
            Require(nullable.Args.Value[0] is BirValueBlock { Stmts.Value: [BirVariable temp], Result.Value: BirConditional conditional }
                && ReferenceEquals(temp.Init.Value, nullableValue)
                && conditional.Then.Value is BirConstant { Value.Value: BirLiteral.NullLiteral }
                && Adapted(conditional.Else.Value), "nullable effectful input must be evaluated once and preserve null");
            Require(Adapted(join.Then.Value) && ReferenceEquals(join.Else.Value, custom), "conditional branches must preserve custom values");
            Require(ReferenceEquals(physical.Args.Value[0], physicalValue) && !source.Sig.IsPresent
                && ReferenceEquals(source.ShapeTypes.Value, shape) && source.DeclarationId.Value == "selected"
                && source.Args.Value.Length == 2 && Adapted(source.Args.Value[0]) && ReferenceEquals(source.Args.Value[1], witness),
                "physical signature precedence/source shape/witness/identity changed");
            Require(SourceSpecializeCallType(new TypeNode.Tv("type", 0), new BirCallStatic {
                    Target = BirStaticTarget.Lowered(ownerType: new TypeNode.Fqn("Declared", new[] { T(CharSeq) }),
                        owner: new TypeNode.Fqn("Physical", new[] { T("kotlin.Int") })),
                }) is TypeNode.Fqn { Name: CharSeq }, "call ownerType must precede owner during specialization");
            Require(Adapted(store.Value.Value), "local reassignment boundary");
            var restored = ((BirExpressionStatement)method.Body.Value[10]).Expr.Value;
            Require(restored is BirValueBlock { Stmts.Value: [BirVariable savedValue], Result.Value: BirConditional }
                && ReferenceEquals(savedValue.Init.Value, boxed) && !restore.FunctionValueRestoration.IsPresent
                && ReferenceEquals(((BirExpressionStatement)method.Body.Value[11]).Expr.Value, arrayCast), "opaque restoration must be scalar/once only");
            Require(result.AppendedTypes is [var adapter] && ReferenceEquals(root.Types.Value[0], adapter)
                && adapter.Name.Value == Adapter && adapter.Base.IsNull
                && adapter.Methods.Value.Select(value => value.Name.Value).SequenceEqual(new[] { "get", "subSequence", "value", "length", PhysicalWrap, "ToString" })
                && adapter.Methods.Value[4] is { Static.Value: true, Virtual.Value: false, Vis.Value: "internal",
                    Params.Value: [{ Type.Value: TypeNode.Fqn { Name: "object" } }], Ret.Value: TypeNode.Fqn { Name: CharSeq } }
                && adapter.Ctors.Value[0].BaseArgs.IsNull && adapter.Ctors.Value[0].ThisArgs.IsNull
                && adapter.Methods.Value[0].Mods.Value.Operator.Value && !adapter.Methods.Value[2].Attrs.IsPresent,
                "single adapter declaration shape/order/presence");
            var actualAdapter = result.AppendedTypes.Single();
            var conversion = (BirCallStatic)AdaptPhysicalSlotReturn(Local("text"), T("kotlin.String"), T(CharSeq));
            var forwarder = new BirFunctionDeclaration { Name = "forward", Body = new IBirStatement[] { Statement(conversion) } };
            var wrapper = actualAdapter.Methods.Value.Single(m => m.Name.Value == PhysicalWrap);
            RuntimeMethodDefinitions.BindLocalSlots([new BirFileDeclaration { FileClass = "Caller", Methods = new[] { forwarder },
                Types = new IBirTypeDeclaration[] { new BirClassDefinition { Name = actualAdapter.Name,
                    Methods = new[] { wrapper } } } }], refs, firstSlot: 17);
            var physicalCall = new TypedCirProjection(new HashSet<string> { Adapter },
                new BirTypeLowering.PhysicalTypeContext(refs)).ProjectCirCallStatic(conversion);
            Require(wrapper.LocalMethodDefinitionSlot.HasValue && physicalCall.LocalMethodDefinitionSlot == wrapper.LocalMethodDefinitionSlot
                && !physicalCall.MemberRef.IsPresent, "late CharSequence conversion lost its generated method definition");
            var objectOverride = actualAdapter.Methods.Value.Single(method => method.Name.Value == nameof(object.ToString));
            var coreObject = refs.CoreType("System.Object");
            Require(!objectOverride.ObjectOverride.IsPresent && !objectOverride.Overrides.IsPresent
                && objectOverride.PendingOverrideOwner.Value == ReferenceMetadataIndex.ClrDefinitionType(coreObject)
                && ClrDeclarationMatching.OverrideForNativeKey(refs, coreObject,
                    objectOverride.PendingOverrideNativeKey.Value, declaredOnly: true).Name == nameof(object.ToString),
                "the generated adapter must select its CLR slot without a fabricated Kotlin edge");
            Require(actualAdapter.Methods.Value[0].Body.Value[0] is BirReturn { Value.Value: BirNativeInstance {
                    Type.Value: TypeNode.Fqn { Name: "System.String" }, Method.Value: "get_Chars",
                    Ret.Value: TypeNode.Fqn { Name: "System.Char" }, Args.Value: [BirLocal { Name.Value: "index" }] } }
                && actualAdapter.Methods.Value[3].Body.Value[0] is BirReturn { Value.Value: BirPropertyGet {
                    Type.Value: TypeNode.Fqn { Name: "System.String" }, Name.Value: "Length" } }
                && actualAdapter.Methods.Value[1].Body.Value[0] is BirReturn { Value.Value: BirNew {
                    Args.Value: [BirNativeInstance { Method.Value: "Substring", Args.Value: [BirLocal { Name.Value: "startIndex" },
                        BirBinaryOperation { Op.Value: "-", Lhs.Value: BirLocal { Name.Value: "endIndex" }, Rhs.Value: BirLocal { Name.Value: "startIndex" } }] }] } },
                "adapter must keep CLR UTF-16 character/length and exclusive-end substring operations");
            Require(result.DelegateAdapters.Count == 0 && Apply(new BirFileDeclaration { Methods = Array.Empty<BirFunctionDeclaration>() }, refs, null, null).AppendedTypes.Count == 0,
                "adapter emission must remain process-wide, not per-file");

            var parameterType = new TypeNode.Tv("method", 2);
            var sourceType = new TypeNode.Fn(false, T("kotlin.String"), new TypeNode[] { parameterType });
            var targetType = new TypeNode.Fn(false, T(CharSeq), new TypeNode[] { parameterType });
            var callback = Local("callback");
            var consume = Call(callback, targetType);
            var callbackMethod = new BirFunctionDeclaration { Name = "callbackOwner", Params = new[] { new BirParameter { Name = "callback", Type = sourceType } },
                TypeParams = new[] { new BirTypeParameter { Name = "T0" }, new BirTypeParameter { Name = "T1" }, new BirTypeParameter { Name = "T2" } },
                Ret = T("object"), Pos = new BirDeclarationPosition { F = "scope.kt", L = 12 }, Body = new IBirStatement[] { Statement(consume) } };
            var callbackFile = new BirFileDeclaration { Methods = new[] { callbackMethod }, Types = Array.Empty<IBirTypeDeclaration>() };
            var callbackResult = Apply(callbackFile, refs, null, null);
            Require(callbackResult.DelegateAdapters is [var occurrence] && ReferenceEquals(occurrence.Slot.Value, consume.Args.Value[0])
                && occurrence.Context.Owner == "callbackOwner" && occurrence.Context.Path == "scope.kt" && occurrence.Context.Line == 12
                && occurrence.Slot.Value is BirNewClosure { Captures.Value: [var captured], SynthClass.Value: var ingredients, TypeArgs.Value: [TypeNode.Tv { Scope: "method", I: 2 }] }
                && ReferenceEquals(captured, callback) && ingredients.TypeParams.Value is [{ Name.Value: "T0" }]
                && ingredients.Body.Value is [BirReturn { Value.Value: BirNew { Args.Value: [BirDelegateInvoke] } }],
                "callback actual slot/source capture/context/caller frame");
            var materialized = ClosureSynthesis.ApplyMaterialized(callbackFile, callbackResult.DelegateAdapters, null);
            Require(materialized.AppendedTypes.Count == 1 && callbackFile.Types.Value.Length == 1
                && ReferenceEquals(callbackFile.Types.Value[0], materialized.AppendedTypes[0])
                && consume.Args.Value[0] is BirNewClosure { SynthClass.IsPresent: false }, "existing typed closure capability did not consume the published occurrence");

            var lifted = new BirFunctionDeclaration { Name = "lifted", Params = Array.Empty<BirParameter>(), Ret = T("System.String"),
                DeclarationId = "lifted-selected", Body = new IBirStatement[] { new BirReturn { Value = Text("return") } } };
            // An overload spelled the same is a different declaration: it keeps its declared String return.
            var overload = new BirFunctionDeclaration { Name = "lifted", Params = new[] { new BirParameter { Name = "n", Type = T("System.Int32") } },
                Ret = T("System.String"), DeclarationId = "lifted-overload", Body = new IBirStatement[] { new BirReturn { Value = Text("overload") } } };
            var literal = new BirNewDelegate { Method = "lifted", DeclarationId = "lifted-selected",
                FuncType = new TypeNode.Fn(false, T("kotlin.String"), Array.Empty<TypeNode>()) };
            var homonymLiteral = new BirNewDelegate { Method = "lifted", DeclarationId = "lifted-overload",
                FuncType = new TypeNode.Fn(false, T("kotlin.String"), new[] { T("System.Int32") }) };
            var liftedFile = new BirFileDeclaration { Methods = new[] { lifted, overload, new BirFunctionDeclaration { Name = "use", Params = Array.Empty<BirParameter>(),
                Body = new IBirStatement[] { Statement(literal), Statement(homonymLiteral) } } }, Types = Array.Empty<IBirTypeDeclaration>() };
            Apply(liftedFile, refs, null, new(new HashSet<string>(StringComparer.Ordinal) { "lifted-selected" }, new Dictionary<string, string>(StringComparer.Ordinal)));
            Require(lifted.Ret.Value is TypeNode.Fqn { Name: CharSeq }
                && lifted.Body.Value[0] is BirReturn { Value.Value: BirNew }
                && literal.FuncType.Value is TypeNode.Fn { Ret: TypeNode.Fqn { Name: CharSeq } }, "lifted return/body/delegate signature synchronization");
            Require(overload.Ret.Value is TypeNode.Fqn { Name: "System.String" }
                && homonymLiteral.FuncType.Value is TypeNode.Fn { Ret: TypeNode.Fqn { Name: "kotlin.String" } },
                "lifted-return restoration followed a function's spelling instead of the referenced declaration");

            // Only the body method the closure construction names is the function value's return; a sibling member
            // merely spelled `invoke` keeps its declared String result.
            BirFunctionDeclaration ClosureMethod(string name) => new() { Name = name, Params = Array.Empty<BirParameter>(), Ret = T("kotlin.String"),
                Body = new IBirStatement[] { new BirReturn { Value = Text(name) } } };
            var namedBody = ClosureMethod("body");
            var spelledInvoke = ClosureMethod("invoke");
            var closureFile = new BirFileDeclaration { Methods = Array.Empty<BirFunctionDeclaration>(), Types = new IBirTypeDeclaration[] {
                new BirClassDefinition { Name = "NamedBodyClosure", Kind = "class", Generated = true, Methods = new[] { namedBody, spelledInvoke } } } };
            Apply(closureFile, refs, null, new(new HashSet<string>(StringComparer.Ordinal),
                new Dictionary<string, string>(StringComparer.Ordinal) { ["NamedBodyClosure"] = "body" }));
            Require(namedBody.Ret.Value is TypeNode.Fqn { Name: CharSeq } && spelledInvoke.Ret.Value is TypeNode.Fqn { Name: "kotlin.String" },
                "closure return restoration followed a member's spelling instead of the constructed body method");

            var outer = new BirClassDefinition { Kind = "class", Name = "Derived", Base = new TypeNode.Fqn("Base", new[] { T(CharSeq) }),
                Ctors = new[] { new BirConstructor { Params = Array.Empty<BirParameter>(), DelegationSig = new TypeNode[] { new TypeNode.Tv("type", 0) },
                    BaseArgs = new IBirExpression[] { Text("base") } } } };
            Apply(new BirFileDeclaration { Types = new IBirTypeDeclaration[] { outer } }, refs, null, null);
            Require(Adapted(outer.Ctors.Value[0].BaseArgs.Value[0]), "constructed base delegation must specialize in the actual owner frame");
            var local = new BirClassDefinition { Name = "CtorOwner", Kind = "class", Ctors = new[] {
                new BirConstructor { DeclarationId = "selected-ctor", Params = new[] {
                    new BirParameter { Name = "text", Type = T("kotlin.String") },
                } },
            } };
            var ctorSlots = ConstructorSlots(new[] { new BirFileDeclaration { Types = new IBirTypeDeclaration[] { local } } }, null);
            var localOwner = new TypeNode.Fqn("CtorOwner");
            var foreignOwner = localOwner with { KotlinAssembly = "Producer" };
            Require(ctorSlots(localOwner, "selected-ctor", new[] { T(CharSeq) }) is [TypeNode.Fqn { Name: "kotlin.String" }]
                && ctorSlots(foreignOwner, "selected-ctor", new[] { T(CharSeq) }) == null,
                "a scoped constructor must not use the local declaration's slots");
            var asserted = new BirValueBlock { Result = new BirConditional {
                Cond = new BirUnaryOperation { Op = "!", E = new BirObjectEquals { Lhs = Local("x"), Rhs = new BirConstant { Value = new BirLiteral.NullLiteral() } } },
                Then = Local("x"), Else = new BirThrowExpression { Value = new BirNew { Type = T("System.InvalidOperationException"), Args = Array.Empty<IBirExpression>() } },
            } };
            Require(SourceIsNotNullAssertion(asserted), "current null-literal non-null assertion shape");
            ((BirObjectEquals)((BirUnaryOperation)((BirConditional)asserted.Result.Value).Cond.Value).E.Value).Rhs = Text("not-null");
            Require(!SourceIsNotNullAssertion(asserted), "non-null comparison is not a non-null assertion");
            var opaqueBody = new IBirStatement[] { Statement(Call(Text("opaque"), T(CharSeq))) };
            BirGraphValue payload = new BirInlinePayload { Body = opaqueBody };
            WalkSourceBridge(new BirGraphSlot(() => payload, value => payload = value),
                new SourceBridgeEnv(new("<file>", null, null), refs), new());
            Require(ReferenceEquals(((BirInlinePayload)payload).Body.Value, opaqueBody)
                && ((BirCallStatic)((BirExpressionStatement)opaqueBody[0]).Expr.Value).Args.Value[0] is BirConstant,
                "executable carrier must remain opaque");

            _physicalWrapDefinition = null;
            var lateValue = Local("lateText");
            var untouched = Text("argument");
            var lateCall = Call(untouched, T(CharSeq));
            var lateReturn = new BirReturn { Value = lateValue };
            var lateMethod = new BirFunctionDeclaration { Name = "exactBridge", Ret = T(CharSeq),
                Params = Array.Empty<BirParameter>(), Body = new IBirStatement[] {
                    new BirVariable { Name = "lateText", Type = T("kotlin.String"), Init = Text("value") },
                    Statement(lateCall), lateReturn,
                } };
            var lateFile = new BirFileDeclaration { Methods = new[] { lateMethod }, Types = Array.Empty<IBirTypeDeclaration>() };
            var lateAdapters = ApplyMaterializedReturns(lateFile, lateMethod, refs);
            Require(lateAdapters is [var lateAdapter] && ReferenceEquals(lateFile.Types.Value[0], lateAdapter)
                && lateReturn.Value.Value is BirNew { Args.Value: [var moved] } && ReferenceEquals(moved, lateValue)
                && ReferenceEquals(lateCall.Args.Value[0], untouched) && ReferenceEquals(lateFile.Methods.Value[0], lateMethod),
                "materialized bridge must adapt only returns, preserve scope/operands and report its actual appended adapter");
            Require(ApplyMaterializedReturns(lateFile, lateMethod, refs).Count == 0 && lateFile.Types.Value.Length == 1,
                "late bridge adapter must share the process-wide emission authority");
            Console.WriteLine("[selftest] Owning String/CharSequence bridge: OK");
        }
    }

    static void SelectedFieldOwnsStringView(ReferenceMetadataIndex refs)
    {
        var owner = new TypeNode.Fqn("FieldViewOwner");
        var externalOwner = owner with { Assembly = "OtherAssembly" };
        var charSeq = new TypeNode.Fqn(CharSeq) { Assembly = "DotKt.Stdlib" };
        var stringType = new TypeNode.Fqn("kotlin.String");
        var field = new BirFieldDeclaration { Name = "value", Type = charSeq, Static = true };
        var vector = new BirFieldDeclaration { Name = "items", Type = new TypeNode.Array(charSeq), Static = true };
        BirStaticFieldGet External() => new() {
            OwnerType = externalOwner, Name = "value", Sty = charSeq,
            FieldRef = BirMemberReference.FromPhysical(new MemberRefNode(MemberRefNode.Kinds.Field,
                externalOwner.Assembly, owner, "value", 0, charSeq)),
        };
        var earlyForeign = External();
        var local = LocalFieldDefinitions.Select(new BirStaticFieldGet {
            OwnerType = owner, Name = "displayOnly", Sty = charSeq,
        }, field);
        var earlyUse = new BirFunctionDeclaration { Name = "early", Body = new IBirStatement[] {
            new BirExpressionStatement { Expr = earlyForeign },
            new BirExpressionStatement { Expr = local },
        } };
        var file = new BirFileDeclaration { FileClass = owner.Name, Fields = new[] { field, vector }, Methods = new[] { earlyUse } };
        var slots = new CharSeqStringLowering.MemberSlots();

        var lateForeign = External();
        var lateLocal = LocalFieldDefinitions.Select(new BirStaticFieldGet {
            OwnerType = owner, Name = "displayOnly", Sty = charSeq,
        }, field);
        var foreignArray = new BirNewArray { Elem = charSeq, Elems = Array.Empty<IBirExpression>() };
        var localArray = new BirNewArray { Elem = charSeq, Elems = Array.Empty<IBirExpression>() };
        var foreignWrite = new BirStaticFieldSet {
            OwnerType = externalOwner, Name = "items", Value = foreignArray,
            FieldRef = BirMemberReference.FromPhysical(new MemberRefNode(MemberRefNode.Kinds.Field,
                externalOwner.Assembly, owner, "items", 0, new TypeNode.Array(charSeq))),
        };
        var localWrite = LocalFieldDefinitions.Select(new BirStaticFieldSet {
            OwnerType = owner, Name = "displayOnly", Value = localArray,
        }, vector);
        var late = new BirFileDeclaration { Methods = new[] { new BirFunctionDeclaration { Name = "late", Body = new IBirStatement[] {
            new BirExpressionStatement { Expr = lateForeign }, new BirExpressionStatement { Expr = lateLocal },
            new BirExpressionStatement { Expr = foreignWrite }, new BirExpressionStatement { Expr = localWrite },
        } } } };

        CharSeqStringLowering.Apply(file, refs, null, out _, slots);
        if (field.Type.Value != stringType || local.Sty.Value != stringType)
            throw new InvalidOperationException("The selected local CharSequence field should use the String view");
        if (earlyForeign.Sty.Value != charSeq)
            throw new InvalidOperationException("Early retyping changed the selected foreign CharSequence field");

        Apply(late, refs, null, null, slots);
        if (lateForeign.Sty.Value != charSeq || lateLocal.Sty.Value != stringType)
            throw new InvalidOperationException($"Selected CharSequence field read types changed: local {lateLocal.Sty.Value}, foreign {lateForeign.Sty.Value}");
        if (foreignArray.Elem.Value != charSeq || localArray.Elem.Value != stringType)
            throw new InvalidOperationException($"Selected CharSequence field write types changed: local {localArray.Elem.Value}, foreign {foreignArray.Elem.Value}");

        var useType = new TypeNode.Nullable(charSeq);
        var genericField = new BirFieldDeclaration { Name = "item", Type = new TypeNode.Tv("type", 0) };
        var box = new BirClassDefinition { Name = "FieldViewBox", Kind = "class",
            TypeParams = new[] { new BirTypeParameter { Name = "T" } }, Fields = new[] { genericField } };
        var boxUse = new TypeNode.Fqn(box.Name.Value, [useType]);
        var genericRead = LocalFieldDefinitions.Select(new BirFieldGet {
            OwnerType = boxUse, Name = genericField.Name, Sty = useType, Ret = useType,
            Recv = new BirLocal { Name = "box", Sty = boxUse },
        }, genericField);
        var get = new BirReturn { Value = genericRead };
        var genericUse = new BirFunctionDeclaration { Name = "read", Params = new[] { new BirParameter { Name = "box", Type = boxUse } },
            Ret = useType, Body = new IBirStatement[] { get } };
        CharSeqStringLowering.Apply(new BirFileDeclaration { FileClass = "FieldViewBoxKt",
            Types = new IBirTypeDeclaration[] { box }, Methods = new[] { genericUse } }, refs, null, out _, new CharSeqStringLowering.MemberSlots());
        if (genericRead.Sty.Value != useType || ReferenceEquals(genericRead, get.Value.Value))
            throw new InvalidOperationException("CharSequence read from a generic field skipped the String snapshot");
    }
}
