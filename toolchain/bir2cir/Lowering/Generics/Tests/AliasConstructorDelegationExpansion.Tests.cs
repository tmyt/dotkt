using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

sealed partial class AliasConstructorDelegationExpansion
{
    static BirLocal Read(string name) => new() { Name = name };
    static BirConstant Constant(string value) => new() { Type = new TypeNode.Fqn("System.String"),
        Value = value is null ? new BirLiteral.NullLiteral() : new BirLiteral.TextLiteral(value) };
    static BirExpressionStatement ReadStatement(string name) => new() { Expr = Read(name) };
    static BirConstructorAdapterPayload Payload(string[] parameters, TypeNode[] signature, IBirStatement[] statements,
        IBirExpression[] arguments, TypeNode[] terminal) => new() {
            Parameters = parameters, Signature = signature, Statements = statements, Arguments = arguments, TerminalSignature = terminal,
        };

    internal static void SelfTest()
    {
        var statement = new BirBlock { Body = new IBirStatement[] {
            ReadStatement("argument"),
            new BirTry { Body = Array.Empty<IBirStatement>(), Catches = new[] {
                new BirCatch { Var = "argument", Body = new IBirStatement[] { ReadStatement("argument") } },
            } },
            new BirForRange { Var = "argument", Range = Read("argument"), Body = new IBirStatement[] { ReadStatement("argument") } },
            new BirExpressionStatement { Expr = new BirInlineLambda {
                Params = new[] { new BirLambdaParameter { Name = "argument" } },
                Body = new IBirStatement[] { ReadStatement("argument") }, Result = Read("argument"),
            } },
        } };
        var substituted = (BirBlock)ConstructorAdapterLocals.Substitute(statement,
            new Dictionary<string, IBirExpression> { ["argument"] = Read("consumer") });
        var body = substituted.Body.Value;
        string Name(IBirStatement value) => ((BirLocal)((BirExpressionStatement)value).Expr.Value).Name.Value;
        var catchClause = ((BirTry)body[1]).Catches.Value[0];
        var loop = (BirForRange)body[2];
        var lambda = (BirInlineLambda)((BirExpressionStatement)body[3]).Expr.Value;
        if (Name(body[0]) != "consumer" || Name(catchClause.Body.Value[0]) != "argument"
            || ((BirLocal)loop.Range.Value).Name.Value != "consumer" || Name(loop.Body.Value[0]) != "argument"
            || Name(lambda.Body.Value[0]) != "argument" || ((BirLocal)lambda.Result.Value).Name.Value != "argument")
            throw new InvalidOperationException("Alias adapter substitution captured a nested lexical binder");

        var freshening = Payload(Array.Empty<string>(), Array.Empty<TypeNode>(), new IBirStatement[] {
            new BirTry { Body = Array.Empty<IBirStatement>(), Catches = new[] {
                new BirCatch { Var = "caught", Body = new IBirStatement[] { ReadStatement("caught") } },
            } },
            new BirForRange { Var = "item", Range = Read("consumer"), Body = new IBirStatement[] { ReadStatement("item") } },
            new BirForIn {
                Iterator = new BirVariable { Name = "cursor", Init = Read("cursor") },
                HasNext = Read("cursor"), Next = Read("cursor"), Var = "element",
                Body = new IBirStatement[] { ReadStatement("element") },
            },
        }, Array.Empty<IBirExpression>(), Array.Empty<TypeNode>());
        FreshenLocals(freshening, Read("caught"), Read("item"), Read("cursor"), Read("element"));
        var protocol = (BirForIn)freshening.Statements.Value[2];
        if (((BirLocal)protocol.Iterator.Value.Init.Value).Name.Value != "cursor"
            || protocol.Iterator.Value.Name.Value != "cursor$1"
            || ((BirLocal)protocol.HasNext.Value).Name.Value != "cursor$1"
            || ((BirLocal)protocol.Next.Value).Name.Value != "cursor$1"
            || protocol.Var.Value != "element$1" || Name(protocol.Body.Value[0]) != "element$1")
            throw new InvalidOperationException("Iterator or element escaped its declaration region");
        catchClause = ((BirTry)freshening.Statements.Value[0]).Catches.Value[0];
        loop = (BirForRange)freshening.Statements.Value[1];
        if (catchClause.Var.Value != "caught$1" || Name(catchClause.Body.Value[0]) != "caught$1"
            || loop.Var.Value != "item$1" || Name(loop.Body.Value[0]) != "item$1"
            || ((BirLocal)loop.Range.Value).Name.Value != "consumer")
            throw new InvalidOperationException("Alias adapter alpha-conversion changed its lexical ownership");

        var exactSlot = new TypeNode.Fqn("System.Int32");
        var typedRead = Payload(Array.Empty<string>(), Array.Empty<TypeNode>(), new IBirStatement[] {
            new BirVariable { Name = "typed", Type = exactSlot,
                Init = new BirConstant { Type = exactSlot, Value = new BirLiteral.IntegerLiteral(7) } },
        }, new IBirExpression[] { new BirLocal { Name = "typed", Sty = exactSlot } }, new TypeNode[] { exactSlot });
        FreshenLocals(typedRead, Read("typed"));
        if (typedRead.Arguments.Value[0] is not BirLocal { Name.Value: "typed$1", Sty.Value: TypeNode.Fqn { Name: "System.Int32" } }
            || ((BirVariable)typedRead.Statements.Value[0]).Type.Value != exactSlot)
            throw new InvalidOperationException("Alias alpha-conversion discarded an exact known local slot type");

        var nestedName = $"cir$alias${localCounter + 1}";
        var argument = new BirValueBlock { Stmts = new IBirStatement[] {
            new BirVariable { Name = nestedName, Type = new TypeNode.Fqn("System.Object"), Init = Constant(null) },
        }, Result = Constant("argument") };
        var host = new BirConstructor();
        var template = Payload(new[] { "argument" }, new TypeNode[] { new TypeNode.Fqn("System.String") },
            Array.Empty<IBirStatement>(), Array.Empty<IBirExpression>(), Array.Empty<TypeNode>());
        var reads = MaterializeArguments(host, new IBirExpression[] { argument }, template);
        var temporary = (BirVariable)host.PreStmts.Value.Single();
        if (temporary.Name.Value == nestedName || ((BirLocal)reads["argument"]).Name.Value != temporary.Name.Value
            || ((BirVariable)((BirValueBlock)temporary.Init.Value).Stmts.Value[0]).Name.Value != nestedName)
            throw new InvalidOperationException("Alias argument temporary captured an incoming argument's local");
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
            Args = new IBirExpression[] { Read("source") }, ArgTypes = new TypeNode[] { new TypeNode.Fqn("object") },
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
            var payload = Payload(Array.Empty<string>(), Array.Empty<TypeNode>(), Array.Empty<IBirStatement>(),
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
        BirLocal TypedRead(string name = "shared") => new() { Name = name, Sty = slot };
        IBirStatement[] Statements() => new IBirStatement[] {
            new BirVariable { Name = "shared", Type = slot, Init = TypedRead() },
            new BirExpressionStatement { Expr = TypedRead() },
            new BirSetLocal { Name = "shared", Value = TypedRead() },
        };
        var tryBody = Statements();
        var finallyBody = Statements();
        var catchRead = TypedRead();
        var loopBody = Statements();
        var loopCondition = TypedRead();
        var firstBranch = Statements();
        var secondBranch = Statements();
        var firstCondition = TypedRead();
        var secondCondition = TypedRead();
        var cases = new (IBirStatement Owner, IBirStatement[][] Bodies, BirLocal[] Outside)[] {
            (new BirTry { Body = tryBody, Finally = finallyBody, Catches = new[] {
                new BirCatch { Var = "caught", Body = new IBirStatement[] { new BirExpressionStatement { Expr = catchRead } } },
            } }, new[] { tryBody, finallyBody }, new[] { catchRead }),
            (new BirWhile { Cond = loopCondition, Body = loopBody }, new[] { loopBody }, new[] { loopCondition }),
            (new BirIf { Branches = new[] {
                new BirBranch { Cond = firstCondition, Body = firstBranch },
                new BirBranch { Cond = secondCondition, Body = secondBranch },
            } }, new[] { firstBranch, secondBranch }, new[] { firstCondition, secondCondition }),
        };
        foreach (var test in cases)
        {
            var after = TypedRead();
            var argument = TypedRead();
            var adapter = Payload(Array.Empty<string>(), Array.Empty<TypeNode>(), new IBirStatement[] {
                test.Owner, new BirExpressionStatement { Expr = after },
            }, new IBirExpression[] { argument }, new TypeNode[] { slot });
            FreshenLocals(adapter, Read("shared"));
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var body in test.Bodies)
            {
                var declaration = (BirVariable)body[0];
                var read = (BirLocal)((BirExpressionStatement)body[1]).Expr.Value;
                var write = (BirSetLocal)body[2];
                if (declaration.Name.Value == "shared" || !names.Add(declaration.Name.Value)
                    || read.Name.Value != declaration.Name.Value || write.Name.Value != declaration.Name.Value
                    || ((BirLocal)write.Value.Value).Name.Value != declaration.Name.Value
                    || ((BirLocal)declaration.Init.Value).Name.Value != "shared"
                    || declaration.Type.Value != slot || read.Sty.Value != slot
                    || ((BirLocal)write.Value.Value).Sty.Value != slot)
                    throw new InvalidOperationException("Alias adapter statement region lost a declaration edge or exact slot type");
            }
            if (test.Outside.Append(after).Append(argument).Any(read => read.Name.Value != "shared" || read.Sty.Value != slot))
                throw new InvalidOperationException("Alias adapter statement region leaked its lexical frame");
        }

        var substituted = (BirTry)ConstructorAdapterLocals.Substitute(new BirTry {
            Body = Statements(), Finally = new IBirStatement[] { new BirExpressionStatement { Expr = TypedRead() } },
        }, new Dictionary<string, IBirExpression> { ["shared"] = TypedRead("consumer") });
        if (((BirLocal)((BirVariable)substituted.Body.Value[0]).Init.Value).Name.Value != "consumer"
            || ((BirLocal)((BirExpressionStatement)substituted.Body.Value[1]).Expr.Value).Name.Value != "shared"
            || ((BirLocal)((BirExpressionStatement)substituted.Finally.Value[0]).Expr.Value).Name.Value != "consumer")
            throw new InvalidOperationException("Alias adapter substitution confused independent try/finally scopes");
    }

    static void SelfTestAliasDefinitionOwnership()
    {
        var text = new TypeNode.Fqn("System.String");
        var terminal = new TypeNode[] { text, new TypeNode.Fqn("System.Exception") };
        // The base stands for an alias whose terminal CLR declaration is real,
        // so the consumer's delegation selects an exact constructor.
        var baseType = new TypeNode.Fqn("System.Exception");
        BirConstructor Constructor() => new() {
            DeclarationId = "base-ctor", DelegationDeclarationId = "base-ctor",
            Params = new[] { new BirParameter { Name = "p0", Type = text } },
            BaseArgs = new IBirExpression[] { Read("p0") }, DelegationSig = new TypeNode[] { text },
        };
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
        expansion.memo[(baseType.Name, 0)] = Payload(new[] { "p0" }, new TypeNode[] { text }, Array.Empty<IBirStatement>(),
            new IBirExpression[] { Read("p0"), Constant(null) }, terminal);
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
            var adapterLocal = $"cir$alias${localCounter + (baseDelegation ? 1 : 2)}";
            var expansion = new AliasConstructorDelegationExpansion(new Dictionary<string, BirClassDefinition> {
                [inner.Name] = new() { Name = inner.Name, Kind = "class", Ctors = new[] { Constructor(new[] { text }), Constructor(terminal) } },
                [outer] = new() { Name = outer, Kind = "class", Ctors = new[] { Constructor(outerSignature) } },
            }, ReferenceMetadataIndex.Build(new[] { typeof(object).Assembly.Location }));
            IBirStatement[] Prefix() => new IBirStatement[] { new BirVariable { Name = adapterLocal, Type = text, Init = Read("p0") } };
            expansion.memo[(inner.Name, 0)] = Payload(new[] { "p0" }, new[] { text }, baseDelegation ? Prefix() : Array.Empty<IBirStatement>(),
                new IBirExpression[] { Read(baseDelegation ? adapterLocal : "p0"), Constant(null) }, terminal);
            expansion.memo[(inner.Name, 1)] = Payload(new[] { "p0", "p1" }, terminal, baseDelegation ? Array.Empty<IBirStatement>() : Prefix(),
                new IBirExpression[] { Read(baseDelegation ? "p0" : adapterLocal), Read("p1") }, terminal);
            expansion.memo[(outer, 0)] = Payload(new[] { "p0", "p1" }, outerSignature, Array.Empty<IBirStatement>(),
                new IBirExpression[] { Read("p0"), Read("p1") }, terminal);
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
            var names = new HashSet<string>(StringComparer.Ordinal);
            var completed = 0;
            root.Visit(node => {
                if (node is BirVariable variable && !names.Add(variable.Name.Value))
                    throw new InvalidOperationException("Nested alias construction shadows an argument");
                if (node is BirNew { Type.Value: TypeNode.Fqn { Name: "Probe.InnerAlias" } }) completed++;
            });
            if (completed != 1 || names.Count != (baseDelegation ? 5 : 3))
                throw new InvalidOperationException("A completed nested alias argument was expanded again");
        }
    }

    static void SelfTestCarrier()
    {
        var frame = new TypeNode.Fqn("Probe.Box", new TypeNode[] { new TypeNode.Tv("type", 1) });
        var source = Payload(new[] { "argument" }, new TypeNode[] { frame }, new IBirStatement[] {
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
