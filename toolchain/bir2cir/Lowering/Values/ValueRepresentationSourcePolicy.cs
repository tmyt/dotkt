using System;
using System.Collections.Generic;
using System.Linq;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using System.Text.Json.Nodes;

// Trusted source binding declarations and referenced metadata establish the
// representation rules before any source bound is erased. No DOM declarations
// or mutable physical slots are retained in this source policy.
sealed class ValueRepresentationSourcePolicy
{
    readonly IReadOnlyDictionary<string, ValueRepresentationBinding> bindings;
    internal IReadOnlyDictionary<string, string> Aliases { get; }
    internal bool HasBindings { get; }
    internal IReadOnlyDictionary<string, SupertypeGraph.Def> Hierarchy { get; }
    readonly bool referenceBuild;
    readonly ReferenceMetadataIndex references;

    internal static string SourceClassifier(string owner, BirAttribute binding) =>
        Argument(binding, 4) is { Length: > 0 } specified ? specified : owner;

    static string Argument(BirAttribute attribute, int index) =>
        attribute?.Args.OrEmpty().ElementAtOrDefault(index) is BirConstant { Value.HasValue: true } constant
            && constant.Value.Value is BirLiteral.TextLiteral text ? text.Value : null;

    internal static ValueRepresentationBinding ReadBinding(BirAttribute binding, IEnumerable<BirAttribute> attributes) =>
        new(Argument(binding, 0), Argument(binding, 1), Argument(binding, 2), Argument(binding, 3),
            Argument(attributes.SingleOrDefault(attribute => attribute.Attr.OrDefault() is TypeNode.Fqn {
                Name: ValueRepresentationLowering.CaptureAttribute,
            }), 0), ReflectionToken: Argument(binding, 5));

    internal ValueRepresentationSourcePolicy(IReadOnlyList<BirFileDeclaration> roots,
        ReferenceMetadataIndex refs, bool referenceBuild)
    {
        this.referenceBuild = referenceBuild;
        references = refs;
        Hierarchy = SupertypeGraph.CollectSource(roots);
        var bindings = new Dictionary<string, ValueRepresentationBinding>(StringComparer.Ordinal);
        var aliases = new SpellingOverlay<string>(refs?.Vocabulary.Aliases);

        foreach (var declaration in roots.SelectMany(root => root.Types.OrEmpty()))
        {
            var (name, attributes) = declaration switch {
                BirClassDefinition type => (type.Name.OrDefault(), type.Attrs.OrEmpty()),
                BirInterfaceDefinition type => (type.Name.OrDefault(), type.Attrs.OrEmpty()),
                BirEnumDefinition type => (type.Name.OrDefault(), type.Attrs.OrEmpty()),
                _ => throw new InvalidOperationException("Unaccounted value representation owner: " + declaration.GetType().Name),
            };
            if (name == null) continue;
            BirAttribute Attribute(string identity) => attributes.SingleOrDefault(attribute =>
                attribute.Attr.OrDefault() is TypeNode.Fqn type && type.Name == identity);
            var binding = Attribute(ValueRepresentationLowering.TypeAttribute);
            var source = SourceClassifier(name, binding);
            if (Attribute("kotlin.clr.ClrTypeAlias") is { } alias)
            {
                aliases[name] = Argument(alias, 0);
                aliases[source] = Argument(alias, 0);
            }
            if (binding != null) bindings[source] = ReadBinding(binding, attributes);
        }
        this.bindings = bindings;
        Aliases = aliases;
        HasBindings = bindings.Count != 0 || refs?.Assemblies.Any(assembly => assembly.DotKt.ValueRepresentations.Count != 0) == true;
    }

    internal ValueRepresentationBinding Representation(TypeNode.Fqn owner)
    {
        if (owner.Assembly != null || owner.ProducerRelative == true) return null;
        if (owner.KotlinAssembly == null && bindings.TryGetValue(owner.Name, out var local)) return local;
        return references?.SelectedValueRepresentation(owner);
    }

    string Alias(TypeNode.Fqn owner) => owner.KotlinAssembly == null && Aliases.TryGetValue(owner.Name, out var local)
        ? local : references?.DeclaredClrAlias(owner)?.Name;

    internal BirFileDeclaration EraseBounds(BirFileDeclaration root) => referenceBuild || !HasBindings ? root
        : (BirFileDeclaration)SourceConstraintErasure.Apply(root, constraints => {
            var retained = constraints.Where(bound => bound is not TypeNode.Fqn type || Representation(type) == null).ToArray();
            return (retained, retained.Length != constraints.Length || constraints.Any(type => !type.Equals(AliasFace(type))));
        }, includeEmptyBounds: true);

    internal TypeNode AliasFace(TypeNode type) => type switch {
        TypeNode.Fqn f when Representation(f) != null =>
            BirTypeLowering.PhysicalHead(f.Name, Alias(f), f.Args?.Select(AliasFace).ToArray()),
        TypeNode.Fqn f => f with { Args = f.Args?.Select(AliasFace).ToArray() },
        TypeNode.Array a => new TypeNode.Array(AliasFace(a.Elem), a.Rank, a.SzArray),
        TypeNode.Nullable n => new TypeNode.Nullable(AliasFace(n.Of)),
        TypeNode.Oblivious o => new TypeNode.Oblivious(AliasFace(o.Of)),
        TypeNode.ByRef b => new TypeNode.ByRef(AliasFace(b.Of)),
        TypeNode.Projection p => new TypeNode.Projection(p.Variance, AliasFace(p.Of)),
        TypeNode.Fn f => f with { Ret = AliasFace(f.Ret), Params = f.Params.Select(AliasFace).ToArray(),
            Recv = f.Recv == null ? null : AliasFace(f.Recv), Ctx = f.Ctx?.Select(AliasFace).ToArray() },
        _ => type,
    };

    internal bool HasClassifier(TypeNode type) => Classifier(type).Binding != null;

    internal (ValueRepresentationBinding Binding, string Shape) Classifier(TypeNode type)
    {
        var shape = "";
        for (;;)
            switch (type)
            {
                case TypeNode.Nullable nullable: type = nullable.Of; break;
                case TypeNode.Oblivious oblivious: type = oblivious.Of; break;
                case TypeNode.Projection { Variance: "out" } projection: type = projection.Of; break;
                case TypeNode.Array { SzArray: true, Rank: 1 } array:
                    shape += GenericArrayStorageLowering.NeedsStorage(array) ? "o" : "a";
                    type = array.Elem;
                    break;
                case TypeNode.Fqn named when Representation(named) is { } binding: return (binding, shape);
                default: return (null, "");
            }
    }

    internal static void SelfTest()
    {
        var union = new TypeNode.Fqn("Union");
        var sibling = new TypeNode.Fqn("Sibling");
        BirAttribute Attribute(string name, params string[] values) => new() {
            Attr = new TypeNode.Fqn(name), Args = values.Select(value => (IBirAttributeValue)new BirConstant {
                Value = new BirLiteral.TextLiteral(value),
            }).ToArray(),
        };
        var root = new BirFileDeclaration {
            Types = new IBirTypeDeclaration[] { new BirInterfaceDefinition {
                Name = "Union", Kind = "interface", Attrs = new[] {
                    Attribute("kotlin.clr.ClrTypeAlias", "System.Object"),
                    Attribute(ValueRepresentationLowering.TypeAttribute, "Helpers.matches", "Helpers.classifier", "Helpers.component", "Slots.Union", ""),
                },
            }, new BirClassDefinition {
                Name = "GenericOwner", Kind = "class", Base = union,
                CapturedTypeParams = new[] { new BirTypeParameter { Name = "O" } },
                TypeParams = new[] { new BirTypeParameter { Name = "T", Constraints = new[] { union } } },
            } },
            Methods = new[] { new BirFunctionDeclaration {
                TypeParams = new[] {
                    new BirTypeParameter { Name = "T", Constraints = new[] { union, sibling } },
                    new BirTypeParameter { Name = "U", Constraints = Array.Empty<TypeNode>() },
                    new BirTypeParameter { Name = "V", Constraints = OptionalField<TypeNode[]>.Null },
                    new BirTypeParameter { Name = "W" },
                    new BirTypeParameter { Name = "N", Constraints = new TypeNode[] { new TypeNode.Array(union) } },
                },
                MethodTypeParameterBoundsPre = new SourceBoundsSnapshot(new Dictionary<int, TypeNode[]> {
                    [0] = new[] { new TypeNode.Fqn("kotlin.Comparable"), union, sibling },
                }),
            } },
        };
        var before = root.ToDom();
        var policy = new ValueRepresentationSourcePolicy(new[] { root }, null, false);
        var exact = new TypeNode.Fqn("Imported.Generic", [sibling with { Assembly = "SiblingLibrary" }]) { KotlinAssembly = "Library" };
        foreach (var namesake in new[] { union with { Assembly = "Foreign" }, union with { KotlinAssembly = "Foreign" } })
            if (policy.HasClassifier(namesake) || policy.AliasFace(namesake) != namesake)
                throw new InvalidOperationException("An explicitly selected namesake acquired a local value representation");
        if (policy.AliasFace(exact) != exact)
            throw new InvalidOperationException("A type without a value-binding change lost its selected declaration");
        var array = new TypeNode.Array(union);
        var wrapped = new TypeNode.Nullable(new TypeNode.Oblivious(new TypeNode.Projection("out", array)));
        if (!policy.HasClassifier(union) || !policy.HasClassifier(wrapped)
            || policy.Classifier(wrapped).Shape != (GenericArrayStorageLowering.NeedsStorage(array) ? "o" : "a")
            || policy.HasClassifier(new TypeNode.Projection("in", union))
            || policy.HasClassifier(new TypeNode.Array(union, 2, false)) || policy.HasClassifier(sibling))
            throw new InvalidOperationException("Value classifier policy changed supported wrappers or exact array shapes");
        var erased = policy.EraseBounds(root);
        var method = erased.Methods.Value[0];
        var bounds = method.MethodTypeParameterBoundsPre.Value.Bounds;
        if (!JsonNode.DeepEquals(before, root.ToDom())
            || method.TypeParams.Value[0].Constraints.Value.Single() != sibling
            || bounds[0][0] is not TypeNode.Fqn { Name: "kotlin.Comparable" }
            || bounds[1].Length != 0 || bounds.ContainsKey(2) || bounds.ContainsKey(3)
            || bounds[4][0] != new TypeNode.Array(union)
            || method.TypeParams.Value[4].Constraints.Value[0] != new TypeNode.Array(union)
            || ((BirClassDefinition)erased.Types.Value[1]).KotlinSupertypesPre.Value.Bounds[0][0] != union
            || policy.Hierarchy["GenericOwner"].Arity != 2 || policy.Hierarchy["GenericOwner"].Base != union)
            throw new InvalidOperationException("Value source policy lost bounds, presence, source hierarchy or input ownership");
        if (!ReferenceEquals(root, new ValueRepresentationSourcePolicy(new[] { root }, null, true).EraseBounds(root)))
            throw new InvalidOperationException("A reference face erased its source bounds");
        var originalHierarchy = SupertypeGraph.Collect(new[] { root.ToDom() });
        foreach (var (name, shape) in policy.Hierarchy)
            if (shape.Arity != originalHierarchy[name].Arity || shape.Kind != originalHierarchy[name].Kind
                || shape.Base != originalHierarchy[name].Base || !shape.Interfaces.SequenceEqual(originalHierarchy[name].Interfaces))
                throw new InvalidOperationException("Typed source hierarchy disagrees with declaration facts");
        Console.WriteLine("[value source policy] self-test OK (typed rules, least-erased bounds, empty/null slots, complete arity)");
    }
}
