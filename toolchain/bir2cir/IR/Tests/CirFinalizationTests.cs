using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static class CirFinalizationTests
{
    internal static void Run()
    {
        MetadataConstructorLiterals();
        AttributeDefinitionLiveness();
        var synthesis = CanonicalDelegateSynthesis.Synthesize();
        var delegates = synthesis.File;
        LocalDelegateSelection(synthesis);
        var expectedTypes = 2 * (BirTypeLowering.CanonicalDelegateMaxArity - BirTypeLowering.CanonicalDelegateMinArity + 1) + 1;
        if (delegates.Types.Length != expectedTypes || delegates.Methods.Length != 0 || delegates.Fields.Length != 0)
            throw new InvalidOperationException("Typed canonical delegate synthesis changed the physical family");
        for (var arity = BirTypeLowering.CanonicalDelegateMinArity; arity <= BirTypeLowering.CanonicalDelegateMaxArity; arity++)
            foreach (var returnsValue in new[] { false, true })
            {
                var genericArity = arity + (returnsValue ? 1 : 0);
                var family = returnsValue ? "KFunc" : "KAction";
                var type = delegates.Types.Single(type => type.Name == $"DotKt.Runtime.CompilerServices.{family}`{genericArity}");
                var invoke = type.Methods.Value.Single();
                var delegateConstructor = type.Ctors.Value.Single();
                if (type.Kind != CirTypeKind.Delegate || type.Vis.Value != "public" || type.Generated.Value != true
                    || invoke.Name != "Invoke" || !invoke.Virtual || invoke.Params.Length != arity
                    || type.TypeParams.Value.Length != genericArity
                    || !delegateConstructor.Params.Select(p => p.Type).SequenceEqual(new[] {
                        new TypeNode.Fqn("System.Object"), new TypeNode.Fqn("System.IntPtr"),
                    }))
                    throw new InvalidOperationException("A synthesized delegate lost physical declaration facts");
                if (type.DefinitionKey.Value != DeclarationIdentityBinding.PhysicalOnlyId(type.Name, "delegate-type")
                    || delegateConstructor.DefinitionKey.Value != DeclarationIdentityBinding.PhysicalOnlyId(type.Name, "delegate-constructor")
                    || invoke.DefinitionKey.Value != DeclarationIdentityBinding.PhysicalOnlyId(type.Name, "delegate-invoke"))
                    throw new InvalidOperationException("A declaration shared by both stdlib images lost its producer-owned identity");
                for (var index = 0; index < arity; index++)
                    if (invoke.Params[index].Type != new TypeNode.Tv("type", index)
                        || type.TypeParams.Value[index].Variance.Value != "in")
                        throw new InvalidOperationException("A delegate parameter lost its declaration frame or variance");
                if (returnsValue ? invoke.Ret != new TypeNode.Tv("type", genericArity - 1)
                    || type.TypeParams.Value[^1].Variance.Value != "out"
                    : invoke.Ret != new TypeNode.Fqn("System.Void"))
                    throw new InvalidOperationException("A delegate return lost its frame or void representation");
            }
        var localDelegate = PhysicalDelegateDeclarations.Define("ByRefDispatch", "internal", [],
            [new CirParameter { Type = new TypeNode.ByRef(new TypeNode.Fqn("System.Int32")) }], new TypeNode.Fqn("System.Void"));
        if (localDelegate.DefinitionKey.IsPresent || localDelegate.Methods.Value.Single().DefinitionKey.IsPresent
            || localDelegate.Ctors.Value.Single().DefinitionKey.IsPresent)
            throw new InvalidOperationException("A local dispatch delegate must not publish a twin identity");

        // Exercise the production projection seam before the reference-only
        // rewrite, including source numeric tokens rather than prebuilt scalars.
        foreach (var sourceType in new[] { "kotlin.Float", "kotlin.Double" })
        foreach (var literal in new[] { "0.5", "-1.25", "-0.0", "1e-30" })
        {
            var source = System.Text.Json.Nodes.JsonNode.Parse($$$"""
                {"fileClass":"FractionalReference","types":[],"methods":[],
                 "fields":[{"name":"fraction","type":{"t":"fqn","name":"{{{sourceType}}}"},
                  "init":{"k":"const","type":{"t":"fqn","name":"{{{sourceType}}}"},"value":{{{literal}}}}}]}
                """)!;
            var projected = CirDeclarationProjection.ReadCirFileDeclaration(source);
            var reference = RefBodySquash.LowerLiteralPlaceholders(projected, new BirTypeLowering.PhysicalTypeContext(null, refBuild: true));
            if (reference.Fields[0].Init.Value is not CirConstant {
                Type: TypeNode.Fqn { Name: "System.Object" }, Value: AttributeArgument.NullValue })
                throw new InvalidOperationException("A reference numeric token did not reach placeholder lowering");
            var scalar = ((CirConstant)projected.Fields[0].Init.Value).Value;
            if (sourceType == "kotlin.Float" ? scalar is not AttributeArgument.Float32Value
                : scalar is not AttributeArgument.Float64Value)
                throw new InvalidOperationException("A reference numeric token lost its scalar width before rewriting");
        }

        var facade = new TypeNode.Fqn("kotlin.Int");
        var frame = new TypeNode.Tv("method", 1);
        var bytes = new byte[] { 0, 255, 0xd8, 0, 17 };
        var attribute = new AttributeApplication(new TypeNode.Fqn("Physical.Metadata"),
            [new TypeNode.Array(new TypeNode.Fqn("System.Byte"))], [new AttributeArgument.BytesValue(bytes)]);
        CirConstant Literal() => new() { Type = facade, Value = new AttributeArgument.Int32Value(42) };
        var signature = new CirParameter { Name = "input", Type = facade,
            Default = new AttributeArgument.Int32Value(7), Attrs = new[] { attribute } };
        var constructor = new CirConstructor { Params = [signature],
            BaseArgs = new ICirExpression[] { Literal() }, ThisArgs = OptionalField<ICirExpression[]>.Null,
            PreStmts = new ICirStatement[] { new CirExpressionStatement { Expr = Literal() } },
            Body = [new CirThrow { Value = Literal() }] };
        var method = new CirMethod { Name = "Read", Static = true, Override = false, Virtual = false, Params = [signature], Ret = frame,
            Body = new ICirStatement[] { new CirReturn { Value = Literal() } }, InlineBir = bytes,
            Attrs = new[] { attribute }, TypeParams = new[] { new CirTypeParameter { Name = "T", Constraints = new[] { facade } }, new CirTypeParameter { Name = "N" } } };
        var field = new CirField { Name = "slot", Type = facade, Init = Literal(), Constant = new AttributeArgument.Int32Value(19) };
        var file = new CirFileDeclaration { FileClass = "PhysicalTail", Fields = [field], Methods = [method],
            Types = [new CirTypeDeclaration { Name = "Nested", Kind = CirTypeKind.Class,
                Fields = new[] { field }, Ctors = new[] { constructor,
                    constructor with { BaseArgs = OptionalField<ICirExpression[]>.Null, ThisArgs = new ICirExpression[] { Literal() } } },
                Methods = new[] { method }, Attrs = new[] { attribute } }] };
        var lowered = RefBodySquash.LowerLiteralPlaceholders(file, new BirTypeLowering.PhysicalTypeContext(null, refBuild: true));
        if (lowered.Fields[0].Init.Value is not CirConstant { Type: TypeNode.Fqn { Name: "System.Object" }, Value: AttributeArgument.NullValue }
            || file.Fields[0].Init.Value is not CirConstant { Type: TypeNode.Fqn { Name: "kotlin.Int" }, Value: AttributeArgument.Int32Value { Value: 42 } })
            throw new InvalidOperationException("Typed reference placeholders changed their source graph or failed to lower a field initializer");
        var remaining = 0;
        CirBodyRewrite.RewriteCirFileDeclaration(lowered, node => {
            if (node is CirConstant { Type: TypeNode.Fqn { Name: "kotlin.Int" } }) remaining++;
            return node;
        });
        if (remaining != 0 || lowered.Types[0].Ctors.Value[0].ThisArgs.IsNull != true
            || lowered.Types[0].Ctors.Value[1].ThisArgs.Value[0] is not CirConstant {
                Type: TypeNode.Fqn { Name: "System.Object" }, Value: AttributeArgument.NullValue }
            || lowered.Methods[0].Ret != frame || lowered.Methods[0].Params[0].Type != facade
            || lowered.Methods[0].Params[0].Default.Value is not AttributeArgument.Int32Value { Value: 7 }
            || lowered.Fields[0].Constant.Value is not AttributeArgument.Int32Value { Value: 19 }
            || !lowered.Methods[0].InlineBir.Value.SequenceEqual(bytes)
            || !((AttributeArgument.BytesValue)lowered.Methods[0].Attrs.Value[0].Args[0]).Bytes.SequenceEqual(bytes)
            || lowered.Methods[0].TypeParams.Value[0].Constraints.Value[0] != facade)
            throw new InvalidOperationException("CIR executable rewriting missed a body edge or changed signatures/opaque metadata");
        Console.WriteLine("[typed CIR finalization] self-test OK (canonical delegates, bodies, frozen metadata, attribute definition liveness, frames)");
    }

    static void LocalDelegateSelection(CanonicalDelegateSynthesis.Definitions synthesis)
    {
        using var references = ReferenceMetadataIndex.Build([typeof(object).Assembly.Location], metadataBuild: true);
        references.LocalCanonicalDelegates = synthesis;
        var type = new TypeNode.Fqn("System.Object");
        var arity = BirTypeLowering.CanonicalDelegateMinArity;
        var shape = BirTypeLowering.PhysicalDelegate(type, Enumerable.Repeat<TypeNode>(type, arity).ToArray());
        var owner = BirTypeLowering.SelectedDelegateCarrier(shape, references);
        var selected = synthesis.Types[owner.Name];
        var invoke = ClrMemberResolution.DelegateInvokeReference(null, references, shape);
        var construct = ClrMemberResolution.DelegateConstructorReference(null, references, shape);
        var projection = new TypedCirProjection(null, new BirTypeLowering.PhysicalTypeContext(references));
        var receiver = new BirParameter { Type = owner };
        var inputs = Enumerable.Range(0, arity).Select(_ => new BirParameter { Type = type }).ToArray();
        var invocation = new BirDelegateInvoke {
            FuncType = owner, InvokeRef = invoke, Recv = new BirLocal { Binding = receiver.Binding },
            Args = inputs.Select(parameter => (IBirExpression)new BirLocal { Binding = parameter.Binding }).ToArray(),
        };
        var rendered = projection.ProjectCirMethod(new BirFunctionDeclaration { Name = "Invoke", Ret = type,
            Params = new[] { receiver }.Concat(inputs).ToArray(), Body = new IBirStatement[] { new BirReturn { Value = invocation } },
        });
        var use = (CirDelegateInvoke)((CirReturn)rendered.Body.Value.Single()).Value.Value;
        var creation = projection.ProjectCirDelegate(new BirNewDelegate {
            FuncType = owner, DelegateCtorRef = construct, CalleeOwner = new TypeNode.Fqn("Caller"), Method = "target",
        });
        if (use.InvokeRef.IsPresent || creation.DelegateCtorRef.IsPresent
            || use.LocalDelegateInvokeSlot != selected.Methods.Value.Single().LocalMethodDefinitionSlot
            || creation.LocalDelegateCtorIndex.OrDefault() != 0 || !creation.LocalDelegateCtorIndex.HasValue)
            throw new InvalidOperationException("An owned delegate member lost its selected local definition");
    }

    static void AttributeDefinitionLiveness()
    {
        CirTypeDeclaration Type(string name) => new() { Kind = CirTypeKind.Class, Name = name };
        AttributeApplication Attribute(string name) => new(new TypeNode.Fqn(name), [], []);
        var definitions = new CirFile("definitions", new CirFileDeclaration
        {
            FileClass = "", Fields = [], Methods = [],
            Types = [
                Type("AssemblyMarker") with { Attrs = new[] { Attribute("DefinitionDependency") } },
                Type("DefinitionDependency"), Type("LiteralToken"), Type("FacadeMarker"),
                Type("UnmaterializedFacadeMarker"), Type("ForeignMarker"), Type("SplitMarker"),
                Type("PrivateFieldType"),
            ],
        });
        var declaration = new CirFileDeclaration
        {
            FileClass = "NoFacade", Fields = [], Methods = [],
            Types = [Type("Root") with {
                Fields = new[] { new CirField { Name = "kept", Vis = "private", Type = new TypeNode.Fqn("PrivateFieldType") } },
                Methods = new[] { new CirMethod {
                    Name = "Token", Static = true, Override = false, Virtual = false, Params = [],
                    Ret = new TypeNode.Fqn("System.Type"),
                    Body = new ICirStatement[] { new CirReturn {
                        Value = new CirClassReference { Type = new TypeNode.Fqn("LiteralToken") },
                    } },
                } },
            }],
            Attrs = new[] { Attribute("UnmaterializedFacadeMarker") },
            AssemblyAttrs = new[] { Attribute("AssemblyMarker"), Attribute("ForeignMarker") with { AttrExternal = true } },
        };
        // A nested CLR owner found in a different file can require materializing a facade.
        var facade = declaration with { FileClass = "Facade", Types = [], Attrs = new[] { Attribute("FacadeMarker") } };
        var child = declaration with { FileClass = "Child", Types = [Type("ChildType") with { NestedIn = "Facade" }] };
        var split = facade with { Attrs = new[] { Attribute("SplitMarker") } };
        List<CirFile> files = [definitions, new("declaration", declaration), new("facade-z", split), new("facade-a", facade), new("child", child)];
        RoundtripMetadata.PruneAttributeDefinitions(files, definitions);
        var implementation = files[0].Model;
        if (!implementation.Types.Select(type => type.Name).SequenceEqual(
                new[] { "AssemblyMarker", "DefinitionDependency", "LiteralToken", "FacadeMarker", "SplitMarker", "PrivateFieldType" }) ||
            !DeclarationEmission.ReferenceView(implementation).Types.Select(type => type.Name).SequenceEqual(
                new[] { "AssemblyMarker", "DefinitionDependency", "FacadeMarker", "SplitMarker", "PrivateFieldType" }) ||
            files[1].Model.Attrs.HasValue || !files[2].Model.Attrs.HasValue || !files[3].Model.Attrs.HasValue)
            throw new InvalidOperationException("Compiler attribute definitions must follow local physical references only");
    }

    static void MetadataConstructorLiterals()
    {
        var facade = new TypeNode.Fqn("kotlin.Int");
        var physical = new TypeNode.Fqn("System.Int32");
        CirConstant Literal() => new() { Type = facade, Value = new AttributeArgument.Int32Value(3) };
        MemberRefNode Constructor(TypeNode owner, TypeNode parameter) => new(MemberRefNode.Kinds.Ctor,
            "NativeLiteralFixture", owner, ".ctor", 0, MemberRefNode.Void, MemberRefNode.Instance, [parameter]);
        var selected = Constructor(new TypeNode.Fqn("NativeBase"), physical);
        var generic = Constructor(new TypeNode.Fqn("NativeBox`1", [physical]), new TypeNode.Tv("type", 0));
        var genericFacade = generic with { DeclaringType = new TypeNode.Fqn("NativeBox`1", [
            facade with { Assembly = "DotKt.Private.Stdlib" }]) };
        CirNew New(MemberRefNode reference) => new() {
            Type = reference.DeclaringType, MemberRef = reference, Args = [Literal()],
        };
        var nested = new CirNewClr { Type = new TypeNode.Fqn("NativeOuter"),
            MemberRef = Constructor(new TypeNode.Fqn("NativeOuter"), new TypeNode.Fqn("NativeBase")),
            Args = [New(selected)] };
        var sourceValue = new CirLocal { Operand = new CirStorageOperand { Kind = CirStorageKind.Argument, Index = 0 } };
        var utf16 = new AttributeArgument.Utf16Value([0x0041, 0xd800, 0]);
        var wide = new AttributeArgument.Int64Value(long.MaxValue);
        var tuple = new TypeNode.Fqn("System.Tuple`3", [new TypeNode.Fqn("System.Object"),
            new TypeNode.Fqn("System.String"), new TypeNode.Fqn("System.Int64")]);
        var mixed = new CirNew { Type = tuple, MemberRef = new MemberRefNode(MemberRefNode.Kinds.Ctor,
            "System.Runtime", tuple, ".ctor", 0, MemberRefNode.Void, MemberRefNode.Instance,
            [new TypeNode.Tv("type", 0), new TypeNode.Tv("type", 1), new TypeNode.Tv("type", 2)]),
            Args = [sourceValue, new CirConstant { Type = new TypeNode.Fqn("kotlin.String"), Value = utf16 },
                new CirConstant { Type = new TypeNode.Fqn("kotlin.Long"), Value = wide }] };
        var input = new CirFileDeclaration { FileClass = "MetadataLiteralSlots", Fields = [], Methods = [],
            Types = [new CirTypeDeclaration { Kind = CirTypeKind.Class, Name = "Derived", Ctors = new[] {
                new CirConstructor { Params = [new CirParameter { Type = new TypeNode.Fqn("System.Object") }], Body = [], BaseCtorRef = selected, BaseArgs = new ICirExpression[] { Literal() },
                    PreStmts = new ICirStatement[] {
                        new CirExpressionStatement { Expr = New(selected) },
                        new CirExpressionStatement { Expr = New(generic) },
                        new CirExpressionStatement { Expr = New(genericFacade) },
                        new CirExpressionStatement { Expr = nested },
                        new CirExpressionStatement { Expr = New(selected with { ParameterTypes = [
                            new TypeNode.Mod(false, new TypeNode.Fqn("NativeModifier"), physical) ] }) },
                        new CirExpressionStatement { Expr = new CirNew { Type = new TypeNode.Fqn("LocalScalar"),
                            LocalCtorIndex = 0, ArgTypes = new[] { physical }, Args = [Literal()] } },
                        new CirExpressionStatement { Expr = new CirNew { Type = new TypeNode.Fqn("LocalFacade"),
                            LocalCtorIndex = 0, ArgTypes = new[] { facade }, Args = [Literal()] } },
                        new CirExpressionStatement { Expr = mixed },
                    } },
                new CirConstructor { Params = [], Body = [], DelegationSig = new[] { facade },
                    ThisArgs = new ICirExpression[] { Literal() } },
                new CirConstructor { Params = [], Body = [], DelegationSig = new[] { physical },
                    ThisArgs = new ICirExpression[] { Literal() } },
            } }] };
        var output = RefBodySquash.LowerLiteralPlaceholders(input, new BirTypeLowering.PhysicalTypeContext(null, refBuild: true));
        var constructors = output.Types[0].Ctors.Value;
        void Native(ICirExpression expression)
        {
            if (expression is not CirConstant { Type: TypeNode.Fqn { Name: "int" or "System.Int32" },
                Value: AttributeArgument.Int32Value { Value: 3 } })
                throw new InvalidOperationException("A selected native constructor lost its literal stack type/payload");
        }
        void Facade(ICirExpression expression)
        {
            if (expression is not CirConstant { Type: TypeNode.Fqn { Name: "System.Object" }, Value: AttributeArgument.NullValue })
                throw new InvalidOperationException("A metadata facade constructor lost its null placeholder");
        }
        Native(constructors[0].BaseArgs.Value[0]);
        var statements = constructors[0].PreStmts.Value.Cast<CirExpressionStatement>().ToArray();
        Native(((CirNew)statements[0].Expr).Args[0]);
        Native(((CirNew)statements[1].Expr).Args[0]);
        Facade(((CirNew)statements[2].Expr).Args[0]);
        Native(((CirNew)((CirNewClr)statements[3].Expr).Args[0]).Args[0]);
        Native(((CirNew)statements[4].Expr).Args[0]);
        Native(((CirNew)statements[5].Expr).Args[0]);
        Facade(((CirNew)statements[6].Expr).Args[0]);
        var mixedOutput = (CirNew)statements[7].Expr;
        if (!Equals(mixedOutput.Args[0], sourceValue)
            || mixedOutput.Args[1] is not CirConstant { Type: TypeNode.Fqn { Name: "string" or "System.String" } } text
            || !ReferenceEquals(text.Value, utf16)
            || mixedOutput.Args[2] is not CirConstant { Type: TypeNode.Fqn { Name: "long" or "System.Int64" } } number
            || !ReferenceEquals(number.Value, wide))
            throw new InvalidOperationException("Mixed constructor positions changed a nonliteral or UTF16/Int64 payload");
        Facade(constructors[1].ThisArgs.Value[0]);
        Native(constructors[2].ThisArgs.Value[0]);
        if (!ReferenceEquals(((CirNew)statements[0].Expr).MemberRef.Value, selected)
            || input.Types[0].Ctors.Value[0].BaseArgs.Value[0] is not CirConstant { Type: TypeNode.Fqn { Name: "kotlin.Int" } })
            throw new InvalidOperationException("Literal lowering changed a selected declaration or its input");
    }
}
