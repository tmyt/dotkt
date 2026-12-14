using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class TypedAttributeBinding
{
    internal static void SelfTest()
    {
        var attributes = new List<BirAttribute>();
        BirAttribute Bound()
        {
            var attribute = new BirAttribute {
                Attr = new TypeNode.Fqn("System.ObsoleteAttribute"), AttrClr = true, AttrExternal = false,
                ArgTypes = Array.Empty<TypeNode>(), Args = Array.Empty<IBirAttributeValue>(),
                MemberRef = BirMemberReference.FromPhysical(new MemberRefNode(MemberRefNode.Kinds.Ctor,
                    typeof(ObsoleteAttribute).Assembly.GetName().Name, new TypeNode.Fqn("System.ObsoleteAttribute"),
                    ".ctor", 0, new TypeNode.Fqn("System.Void"), MemberRefNode.Instance, Array.Empty<TypeNode>())),
            };
            attributes.Add(attribute);
            return attribute;
        }
        var falseOrigin = new BirAttribute { Attr = new TypeNode.Fqn("probe.Marker"), AttrClr = false };
        var nullOrigin = new BirAttribute { Attr = new TypeNode.Fqn("probe.Marker"), AttrClr = OptionalField<bool>.Null };
        var nullReference = new BirAttribute { Attr = new TypeNode.Fqn("System.ObsoleteAttribute"), AttrExternal = true,
            ArgTypes = Array.Empty<TypeNode>(), MemberRef = OptionalField<BirMemberReference>.Null };
        var unresolved = new BirAttribute { Attr = new TypeNode.Fqn("probe.UnresolvedAttribute"), AttrExternal = true,
            ArgTypes = Array.Empty<TypeNode>(), Args = Array.Empty<IBirAttributeValue>() };
        var root = new BirFileDeclaration {
            FileClass = "probe.File", AssemblyAttrs = new[] { Bound() },
            Methods = new[] { new BirFunctionDeclaration {
                Name = "method", Ret = new TypeNode.Fqn("System.Void"), Attrs = new[] { Bound() },
                RetAttrs = new[] { Bound() }, Params = new[] { new BirParameter {
                    Name = "parameter", Type = new TypeNode.Fqn("System.Int32"), Attrs = new[] { Bound() },
                } },
            } },
            Fields = new[] { new BirFieldDeclaration { Name = "field", Type = new TypeNode.Fqn("System.Int32"),
                Attrs = new[] { Bound() } } },
            Types = new IBirTypeDeclaration[] { new BirClassDefinition {
                Name = "probe.Type", Attrs = new[] { Bound(), falseOrigin, nullOrigin, nullReference },
            } },
        };
        var selected = attributes.Select(attribute => attribute.MemberRef.Value).ToArray();
        attributes[0].Attr = new TypeNode.Fqn("System.ObsoleteAttribute") { KotlinAssembly = "probe.FrontendProducer" };
        var refs = ReferenceMetadataIndex.Build(Array.Empty<string>());
        Apply(null, root, refs, "attributes");
        for (var index = 0; index < attributes.Count; index++)
            if (attributes[index].AttrClr.IsPresent || !attributes[index].AttrExternal.OrDefault()
                || !ReferenceEquals(attributes[index].MemberRef.Value, selected[index]))
                throw new InvalidOperationException("Typed attribute binding missed a carrier or replaced an exact selected constructor");
        if (attributes[0].Attr.Value != new TypeNode.Fqn("System.ObsoleteAttribute") { Assembly = selected[0].Assembly.Value })
            throw new InvalidOperationException("Typed attribute binding leaked a semantic origin rather than the selected CLR declaration");
        if (!falseOrigin.AttrClr.HasValue || falseOrigin.AttrClr.Value || falseOrigin.AttrExternal.IsPresent
            || !nullOrigin.AttrClr.IsNull || nullOrigin.AttrExternal.IsPresent || !nullReference.MemberRef.IsNull)
            throw new InvalidOperationException("Typed attribute binding changed false/null origin or explicit-null identity");

        var savedAttribute = Bound();
        Visit(new BirInlinePayload { Params = new[] { new BirParameter {
            Name = "saved", Type = new TypeNode.Fqn("System.Int32"), Attrs = new[] { savedAttribute },
        } } }, _ => throw new InvalidOperationException("Physical attribute binding entered a saved executable payload"));

        void RequireRejection(BirAttribute attribute, string diagnostic)
        {
            try { Apply(null, new BirFileDeclaration { AssemblyAttrs = new[] { attribute } }, refs, "attributes"); }
            catch (InvalidOperationException exception) when (exception.Message.Contains(diagnostic, StringComparison.Ordinal))
            {
                return;
            }
            throw new InvalidOperationException($"Applied attribute binding did not reject '{diagnostic}'");
        }

        var imported = new BirAttribute {
            Attr = new TypeNode.Fqn("probe.Marker") { Assembly = "SelectedProducer" }, AttrClr = true,
            ArgTypes = Array.Empty<TypeNode>(), Args = Array.Empty<IBirAttributeValue>(),
        };
        RequireRejection(imported, "exactly one constructor identity");
        // A synthesized attribute without a declaration is never left without its constructor.
        RequireRejection(unresolved, "has no declaring assembly");
        RequireRejection(unresolved with { AttrAssembly = typeof(object).Assembly.GetName().Name },
            "has no declaration in");
        RequireRejection(imported with { Attr = new TypeNode.Fqn("probe.Marker"), AttrClr = true, ConstructorNativeKey = "32:0:" },
            "no declaring assembly");

        TypeNode integer = new TypeNode.Fqn("System.Int32");
        var nullable = new TypeNode.Fqn("System.Nullable`1", new[] { integer });
        ForeignNullableGenericCrossing.CheckParameters(new[] { nullable }, "attributes", "probe.Owner", "method");
        var crossingAttribute = Bound();
        crossingAttribute.MemberRef.Value.ParameterTypes = new TypeNode[] { new TypeNode.Array(nullable) };
        RequireRejection(crossingAttribute, "parameter 0");
        CheckDeclaredNamedArgument();
        CheckSynthesizedConstructorSelection();
        CheckRetainedMethodOwner();
        Console.WriteLine("[typed applied attributes] self-test OK (all carriers, exact identity/presence, opaque payloads, shared crossing policy)");
    }

    static void CheckRetainedMethodOwner()
    {
        var imported = new TypeNode.Fqn("System.Collections.Generic.ICollection`1", [new TypeNode.Star()]) {
            Assembly = "System.Runtime",
        };
        var local = new TypeNode.Fqn("probe.Owner", [new TypeNode.Star()]);
        var otherProducer = imported with { Assembly = "OtherProducer" };
        foreach (var owner in new[] { imported, local, otherProducer })
        {
            var attribute = new BirAttribute {
                Attr = new TypeNode.Fqn("kotlin.clr.ClrRetainMethodMetadata"),
                Args = new IBirAttributeValue[] {
                    new BirConstant { Value = new BirLiteral.TextLiteral("Read()") },
                    new BirClassReference { Type = owner },
                },
            };
            PreserveDeclaredMethodMetadata(new BirFileDeclaration { AssemblyAttrs = new[] { attribute } });
            if (attribute.Args.Value[1] is not BirClassReference { DefinitionToken.Value: true } token
                || TypedCirProjection.ProjectAttributeArgument(token) is not AttributeArgument.TypeValue { Type: var projected }
                || projected != owner with { Args = null })
                throw new InvalidOperationException("Retained method metadata did not keep its selected open TypeDef");
        }
    }

    static void CheckDeclaredNamedArgument()
    {
        var declaring = typeof(NamedAttribute);
        var constructor = declaring.GetConstructor(Type.EmptyTypes);
        using var image = new PEReader(File.OpenRead(declaring.Assembly.Location));
        var key = DotKt.Toolchain.RawSignatureTypeProvider<object>.ConstructorKey(image.GetMetadataReader(),
            MetadataTokens.MethodDefinitionHandle(constructor.MetadataToken & 0xffffff));
        var core = typeof(object).Assembly.Location;
        using var refs = ReferenceMetadataIndex.Build([
            core, Path.Combine(Path.GetDirectoryName(core)!, "System.Runtime.dll"), declaring.Assembly.Location]);
        BirAttribute Bind(string name, TypeNode type, BirLiteral value)
        {
            var attribute = new BirAttribute {
                Attr = new TypeNode.Fqn(declaring.FullName) { Assembly = declaring.Assembly.GetName().Name },
                AttrClr = true, ConstructorNativeKey = key, ArgTypes = Array.Empty<TypeNode>(), Args = Array.Empty<IBirAttributeValue>(),
                NamedArgs = new[] { new BirAttributeNamedArgument { Kind = "property", Name = name,
                    Type = type, Value = new BirAttributeLiteral { Type = type, Value = value } } },
            };
            Apply(null, new BirFileDeclaration { AssemblyAttrs = new[] { attribute } }, refs, "named-attribute");
            return attribute;
        }
        var integer = new TypeNode.Fqn("System.Int32");
        var value = new BirLiteral.IntegerLiteral(42);
        var selected = Bind(nameof(NamedAttribute.Own), integer, value);
        if (!selected.MemberRef.HasValue || selected.NamedArgs.Value is not [var operand]
            || operand.Name.Value != nameof(NamedAttribute.Own)
            || !TypeNodeDataEquality.Equal(BirTypeLowering.CanonicalPhysicalSlotType(operand.Type.Value), integer)
            || operand.Value.Value is not BirAttributeLiteral { Value.Value: BirLiteral.IntegerLiteral { Value: 42 } })
            throw new InvalidOperationException("Named attribute did not preserve its selected declaration");
        Reject(() => Bind(nameof(BaseNamedAttribute.Inherited), integer, value), "has no selected property on its declaring type");
        Reject(() => Bind(nameof(NamedAttribute.Own), new TypeNode.Fqn("System.String"), new BirLiteral.TextLiteral("base")),
            "does not match its selected slot type");
        Reject(() => Bind(nameof(NamedAttribute.Token), new TypeNode.Fqn("System.String"), new BirLiteral.TextLiteral("System.String")),
            "does not match its selected slot type");
        var token = refs.PlatformTypeNode("System.Type");
        var namedToken = Bind(nameof(NamedAttribute.Token), new TypeNode.Fqn(token.Name), new BirLiteral.NullLiteral());
        if (namedToken.NamedArgs.Value.Single().Type.Value != token)
            throw new InvalidOperationException("Named class-token attribute operand lost its selected framework declaration");
        var positionalToken = new BirAttribute {
            Attr = new TypeNode.Fqn("System.Runtime.CompilerServices.IteratorStateMachineAttribute"),
            AttrExternal = true, AttrAssembly = "System.Runtime",
            ArgTypes = new TypeNode[] { new TypeNode.Fqn("System.Type") },
            Args = new IBirAttributeValue[] { new BirClassReference { Type = integer } },
        };
        Apply(null, new BirFileDeclaration { AssemblyAttrs = new[] { positionalToken } }, refs, "class-token-attribute");
        if (positionalToken.ArgTypes.Value.Single() != token || positionalToken.MemberRef.Value.ParameterTypes.Value.Single() != token)
            throw new InvalidOperationException("Positional class-token attribute operand lost its selected framework declaration");

        static void Reject(Action bind, string diagnostic)
        {
            try { bind(); }
            catch (InvalidOperationException exception) when (exception.Message.Contains(diagnostic)) { return; }
            throw new InvalidOperationException("Named attribute reselected an unprojected inherited property");
        }
    }

    class BaseNamedAttribute : Attribute
    {
        public int Inherited { get; set; }
        public string Own { get; set; }
        public string Token { get; set; }
    }
    sealed class NamedAttribute : BaseNamedAttribute
    {
        public new int Own { get; set; }
        public new Type Token { get; set; }
    }

    // A compiler-authored attribute binds by its argument vector. An exact match selects; a vector that only
    // converts to several constructors is ambiguous and fails rather than leaving the attribute unbound.
    static void CheckSynthesizedConstructorSelection()
    {
        var declaring = typeof(SynthesizedChoiceAttribute);
        var core = typeof(object).Assembly.Location;
        using var refs = ReferenceMetadataIndex.Build([
            core, Path.Combine(Path.GetDirectoryName(core)!, "System.Runtime.dll"), declaring.Assembly.Location]);
        BirAttribute Synthesized(string type, BirLiteral value)
        {
            var argument = new TypeNode.Fqn(type);
            var attribute = new BirAttribute {
                Attr = new TypeNode.Fqn(declaring.FullName), AttrExternal = true, AttrAssembly = declaring.Assembly.GetName().Name,
                ArgTypes = new TypeNode[] { argument },
                Args = new IBirAttributeValue[] { new BirAttributeLiteral { Type = argument, Value = value } },
            };
            Apply(null, new BirFileDeclaration { AssemblyAttrs = new[] { attribute } }, refs, "synthesized-attribute");
            return attribute;
        }
        var exact = Synthesized("System.Int32", new BirLiteral.IntegerLiteral(1));
        if (exact.MemberRef.OrDefault()?.ParameterTypes.OrEmpty() is not [TypeNode.Fqn { Name: "System.Int32" }])
            throw new InvalidOperationException("Synthesized attribute lost its exact constructor");
        try
        {
            Synthesized("System.String", new BirLiteral.TextLiteral("both"));
            throw new InvalidOperationException("Ambiguous synthesized attribute constructor was bound or dropped");
        }
        catch (InvalidOperationException error) when (error.Message.Contains("does not select exactly one constructor", StringComparison.Ordinal)) { }
    }

    sealed class SynthesizedChoiceAttribute : Attribute
    {
        public SynthesizedChoiceAttribute(int value) { }
        public SynthesizedChoiceAttribute(object value) { }
        public SynthesizedChoiceAttribute(IComparable value) { }
    }
}
