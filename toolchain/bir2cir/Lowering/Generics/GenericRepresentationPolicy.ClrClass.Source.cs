using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

sealed partial class GenericRepresentationPolicy
{
    void ValidateClrClassSlots(IReadOnlyList<BirFileDeclaration> roots)
    {
        var declarations = roots.SelectMany(root => root.Types.OrEmpty()).ToLookup(type => type.Name.OrDefault());
        foreach (var owner in declarations.SelectMany(group => group).OfType<BirClassDefinition>()
            .Where(type => type.ClrClassAbi.OrDefault()))
        {
            var arity = owner.TypeParams.OrEmpty().Length;
            foreach (var property in owner.Properties.OrEmpty())
                if (!OrdinarySlot(property.Type.OrDefault(), arity, nullable: false))
                {
                    var pos = owner.Pos.OrDefault();
                    var prefix = pos?.F.OrDefault() is string path
                        ? $"{path}:{pos.L.OrDefault()}:{pos.C.OrDefault()}: " : "";
                    throw new InvalidOperationException(prefix
                        + $"@ClrClass property '{property.Name.OrDefault()}' must have a supported CLR slot type");
                }
        }

        bool OrdinarySlot(TypeNode slot, int frame, bool nullable)
        {
            if (slot is TypeNode.Nullable optional) return OrdinarySlot(optional.Of, frame, nullable: true);
            if (slot is TypeNode.Oblivious flexible) return OrdinarySlot(flexible.Of, frame, nullable);
            if (slot is TypeNode.Tv parameter)
                return !nullable && parameter.Scope == "type" && parameter.I >= 0 && parameter.I < frame;
            if (slot is not TypeNode.Fqn named || named.Name is "kotlin.Unit" or "kotlin.Nothing"
                || BirTypeLowering.PrimArrayElem.ContainsKey(named.Name))
                return false;
            var args = named.Args ?? [];
            if (args.Any(arg => !OrdinarySlot(arg, frame, nullable: false))) return false;
            if (declarations[named.Name].FirstOrDefault() is { } local)
            {
                if (local.TypeParams.OrEmpty().Length != args.Length) return false;
                return UsesLocalNativeSlots(named.Name) || args.Length == 0
                    && local.Kind.OrDefault() is "class" or "interface"
                    && local.Mods.OrDefault()?.Value.OrDefault() != true;
            }
            if (ReferenceMetadataIndex.IsFoundationalValuePrimitive(named.Name)) return !nullable && args.Length == 0;
            if (_references == null || _references.IsByRefLikeFqn(named)) return false;
            var alias = _references.TryResolveClrOwner(named.Name, out var native, out _);
            // Kotlin generic binding faces can carry source-only element/owner
            // witnesses. Select an actual CLR generic declaration here instead.
            if (alias && args.Length != 0) return false;
            var physical = alias ? native : _references.ExactReflectedOwner(named.Name, args.Length);
            if (_references.ResolveNetType(physical, args.Length) is { } target)
                return !target.IsByRefLike && (!target.IsValueType || !nullable && target.IsPrimitive);
            return args.Length == 0 && _references.TryReferenceTypeShape(named, out var count, out var kind, out _, out _)
                && count == 0 && kind is "class" or "interface";
        }
    }
}
