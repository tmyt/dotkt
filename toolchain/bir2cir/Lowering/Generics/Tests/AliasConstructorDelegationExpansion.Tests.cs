using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

sealed partial class AliasConstructorDelegationExpansion
{
    static BirLocal Read(BirLocalBinding binding, TypeNode type = null) => new() {
        Binding = binding, Sty = type == null ? default : OptionalField<TypeNode>.Of(type),
    };
    static BirConstant Constant(string value) => new() { Type = new TypeNode.Fqn("System.String"),
        Value = value is null ? new BirLiteral.NullLiteral() : new BirLiteral.TextLiteral(value) };
    static BirExpressionStatement ReadStatement(BirLocalBinding binding, TypeNode type = null) => new() { Expr = Read(binding, type) };
    static BirLocalBinding Selected(IBirStatement statement) => ((BirLocal)((BirExpressionStatement)statement).Expr.Value).Binding.Value;
    static BirConstructorAdapterPayload Payload(BirLocalBinding[] parameters, TypeNode[] signature, IBirStatement[] statements,
        IBirExpression[] arguments, TypeNode[] terminal) => new() {
            Parameters = parameters, Signature = signature, Statements = statements, Arguments = arguments, TerminalSignature = terminal,
        };

    internal static void SelfTest()
    {
        var formal = new BirLocalBinding();
        var actual = new BirParameter { Name = "argument", Type = new TypeNode.Fqn("System.Int32") };
        var text = new TypeNode.Fqn("System.String");
        var handlerKey = new BirLocalBinding();
        var catchClause = new BirCatch { Binding = handlerKey, Var = "argument", Body = new IBirStatement[] { ReadStatement(handlerKey) } };
        var loop = new BirForRange { Var = "argument", Range = Read(formal) };
        loop.Body = new IBirStatement[] { ReadStatement(loop.Binding.Value) };
        var inner = new BirLambdaParameter { Name = "argument", Type = actual.Type };
        var cursor = new BirVariable { Name = "argument", Type = text, Init = Read(formal) };
        var protocol = new BirForIn { Iterator = cursor, HasNext = Read(cursor.Binding.Value), Next = Read(cursor.Binding.Value),
            Var = "argument" };
        protocol.Body = new IBirStatement[] { ReadStatement(protocol.Binding.Value) };
        var helper = new BirLocalFunction { Id = "adapter-helper", Decl = new BirFunctionDeclaration {
            Params = Array.Empty<BirParameter>(), Ret = actual.Type,
            Body = new IBirStatement[] { new BirReturn { Value = Read(formal) } },
        } };
        var freeCall = new BirCallLocal { Id = "enclosing-helper", Args = Array.Empty<IBirExpression>() };
        var payload = Payload([formal], [actual.Type.Value], [
            ReadStatement(formal), new BirTry { Body = Array.Empty<IBirStatement>(), Catches = new[] { catchClause } }, loop,
            new BirExpressionStatement { Expr = new BirInlineLambda { Params = new[] { inner }, Captures = Array.Empty<BirInlineCapture>(),
                Body = new IBirStatement[] { ReadStatement(inner.Binding.Value) }, Result = Read(inner.Binding.Value) } },
            protocol, helper, new BirExpressionStatement { Expr = freeCall },
        ], [Read(formal, actual.Type.Value), new BirCallLocal { Id = helper.Id, Args = Array.Empty<IBirExpression>() }],
            [actual.Type.Value, actual.Type.Value]);
        var materialized = ConstructorAdapterLocals.Materialize(payload, [Read(actual.Binding.Value, actual.Type.Value)]);
        var second = ConstructorAdapterLocals.Materialize(payload, [Read(actual.Binding.Value, actual.Type.Value)]);
        var body = materialized.Statements.Value;
        var copiedHandler = ((BirTry)body[1]).Catches.Value[0];
        var copiedLoop = (BirForRange)body[2];
        var copiedLambda = (BirInlineLambda)((BirExpressionStatement)body[3]).Expr.Value;
        var copiedProtocol = (BirForIn)body[4];
        if (Selected(body[0]) != actual.Binding.Value || Selected(payload.Statements.Value[0]) != formal
            || copiedHandler.Binding.Value == handlerKey || Selected(copiedHandler.Body.Value[0]) != copiedHandler.Binding.Value
            || copiedLoop.Binding.Value == loop.Binding.Value || Selected(copiedLoop.Body.Value[0]) != copiedLoop.Binding.Value
            || ((BirLocal)copiedLoop.Range.Value).Binding.Value != actual.Binding.Value
            || copiedLambda.Params.Value[0].Binding.Value == inner.Binding.Value
            || Selected(copiedLambda.Body.Value[0]) != copiedLambda.Params.Value[0].Binding.Value
            || ((BirLocal)copiedLambda.Result.Value).Binding.Value != copiedLambda.Params.Value[0].Binding.Value
            || copiedProtocol.Iterator.Value.Binding.Value == ((BirForIn)second.Statements.Value[4]).Iterator.Value.Binding.Value
            || ((BirLocal)copiedProtocol.Iterator.Value.Init.Value).Binding.Value != actual.Binding.Value
            || ((BirLocal)copiedProtocol.HasNext.Value).Binding.Value != copiedProtocol.Iterator.Value.Binding.Value
            || ((BirLocal)copiedProtocol.Next.Value).Binding.Value != copiedProtocol.Iterator.Value.Binding.Value
            || Selected(copiedProtocol.Body.Value[0]) != copiedProtocol.Binding.Value
            || materialized.Arguments.Value[0] is not BirLocal argument || argument.Binding.Value != actual.Binding.Value
            || argument.Sty.Value != actual.Type.Value)
            throw new InvalidOperationException("Alias adapter instantiation lost selected formal, nested lexical binder or operand type");

        var helperCopy = (BirLocalFunction)body[5];
        var secondHelper = (BirLocalFunction)second.Statements.Value[5];
        if (helperCopy.Id == helper.Id || helperCopy.Id == secondHelper.Id
            || ((BirCallLocal)materialized.Arguments.Value[1]).Id != helperCopy.Id
            || ((BirCallLocal)second.Arguments.Value[1]).Id != secondHelper.Id
            || ((BirCallLocal)((BirExpressionStatement)body[6]).Expr.Value).Id != freeCall.Id
            || ((BirLocal)((BirReturn)helperCopy.Decl.Value.Body.Value.Single()).Value.Value).Binding != actual.Binding)
            throw new InvalidOperationException("Alias adapter instantiation split owned callable declarations from their uses");

        var nested = new BirVariable { Name = "argument", Type = text, Init = Constant("argument") };
        var incoming = new BirValueBlock { Stmts = new IBirStatement[] { nested }, Result = Read(nested.Binding.Value) };
        var host = new BirConstructor();
        var reads = MaterializeArguments(host, [incoming], payload);
        var temporary = (BirVariable)host.PreStmts.Value.Single();
        if (temporary.Binding.Value == nested.Binding.Value || reads[0].Binding.Value != temporary.Binding.Value
            || !ReferenceEquals(temporary.Init.Value, incoming))
            throw new InvalidOperationException("Alias argument temporary changed the selected occurrence or its input binding");
        SelfTestAliasDefinitionOwnership();
        SelfTestStatementRegions();
        SelfTestNestedConstructions();
        SelfTestCarrier();
        SelfTestMetadataIdentityLifetime();
        SelfTestCollectionCopySelection();
        TypedCallEvalLowering.SelfTest();
        Console.WriteLine("[alias constructor expansion] self-test OK (owning composition, lexical scopes, nested identity, executable codecs)");
    }

    static void SelfTestMetadataIdentityLifetime()
    {
        using var refs = ReferenceMetadataIndex.Build(new[] { typeof(object).Assembly.Location });
        foreach (var metadata in new[] { false, true })
        {
            // The alias's terminal is a real CLR class: materialization selects
            // its constructor once the Kotlin row is consumed.
            var owner = new TypeNode.Fqn("Probe.ExceptionAlias");
            const string identity = "selected-alias-constructor";
            var alias = new BirClassDefinition { Name = owner.Name, Kind = "class",
                Ctors = new[] { new BirConstructor { DeclarationId = identity } },
                Attrs = new[] { new BirAttribute { Attr = new TypeNode.Fqn("kotlin.clr.ClrTypeAlias"),
                    Args = new IBirAttributeValue[] { new BirAttributeLiteral { Type = new TypeNode.Fqn("kotlin.String"),
                        Value = new BirLiteral.TextLiteral("System.Exception") } } } } };
            refs.WithFixtureLocalAliases(alias);
            var construction = new BirNew { Type = owner, Args = Array.Empty<IBirExpression>(),
                ArgTypes = Array.Empty<TypeNode>(), ConstructorDeclarationId = identity };
            var prologue = (BirNew)construction.DeepClone();
            var initializer = (BirNew)construction.DeepClone();
            var planned = (BirNew)construction.DeepClone();
            var delegation = new BirConstructor { BaseArgs = Array.Empty<IBirExpression>(),
                DelegationSig = Array.Empty<TypeNode>(), DelegationDeclarationId = identity,
                PreStmts = new IBirStatement[] { new BirExpressionStatement { Expr = prologue } },
                DelegationBindings = new[] { new BirCallBinding { Id = "planned", Expr = planned, Type = owner,
                    Kind = "value", Phase = "arg", Stable = false } } };
            var opaque = new byte[] { 3, 2, 1 };
            var method = new BirFunctionDeclaration { Name = "use", InlineBir = opaque,
                Body = new IBirStatement[] { new BirExpressionStatement { Expr = construction } } };
            var file = new BirFileDeclaration { Types = new IBirTypeDeclaration[] {
                alias, new BirClassDefinition { Name = "Probe.Derived", Kind = "class", Base = owner, Ctors = new[] { delegation } },
            }, Methods = new[] { method }, Fields = new[] {
                new BirFieldDeclaration { Name = "metadataValue", Type = owner, Static = true, Init = initializer },
            } };
            var expansion = Collect(new[] { file }, refs, _ => false, carryForReference: metadata);
            var uses = new[] { construction, prologue, initializer, planned };
            if (uses.Any(use => use.ConstructorDeclarationId.OrDefault() != identity)
                || delegation.DelegationDeclarationId.OrDefault() != identity)
                throw new InvalidOperationException("Alias collection discarded a selected constructor before expansion");
            if (!metadata)
            {
                var malformed = (BirNew)construction.DeepClone();
                malformed.ConstructorDeclarationId = default;
                try
                {
                    expansion.ApplyMaterialized(malformed);
                    throw new InvalidOperationException("Alias preparation accepted a missing selection");
                }
                catch (InvalidOperationException error) when (error.Message.Contains("has no selected Kotlin constructor")) { }
                expansion.Apply(file);
            }
            if (uses.Any(use => use.ConstructorDeclarationId.HasValue != metadata || use.ConstructorNativeKey.HasValue == metadata)
                || delegation.DelegationDeclarationId.HasValue != metadata || delegation.DelegationNativeKey.HasValue == metadata
                || !ReferenceEquals(method.InlineBir.Value, opaque))
                throw new InvalidOperationException("Only alias materialization may consume the selected source identity");
        }
    }

    static void SelfTestCollectionCopySelection()
    {
        var parameter = new TypeNode.Tv("type", 0);
        var collection = new TypeNode.Fqn("kotlin.collections.Collection", new TypeNode[] { parameter });
        var native = new TypeNode.Fqn("System.Collections.Generic.IEnumerable", new TypeNode[] { parameter });
        var element = new TypeNode.Tv("method", 0);
        BirNew Construction(string id) => new() {
            Type = new TypeNode.Fqn("CopyAlias", new TypeNode[] { element }), ConstructorDeclarationId = id,
            Args = new IBirExpression[] { Read(new BirLocalBinding()) }, ArgTypes = new TypeNode[] { new TypeNode.Fqn("object") },
        };
        var copy = Construction("copy");
        var ordinary = Construction("native");
        var unselected = Construction(null);
        var root = new BirFileDeclaration {
            Types = new IBirTypeDeclaration[] { new BirClassDefinition {
                Name = "CopyAlias", Kind = "class", TypeParams = new[] { new BirTypeParameter { Name = "E" } },
                Attrs = new[] { new BirAttribute { Attr = new TypeNode.Fqn("kotlin.clr.ClrTypeAlias") } },
                Ctors = new[] {
                    new BirConstructor { DeclarationId = "copy", Params = new[] { new BirParameter { Name = "source", Type = collection } }, Body = Array.Empty<IBirStatement>() },
                    new BirConstructor { DeclarationId = "native", Params = new[] { new BirParameter { Name = "source", Type = native } }, Body = Array.Empty<IBirStatement>() },
                },
            } },
            Methods = new[] { new BirFunctionDeclaration { Name = "probe", Params = Array.Empty<BirParameter>(),
                Ret = new TypeNode.Fqn("kotlin.Unit"), Body = new IBirStatement[] {
                    new BirExpressionStatement { Expr = copy }, new BirExpressionStatement { Expr = ordinary },
                    new BirExpressionStatement { Expr = unselected },
                } } },
        };
        var reference = (BirFileDeclaration)root.DeepClone();
        var references = ReferenceMetadataIndex.Build(Array.Empty<string>());
        Collect(new[] { reference }, references, _ => false, true);
        var retained = (BirNew)((BirExpressionStatement)reference.Methods.Value[0].Body.Value[0]).Expr.Value;
        if (retained.ConstructorDeclarationId.OrDefault() != "copy" || !retained.KotlinCollectionCopy.OrDefault()
            || ((BirClassDefinition)reference.Types.Value[0]).Ctors.Value[0].DeclarationId.Value != "copy")
            throw new InvalidOperationException("Metadata source lost its selected declaration or the copy fact before executable payload capture");
        var expansion = Collect(new[] { root }, references, _ => false, false);
        if (!copy.KotlinCollectionCopy.OrDefault() || ordinary.KotlinCollectionCopy.IsPresent || unselected.KotlinCollectionCopy.IsPresent
            || copy.ConstructorDeclarationId.OrDefault() != "copy" || ordinary.ConstructorDeclarationId.OrDefault() != "native")
            throw new InvalidOperationException("Collection-copy admission did not use the selected source constructor contract");
        var later = Construction("copy");
        later.ArgTypes = new[] { (TypeNode)new TypeNode.Fqn("kotlin.collections.Collection", new[] { element }) };
        var admitted = expansion.ApplyMaterialized(later);
        if (!ReferenceEquals(admitted, later) || !later.KotlinCollectionCopy.OrDefault() || later.ConstructorDeclarationId.Value != "copy")
            throw new InvalidOperationException("Materialized source default missed the same selected constructor admission");
        var selected = expansion.SelectAdapter(new TypeNode.Fqn("CopyAlias"), "copy", new[] { element });
        if (!selected.TerminalCollectionCopy.OrDefault())
            throw new InvalidOperationException("Open terminal copy contract was lost during specialization");
        var fixedCollection = new TypeNode.Fqn("kotlin.collections.Collection", new TypeNode[] { new TypeNode.Fqn("System.String") });
        var fixedAlias = (BirClassDefinition)((BirGraphValue)root.Types.Value[0]).DeepClone();
        fixedAlias.Name = "FixedAlias";
        fixedAlias.Ctors = new[] { new BirConstructor { DeclarationId = "fixed", Params = new[] {
            new BirParameter { Name = "source", Type = fixedCollection } }, Body = Array.Empty<IBirStatement>() } };
        var fixedExpansion = Collect(new[] { new BirFileDeclaration { Types = new IBirTypeDeclaration[] { fixedAlias } } },
            references, _ => false, false);
        if (fixedExpansion.SelectAdapter(new TypeNode.Fqn("FixedAlias"), "fixed",
                new TypeNode[] { new TypeNode.Fqn("System.String") }).TerminalCollectionCopy.IsPresent)
            throw new InvalidOperationException("Coincidentally equal closed types invented an open copy-constructor contract");
        foreach (var codec in new[] { BirCarrier.JsonV1, BirCarrier.MessagePackV1 })
        {
            var payload = Payload(Array.Empty<BirLocalBinding>(), Array.Empty<TypeNode>(), Array.Empty<IBirStatement>(),
                new IBirExpression[] { copy }, new TypeNode[] { element });
            if (((BirNew)ConstructorAdapterCarrier.Decode(codec, ConstructorAdapterCarrier.Encode(codec, payload)).Arguments.Value[0])
                    .KotlinCollectionCopy.OrDefault() != true)
                throw new InvalidOperationException("Selected collection-copy fact was lost in an executable carrier");
            if (!ConstructorAdapterCarrier.Decode(codec, ConstructorAdapterCarrier.Encode(codec, selected)).TerminalCollectionCopy.OrDefault())
                throw new InvalidOperationException("Open terminal copy contract was lost in a constructor adapter carrier");
        }
    }

    static void SelfTestStatementRegions()
    {
        var slot = new TypeNode.Fqn("System.Int32");
        var outer = new BirLocalBinding();
        var supplied = new BirLocalBinding();
        IBirStatement[] Statements()
        {
            var local = new BirVariable { Name = "shared", Type = slot, Init = Read(outer, slot) };
            return [local, ReadStatement(local.Binding.Value, slot), new BirSetLocal {
                Binding = local.Binding, Value = Read(local.Binding.Value, slot),
            }];
        }
        var source = new BirTry { Body = Statements(), Finally = Statements(), Catches = new[] {
            new BirCatch { Var = "shared", Body = new IBirStatement[] { ReadStatement(outer, slot) } },
        } };
        var payload = Payload([outer], [slot], [source, ReadStatement(outer, slot)], [Read(outer, slot)], [slot]);
        var copy = ConstructorAdapterLocals.Materialize(payload, [Read(supplied, slot)]);
        var owner = (BirTry)copy.Statements.Value[0];
        var keys = new HashSet<BirLocalBinding>();
        foreach (var body in new[] { owner.Body.Value, owner.Finally.Value })
        {
            var declaration = (BirVariable)body[0];
            var write = (BirSetLocal)body[2];
            if (declaration.Name.Value != "shared" || !keys.Add(declaration.Binding.Value)
                || Selected(body[1]) != declaration.Binding.Value || write.Binding.Value != declaration.Binding.Value
                || ((BirLocal)write.Value.Value).Binding.Value != declaration.Binding.Value
                || ((BirLocal)declaration.Init.Value).Binding.Value != supplied
                || declaration.Type.Value != slot || ((BirLocal)write.Value.Value).Sty.Value != slot)
                throw new InvalidOperationException("Alias adapter statement region lost a declaration edge or exact slot type");
        }
        if (Selected(owner.Catches.Value[0].Body.Value[0]) != supplied || Selected(copy.Statements.Value[1]) != supplied
            || ((BirLocal)copy.Arguments.Value[0]).Binding.Value != supplied)
            throw new InvalidOperationException("Alias adapter statement region changed an outer use");
    }

    static void SelfTestAliasDefinitionOwnership()
    {
        var text = new TypeNode.Fqn("System.String");
        var terminal = new TypeNode[] { text, new TypeNode.Fqn("System.Exception") };
        // The base stands for an alias whose terminal CLR declaration is real,
        // so the consumer's delegation selects an exact constructor.
        var baseType = new TypeNode.Fqn("System.Exception");
        BirConstructor Constructor()
        {
            var input = new BirParameter { Name = "p0", Type = text };
            return new() { DeclarationId = "base-ctor", DelegationDeclarationId = "base-ctor",
                Params = new[] { input }, BaseArgs = new IBirExpression[] { Read(input.Binding.Value) }, DelegationSig = new TypeNode[] { text } };
        }
        var alias = new BirClassDefinition {
            Name = "Probe.DefinedAlias", Kind = "class", Base = baseType, Ctors = new[] { Constructor() },
        };
        var derived = new BirClassDefinition {
            Name = "Probe.Consumer", Kind = "class", Base = baseType, Ctors = new[] { Constructor() },
        };
        var expansion = new AliasConstructorDelegationExpansion(new Dictionary<string, BirClassDefinition> {
            ["Probe.DefinedAlias"] = (BirClassDefinition)alias.DeepClone(),
            [baseType.Name] = new() { Name = baseType.Name, Kind = "class", Ctors = new[] { Constructor() } },
        }, ReferenceMetadataIndex.Build(new[] { typeof(object).Assembly.Location }));
        var formal = new BirLocalBinding();
        expansion.memo[(baseType.Name, 0)] = Payload([formal], [text], [],
            new IBirExpression[] { Read(formal), Constant(null) }, terminal);
        expansion.Apply(new BirFileDeclaration { Types = new IBirTypeDeclaration[] { alias, derived } });
        var definition = alias.Ctors.Value[0];
        var consumer = derived.Ctors.Value[0];
        if (definition.PreStmts.IsPresent || definition.BaseArgs.Value.Length != 1
            || !definition.DelegationSig.Value.SequenceEqual(new TypeNode[] { text })
            || consumer.PreStmts.OrEmpty().Length != 1 || consumer.BaseArgs.Value.Length != 2
            || !consumer.DelegationSig.Value.SequenceEqual(terminal) || !consumer.DelegationNativeKey.HasValue
            || definition.DelegationNativeKey.HasValue
            || expansion.aliases["Probe.DefinedAlias"].Ctors.Value[0].PreStmts.IsPresent)
            throw new InvalidOperationException("Alias adapter definitions were materialized as runtime constructor consumers");
    }

    static void SelfTestNestedConstructions()
    {
        var text = new TypeNode.Fqn("System.String");
        var value = new TypeNode.Fqn("System.Exception");
        // The outer alias's terminal is a real CLR declaration so a base
        // delegation to it selects an exact constructor.
        const string outer = "System.Exception";
        var inner = new TypeNode.Fqn("Probe.InnerAlias");
        var outerSignature = new TypeNode[] { text, inner };
        var terminal = new TypeNode[] { text, value };
        BirConstructor Constructor(TypeNode[] signature) => new() { DeclarationId = "ctor-" + signature.Length, Params = signature.Select((slot, index) =>
            new BirParameter { Name = "p" + index, Type = slot }).ToArray() };
        BirNew Inner() => new() { Type = inner, ConstructorDeclarationId = "ctor-1",
            ArgTypes = new TypeNode[] { text }, Args = new IBirExpression[] { Constant("inner") } };
        foreach (var baseDelegation in new[] { false, true })
        {
            var expansion = new AliasConstructorDelegationExpansion(new Dictionary<string, BirClassDefinition> {
                [inner.Name] = new() { Name = inner.Name, Kind = "class", Ctors = new[] { Constructor(new[] { text }), Constructor(terminal) } },
                [outer] = new() { Name = outer, Kind = "class", Ctors = new[] { Constructor(outerSignature) } },
            }, ReferenceMetadataIndex.Build(new[] { typeof(object).Assembly.Location }));
            BirConstructorAdapterPayload Adapter(TypeNode[] shape, bool prefix, bool secondary)
            {
                var formal = shape.Select(_ => new BirLocalBinding()).ToArray();
                var local = new BirVariable { Name = "p0", Type = text, Init = Read(formal[0]) };
                return Payload(formal, shape, prefix ? [local] : [],
                    [Read(prefix ? local.Binding.Value : formal[0]), secondary ? Read(formal[1]) : Constant(null)], terminal);
            }
            expansion.memo[(inner.Name, 0)] = Adapter([text], baseDelegation, false);
            expansion.memo[(inner.Name, 1)] = Adapter(terminal, !baseDelegation, true);
            expansion.memo[(outer, 0)] = Adapter(outerSignature, false, true);
            var arguments = new IBirExpression[] { Constant("outer"), Inner() };
            var root = new BirFileDeclaration {
                Types = baseDelegation ? new IBirTypeDeclaration[] { new BirClassDefinition {
                    Name = "Probe.Consumer", Kind = "class", Base = new TypeNode.Fqn(outer),
                    Ctors = new[] { new BirConstructor { Params = Array.Empty<BirParameter>(),
                        DelegationBindings = new[] {
                            new BirCallBinding { Id = "nested", Expr = OptionalField<IBirExpression>.Of(arguments[1]), Type = inner, Kind = "value", Stable = false },
                            new BirCallBinding { Id = "text", Expr = OptionalField<IBirExpression>.Of(arguments[0]), Type = text, Kind = "value", Stable = false },
                        },
                        BaseArgs = new IBirExpression[] { new BirBindingReference { Id = "text" }, new BirBindingReference { Id = "nested" } },
                        DelegationSig = outerSignature, DelegationDeclarationId = "ctor-2" } },
                } } : Array.Empty<IBirTypeDeclaration>(),
                Methods = baseDelegation ? Array.Empty<BirFunctionDeclaration>() : new[] { new BirFunctionDeclaration {
                    Name = "test", Static = true, Params = Array.Empty<BirParameter>(), Ret = new TypeNode.Fqn("kotlin.Unit"),
                    Body = new IBirStatement[] { new BirExpressionStatement { Expr = new BirNew {
                        Type = new TypeNode.Fqn(outer), Args = arguments, ArgTypes = outerSignature, ConstructorDeclarationId = "ctor-2",
                    } } },
                } },
            };
            expansion.Apply(root);
            var keys = new HashSet<BirLocalBinding>();
            var completed = 0;
            root.Visit(node => {
                if (node is BirVariable variable && !keys.Add(variable.Binding.Value))
                    throw new InvalidOperationException("Nested alias construction reused one argument binder");
                if (node is BirNew { Type.Value: TypeNode.Fqn { Name: "Probe.InnerAlias" } }) completed++;
            });
            if (completed != 1 || keys.Count != (baseDelegation ? 5 : 3))
                throw new InvalidOperationException("A completed nested alias argument was expanded again");
        }
    }

    static void SelfTestCarrier()
    {
        var frame = new TypeNode.Fqn("Probe.Box", new TypeNode[] { new TypeNode.Tv("type", 1) });
        var source = Payload([new BirLocalBinding()], new TypeNode[] { frame }, new IBirStatement[] {
            new BirSourcePoint { Span = new BirSourceSpan { F = "producer.kt", L = 3 } },
        }, new IBirExpression[] { new BirConstant {
            Type = new TypeNode.Fqn("System.String"), Value = new BirLiteral.TextLiteral("a\ud800b\udfff"),
        } }, new TypeNode[] { new TypeNode.Fqn("System.String") });
        foreach (var codec in new[] { BirCarrier.JsonV1, BirCarrier.MessagePackV1, BirCarrier.MessagePackDeflateV1 })
        {
            var restored = ConstructorAdapterCarrier.Decode(codec, ConstructorAdapterCarrier.Encode(codec, source));
            if (!ConstructorAdapterCarrier.Same(source, restored) || restored.Signature.Value[0] != frame)
                throw new InvalidOperationException("Constructor adapter codec changed frames or scalar values");
            var first = (BirConstructorAdapterPayload)restored.DeepClone();
            var second = (BirConstructorAdapterPayload)restored.DeepClone();
            ((TypeNode.Fqn)first.Signature.Value[0]).Args[0] = new TypeNode.Tv("type", 0);
            if (second.Signature.Value[0] != frame || source.Signature.Value[0] != frame)
                throw new InvalidOperationException("Constructor adapter snapshots share mutable type-argument vectors");
        }
        var attribute = ConstructorAdapterCarrier.Create(source);
        var hidden = ConstructorAdapterCarrier.Decode(ConstructorAdapterCarrier.Codec, ((BirOpaqueBytes)attribute.Args.Value[2]).Bytes.Value);
        if (((BirSourcePoint)hidden.Statements.Value[0]).Span.IsPresent || !((BirSourcePoint)source.Statements.Value[0]).Span.HasValue)
            throw new InvalidOperationException("Outgoing constructor metadata leaked or rewrote producer source positions");

        var call = new BirCallStatic {
            Target = BirStaticTarget.Kotlin("selected-producer-call", owner: new TypeNode.Fqn("Producer.Helper") { ProducerRelative = true }),
            Method = "value", Ret = frame,
        };
        var checkedAdapter = Payload([], [],
            [new BirExpressionStatement { Expr = call }], [call with { }], [frame]);
        var published = ConstructorAdapterCarrier.Create(checkedAdapter);
        var imported = ConstructorAdapterCarrier.Import(ConstructorAdapterCarrier.Codec,
            ((BirOpaqueBytes)published.Args.Value[2]).Bytes.Value, "Producer", "constructor adapter fixture");
        if (imported.Arguments.Value[0] is not BirCallStatic {
            DeclarationId.Value: "selected-producer-call", Owner.Value: TypeNode.Fqn { KotlinAssembly: "Producer" },
        })
            throw new InvalidOperationException("Constructor adapter import changed its selected declaration");

        foreach (var inStatement in new[] { true, false })
        {
            var invalid = (BirConstructorAdapterPayload)checkedAdapter.DeepClone();
            var selected = inStatement ? ((BirExpressionStatement)invalid.Statements.Value[0]).Expr.Value : invalid.Arguments.Value[0];
            ((BirCallStatic)selected).Target = ((BirCallStatic)selected).Target.ConsumeDeclaration();
            Refuse(() => ConstructorAdapterCarrier.Create(invalid), "outgoing payload call 'Producer.Helper.value'");
            try { ConstructorAdapterCarrier.Encode(ConstructorAdapterCarrier.Codec, invalid); }
            catch (FormatException) { continue; }
            throw new InvalidOperationException("Encoded a constructor adapter with an unselected static call");
        }

        static void Refuse(Action action, string message)
        {
            try { action(); }
            catch (InvalidOperationException error) when (error.Message.Contains(message, StringComparison.Ordinal)) { return; }
            throw new InvalidOperationException($"Constructor adapter did not require selection at {message}");
        }
    }
}
