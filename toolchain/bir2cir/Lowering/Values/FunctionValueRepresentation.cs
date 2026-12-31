using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Ordinary Kotlin function variance must not change the identity of the stored value.
// Choose argument/result carriers at construction, rather than allocating adapters at
// each assignment or generic use. A function carrying an explicit physical delegate
// family retains its exact signature.
static partial class FunctionValueRepresentation
{
    internal const string RootMarker = "DotKt.Runtime.CompilerServices.KotlinFunctionMarker";
    static readonly TypeNode Object = new TypeNode.Fqn("object");

    // Preserve the complete source slot, including nested generic function arguments,
    // before either nullable-frame expansion or function representation changes it.
    public static BirFileDeclaration[] PreserveSourceFacts(IReadOnlyList<BirFileDeclaration> roots, TypeNode.Fqn rootMarker)
    {
        static OptionalField<T[]> Map<T>(OptionalField<T[]> source, Func<T, T> rewrite) =>
            source.HasValue ? source.Value.Select(rewrite).ToArray() : source;
        static OptionalField<TypeNode> Slot(OptionalField<TypeNode> type, OptionalField<TypeNode> previous) =>
            !previous.HasValue && ContainsOrdinaryFunction(type.OrDefault()) ? type : previous;
        BirParameter Parameter(BirParameter parameter) => parameter with { KotlinType = Slot(parameter.Type, parameter.KotlinType) };
        BirFunctionDeclaration Method(BirFunctionDeclaration method) => method with {
            RetKotlinType = Slot(method.Ret, method.RetKotlinType), Params = Map(method.Params, Parameter),
        };
        BirConstructor Constructor(BirConstructor constructor) => constructor with { Params = Map(constructor.Params, Parameter) };
        BirFieldDeclaration Field(BirFieldDeclaration field) => field with { KotlinType = Slot(field.Type, field.KotlinType) };
        BirPropertyDeclaration Property(BirPropertyDeclaration property) => property with { KotlinType = Slot(property.Type, property.KotlinType) };

        OptionalField<SourceTypeFacts> Edges(OptionalField<TypeNode> baseType, OptionalField<TypeNode[]> interfaces,
            OptionalField<BirTypeParameter[]> parameters, OptionalField<SourceTypeFacts> previous)
        {
            var original = previous.OrDefault() ?? SourceTypeFacts.Empty;
            var bounds = parameters.OrEmpty().Select((parameter, index) => (parameter, index))
                .Where(entry => entry.parameter.Constraints.OrEmpty().Any(ContainsOrdinaryFunction))
                .ToDictionary(entry => entry.index, entry => entry.parameter.Constraints.Value);
            var merged = original.Merge(ContainsOrdinaryFunction(baseType.OrDefault()) ? baseType.Value : null,
                interfaces.OrEmpty(), bounds, type => IsKotlinFunctionEdge(type) || ContainsOrdinaryFunction(type));
            if (interfaces.OrEmpty().Any(t => t is TypeNode.Fn))
            {
                var next = 0;
                merged = merged.RemapInterfaces(interfaces.Value.Select(t => t is TypeNode.Fn ? -1 : next++).ToArray());
            }
            return ReferenceEquals(original, merged) ? previous : merged;
        }
        // The source edge remains available to Kotlin. A delegate cannot be a CLR
        // interface; use the nominal root facet independently of any invoke view.
        OptionalField<TypeNode[]> PhysicalEdges(OptionalField<TypeNode[]> edges)
        {
            if (!edges.HasValue || !edges.Value.Any(t => t is TypeNode.Fn)) return edges;
            var retained = edges.Value.Where(t => t is not TypeNode.Fn).ToArray();
            return edges.Value.Any(IsKotlinFunctionEdge) && !retained.Contains(rootMarker)
                ? retained.Append(rootMarker).ToArray() : retained;
        }
        IBirTypeDeclaration Owner(IBirTypeDeclaration declaration) => declaration switch {
            BirClassDefinition owner => owner with {
                Interfaces = PhysicalEdges(owner.Interfaces),
                KotlinSupertypesPre = Edges(owner.Base, owner.Interfaces, owner.TypeParams, owner.KotlinSupertypesPre),
                Methods = Map(owner.Methods, Method), Ctors = Map(owner.Ctors, Constructor),
                Fields = Map(owner.Fields, Field), Properties = Map(owner.Properties, Property),
            },
            BirInterfaceDefinition owner => owner with {
                Interfaces = PhysicalEdges(owner.Interfaces),
                KotlinSupertypesPre = Edges(owner.Base, owner.Interfaces, owner.TypeParams, owner.KotlinSupertypesPre),
                Methods = Map(owner.Methods, Method), Ctors = Map(owner.Ctors, Constructor),
                Fields = Map(owner.Fields, Field), Properties = Map(owner.Properties, Property),
            },
            BirEnumDefinition owner => owner with {
                Interfaces = PhysicalEdges(owner.Interfaces),
                KotlinSupertypesPre = Edges(owner.Base, owner.Interfaces, owner.TypeParams, owner.KotlinSupertypesPre),
                Methods = Map(owner.Methods, Method), Ctors = Map(owner.Ctors, Constructor),
                Fields = Map(owner.Fields, Field), Properties = Map(owner.Properties, Property),
            },
            _ => throw new InvalidOperationException("Unaccounted function-source owner: " + declaration.GetType().Name),
        };
        return roots.Select(root => root with {
            Methods = Map(root.Methods, Method), Fields = Map(root.Fields, Field),
            Properties = Map(root.Properties, Property), Types = Map(root.Types, Owner),
        }).ToArray();
    }

    static bool IsKotlinFunctionEdge(TypeNode type) => type is TypeNode.Fn { Clr: null };

    internal static bool ContainsOrdinaryFunction(TypeNode type) => ContainsFunction(type, wideOnly: false);
    internal static bool ContainsWideFunction(TypeNode type) => ContainsFunction(type, wideOnly: true);

    static bool ContainsFunction(TypeNode root, bool wideOnly)
    {
        return Contains(root);
        bool Contains(TypeNode type) => type switch {
            TypeNode.Fqn { Name: FunctionPointerVocabulary.Pointer } => false,
            TypeNode.Fqn f => f.Args?.Any(Contains) == true,
            TypeNode.Fn { Suspend: false, Clr: null } fn when !wideOnly || BirTypeLowering.IsWideFunction(fn) => true,
            TypeNode.Fn f => Contains(f.Ret) || f.Params.Any(Contains)
                || Contains(f.Recv) || f.Ctx?.Any(Contains) == true,
            TypeNode.Array a => Contains(a.Elem),
            TypeNode.Nullable n => Contains(n.Of),
            TypeNode.Oblivious o => Contains(o.Of),
            TypeNode.Projection p => Contains(p.Of),
            TypeNode.ByRef b => Contains(b.Of),
            TypeNode.Ptr p => Contains(p.Of),
            TypeNode.FnPtr f => Contains(f.Ret) || f.Params.Any(Contains),
            TypeNode.Mod m => Contains(m.M) || Contains(m.Of),
            _ => false,
        };
    }

    internal static TypeNode.Fn OrdinaryView(TypeNode.Fn function, ValueTypeOracle isByRefLike)
    {
        // Check before erasure: neither the argument vector nor the result
        // can represent a managed reference, a pointer or a stack-only value.
        if (BirTypeLowering.IsWideFunction(function))
            foreach (var slot in function.DelegateParams.Append(function.Ret))
                if (!CanBoxSlot(slot))
                    throw new InvalidOperationException(
                        $"a {function.DelegateParams.Length}-argument Kotlin function cannot box " +
                        $"'{FieldLegality.Render(slot)}' in the variadic calling convention.");
        return new(false, Carrier(function.Ret, isByRefLike),
            function.Params.Select(parameter => Carrier(parameter, isByRefLike)).ToArray(),
            function.Recv == null ? null : Carrier(function.Recv, isByRefLike)) {
                Reflective = BirTypeLowering.IsWideFunction(function) ? function.Reflective : null,
            };

        bool CanBoxSlot(TypeNode type) => type switch {
            TypeNode.Mod mod => CanBoxSlot(mod.Of),
            TypeNode.Nullable n => CanBoxSlot(n.Of),
            TypeNode.Oblivious o => CanBoxSlot(o.Of),
            TypeNode.ByRef or TypeNode.Ptr or TypeNode.FnPtr or TypeNode.Fqn { Name: FunctionPointerVocabulary.Pointer } => false,
            TypeNode.Fqn named => !isByRefLike(named),
            _ => true,
        };
    }

    static TypeNode Carrier(TypeNode type, ValueTypeOracle isByRefLike) => type switch
    {
        // Changing the CLR value representation must not change the slot's nullability contract.
        TypeNode.Nullable n => new TypeNode.Nullable(Carrier(n.Of, isByRefLike)),
        TypeNode.Oblivious o => new TypeNode.Oblivious(Carrier(o.Of, isByRefLike)),
        TypeNode.Fqn named when isByRefLike(named) => type,
        _ => Object,
    };

    // Owning source occurrences use this mapping. A native pointer or already-selected callable is a
    // complete signature boundary, including any nested function types.
    internal static TypeNode RepresentType(TypeNode type, ValueTypeOracle isByRefLike) => type switch {
        TypeNode.Fqn { Name: FunctionPointerVocabulary.Pointer } => type,
        TypeNode.Fn { Suspend: false, Clr: null } fn => OrdinaryView(fn, isByRefLike),
        TypeNode.Fn => type,
        TypeNode.Fqn named => named with { Args = named.Args?.Select(argument => RepresentType(argument, isByRefLike)).ToArray() },
        TypeNode.Array array => array with { Elem = RepresentType(array.Elem, isByRefLike) },
        TypeNode.Nullable nullable => nullable with { Of = RepresentType(nullable.Of, isByRefLike) },
        TypeNode.Oblivious oblivious => oblivious with { Of = RepresentType(oblivious.Of, isByRefLike) },
        TypeNode.Projection projection => projection with { Of = RepresentType(projection.Of, isByRefLike) },
        TypeNode.ByRef byRef => byRef with { Of = RepresentType(byRef.Of, isByRefLike) },
        TypeNode.Ptr pointer => pointer with { Of = RepresentType(pointer.Of, isByRefLike) },
        TypeNode.FnPtr pointer => pointer with { Ret = RepresentType(pointer.Ret, isByRefLike),
            Params = pointer.Params.Select(parameter => RepresentType(parameter, isByRefLike)).ToArray() },
        TypeNode.Mod modifier => modifier with { M = RepresentType(modifier.M, isByRefLike), Of = RepresentType(modifier.Of, isByRefLike) },
        TypeNode.Tv or TypeNode.Star => type,
        _ => throw new InvalidOperationException("Unaccounted function-value type: " + type.GetType().Name),
    };

    internal static void SelfTestSourceFacts()
    {
        var integer = new TypeNode.Fqn("kotlin.Int");
        var function = new TypeNode.Fn(false, new TypeNode.Nullable(new TypeNode.Tv("method", 1)),
            new TypeNode[] { new TypeNode.Tv("type", 0) }, new TypeNode.Fqn("Receiver"),
            Ctx: new TypeNode[] { new TypeNode.Fqn("Context") });
        var native = new TypeNode.Fqn(FunctionPointerVocabulary.Pointer, new TypeNode[] { function });
        var samples = new (TypeNode Type, bool ContainsFunction)[] {
            (function, true), (native, false), (new TypeNode.Fqn("Box", new TypeNode[] { function }), true),
            (integer, false), (new TypeNode.Tv("type", 0), false), (new TypeNode.Star(), false),
            (new TypeNode.Projection("in", function), true), (new TypeNode.Nullable(function), true),
            (new TypeNode.Oblivious(function), true), (new TypeNode.Array(function), true),
            (new TypeNode.ByRef(function), true), (new TypeNode.Ptr(function), true),
            (new TypeNode.FnPtr(0, 0, 0, function, Array.Empty<TypeNode>()), true),
            (new TypeNode.Mod(true, function, integer), true),
            (new TypeNode.Fn(true, integer, Array.Empty<TypeNode>()), false),
            (new TypeNode.Fn(true, function, Array.Empty<TypeNode>()), true),
            (new TypeNode.Fn(true, integer, Array.Empty<TypeNode>(), Recv: function), true),
            (new TypeNode.Fn(true, integer, Array.Empty<TypeNode>(), Ctx: new TypeNode[] { function }), true),
            (new TypeNode.Fn(false, integer, Array.Empty<TypeNode>(), Clr: "System.Func"), false),
            (new TypeNode.Fn(false, function, Array.Empty<TypeNode>(), Clr: "System.Func"), true),
        };
        var families = typeof(TypeNode).GetNestedTypes(System.Reflection.BindingFlags.Public)
            .Where(type => type.IsSubclassOf(typeof(TypeNode))).Select(type => type.Name).ToHashSet(StringComparer.Ordinal);
        if (!families.SetEquals(samples.Select(sample => sample.Type.GetType().Name)))
            throw new InvalidOperationException("Audit ordinary function recognition for the current type families");
        foreach (var (type, containsFunction) in samples)
            if (ContainsOrdinaryFunction(type) != containsFunction)
                throw new InvalidOperationException("Typed function recognition changed " + type.GetType().Name);

        var baseType = new TypeNode.Fqn("Base", new TypeNode[] { function });
        var edge = new TypeNode.Fqn("Contract", new TypeNode[] { function });
        var sibling = new TypeNode.Fqn("Sibling");
        BirParameter Parameter(TypeNode type) => new() { Name = "value", Type = type };
        var method = new BirFunctionDeclaration { Name = "value", Ret = function,
            Params = new[] { Parameter(function), Parameter(native), Parameter(integer) } };
        var field = new BirFieldDeclaration { Name = "value", Type = function };
        var property = new BirPropertyDeclaration { Name = "value", Type = function };
        var root = new BirFileDeclaration { FileClass = "Functions", Methods = new[] { method },
            Fields = new[] { field }, Properties = new[] { property },
            Types = new IBirTypeDeclaration[] {
                new BirClassDefinition { Name = "Owner", Kind = "class", Base = baseType,
                    Interfaces = new[] { edge }, Methods = new[] { method }, Fields = new[] { field },
                    Properties = new[] { property }, Ctors = new[] { new BirConstructor { Params = new[] { Parameter(function) } } },
                    TypeParams = new[] { new BirTypeParameter { Name = "T", Constraints = new TypeNode[] {
                        new TypeNode.Fqn("kotlin.Comparable"), edge, sibling,
                    } } },
                },
                new BirInterfaceDefinition { Name = "ContractOwner", Kind = "interface", Interfaces = new[] { edge },
                    Methods = new[] { method }, Fields = new[] { field }, Properties = new[] { property } },
                new BirEnumDefinition { Name = "EnumOwner", Kind = "enum", Methods = new[] { method }, Interfaces = new[] { edge } },
            },
        };
        root = ComparableRepresentationLowering.ApplySelfTest(new[] { root }, referenceBuild: false)[0];
        var before = root.ToDom();
        var rootMarker = new TypeNode.Fqn(RootMarker);
        var rewritten = PreserveSourceFacts(new[] { root }, rootMarker)[0];
        var result = rewritten.Methods.Value[0];
        var owner = (BirClassDefinition)rewritten.Types.Value[0];
        if (!JsonNode.DeepEquals(before, root.ToDom()) || result.RetKotlinType.Value != function
            || result.Params.Value[0].KotlinType.Value != function || result.Params.Value[1].KotlinType.IsPresent
            || result.Params.Value[2].KotlinType.IsPresent || rewritten.Fields.Value[0].KotlinType.Value != function
            || rewritten.Properties.Value[0].KotlinType.Value != function
            || owner.Ctors.Value[0].Params.Value[0].KotlinType.Value != function
            || owner.Methods.Value[0].RetKotlinType.Value != function || owner.Fields.Value[0].KotlinType.Value != function
            || owner.Properties.Value[0].KotlinType.Value != function
            || ((BirInterfaceDefinition)rewritten.Types.Value[1]).Methods.Value[0].RetKotlinType.Value != function
            || ((BirInterfaceDefinition)rewritten.Types.Value[1]).KotlinSupertypesPre.Value.Interfaces.Single() != edge
            || ((BirEnumDefinition)rewritten.Types.Value[2]).KotlinSupertypesPre.Value.Interfaces.Single() != edge
            || ((BirEnumDefinition)rewritten.Types.Value[2]).Methods.Value[0].RetKotlinType.Value != function)
            throw new InvalidOperationException("Function source facts lost slots, ownership or native signature boundaries");
        var hierarchy = owner.KotlinSupertypesPre.Value;
        if (hierarchy.Base != baseType || hierarchy.Interfaces.Single() != edge
            || hierarchy.Bounds[0][0] is not TypeNode.Fqn { Name: "kotlin.Comparable" })
            throw new InvalidOperationException("Function source facts lost earliest edges or sibling bounds");
        SelfTestSourceRepresentation();
        Console.WriteLine("[function source facts] self-test OK (typed slots, all type families, native signatures, least-erased edges/bounds)");
    }
}
