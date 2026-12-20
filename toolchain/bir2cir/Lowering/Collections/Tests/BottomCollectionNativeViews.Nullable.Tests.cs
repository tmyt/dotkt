using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class BottomCollectionNativeViews
{
    internal static void NullableViewSelfTest()
    {
        using var refs = ReferenceMetadataIndex.Build(new[] { typeof(object).Assembly.Location });
        OpaqueFlowSelfTest(refs);
        static void Require(bool condition, string message)
        { if (!condition) throw new InvalidOperationException("Nullable collection views: " + message); }
        var integer = new TypeNode.Fqn("kotlin.Int");
        var logical = Face(Collection, new TypeNode.Nullable(integer));
        var operand = new BirLocal { Name = "source" };
        var cast = new BirCast { Type = logical, E = operand };
        var safe = new BirInstanceOrNull { Type = logical, E = new BirLocal { Name = "source" } };
        var parameter = new BirParameter { Name = "source", Type = logical };
        var root = new BirFileDeclaration { FileClass = "ViewTest", Methods = new[] { new BirFunctionDeclaration {
            Name = "view", Ret = Void, Params = new[] { parameter }, Body = new IBirStatement[] {
                new BirExpressionStatement { Expr = cast }, new BirExpressionStatement { Expr = safe },
            } } } };
        bool Value(TypeNode.Fqn type) => type.Name is "kotlin.Int" or "System.Int32";
        CaptureNullableTargets(refs, root, Value);
        NullableGenericErasure.Apply(root, Value);
        Require(cast.Type.Value == Face(Collection, new TypeNode.Fqn("object"))
            && parameter.Type.Value == cast.Type.Value && cast.ExactNativeCollectionTarget.HasValue
            && safe.ExactNativeCollectionTarget.Value == cast.ExactNativeCollectionTarget.Value
            && ReferenceEquals(cast.E.Value, operand), "canonical erasure or exact-target ownership changed");
        var clone = (BirCast)cast.DeepClone();
        Require(clone.ExactNativeCollectionTarget.Value == cast.ExactNativeCollectionTarget.Value
            && !ReferenceEquals(((TypeNode.Fqn)clone.ExactNativeCollectionTarget.Value).Args,
                ((TypeNode.Fqn)cast.ExactNativeCollectionTarget.Value).Args), "target did not participate in deep cloning");
        var context = new BirTypeLowering.PhysicalTypeContext(null,
            aliases: new Dictionary<string, string> { ["kotlin.Int"] = "System.Int32" },
            isValue: Value);
        BirTypeLowering.Apply(root, context);
        Require(cast.ExactNativeCollectionTarget.Value == Face(Collection, Face("System.Nullable`1", Face("System.Int32")))
            && !cast.Type.Value.Equals(cast.ExactNativeCollectionTarget.Value), "native and source faces were conflated");

        var local = new BirCast { Type = Face(Collection, new TypeNode.Nullable(Face("External.Inner"))), E = new BirLocal { Name = "otherSource" } };
        CaptureNullableTargets(refs, local, type => type.Name == "External.Inner");
        var localRoot = new BirFileDeclaration { Fields = new[] { new BirFieldDeclaration { Name = "view", Type = Obj, Init = local } } };
        BirTypeLowering.Apply(localRoot, new BirTypeLowering.PhysicalTypeContext(null,
            physicalNames: new Dictionary<string, string> { ["External.Inner"] = "External`1+Inner" },
            localTypes: new HashSet<string> { "Local" }));
        Require(local.ExactNativeCollectionTarget.Value == Face(Collection, Face("System.Nullable`1", Face("External`1+Inner"))),
            "exact target escaped the shared physical-name projection");
        foreach (var target in new TypeNode[] { Face("System.Collections.Generic.ICollection`1", new TypeNode.Nullable(integer)),
            Face(Collection, new TypeNode.Nullable(Face("System.String"))),
            Face(Collection, new TypeNode.Nullable(new TypeNode.Tv("method", 0))) })
        {
            var ordinary = new BirCast { Type = target, E = new BirLocal { Name = "ordinarySource" } };
            CaptureNullableTargets(refs, ordinary, Value);
            Require(!ordinary.ExactNativeCollectionTarget.IsPresent, "an unproved or mutable target acquired a native-view fact");
        }

        var indexOf = Bind(refs, refs.PlatformTypeNode("System.String"), "IndexOf", Int,
            [refs.PlatformTypeNode("System.Char")]);
        Require(indexOf.ParameterTypes is [TypeNode.Fqn { Name: "System.Char" }],
            "a generated platform call must distinguish equal-arity overloads");
        var nextStorage = 7;
        const int sourceSlot = 31;
        var synthesized = SynthDefsFile(refs, release: true, publishMetadata: true, firstMethodSlot: sourceSlot, allocateFieldSlot: () => nextStorage++);
        var definitions = synthesized.File;
        var fieldSlots = definitions.Types.SelectMany(type => type.Fields.OrEmpty()).Select(field => field.LocalFieldDefinitionSlot.Value);
        Require(fieldSlots.Order().SequenceEqual(System.Linq.Enumerable.Range(7, nextStorage - 7)),
            "physical native views did not allocate disjoint local FieldDefs");
        var source = definitions.Types.Single(type => type.Name == Capability).Methods.Value.Single();
        var implementations = definitions.Types.SelectMany(type => type.Methods.OrEmpty())
            .SelectMany(method => method.ClrInterfaceImpls.OrEmpty())
            .Where(slot => slot.Owner == Face(Capability)).ToArray();
        Require(implementations.Length > 0 && implementations.All(slot =>
            slot.LocalMethodDefinitionSlot == source.LocalMethodDefinitionSlot), "source views lost their selected capability MethodDef");
        var exports = definitions.Types.Single(type => type.Name == Runtime).Methods.Value;
        Require(exports.Select(method => method.LocalMethodDefinitionSlot.Value)
            .SequenceEqual(System.Linq.Enumerable.Range(sourceSlot + 1, exports.Length))
            && synthesized.NextMethodSlot == sourceSlot + exports.Length + 1,
            "native view exports did not reserve distinct module MethodDef slots");
        var sourceCall = (CirCallInstance)((CirReturn)((CirIf)exports.Single(method => method.Name == "Source")
            .Body.Value[0]).Branches[0].Body[0]).Value.Value;
        Require(source.LocalMethodDefinitionSlot.Value == sourceSlot && sourceCall.LocalMethodDefinitionSlot.Value == sourceSlot
            && !sourceCall.MemberRef.IsPresent, "the source view probe lost its selected local interface method");
        var recovery = exports.Single(method => method.Name == "Source");
        var reads = exports.SelectMany(method => method.Body.OrEmpty()).OfType<CirVariable>()
            .Select(variable => variable.Init.OrDefault()).OfType<CirCallStatic>().ToArray();
        Require(reads.Length > 0 && reads.All(read => read.LocalMethodDefinitionSlot == recovery.LocalMethodDefinitionSlot),
            "native view source recovery lost the selected export");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var method in exports)
        {
            var identity = method.Attrs.Value.Single();
            Require(identity.Attr == Face(DeclarationIdentityCodec.AttributeName)
                && identity.Args is [AttributeArgument.TextValue codec, AttributeArgument.BytesValue payload]
                && ids.Add(DeclarationIdentityCodec.Decode(codec.Value, payload.Bytes,
                    method.TypeParams.OrEmpty().Length, constructor: false).Id),
                "a synthetic runtime export has no unique physical declaration identity");
        }
        foreach (var method in exports.Where(method => method.Name.StartsWith("TrySource", StringComparison.Ordinal)))
            Require(method.Body.Value.Last() is CirReturn { Value.Value: CirIsInstanceReference },
                "a safe canonical cast returned a Boolean test instead of its reference");
        // The physical views name their framework faces with the platform assembly.
        TypeNode.Fqn Platform(string name, TypeNode element) => refs.PlatformTypeNode(name, [element]);
        foreach (var name in new[] { CollectionStorage, ListStorage })
        {
            var view = definitions.Types.Single(type => type.Name == name);
            Require(view.TypeParams.Value.Single().SpecialConstraints.Value.Contains("struct")
                && view.Interfaces.Value.Contains(Platform(Enumerable, Obj))
                && view.Interfaces.Value.Contains(Platform(Enumerable, Platform("System.Nullable`1", new TypeNode.Tv("type", 0))))
                && view.Fields.Value.Length == 1, "the native view is not one constrained, dual-face, source-retaining object");
        }
        Console.WriteLine("[nullable collection native views] self-test OK (canonical storage, exact targets, generated clone/name traversal, readonly domain and dual CLR faces)");
    }
}
