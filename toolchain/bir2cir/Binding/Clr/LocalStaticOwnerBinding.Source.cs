using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class LocalStaticOwnerBinding
{
    public static Dictionary<string, LocalStatics> Collect(IEnumerable<BirFileDeclaration> roots)
    {
        var result = new Dictionary<string, LocalStatics>(StringComparer.Ordinal);
        foreach (var file in roots)
            foreach (var type in file.Types.OrEmpty().OfType<IBirTypeDeclaration>())
            {
                if (!type.Name.HasValue) continue;
                var physical = type.Name.Value;
                // Calls name the semantic owner; its explicit carrier supplies
                // dispatch, before an ownerless helper recognizer can claim it.
                var semantic = type.StaticCarrier.OrDefault()?.Owner.OrDefault() ?? physical;
                foreach (var method in type.Methods.OrEmpty())
                    // Physical helpers do not declare Kotlin static members.
                    if (method.Static.OrDefault() && !method.Generated.OrDefault() && method.Name.HasValue)
                    {
                        AddStatic(result, semantic, physical, method.Name.Value, method.DeclarationId.OrDefault(),
                            KotlinPropertyAccessors.TryIdentity(method, out _, out _));
                    }
            }
        return result;
    }

    public static BirFileDeclaration Apply(BirFileDeclaration root, Dictionary<string, LocalStatics> index)
    {
        if (index.Count == 0) return root;
        Walk(root);
        return root;

        void Walk(BirGraphValue node)
        {
            if (node == null || node is IBirExecutablePayload) return;
            if (node is BirCallStatic call && !call.Owner.IsPresent
                && call.OwnerType.OrDefault() is TypeNode.Fqn owner && call.Method.HasValue
                && index.TryGetValue(owner.Name, out var statics))
            {
                var method = call.Method.Value;
                var kind = call.Prop.OrDefault();
                // The call's selected declaration names the member, not its source name; a property marker selects a
                // declared accessor, never creates one.
                if (call.DeclarationId.OrDefault() is { } selected
                    && statics.Declarations.TryGetValue(selected, out var declared)
                    && (declared.Accessor || kind is not ("get" or "set")))
                {
                    if (kind is "get" or "set")
                    {
                        KotlinPropertyAccessors.PreserveCallIdentity(call, method, kind);
                        call.Prop = default;
                    }
                    call.Method = declared.Method;
                    // The complete signature is also the later overload key.
                    if (!call.Sig.HasValue && call.ArgTypes.HasValue)
                        call.Sig = call.ArgTypes.Value.Select(BirGraphValue.CopyType).ToArray();
                    call.Owner = new TypeNode.Fqn(statics.PhysicalOwner);
                    call.OwnerType = default;
                }
            }
            node.VisitChildren(Walk);
        }
    }
}
