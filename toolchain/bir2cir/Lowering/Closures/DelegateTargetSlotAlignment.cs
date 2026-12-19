using System;
using System.Collections.Generic;
using System.Linq;
using DotKt.Bir;
using DotKt.Bir.Lowering;

// A lifted method's ordinary declaration slots must match the reified delegate
// construction that consumes it. `(T?) -> String` can become Func<object,string>
// while a concrete `(Int?) -> String` remains Func<Nullable<int>,string>.
// ECMA-335 II.14.6 requires compatible ldftn parameters and returns; nullable
// value storage and object are not directly interchangeable.
//
// Source callable references reach this pass through compiler-owned static or
// closure forwarders. The authored target stays behind an ordinary call. Once
// those owned slots follow the delegate, the normal nullable use axis narrows
// incoming objects and boxes outgoing values; this pass does not redo body flow.
static partial class DelegateTargetSlotAlignment
{
    static ValueTypeOracle _isValue = _ => false;
    internal static void ResetModule() => _isValue = _ => false;
    sealed record Target(int File, BirFunctionDeclaration Method);

    // Parameter indices address the delegate vector, including an extension
    // receiver first. Accumulate requirements from every use of one target.
    sealed class Demand
    {
        public readonly HashSet<int> Params = new();
        public bool Ret;
    }

    static void Demanded(Dictionary<Target, Demand> into, Target key, TypeNode.Fn fn)
    {
        if (!into.TryGetValue(key, out var d)) into[key] = d = new Demand();
        var ps = fn.DelegateParams;
        for (var i = 0; i < ps.Length; i++) if (IsBareObject(ps[i])) d.Params.Add(i);
        if (IsBareObject(fn.Ret)) d.Ret = true;
    }

    readonly record struct AlignmentPlan(int[] Parameters, bool Return);
    static AlignmentPlan Plan(TypeNode[] parameters, TypeNode result, Demand demand)
        => new(parameters.Select((type, index) => (type, index))
            .Where(slot => demand.Params.Contains(slot.index) && slot.type != null && !IsBareObject(slot.type))
            .Select(slot => slot.index).ToArray(), demand.Ret && result != null && NeedsObjectSeam(result));

    // Delegate parameters are CONTRAVARIANT: only an object target parameter
    // accepts every object supplied by the erased delegate, so references also
    // follow. Returns are COVARIANT: references already reach object and must
    // retain their exact declaration (otherwise Func<string> construction fails).
    // Only a value / Nullable<V> / type-variable return needs the object seam.
    static readonly TypeNode ObjFqn = new TypeNode.Fqn("object");

    static bool IsBareObject(TypeNode t) => t switch
    {
        TypeNode.Nullable n => IsBareObject(n.Of),
        TypeNode.Oblivious o => IsBareObject(o.Of),
        TypeNode.Fqn { Name: "object", Args: null } => true,
        _ => false,
    };

    // The complete construction matters: a constructed CLR struct still needs
    // boxing, whereas a generic reference does not change the return rule.
    static bool NeedsObjectSeam(TypeNode t) => t switch
    {
        TypeNode.Tv => true,
        TypeNode.Nullable n => NeedsObjectSeam(n.Of),
        TypeNode.Fqn f => _isValue(f),
        _ => false,
    };
}
