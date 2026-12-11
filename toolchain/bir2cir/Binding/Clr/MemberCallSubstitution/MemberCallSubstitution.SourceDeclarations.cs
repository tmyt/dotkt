using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class MemberCallSubstitution
{
    // Keep the selected source binding after retirement of its non-executable stub.
    internal sealed record LocalIntrinsic(string Target, int[] ByRefParameters);

    internal static string ReadLocalIntrinsic(BirFunctionDeclaration method)
    {
        var marker = method.Attrs.OrEmpty().SingleOrDefault(attribute =>
            attribute.Attr.OrDefault() is TypeNode.Fqn { Name: "kotlin.clr.ClrIntrinsic" });
        if (marker == null) return null;
        var literal = marker.Args.OrEmpty().SingleOrDefault() switch {
            BirConstant value => value.Value.OrDefault(),
            BirAttributeLiteral value => value.Value.OrDefault(),
            _ => null,
        };
        return literal is BirLiteral.TextLiteral { Value.Length: > 0 } target ? target.Value
            : throw new InvalidOperationException(
                $"bir2cir: invalid intrinsic on selected declaration '{method.DeclarationId.OrDefault()}'");
    }

    internal static IReadOnlyDictionary<string, LocalIntrinsic> CollectLocalTopLevelIntrinsics(
        IReadOnlyList<BirFileDeclaration> roots)
    {
        var result = new Dictionary<string, LocalIntrinsic>(StringComparer.Ordinal);
        foreach (var method in roots.SelectMany(root => root.Methods.OrEmpty()))
        {
            if (method.DeclarationId.OrDefault() is not { } id) continue;
            if (ReadLocalIntrinsic(method) is not { } target) continue;
            var byref = method.Params.OrEmpty().Select((parameter, position) => (parameter, position))
                .Where(item => item.parameter.Attrs.OrEmpty().Any(attribute =>
                    attribute.Attr.OrDefault() is TypeNode.Fqn { Name: "kotlin.clr.ClrRefArgument" }))
                .Select(item => item.position).ToArray();
            result.Add(id, new LocalIntrinsic(target, byref));
        }
        return result;
    }

    public static IReadOnlyDictionary<string, LocalFactory> CollectLocalFactories(IReadOnlyList<BirFileDeclaration> roots)
    {
        var result = new Dictionary<string, LocalFactory>(StringComparer.Ordinal);
        void Collect(IEnumerable<BirFunctionDeclaration> methods)
        {
            foreach (var method in methods)
            {
                if (method.DeclarationId.OrDefault() is not string id || !method.Attrs.HasValue) continue;
                foreach (var attribute in method.Attrs.Value)
                {
                    var marker = (attribute.Attr.OrDefault() as TypeNode.Fqn)?.Name;
                    if (marker != "kotlin.clr.ClrArrayFactory") continue;
                    var argument = attribute.Args.OrEmpty().FirstOrDefault();
                    var literal = argument switch { BirConstant value => value.Value.OrDefault(),
                        BirAttributeLiteral value => value.Value.OrDefault(), _ => null };
                    var kind = (literal as BirLiteral.TextLiteral)?.Value;
                    var elementHint = ArrayConstructionLowering.ArrayElementOf(method.Ret.OrDefault()) is TypeNode.Fqn element ? element.Name : null;
                    // Frames are immutable declaration-owned maps; their constructor copies and wraps all vectors.
                    result.Add(id, new LocalFactory(kind, elementHint, method.NullableRepresentationFrame.OrDefault()));
                }
            }
        }
        foreach (var root in roots)
        {
            Collect(root.Methods.OrEmpty());
            foreach (var type in root.Types.OrEmpty()) Collect(type.Methods.OrEmpty());
        }
        return result;
    }

    // Each local property accessor declaration, by its selected declaration id. A physical bridge is not a Kotlin
    // declaration, an accessor without an id cannot be selected by any call, and a @ClrTypeAlias class emits no
    // TypeDef of its own: its accessors are bindings onto the CLR type it names.
    public static IReadOnlyDictionary<string, string> CollectLocalPropertyAccessors(IReadOnlyList<BirFileDeclaration> roots)
    {
        var accessors = new Dictionary<string, string>(StringComparer.Ordinal);
        void Walk(BirGraphValue node)
        {
            if (node is IBirTypeDeclaration type && type.Name.HasValue && type.Kind.HasValue
                && !type.Attrs.OrEmpty().Any(attribute => attribute.Attr.OrDefault() is TypeNode.Fqn { Name: "kotlin.clr.ClrTypeAlias" }))
                foreach (var method in type.Methods.OrEmpty())
                {
                    if (method.PhysicalSlotBridge.OrDefault()
                        || !KotlinPropertyAccessors.HasIdentity(method.PropertyName.OrDefault(), method.PropertyAccessor.OrDefault())
                        || method.DeclarationId.OrDefault() is not { } id || method.Name.OrDefault() is not { } name) continue;
                    if (accessors.TryGetValue(id, out var prior) && prior != name)
                        throw new InvalidOperationException($"Local property accessor declaration '{id}' has two physical names: {prior}, {name}");
                    accessors[id] = name;
                }
            node.VisitChildren(Walk);
        }
        foreach (var root in roots) Walk(root);
        return accessors;
    }
}
