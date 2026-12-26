using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class CollectionBclSlotSynthesis
{
    internal static void SourceSelfTest()
    {
        static void Require(bool condition, string message)
        { if (!condition) throw new InvalidOperationException("Typed native collection slots: " + message); }
        var refs = ReferenceMetadataIndex.Build(new[] { typeof(object).Assembly.Location });
        var element = new TypeNode.Fqn("System.String");
        var list = new TypeNode.Fqn(IList, new TypeNode[] { element });
        var userCopy = new BirFunctionDeclaration { Name = "CopyTo", Static = false, Virtual = false,
            Params = Array.Empty<BirParameter>(), Ret = new TypeNode.Fqn("System.String") };
        var reservedCopy = new BirFunctionDeclaration { Name = "dotkt$native$CopyTo" };
        var suppliedContains = new BirFunctionDeclaration { Name = "Contains", Vis = "public", Virtual = true,
            Params = new[] { new BirParameter { Name = "value", Type = element } }, Ret = new TypeNode.Fqn("System.Boolean") };
        var original = new[] { userCopy, reservedCopy, suppliedContains };
        var owner = new BirClassDefinition { Name = "Tests.NativeCollectionSlots", Kind = "class", Interfaces = new TypeNode[] { list },
            Methods = original, DotktKotlinMutableCollectionContract = SourceTypeVector.Create(new TypeNode[] { list }) };
        var unused = new BirClassDefinition { Name = "Tests.UncapturedCollection", Kind = "class", Interfaces = new TypeNode[] { list } };
        BirFunctionDeclaration Slot(string name, string role) => new() { Name = name, DeclarationId = "id:" + role, DeclarationSourceName = role,
            Params = new[] { new BirParameter { Name = "element", Type = new TypeNode.Fqn("System.Object") } },
            Ret = new TypeNode.Fqn("System.Int32") };
        var selected = Slot("dotktIndexOf", "dotktIndexOf");
        var namesake = Slot("otherIndex", "otherIndex");
        var provider = new BirInterfaceDefinition { Name = KotlinCollectionSlotSynthesis.ListDefaultSlots,
            Kind = "interface", Methods = new[] { namesake, selected } };
        var collection = new BirInterfaceDefinition { Name = KotlinCollectionSlotSynthesis.CollectionDefaultSlots,
            Kind = "interface", Methods = new[] { Slot("renamed$contains", "dotktContains") } };
        var file = new BirFileDeclaration { FileClass = "CollectionSlotsKt", Types = new IBirTypeDeclaration[] { owner, unused, provider, collection } };
        var publications = new List<BirFunctionDeclaration>();
        refs.AsFixtureCompileStdlib(null, compiling: true).CaptureCompilerRuntimeDeclarations([file]);
        var bindings = new CurrentDeclarationBindings([file]);
        // Only the captured declaration identifies the role after physical allocation.
        selected.Name = "renamed$index";
        namesake.Name = "dotktIndexOf";
        ApplyAll(new[] { file }, refs, bindings, type => type, (actualFile, actualOwner, appended) => {
            Require(ReferenceEquals(actualFile, file) && ReferenceEquals(actualOwner, owner)
                && actualOwner.Methods.Value.Skip(original.Length).SequenceEqual(appended, ReferenceEqualityComparer.Instance),
                "publication must follow attachment and report precisely the actual new suffix");
            publications.AddRange(appended);
        });
        Require(owner.Methods.Value.Take(3).SequenceEqual(original, ReferenceEqualityComparer.Instance)
            && publications.Select(method => method.Name.Value).SequenceEqual(new[] { "dotkt$native$Contains", "get_IsReadOnly", "dotkt$native$CopyTo$", "IndexOf" })
            && publications.All(method => method.ClrInterfaceImpls.Value.Single().SelectedReferenceMethod != null)
            && !unused.Methods.IsPresent && !owner.DotktKotlinMutableCollectionContract.IsPresent,
            "explicit slot ownership, collision order or captured-only eligibility changed");
        var copy = publications[2];
        var descriptor = copy.ClrInterfaceImpls.Value.Single();
        Require(copy.Vis.Value == "private" && copy.ClrFinal.Value && copy.Virtual.Value && !copy.Static.Value
            && !copy.Override.Value && !copy.Abstract.Value && !copy.DeclarationId.IsPresent
            && descriptor.Owner.Value == ClrMemberResolution.CompilerCoreInterfaceOwner(refs,
                new TypeNode.Fqn(ICollection, [element]))
            && descriptor.SelectedReferenceMethod?.DeclaringType == refs.CoreType(ICollection + "`1")
            && descriptor.Member.Value == "CopyTo" && descriptor.Arity.Value == 0
            && descriptor.Params.Value is [TypeNode.Array { Elem: TypeNode.Fqn { Name: "System.String" } }, TypeNode.Fqn { Name: "System.Int32" }]
            && descriptor.Ret.Value is TypeNode.Fqn { Name: "void" },
            "explicit native slot identity or exact physical signature changed");
        var query = (BirCallInstance)((BirReturn)publications[3].Body.Value.Single()).Value.Value;
        Require(query.OwnerType.Value is TypeNode.Fqn { Name: "DotKt.Runtime.CompilerServices.KotlinListDefaultSlots" }
            && query.Method.Value == selected.Name.Value
            && query.LocalMethodDefinition != null && ReferenceEquals(query.LocalMethodDefinition, selected.LocalMethodDefinition)
            && namesake.LocalMethodDefinition == null && query.Sig.Value is [TypeNode.Fqn { Name: "System.Object" }]
            && query.Args.Value is [BirCast { Type.HasValue: true, Type.Value: TypeNode.Fqn { Name: "System.Object" }, E.HasValue: true,
                E.Value: BirLocal input } ]
            && input.Binding.Value == publications[3].Params.Value.Single().Binding.Value
            && query.Virtual.Value && query.Ret.Value is TypeNode.Fqn { Name: "System.Int32" } && !query.Sty.IsPresent,
            "query forwarding stopped using the already-selected semantic object slot");

        var openElement = new TypeNode.Fqn("Tests.Pair", new TypeNode[] { new TypeNode.Tv("type", 1) });
        var fresh = CopyToSource(refs, openElement);
        var second = CopyToSource(refs, openElement);
        Require(!ReferenceEquals(fresh, second) && !ReferenceEquals(fresh.Params.Value, second.Params.Value)
            && fresh.Params.Value[0].Type.Value is TypeNode.Array { Elem: TypeNode.Fqn { Args: [TypeNode.Tv { Scope: "type", I: 1 }] } }
            && fresh.Body.Value is [BirVariable, BirVariable, BirTry],
            "native copy renderer did not author independent exact-frame declarations");
        openElement.Args[0] = new TypeNode.Fqn("System.Object");
        var attempt = (BirTry)fresh.Body.Value[2];
        var loop = (BirWhile)attempt.Body.Value.Single();
        var store = (BirArraySet)((BirExpressionStatement)loop.Body.Value[0]).Expr.Value;
        var current = (BirCallInstance)store.Value.Value;
        var cleanup = (BirCallInstance)((BirExpressionStatement)attempt.Finally.Value.Single()).Expr.Value;
        var factory = (BirCallInstance)((BirVariable)fresh.Body.Value[0]).Init.Value;
        var advance = (BirCallInstance)loop.Cond.Value;
        var core = typeof(object).Assembly.GetName().Name;
        Require(store.Elem.Value is TypeNode.Fqn { Args: [TypeNode.Tv { I: 1 }] }
            && current.OwnerType.Value is TypeNode.Fqn { Name: "System.Collections.Generic.IEnumerator`1", Args: [TypeNode.Fqn { Args: [TypeNode.Tv { I: 1 }] }] }
            && current.Method.Value == "get_Current" && current.Sig.HasValue && current.Sig.Value.Length == 0
            && current.MemberRef.Value.ReturnType.Value is TypeNode.Tv { Scope: "type", I: 0 }
            && new[] { factory, advance, current, cleanup }.All(call => call.MemberRef.Value.Assembly.Value == core)
            && current.Args.HasValue && current.Args.Value.Length == 0
            && cleanup.OwnerType.Value is TypeNode.Fqn { Name: "System.IDisposable" } && cleanup.Method.Value == "Dispose"
            && attempt.Catches.HasValue && attempt.Catches.Value.Length == 0
            && advance.Method.Value == "MoveNext",
            "CopyTo lost native enumeration, snapshot isolation or finally-disposal around writes");
        Console.WriteLine("[source native collection slots] self-test OK (captured contracts, exact slots, publication, collisions and native disposal)");
    }
}

static partial class StarProjectionCountLowering
{
    internal static void SourceSelfTest()
    {
        static BirPropertyGet Count(TypeNode type) => new() { Name = "Count", Type = type,
            Recv = OptionalField<IBirExpression>.Of(new BirCast { Type = type, E = new BirLocal { Binding = new BirLocalBinding() } }) };
        var raw = new[] { "System.Collections.ICollection", "System.Collections.IList", "System.Collections.IDictionary" }
            .Select(name => Count(new TypeNode.Fqn(name))).ToArray();
        var enumerable = Count(new TypeNode.Fqn("System.Collections.IEnumerable"));
        var emptyArguments = Count(new TypeNode.Fqn("System.Collections.IList", Array.Empty<TypeNode>()));
        var generic = Count(new TypeNode.Fqn("System.Collections.Generic.ICollection", new TypeNode[] { new TypeNode.Fqn("System.Object") }));
        var missingType = new BirCast { E = new BirLocal { Binding = new BirLocalBinding() } };
        var untyped = new BirPropertyGet { Name = "Count", Recv = OptionalField<IBirExpression>.Of(missingType) };
        var nodes = raw.Concat(new[] { enumerable, emptyArguments, generic, untyped }).ToArray();
        var receivers = nodes.Select(node => node.Recv.Value).ToArray();
        var file = new BirFileDeclaration { Methods = new[] { new BirFunctionDeclaration { Body = nodes.Select(node =>
            (IBirStatement)new BirExpressionStatement { Expr = OptionalField<IBirExpression>.Of(node) }).ToArray() } } };
        Apply(file);
        if (!raw.All(node => node.Type.Value is TypeNode.Fqn { Name: "System.Collections.ICollection", Args: null }
                && ((BirCast)node.Recv.Value).Type.Value is TypeNode.Fqn { Name: "System.Collections.ICollection", Args: null })
            || !nodes.Select(node => node.Recv.Value).SequenceEqual(receivers, ReferenceEqualityComparer.Instance)
            || enumerable.Type.Value is not TypeNode.Fqn { Name: "System.Collections.IEnumerable" }
            || emptyArguments.Type.Value is not TypeNode.Fqn { Args.Length: 0 }
            || generic.Type.Value is not TypeNode.Fqn { Name: "System.Collections.Generic.ICollection" }
            || missingType.Type.IsPresent || untyped.Type.IsPresent)
            throw new InvalidOperationException("Typed raw Count lost exact raw classifier/presence or actual receiver identity");
        Console.WriteLine("[source raw collection count] self-test OK (exact raw faces and actual receiver identity)");
    }
}

static partial class ReadOnlyCollectionViewInterfaces
{
    internal static void SourceSelfTest()
    {
        using var refs = ReferenceMetadataIndex.Build(new[] { typeof(object).Assembly.Location });
        static TypeNode.Fqn Face(string name, string element) => new(name, new TypeNode[] { new TypeNode.Fqn(element) });
        var list = Face(CollectionViewFaces.IList, "System.String");
        var collection = Face(CollectionViewFaces.ICollection, "System.Int32");
        var set = Face(CollectionViewFaces.ISet, "System.Int32");
        var unrelated = new TypeNode.Fqn("Tests.Unrelated");
        var cls = new BirClassDefinition { Kind = "class", Interfaces = new TypeNode[] { unrelated, list, collection, set } };
        var existing = Face(CollectionViewFaces.IReadOnlyList, "System.String");
        var iface = new BirInterfaceDefinition { Kind = "interface", Interfaces = new TypeNode[] { list, existing } };
        var absent = new BirClassDefinition { Kind = "class" };
        var scoped = new BirInterfaceDefinition { Kind = "interface", Interfaces = new TypeNode[] {
            ReferenceMetadataIndex.ClrDefinitionType(typeof(ICollection<>)) with { Args = collection.Args },
        } };
        Apply(new BirFileDeclaration { Types = new IBirTypeDeclaration[] { cls, iface, absent, scoped } }, refs);
        if (cls.Interfaces.Value.Length != 6 || !ReferenceEquals(cls.Interfaces.Value[0], unrelated)
            || !ReferenceEquals(cls.Interfaces.Value[1], list) || !ReferenceEquals(cls.Interfaces.Value[2], collection)
            || !ReferenceEquals(cls.Interfaces.Value[3], set)
            || !cls.Interfaces.Value[4].Equals(Face(CollectionViewFaces.IReadOnlyList, "System.String"))
            || !cls.Interfaces.Value[5].Equals(Face(CollectionViewFaces.IReadOnlyCollection, "System.Int32"))
            || iface.Interfaces.Value.Length != 2 || !ReferenceEquals(iface.Interfaces.Value[1], existing)
            || scoped.Interfaces.Value is not [_, TypeNode.Fqn readOnly]
            || readOnly != ReferenceMetadataIndex.ClrDefinitionType(typeof(IReadOnlyCollection<>)) with { Args = collection.Args }
            || absent.Interfaces.IsPresent || cls.Methods.IsPresent || iface.Methods.IsPresent)
            throw new InvalidOperationException("Typed read-only siblings lost exact original order, interface coverage or first-sibling dedup");
        Console.WriteLine("[source read-only collection faces] self-test OK (class/interface order and first-sibling dedup)");
    }
}
