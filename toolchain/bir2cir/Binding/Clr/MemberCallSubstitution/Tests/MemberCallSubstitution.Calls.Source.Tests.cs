using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class MemberCallSubstitution
{
    internal static void SourceCallsSelfTest()
    {
        var refs = ReferenceMetadataIndex.SourceCallsTestIndex();
        var oldValue = _isValue;
        var oldProperties = _localPropertyAccessors;
        var oldFactories = _localFactories;
        var oldIds = _localDeclarationIds;
        try
        {
            _isValue = _ => false;
            _localFactories = new Dictionary<string, LocalFactory>();
            _localPropertyAccessors = new Dictionary<string, string>();
            var context = new CollectionHelperBinding.CollectionSourceContext();
            var integer = new TypeNode.Fqn("kotlin.Int");
            var text = new TypeNode.Fqn("kotlin.String");
            var boolean = new TypeNode.Fqn("kotlin.Boolean");
            var real = new TypeNode.Fqn("kotlin.Double");
            BirCallStatic Effect(string name, TypeNode result) => new() { Method = name, Ret = result, Sty = result };
            void Require(bool condition, string message)
            { if (!condition) throw new InvalidOperationException("Typed member calls: " + message); }
            var sequence = new TypeNode.Fqn(SharedSyntheticSynthesis.CharSeq) { Assembly = "DotKt.Stdlib" };
            var sameName = sequence with { Assembly = "Namesake" };
            var similarName = sequence with { Name = "Other." + sequence.Name, Assembly = "Namesake" };
            foreach (bool constructor in new[] { false, true })
            {
                TypeNode[] types = [sequence, sameName, similarName];
                IBirExpression[] values = [Effect("selected", sequence), Effect("same", sameName), Effect("similar", similarName)];
                var untouched = values[1..];
                if (constructor) CoerceCharSequenceCtorArgs(values, types);
                else CoerceCharSeqArgsToString(types, values);
                Require(types.SequenceEqual(new TypeNode[] { text, sameName, similarName })
                    && values[0] is BirCallStatic { Method.Value: "toString" }
                    && values[1..].SequenceEqual(untouched),
                    "only the selected CharSequence interface may convert to a native string argument");
            }
            // kotc scopes every classifier the fixture reference declares.
            static TypeNode.Fqn Probe(string name, TypeNode[] args = null) =>
                new(name, args) { KotlinAssembly = typeof(MemberCallSubstitution).Assembly.GetName().Name };

            InjectedStaticPropertySelfTest(refs, context);
            SelectedValueGetterSelfTest(context);

            _localDeclarationIds = new HashSet<string> { "local-clear", "local-contains" };
            foreach (var (member, physical, signature) in new[] {
                ("clear", "Clear", Array.Empty<TypeNode>()),
                ("contains", "Contains", new TypeNode[] { integer }),
            })
            {
                var authoredReceiver = new BirLocal { Binding = new BirLocalBinding(), Sty = new TypeNode.Fqn("Own") };
                BirCallInstance Authored(string identity) => new() {
                    Target = BirInstanceTarget.Kotlin(new TypeNode.Fqn("Own"), identity == null ? default : OptionalField<string>.Of(identity), overrides: new[] { new BirOverride { Owner = Probe("Probe.Collection", new TypeNode[] { integer }),
                        Member = member, Kind = "method", Arity = signature.Length, DeclarationId = "native-" + member } }), Recv = authoredReceiver, Method = physical,
                    Sig = signature,
                    Args = signature.Select(_ => (IBirExpression)new BirConstant {
                        Type = integer, Value = new BirLiteral.IntegerLiteral(7) }).ToArray(),
                };
                foreach (var identity in new[] { "local-" + member, "referenced-" + member })
                {
                    var selectedCall = Authored(identity);
                    Require(TransformCall(selectedCall, refs, context) == null
                        && ReferenceEquals(selectedCall.Recv.Value, authoredReceiver) && selectedCall.DeclarationId.Value == identity
                        && selectedCall.OwnerType.Value is TypeNode.Fqn { Name: "Own" } && selectedCall.Method.Value == physical,
                        "an exact authored declaration must retain its own slot and receiver, not the mapped ancestor");
                }
                var inheritedReference = Authored("referenced-" + member);
                inheritedReference.Target = inheritedReference.Target.WithOwnerType(new TypeNode.Fqn("Child"));
                Require(TransformCall(inheritedReference, refs, context) == null
                    && inheritedReference.OwnerType.Value is TypeNode.Fqn { Name: "Child" },
                    "a selected referenced base declaration must survive until its actual owner is closed");
                foreach (var identity in new[] { null, "native-" + member })
                    Require(TransformCall(Authored(identity), refs, context) is BirNativeInstance { Method.HasValue: true } nativeSlot
                        && nativeSlot.Method.Value == physical,
                        "the exact inherited slot must remain available with or without a direct call ID");

                var unbound = Authored(null);
                unbound.Overrides.Value[0].DeclarationId = "unbound-" + member;
                Require(TransformCall(unbound, refs, context) == null && unbound.OwnerType.Value is TypeNode.Fqn { Name: "Own" },
                    "an inherited declaration without a CLR binding must not borrow a same-shaped member's intrinsic");

                var intermediate = Authored(null);
                intermediate.Overrides.Value[0].DeclarationId = default;
                Require(TransformCall(intermediate, refs, context) == null,
                    "an intermediate edge without a declaration must not select a member by its spelling");

                var scoped = Authored(null);
                var edge = scoped.Overrides.Value[0];
                edge.Owner = ((TypeNode.Fqn)edge.Owner.Value) with { KotlinAssembly = typeof(MemberCallSubstitution).Assembly.GetName().Name };
                Require(TransformCall(scoped, refs, context) is BirNativeInstance scopedSlot && scopedSlot.Method.Value == physical,
                    "the selected scoped declaration must keep the interface's CLR binding");
                var mismatched = Authored(null);
                mismatched.Overrides.Value[0].Owner = edge.Owner;
                mismatched.Overrides.Value[0].DeclarationId = "foreign-" + member;
                Require(TransformCall(mismatched, refs, context) == null,
                    "a scoped edge must not close a declaration from a different TypeDef");

                var scopedReceiver = scoped with { Target = scoped.Target.WithOwnerType(edge.Owner) };
                Require(SelectedInheritedAliasIntrinsic(scopedReceiver, refs)?.Binding.Intrinsic == physical,
                    "a scoped alias receiver must accept the binding from the selected TypeDef");
                var mismatchedReceiver = mismatched with { Target = mismatched.Target.WithOwnerType(edge.Owner) };
                Require(SelectedInheritedAliasIntrinsic(mismatchedReceiver, refs) == null,
                    "a scoped alias receiver must not borrow a binding from a different TypeDef");

                if (member != "clear") continue;
                var duplicate = (BirOverride)edge.DeepClone();
                var sibling = (BirOverride)edge.DeepClone();
                sibling.Owner = ((TypeNode.Fqn)sibling.Owner.Value) with { Args = [text] };
                var ordinaryCall = Authored(null);
                var scopedCall = Authored(null) with { Target = Authored(null).Target.WithOwnerType(edge.Owner) };
                ordinaryCall.Target = ordinaryCall.Target.WithOverrides(new[] { edge, duplicate }); scopedCall.Target = scopedCall.Target.WithOverrides(new[] { edge, duplicate });
                Require(TransformCall(ordinaryCall, refs, context) is BirNativeInstance
                    && SelectedInheritedAliasIntrinsic(scopedCall, refs) != null,
                    "duplicate records of one selected application must not be treated as competing declarations");
                void RejectSibling(Action select)
                {
                    try { select(); }
                    catch (InvalidOperationException exception) when (exception.Message.Contains("distinct exact slot bindings")) { return; }
                    Require(false, "the same open alias declaration on a sibling construction must not win by edge order");
                }
                foreach (var edges in new[] { new[] { edge, sibling }, new[] { sibling, edge } })
                {
                    ordinaryCall = Authored(null);
                    scopedCall = Authored(null) with { Target = Authored(null).Target.WithOwnerType(edge.Owner) };
                    ordinaryCall.Target = ordinaryCall.Target.WithOverrides(edges); scopedCall.Target = scopedCall.Target.WithOverrides(edges);
                    RejectSibling(() => TransformCall(ordinaryCall, refs, context));
                    RejectSibling(() => SelectedInheritedAliasIntrinsic(scopedCall, refs));
                }
                var explicitEdge = (BirOverride)edge.DeepClone();
                explicitEdge.SelectedPublicDeclaration = true;
                ordinaryCall = Authored(null);
                scopedCall = Authored(null) with { Target = Authored(null).Target.WithOwnerType(edge.Owner) };
                ordinaryCall.Target = ordinaryCall.Target.WithOverrides(new[] { sibling, explicitEdge }); scopedCall.Target = scopedCall.Target.WithOverrides(new[] { sibling, explicitEdge });
                Require(TransformCall(ordinaryCall, refs, context) is BirNativeInstance
                    && SelectedInheritedAliasIntrinsic(scopedCall, refs) != null,
                    "the frontend's explicit selection must precede another constructed edge");
            }

            _localDeclarationIds = new HashSet<string> { "array-object" };
            var arrayObject = new BirCallInstance { Target = BirInstanceTarget.Kotlin(new TypeNode.Fqn("kotlin.Array"), "array-object", overrides: new[] { new BirOverride { Owner = new TypeNode.Fqn("kotlin.Any"),
                    Member = "toString", Kind = "method", Arity = 0 } }, anySlot: true), Method = "toString",
                Recv = new BirLocal { Binding = new BirLocalBinding() },
                Args = Array.Empty<IBirExpression>(), Sig = Array.Empty<TypeNode>(),
 };
            Require(TransformCall(arrayObject, refs, context) is BirObjectMethod,
                "an unmatched native-ancestor search must not suppress independent array object lowering");

            var parseArguments = new IBirExpression[] { Effect("TextOnce", text), new BirLocal { Binding = new BirLocalBinding(), Sty = integer } };
            var selected = new BirCallStatic { Method = "sameName", Target = BirStaticTarget.Kotlin("selected-parse"), DeclarationReferencedIntrinsic = true,
                Sig = new TypeNode[] { text, integer }, Args = parseArguments, Ret = boolean };
            var parsed = TransformCall(selected, refs, context) as BirNativeStatic;
            Require(parsed != null && parsed.Method.Value == "TryParse" && parsed.Type.Value is TypeNode.Fqn { Name: "System.Int32" }
                && parsed.ArgTypes.Value[1] is TypeNode.ByRef { Of: TypeNode.Fqn { Name: "kotlin.Int" } }
                && parsed.Args.Value[0] is BirCallStatic { Method.Value: "TextOnce" }
                && !ReferenceEquals(parsed.Args.Value[0], parseArguments[0])
                && selected.Sig.Value[1] == integer && ReferenceEquals(selected.Args.Value, parseArguments),
                "the selected declaration must own its intrinsic/byref vector without replacing source operands");

            var localOwner = new TypeNode.Fqn("Local.Host");
            foreach (var method in new[] { "plainCollision", "sameName" })
            {
                var local = new BirCallStatic { Target = BirStaticTarget.Lowered(ownerType: localOwner), Method = method,
                    Sig = Array.Empty<TypeNode>(), Args = Array.Empty<IBirExpression>(), Ret = boolean };
                Require(ReferenceEquals(TransformCall(local, refs, context), local)
                    && local.Owner.Value == localOwner && local.Method.Value == method,
                    "an explicit static owner must precede unrelated facade and intrinsic name attribution");
            }
            var selectedLocal = selected with {
                Target = BirStaticTarget.Kotlin("local-parse", calleeOwner: new TypeNode.Fqn("Local.File")), DeclarationReferencedIntrinsic = false,
            };
            Require(TransformCall(selectedLocal, refs, context) == null
                && !selectedLocal.Owner.HasValue,
                "a selected local declaration must not be replaced by a referenced intrinsic of the same name and signature");
            var authoredBinding = new BirFunctionDeclaration { Name = "sameName", DeclarationId = "local-bound",
                Params = new[] { new BirParameter { Type = text }, new BirParameter { Type = integer,
                    Attrs = new[] { new BirAttribute { Attr = new TypeNode.Fqn("kotlin.clr.ClrRefArgument") } } } },
                Attrs = new[] { new BirAttribute { Attr = new TypeNode.Fqn("kotlin.clr.ClrIntrinsic"),
                    Args = new IBirAttributeValue[] { new BirConstant { Value = new BirLiteral.TextLiteral("System.Int32.TryParse") } } } } };
            var authoredNamesake = authoredBinding with { DeclarationId = "local-parse", Attrs = default };
            var file = new BirFileDeclaration { Methods = new[] { authoredBinding, authoredNamesake } };
            var localIntrinsics = CollectLocalTopLevelIntrinsics(new[] { file });
            MemberStrip.Apply(file, refs, localIntrinsics, retired => Require(ReferenceEquals(retired, authoredBinding),
                "intrinsic retirement must not remove the ordinary local namesake"));
            Require(ReferenceEquals(file.Methods.Value.Single(), authoredNamesake), "the exact stub was not retired");
            var localBound = selectedLocal with { Target = selectedLocal.Target.WithDeclarationId("local-bound") };
            Require(TransformCall(localBound, refs, context, localIntrinsics) is BirNativeStatic {
                Method.Value: "TryParse", ArgTypes.Value: [_, TypeNode.ByRef { Of: TypeNode.Fqn { Name: "kotlin.Int" } }]
            } && TransformCall(selectedLocal, refs, context, localIntrinsics) == null,
                "retain a local intrinsic's binding and byref vector only for its selected declaration");
            var explicitIntrinsic = selected with { Target = selected.Target.WithOwnerType(Probe("Probe.Functions")) };
            Require(TransformCall(explicitIntrinsic, refs, context) is BirNativeStatic { Method.Value: "TryParse" },
                "an exact declaration intrinsic must remain authoritative with an explicit semantic owner");
            var open = new TypeNode.Tv("method", 0);
            var closedOwner = new TypeNode.Fqn("Local.Generic", new TypeNode[] { text });
            var shaped = new BirCallStatic {
                Target = BirStaticTarget.Lowered(ownerType: closedOwner),
                Method = "plainCollision",
                ShapeTypes = new TypeNode[] { open }, TypeArgs = new TypeNode[] { integer },
                Args = new IBirExpression[] { Effect("ArgumentOnce", integer) } };
            Require(ReferenceEquals(TransformCall(shaped, refs, context), shaped)
                && shaped.Owner.Value == closedOwner && shaped.Sig.Value.Single() == open
                && shaped.ArgTypes.Value.Single() == integer && !shaped.ShapeTypes.HasValue
                && shaped.Args.Value.Single() is BirCallStatic { Method.Value: "ArgumentOnce" },
                "explicit owners must keep their construction frame and promote generic shape without re-evaluating arguments");

            var receiver = Effect("CompanionOnce", Probe("Probe.Companion"));
            var property = new BirCallInstance { Target = BirInstanceTarget.Kotlin(Probe("Probe.Companion"), "selected-pi"), Recv = receiver,
                Method = "pi", Sig = Array.Empty<TypeNode>(), Args = Array.Empty<IBirExpression>(), Ret = real };
            var propertyResult = TransformCall(property, refs, context);
            Require(propertyResult is BirValueBlock block
                && block.Stmts.Value.Single() is BirVariable {
                    Init.Value: BirCallStatic { Method.Value: "CompanionOnce" } saved, _callEvalTemporary.Value: true }
                && !ReferenceEquals(saved, receiver)
                && block.Result.Value is BirPropertyGet { Name.Value: "PI", Static.Value: true, Ret.Value: TypeNode.Fqn { Name: "kotlin.Double" } },
                "mapping a companion must preserve its unread receiver before the native property read");

            var slice = new BirCallInstance { Target = BirInstanceTarget.Kotlin(Probe("Probe.String"), "selected-slice"), Recv = Effect("ReceiverOnce", text),
                Method = "slice", Sig = new TypeNode[] { integer, integer }, Ret = text,
                Args = new IBirExpression[] { Effect("StartOnce", integer), Effect("EndOnce", integer) } };
            var adapted = TransformCall(slice, refs, context);
            var effects = new Dictionary<string, int>(StringComparer.Ordinal);
            void Count(BirGraphValue node)
            {
                if (node is BirCallStatic { Method.HasValue: true } call)
                    effects[call.Method.Value] = effects.GetValueOrDefault(call.Method.Value) + 1;
                node.VisitChildren(Count);
            }
            Count(adapted);
            Require(adapted is BirValueBlock evaluated && evaluated.Result.Value is BirNativeInstance native
                && native.Method.Value == "Substring" && native.Args.Value[1] is BirBinaryOperation { Op.Value: "-" }
                && effects.GetValueOrDefault("ReceiverOnce") == 1 && effects.GetValueOrDefault("StartOnce") == 1
                && effects.GetValueOrDefault("EndOnce") == 1
                && evaluated.Stmts.Value[0] is BirVariable { Init.Value: BirCallStatic { Method.Value: "ReceiverOnce" } }
                && evaluated.Stmts.Value[1] is BirVariable { Init.Value: BirCallStatic { Method.Value: "StartOnce" } },
                "exclusive-end adaptation must evaluate receiver/start/end once in source order");

            var variable = new TypeNode.Tv("method", 0);
            context.Constraints["method:0"] = new() {
                Probe("Probe.Comparable", new TypeNode[] { text }),
                Probe("Probe.Collection", new TypeNode[] { integer }),
                Probe("Probe.RawComparable"),
            };
            var source = new SourceCall(new BirCallInstance { Recv = new BirLocal { Binding = new BirLocalBinding(), Sty = variable } });
            var nativeClear = new BirNativeInstance { Type = new TypeNode.Fqn("System.Collections.Generic.ICollection`1", new TypeNode[] { integer }),
                Method = "Clear", Recv = new BirLocal { Binding = new BirLocalBinding() }, Args = Array.Empty<IBirExpression>() };
            Require(Constrainify(nativeClear, source, refs, context, Probe("Probe.Collection")) is BirConstrainedCall constrained
                && constrained.RecvType.Value == variable
                && constrained.Iface.Value is TypeNode.Fqn { Name: "System.Collections.Generic.ICollection`1", Args: [TypeNode.Fqn { Name: "kotlin.Int" }] },
                "local generic receivers must use the selected interface's constraint frame, not the first generic interface bound");
            source = new SourceCall(new BirCallInstance { Recv = new BirCallInstance { Ret = variable, Method = "Read" } });
            Require(Constrainify(nativeClear, source, refs, context, Probe("Probe.Collection")) is BirConstrainedCall,
                "an expression receiver with the same proven constraint must use the same dispatch policy");
            var compare = nativeClear with { Method = "CompareTo", Type = new TypeNode.Fqn("System.IComparable`1", new TypeNode[] { variable }) };
            Require(Constrainify(compare, source, refs, context, Probe("Probe.Comparable")) is BirConstrainedCall comparison
                && ((TypeNode.Fqn)comparison.Iface.Value).Args.Single() == text,
                "comparison dispatch must use the selected bound's actual argument, not the receiver variable");
            var rawCompare = compare with { Type = new TypeNode.Fqn("System.IComparable") };
            Require(Constrainify(rawCompare, source, refs, context, Probe("Probe.RawComparable")) is BirConstrainedCall rawComparison
                && rawComparison.Iface.Value is TypeNode.Fqn { Name: "System.IComparable", Args: null },
                "a nongeneric comparable bound must not gain a CLR type argument");

            var facts = new BirCallStatic { Ret = integer, DynRet = real, Sty = boolean };
            Require(InferArgType(facts) == integer && RetToken(facts) == real
                && InferArgType(new BirLocal { Binding = new BirLocalBinding(), Sty = text }) is TypeNode.Fqn { Name: "object" },
                "argument/result readers must retain their distinct exact priorities and ignore Sty inference");
            var localProperty = new BirCallInstance { Target = BirInstanceTarget.Kotlin(new TypeNode.Fqn("Own"), "own-size"), Method = "size", Prop = "get",
                Args = Array.Empty<IBirExpression>(), Sig = Array.Empty<TypeNode>() };
            var inheritedProperty = new BirCallInstance { Target = BirInstanceTarget.Inherited(new TypeNode.Fqn("Derived"), new[] { new BirOverride {
                    Owner = new TypeNode.Fqn("Derived"), Member = "size", Kind = "getter", InheritedTargets = new[] {
                        new BirInheritedOverrideTarget { Owner = new TypeNode.Fqn("Own"), DeclarationId = "own-size" } } } }), Method = "size", Prop = "get",
                Args = Array.Empty<IBirExpression>(), Sig = Array.Empty<TypeNode>() };
            _localPropertyAccessors = new Dictionary<string, string> { ["own-size"] = "allocated" };
            Require(TransformCall(localProperty, refs, context) == null && localProperty.Method.Value == "size" && localProperty.Prop.Value == "get"
                && TransformCall(inheritedProperty, refs, context) == null && inheritedProperty.Method.Value == "size",
                "the owning local property must remain selected, directly or through a fake override, without predicting its final allocated name");

            var projected = new BirCast { Type = new TypeNode.Fqn("kotlin.collections.List"), DotktProjectedCollection = true };
            var nestedArgument = new BirCallStatic { Args = new IBirExpression[] { (BirCast)projected.DeepClone() } };
            Require(CollectionHelperBinding.CollectionSourceContext.ProducesProjectedCollection(projected)
                && !CollectionHelperBinding.CollectionSourceContext.ProducesProjectedCollection(nestedArgument),
                "projected provenance follows only the producing value spine, not an unrelated nested argument");
        }
        finally
        {
            refs.Dispose();
            _isValue = oldValue; _localPropertyAccessors = oldProperties;
            _localFactories = oldFactories;
            _localDeclarationIds = oldIds;
        }
        Console.WriteLine("[typed member calls] self-test OK (exact IDs/byref, companion effects, ordered count adaptation, constrained frames, property ownership, scalar readers)");
    }

    static void SelectedValueGetterSelfTest(CollectionHelperBinding.CollectionSourceContext context)
    {
        const string type = "Probe.Value";
        const string assembly = "ValueProbe";
        var catalog = new ReferenceDotKtMetadata().Declare(type, kotlin: true, alias: "System.UInt32");
        catalog.InlineBacking.Add(type, ("data", "getter", "int"));
        using var refs = ReferenceMetadataIndex.CatalogTestIndex((assembly, catalog));
        var owner = new TypeNode.Fqn(type) { KotlinAssembly = assembly };
        var integer = new TypeNode.Fqn("kotlin.Int");
        BirCallInstance Getter(string id) => new() { Target = BirInstanceTarget.Kotlin(owner, id), Method = "data", Prop = "get",
            Sig = Array.Empty<TypeNode>(), Args = Array.Empty<IBirExpression>(),
            Recv = new BirLocal { Binding = new BirLocalBinding(), Sty = owner }, Ret = integer };
        if (TransformCall(Getter("getter"), refs, context) is not BirConvert { To.Value: TypeNode.Fqn { Name: "int" } })
            throw new InvalidOperationException("Value-class getter selection did not preserve its storage conversion");
        try
        {
            TransformCall(Getter("other"), refs, context);
            throw new InvalidOperationException("A mismatched ID was accepted based on the value-class getter's spelling");
        }
        catch (InvalidOperationException failure) when (failure.Message.Contains("requires its selected value-class getter")) { }
    }

    static void InjectedStaticPropertySelfTest(ReferenceMetadataIndex refs, CollectionHelperBinding.CollectionSourceContext context)
    {
        static void Require(bool condition, string message)
        { if (!condition) throw new InvalidOperationException("Injected static property: " + message); }
        var integer = new TypeNode.Fqn("kotlin.Int");
        var fixture = refs.DefinitionOf(ReferenceMetadataIndex.ClrDefinitionType(typeof(SourceCallsStaticProperty<>)));
        var selectedProperty = fixture.GetProperty(nameof(SourceCallsStaticProperty<int>.Selected))!;
        var clrInteger = new TypeNode.Fqn("System.Int32");
        var native = ReferenceMetadataIndex.ClrDefinitionType(fixture);
        var logical = native with { Assembly = null, KotlinAssembly = native.Assembly };
        var applied = logical with { Args = new TypeNode[] { clrInteger } };
        var get = new BirCallStatic {
            Target = BirStaticTarget.Native(refs.NativeMethodKeyOf(selectedProperty.GetMethod), ownerType: applied),
            Method = nameof(SourceCallsStaticProperty<int>.Namesake),
            Prop = "get", Args = Array.Empty<IBirExpression>(), Ret = integer };
        var value = new BirParameter { Type = clrInteger };
        var set = get with { Prop = "set", Target = get.Target.WithNativeKey(refs.NativeMethodKeyOf(selectedProperty.SetMethod)),
            Args = new IBirExpression[] { new BirLocal { Binding = value.Binding } } };
        BirGraphValue LowerInjected(BirCallStatic call)
        {
            var statement = new BirExpressionStatement { Expr = call };
            NetInteropBinding.Apply(new BirFileDeclaration { Methods = new[] { new BirFunctionDeclaration {
                Body = new IBirStatement[] { statement },
            } } }, refs);
            Require(ReferenceEquals(statement.Expr.Value, call), "Kotlin-owned static property must reach injected binding");
            return TransformCall(call, refs, context);
        }
        var boundGet = (BirPropertyGet)LowerInjected(get);
        var boundSet = (BirPropertySet)LowerInjected(set);
        var projection = new TypedCirProjection(new HashSet<string>(), new BirTypeLowering.PhysicalTypeContext(refs));
        ForeignDeclarationFacts.ClearDeclaredReturn(boundGet);
        ForeignDeclarationFacts.ClearDeclaredReturn(boundSet);
        var read = projection.ProjectCirPropertyGet(boundGet);
        var writer = projection.ProjectCirMethod(new BirFunctionDeclaration {
            Name = "write", Static = true, Params = new[] { value }, Ret = new TypeNode.Fqn("void"),
            Body = new IBirStatement[] { new BirExpressionStatement { Expr = boundSet } },
        });
        var write = ((CirExpressionStatement)writer.Body.Value.Single()).Expr;
        Require(read is {
            Static: true, MemberRef.Value.Name: "get_Selected", MemberRef.Value.DeclaringType: TypeNode.Fqn readOwner }
            && readOwner.Args is [var readArgument] && readArgument == clrInteger
            && write is CirPropertySet {
                Static: true, MemberRef.Value.Name: "set_Selected", MemberRef.Value.DeclaringType: TypeNode.Fqn writeOwner,
                Value: CirLocal { Operand: { Kind: CirStorageKind.Argument, Index: 0 } } }
            && writeOwner == readOwner, $"injected static property must keep its selected accessor and declaring application: {boundGet?.ToDom()}, {boundSet?.ToDom()}");
        Require(LowerInjected(get with { Target = get.Target.ConsumeNativeKey() }) is not BirPropertyGet,
            "an unselected static property must not be reconstructed from the display name");
        var openBinding = LowerInjected(get with { Target = get.Target.WithOwnerType(logical) });
        var objectArgument = ClrMemberReferences.PhysicalOwnerArg(refs, null, new TypeNode.Fqn("kotlin.Any"), typeArg: true);
        Require(openBinding is BirPropertyGet {
            MemberRef.Value.DeclaringType.Value: TypeNode.Fqn { Args: [var closedArgument] } } && closedArgument == objectArgument,
            $"a receiverless generic static must carry a closed CLR declaring application: {openBinding?.ToDom()}");
        var rejected = false;
        try { LowerInjected(set with { Target = set.Target.WithNativeKey(get.NativeMethodKey.Value) }); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("not the recorded property set accessor", StringComparison.Ordinal))
        { rejected = true; }
        Require(rejected, "a getter identity cannot stand in for the selected setter");

        var (semanticOwner, staticDefinition) = refs.SourceCallsStaticCarrierFixture();
        var staticGetter = staticDefinition.GetProperty(nameof(SourceCallsStaticCarrier.Selected))!.GetMethod;
        Require(LowerInjected(get with { Target = BirStaticTarget.Native(refs.NativeMethodKeyOf(staticGetter), ownerType: semanticOwner) })
            is BirPropertyGet { MemberRef.Value.DeclaringType.Value: TypeNode.Fqn carrierOwner,
                MemberRef.Value.Name.Value: "get_Selected" }
            && carrierOwner.Name == ReferenceMetadataIndex.ClrDefinitionType(staticDefinition).Name
            && carrierOwner.Args is null, "injected property lost its selected static carrier");
    }

    static class SourceCallsStaticProperty<T>
    {
        public static T Selected { get; set; }
        public static T Namesake { get; set; }
    }

    internal static class SourceCallsStaticCarrier
    {
        public static int Selected { get; set; }
    }
}

sealed partial class ReferenceMetadataIndex
{
    interface SourceCallsBoundCollection<T> { }

    sealed class SourceCallsAuthoredReference
    {
        public void Clear() { }
        public bool Contains(int value) => false;
    }

    internal (TypeNode.Fqn Logical, Type Carrier) SourceCallsStaticCarrierFixture()
    {
        var logical = ClrDefinitionType(typeof(SourceCallsAuthoredReference));
        var carrier = ClrDefinitionType(typeof(MemberCallSubstitution.SourceCallsStaticCarrier));
        _snapshot.GenericStaticCarrierBySemanticOwner.Add(logical.Assembly, CarrierKey(logical.Name), carrier.Name);
        return (logical with { KotlinAssembly = logical.Assembly, Assembly = null }, DefinitionOf(carrier));
    }

    internal static ReferenceMetadataIndex SourceCallsTestIndex()
    {
        var authored = typeof(SourceCallsAuthoredReference);
        var core = typeof(object).Assembly.Location;
        var index = Build(new[] { core, Path.Combine(Path.GetDirectoryName(core)!, "System.Runtime.dll"), authored.Assembly.Location });
        var integer = new TypeNode.Fqn("kotlin.Int");
        var text = new TypeNode.Fqn("kotlin.String");
        var real = new TypeNode.Fqn("kotlin.Double");
        var producer = authored.Assembly.GetName().Name;
        var metadata = index._snapshot.AssembliesByName[producer].DotKt;
        foreach (var (owner, physical, kind) in new[] {
            ("Probe.String", "System.String", "class"),
            ("Probe.Comparable", "System.IComparable`1", "interface"),
            ("Probe.RawComparable", "System.IComparable", "interface"),
            ("kotlin.Int", "System.Int32", "struct"), ("kotlin.Double", "System.Double", "struct"),
            ("kotlin.Boolean", "System.Boolean", "struct"), ("kotlin.String", "System.String", "class"),
        }) metadata.Declare(owner, kind: kind, alias: physical);
        metadata.Declare("Probe.Math", kotlin: true, alias: "System.Math");
        var nominalCollection = typeof(SourceCallsBoundCollection<>);
        var collectionType = nominalCollection.FullName;
        metadata.KotlinAbiTypeDefs.Add(collectionType);
        metadata.AddTypeSpelling("Probe.Collection", collectionType, semantic: true);
        metadata.PhysicalTypeKinds[collectionType] = "interface";
        metadata.AliasesByTypeDef[collectionType] = new("System.Collections.Generic.ICollection`1");
        MemberBinding[] collectionMembers = {
            new("Probe.Collection", "clear", 0, "Clear", true, false, ParamTypeNodes: Array.Empty<TypeNode>()),
            new("Probe.Collection", "contains", 1, "Contains", true, false, ParamTypeNodes: new TypeNode[] { integer }),
        };
        foreach (var binding in collectionMembers) metadata.Member(collectionType, binding);
        index.ReindexFixtureReference(producer);
        index.AsFixtureCompileStdlib(producer);
        foreach (var binding in collectionMembers)
        {
            index._snapshot.DeclarationById["native-" + binding.Name] = binding with { DeclaringReference = DeclaringReference.Of(nominalCollection) };
            index._snapshot.DeclarationById["unbound-" + binding.Name] = binding with { Intrinsic = null };
            index._snapshot.DeclarationById["foreign-" + binding.Name] = binding with { DeclaringReference = DeclaringReference.Of(typeof(object)) };
        }
        foreach (var (member, physical, parameters) in new[] {
            ("clear", "Clear", Array.Empty<TypeNode>()), ("contains", "Contains", new TypeNode[] { integer }),
        })
        {
            var declaration = authored.GetMethod(physical);
            var signature = index.LinkMethodSignature(declaration, required: true);
            index._snapshot.DeclarationById["referenced-" + member] = new("Own", physical, parameters.Length, null, false, false,
                ParamTypeNodes: signature.Parameters, ReturnTypeNode: signature.Return, IsPublic: true,
                DeclarationSemanticParams: parameters,
                DeclarationPhysicalOwner: authored.FullName, MetadataToken: declaration.MetadataToken) {
                DeclaringReference = DeclaringReference.Of(authored),
            };
        }
        index._snapshot.CompanionPhysicalOwnerBySemanticType.Add(producer, "Probe.Companion", "Probe.Carrier");
        index._snapshot.SemanticOwnerByCompanionCarrier.Add(producer, "Probe.Carrier", "Probe.Math");
        index._snapshot.DeclarationById["selected-parse"] = new MemberBinding("Probe.Functions", "sameName", 2, "System.Int32.TryParse", true, true,
            ByrefPositions: new[] { 1 }, ParamTypeNodes: new TypeNode[] { text, integer }, ReturnTypeNode: new TypeNode.Fqn("kotlin.Boolean"));
        index._snapshot.DeclarationById["selected-pi"] = new MemberBinding("Probe.Carrier", "pi", 0, null, true, false,
            PropertyAccess: 1, PropertyName: "PI", ParamTypeNodes: Array.Empty<TypeNode>(), ReturnTypeNode: real);
        index._snapshot.DeclarationById["selected-slice"] = new MemberBinding("Probe.String", "slice", 2, "Substring", true, false,
            ByrefPositions: Array.Empty<int>(), ParamTypeNodes: new TypeNode[] { integer, integer }, ReturnTypeNode: text, CountStart: 0, CountEnd: 1);
        return index;
    }
}
