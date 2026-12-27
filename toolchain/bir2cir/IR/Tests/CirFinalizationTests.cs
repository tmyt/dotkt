using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static class CirFinalizationTests
{
    internal static void Run()
    {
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

        // Exercise the projection seam with source numeric tokens, not prebuilt scalars.
        foreach (var sourceType in new[] { "kotlin.Float", "kotlin.Double" })
        foreach (var literal in new[] { "0.5", "-1.25", "-0.0", "1e-30" })
        {
            var source = System.Text.Json.Nodes.JsonNode.Parse($$$"""
                {"fileClass":"FractionalReference","types":[],"methods":[],
                 "fields":[{"name":"fraction","type":{"t":"fqn","name":"{{{sourceType}}}"},
                  "init":{"k":"const","type":{"t":"fqn","name":"{{{sourceType}}}"},"value":{{{literal}}}}}]}
                """)!;
            var projected = CirDeclarationProjection.ReadCirFileDeclaration(source);
            var scalar = ((CirConstant)projected.Fields[0].Init.Value).Value;
            if (sourceType == "kotlin.Float" ? scalar is not AttributeArgument.Float32Value
                : scalar is not AttributeArgument.Float64Value)
                throw new InvalidOperationException("A numeric token lost its scalar width in projection");
        }

        Console.WriteLine("[typed CIR finalization] self-test OK (canonical delegates, scalar widths, attribute definition liveness, frames)");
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
}
