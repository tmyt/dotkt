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

    sealed class LocalPropertyCollector
    {
        readonly Dictionary<LocalPropertyAccessorKey, List<LocalPropertyAccessor>> candidates = new();

        internal static bool IsOwner(string name, bool hasKind) => name != null && hasKind;

        internal void Add(string owner, bool physicalBridge, string property, string kind, string physicalName,
            int methodArity, int parameterCount, Func<TypeNode[]> readParameters)
        {
            // Preserve the declaration validation order: a bridge is not a Kotlin candidate at all.
            if (physicalBridge || !KotlinPropertyAccessors.HasIdentity(property, kind)) return;
            if (physicalName == null) return;
            var parameterTypes = readParameters();
            if (parameterTypes == null || parameterTypes.Length != parameterCount
                || parameterTypes.Any(type => type == null)) return;
            var key = new LocalPropertyAccessorKey(owner, property, kind, methodArity, parameterCount);
            if (!candidates.TryGetValue(key, out var values)) candidates[key] = values = new();
            // Placement and later representation mutate live declaration graphs; snapshots own their type vectors.
            values.Add(new LocalPropertyAccessor(physicalName, parameterTypes.Select(BirGraphValue.CopyType).ToArray()));
        }

        internal IReadOnlyDictionary<LocalPropertyAccessorKey, IReadOnlyList<LocalPropertyAccessor>> Finish()
            => candidates.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<LocalPropertyAccessor>)pair.Value);
    }

    public static IReadOnlyDictionary<LocalPropertyAccessorKey, IReadOnlyList<LocalPropertyAccessor>>
        CollectLocalPropertyAccessors(IReadOnlyList<BirFileDeclaration> roots)
    {
        var collector = new LocalPropertyCollector();
        void Walk(BirGraphValue node)
        {
            if (node is IBirTypeDeclaration type && LocalPropertyCollector.IsOwner(type.Name.OrDefault(), type.Kind.HasValue))
                foreach (var method in type.Methods.OrEmpty())
                    collector.Add(type.Name.Value, method.PhysicalSlotBridge.OrDefault(), method.PropertyName.OrDefault(),
                        method.PropertyAccessor.OrDefault(), method.Name.OrDefault(), method.TypeParams.OrEmpty().Length,
                        method.Params.OrEmpty().Length, () => method.Params.HasValue ? method.Params.Value.Select(parameter => parameter.Type.OrDefault()).ToArray() : null);
            node.VisitChildren(Walk);
        }
        foreach (var root in roots) Walk(root);
        return collector.Finish();
    }
}
