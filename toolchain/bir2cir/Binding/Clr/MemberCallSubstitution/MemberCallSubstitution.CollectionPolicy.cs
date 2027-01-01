using System;
using System.Collections.Generic;
using System.Linq;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Compiler-owned stdlib contracts. Bind these definitions once per build;
// the selected helper identity survives inline/default body transport.
internal sealed record ProjectedCollectionSlot(string Helper, string Native, string Query, string AuthoredSlot)
{
    internal static readonly ProjectedCollectionSlot Count = new("projectedViewCountErased", "get_Count", null, null);
    internal static readonly ProjectedCollectionSlot Get = new("clrProjectedViewGet", "get_Item", null,
        "DotKt.Runtime.CompilerServices.KotlinListGetSource");
    internal static readonly ProjectedCollectionSlot Empty = new("clrProjectedViewIsEmpty", "get_Count", null,
        "DotKt.Runtime.CompilerServices.KotlinCollectionDefaultSlots");
    internal static readonly ProjectedCollectionSlot Iterator = new("clrProjectedViewIterator", "GetEnumerator", null, null);
    internal static readonly ProjectedCollectionSlot Contains = new("clrProjectedViewContains", null, "viewContains", null);
    internal static readonly ProjectedCollectionSlot ContainsAll = new("clrProjectedViewContainsAll", null, "viewContainsAll", null);
    internal static readonly ProjectedCollectionSlot IndexOf = new("clrProjectedViewIndexOf", null, "viewFindIndex", null);
    internal static readonly ProjectedCollectionSlot LastIndexOf = new("clrProjectedViewLastIndexOf", null, "viewFindIndex", null);
    internal static readonly ProjectedCollectionSlot Remove = new("clrProjectedViewRemove", null, "viewRemove", null);
    internal static readonly ProjectedCollectionSlot Add = new("clrProjectedCollAdd", null, "viewAdd", null);
    internal static readonly ProjectedCollectionSlot AddAll = new("clrProjectedCollAddAll", null, "viewAddAll", null);
    internal static readonly ProjectedCollectionSlot RemoveAll = new("clrProjectedCollRemoveAll", null, "viewRemoveAll", null);
    internal static readonly ProjectedCollectionSlot RetainAll = new("clrProjectedCollRetainAll", null, "viewRetainAll", null);
    internal static readonly ProjectedCollectionSlot Append = new("clrProjectedListAdd", "Add", "get_Count", KotlinCollectionSlotSynthesis.CollectionAddSlot);
    internal static readonly ProjectedCollectionSlot Insert = new("clrProjectedListAddAt", "Insert", null, null);
    internal static readonly ProjectedCollectionSlot Set = new("clrProjectedListSet", "set_Item", "get_Item", KotlinCollectionSlotSynthesis.ListSetSlot);
    internal static readonly ProjectedCollectionSlot RemoveAt = new("clrProjectedListRemoveAt", "RemoveAt", "get_Item", KotlinCollectionSlotSynthesis.ListRemoveAtSlot);
    internal static readonly ProjectedCollectionSlot[] All = [Count, Get, Empty, Iterator, Contains, ContainsAll, IndexOf, LastIndexOf,
        Remove, Add, AddAll, RemoveAll, RetainAll, Append, Insert, Set, RemoveAt];

    internal string Owner => this == Count ? "DotKt.Runtime.CompilerServices.StarProjectionRuntimeKt" : "kotlin.collections.ClrCollectionDefaultsKt";
    internal int Arity => this == Count ? 0 : 1;
    internal bool CollectionOperand => this == ContainsAll || this == AddAll || this == RemoveAll || this == RetainAll;
    internal bool TypedDispatcher => this == Add || this == Remove || this == Contains || CollectionOperand || this == IndexOf || this == LastIndexOf;
    internal bool HasFamily => this == Count || this == Get || this == Empty || this == Iterator || TypedDispatcher;
    internal bool HasIndex => this == Get || this == Insert || this == Set || this == RemoveAt;
    internal bool HasElement => this == Append || this == Insert || this == Set;

    internal TypeNode[] Signature()
    {
        var parameters = new List<TypeNode> { new TypeNode.Fqn("kotlin.Any"), new TypeNode.Nullable(new TypeNode.Fqn(this == Count ? "object" : "kotlin.Any")) };
        if (HasFamily) parameters.Add(new TypeNode.Fqn("kotlin.Int"));
        if (TypedDispatcher) parameters.Add(CollectionOperand
            ? new TypeNode.Fqn("kotlin.collections.Collection", [new TypeNode.Tv("method", 0)])
            : new TypeNode.Nullable(new TypeNode.Fqn("kotlin.Any")));
        if (HasIndex) parameters.Add(new TypeNode.Fqn("kotlin.Int"));
        if (HasElement) parameters.Add(new TypeNode.Tv("method", 0));
        return parameters.ToArray();
    }
}

static partial class MemberCallSubstitution
{
    // An operation selection is scalar policy, not a saved executable graph.
    // The source and physical graph owners render the same argument layout.
    internal sealed record CollectionOperationPlan(string Owner, string Method, TypeNode Element,
        TypeNode.Fqn PreferenceView = null, string NativePreference = null, int? Family = null,
        bool DefaultIndex = false, TypeNode Result = null, ProjectedCollectionSlot Direct = null);

    internal static TypeNode CollectionVariableType(TypeNode type) => type switch {
        TypeNode.Nullable value => CollectionVariableType(value.Of),
        TypeNode.Oblivious value => CollectionVariableType(value.Of), _ => type,
    };

    internal static TypeNode CollectionReceiverType(string kind, TypeNode stamp, TypeNode localType,
        TypeNode expressionType, bool allowExpressionShapes = true)
    {
        if (stamp != null) return stamp switch {
            TypeNode.Nullable value => value.Of, TypeNode.Oblivious value => value.Of, _ => stamp,
        };
        if (kind == "local") return localType;
        return allowExpressionShapes && kind is "field" or "callInstance" or "arrayGet" or "cast" ? expressionType : null;
    }

    internal static TypeNode CollectionElement(TypeNode.Fqn owner, TypeNode receiver,
        IReadOnlyDictionary<string, List<TypeNode>> constraints, ReferenceMetadataIndex refs)
    {
        var own = OwnerElemArg(owner);
        if (!IsObjType(own) || owner.Args != null) return own;
        if (receiver is TypeNode.Tv variable && constraints?.TryGetValue(variable.Scope + ":" + variable.I, out var bounds) == true)
        {
            foreach (var bound in bounds)
                if (bound is TypeNode.Fqn { Args: { Length: >= 1 } arguments } named
                    && refs.TryResolveClrOwner(named, out _, out var kind) && kind == "interface" && arguments[0] != null)
                    return arguments[0];
        }
        else if (receiver is TypeNode.Fqn named)
        {
            var element = OwnerElemArg(named);
            if (!IsObjType(element)) return element;
        }
        return ObjType;
    }

    internal static TypeNode[] MapTypeArguments(TypeNode.Fqn owner, TypeNode receiver,
        IReadOnlyDictionary<string, List<TypeNode>> constraints, ReferenceMetadataIndex refs, CollectionOperationPhase phase)
    {
        TypeNode[] OrdinaryArguments(TypeNode.Fqn map) =>
            CollectionPreferenceArguments(map.Args,
                phase == CollectionOperationPhase.Physical ? refs?.AliasOwnerFrame(map) : null, phase);
        var (key, value) = OwnerKvArgs(OrdinaryArguments(owner));
        // Only a selected map bound supplies erased positions. An unrelated
        // interface with two type arguments says nothing about this map.
        if ((IsObjType(key) || IsObjType(value)) && receiver is TypeNode.Tv
            && CollectionMapBound(receiver, constraints) is { } bound
            && refs?.TryResolveClrOwner(bound, out _, out var kind) == true && kind == "interface"
            && OrdinaryArguments(bound) is [var boundKey, var boundValue])
        {
            if (IsObjType(key) && boundKey != null) key = boundKey;
            if (IsObjType(value) && boundValue != null) value = boundValue;
        }
        return [key, value];
    }

    static bool ContainsCollectionProjection(TypeNode type) => type switch {
        TypeNode.Star or TypeNode.Projection => true,
        TypeNode.Fqn named => named.Args?.Any(ContainsCollectionProjection) == true,
        TypeNode.Nullable value => ContainsCollectionProjection(value.Of),
        TypeNode.Oblivious value => ContainsCollectionProjection(value.Of),
        TypeNode.Array value => ContainsCollectionProjection(value.Elem),
        TypeNode.ByRef value => ContainsCollectionProjection(value.Of),
        TypeNode.Ptr value => ContainsCollectionProjection(value.Of),
        TypeNode.Mod value => ContainsCollectionProjection(value.M) || ContainsCollectionProjection(value.Of),
        TypeNode.Fn value => ContainsCollectionProjection(value.Ret) || value.Params.Any(ContainsCollectionProjection)
            || value.Recv != null && ContainsCollectionProjection(value.Recv) || value.Ctx?.Any(ContainsCollectionProjection) == true,
        _ => false,
    };

    internal static bool ProjectedCollectionReceiver(TypeNode.Fqn owner, TypeNode receiver, bool projectedLocal,
        IReadOnlyDictionary<string, List<TypeNode>> constraints, ReferenceMetadataIndex refs,
        IReadOnlyList<string> sourceVariances = null)
    {
        if (ContainsCollectionProjection(owner) || refs != null
            && AliasVarianceRepresentation.RequiresErasureFromSource(owner, refs, sourceVariances)) return true;
        if (projectedLocal) return true;
        if (receiver == null) return false;
        if (StarProjectionLowering.IsNonGenericCollectionFacade(receiver)) return true;
        if (receiver is TypeNode.Fqn { Args: not null } named && ContainsCollectionProjection(named)
            && refs?.SameNominalTypeDefinition(owner, named) == true) return true;
        if (receiver is not TypeNode.Tv variable) return false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        TypeNode Core(TypeNode type) => type switch {
            TypeNode.Nullable value => Core(value.Of), TypeNode.Oblivious value => Core(value.Of), _ => type,
        };
        bool Visit(TypeNode.Tv current)
        {
            var key = current.Scope + ":" + current.I;
            if (!seen.Add(key) || constraints?.TryGetValue(key, out var bounds) != true) return false;
            foreach (var bound in bounds)
            {
                var core = Core(bound);
                if (core is TypeNode.Fqn { Args: not null } candidate
                    && candidate.Name.StartsWith("kotlin.collections.", StringComparison.Ordinal)
                    && ContainsCollectionProjection(candidate)) return true;
                if (core is TypeNode.Tv next && Visit(next)) return true;
            }
            return false;
        }
        return Visit(variable);
    }

    internal static TypeNode.Fqn CollectionMapBound(TypeNode receiver, IReadOnlyDictionary<string, List<TypeNode>> constraints)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        TypeNode.Fqn Bound(TypeNode type)
        {
            if (type is TypeNode.Nullable nullable) return Bound(nullable.Of);
            if (type is TypeNode.Oblivious oblivious) return Bound(oblivious.Of);
            if (type is TypeNode.Fqn owner && owner.Name is "kotlin.collections.Map" or "kotlin.collections.MutableMap") return owner;
            if (type is TypeNode.Tv variable && seen.Add(variable.Scope + ":" + variable.I)
                && constraints?.TryGetValue(variable.Scope + ":" + variable.I, out var bounds) == true)
                foreach (var bound in bounds) if (Bound(bound) is { } map) return map;
            return null;
        }
        return Bound(receiver);
    }

    internal const string ReadOnlyCollectionView = "System.Collections.Generic.IReadOnlyCollection`1";

    internal static TypeNode CollectionPreferenceType(TypeNode.Fqn owner, ReferenceMetadataIndex refs, string nativeOwner,
        CollectionOperationPhase phase)
    {
        var frame = phase == CollectionOperationPhase.Physical ? refs.AliasOwnerFrame(owner) : null;
        var arguments = CollectionPreferenceArguments(owner.Args, frame, phase);
        if (arguments is not [var element] || HasProjection(element)) return null;
        if (phase == CollectionOperationPhase.Physical)
            element = NullableGenericErasure.EraseArgument(element, refs.IsValueType);
        return refs.PlatformTypeNode(nativeOwner, [element]);
    }

    internal static CollectionOperationPlan SelectCollectionMutation(string member, int count, TypeNode.Fqn owner,
        TypeNode element, bool projected, TypeNode.Fqn preferred, TypeNode explicitResult)
    {
        const string helpers = "kotlin.collections.ClrCollectionDefaultsKt";
        CollectionOperationPlan Plan(string method, bool preference = false, TypeNode result = null) => new(helpers, method, element,
            preference ? preferred ?? owner : null, preference ? "System.Collections.Generic.IList`1" : null, Result: result);
        if (projected && owner.Name == "kotlin.collections.MutableList")
        {
            var slot = (member, count) switch {
                ("add", 1) => ProjectedCollectionSlot.Append,
                ("add", 2) => ProjectedCollectionSlot.Insert,
                ("set", 2) => ProjectedCollectionSlot.Set,
                ("removeAt", 1) => ProjectedCollectionSlot.RemoveAt,
                _ => null,
            };
            if (slot != null)
                return Plan(slot.Helper, true, slot.HasIndex && slot.Query != null && explicitResult is not TypeNode.Tv
                    ? explicitResult : null) with { Direct = slot };
        }
        if (owner.Name.StartsWith("kotlin.collections.", StringComparison.Ordinal) && CollectionSlotHelper(member, count, owner.Name) is { } helper)
        {
            if (projected && member == "add")
                return SelectStaticCollectionOperation(member, null, count, true, owner, element, preferred, projected: true);
            if (projected && helper == "clrListAddAllAt") helper = "clrProjectedListAddAllAt";
            return Plan(helper, helper == "clrProjectedListAddAllAt");
        }
        if (owner.Name == "kotlin.collections.MutableList" && (member, count) is ("set", 2) or ("removeAt", 1))
            return Plan(member == "set" ? "clrListSet" : "clrListRemoveAt", result: explicitResult is TypeNode.Tv ? null : explicitResult)
                with { Element = OwnerElemArg(owner) };
        return null;
    }

    internal static CollectionOperationPlan SelectStaticCollectionOperation(string member, string property, int count,
        bool hasReceiver, TypeNode.Fqn owner, TypeNode element, TypeNode.Fqn preferred, bool projected = false)
    {
        var family = owner.Name switch {
            "kotlin.collections.Collection" => 0, "kotlin.collections.Set" => 1,
            "kotlin.collections.Iterable" or "kotlin.collections.MutableIterable" => 2,
            "kotlin.collections.List" => 3, "kotlin.collections.MutableSet" => 4,
            "kotlin.collections.MutableCollection" => 5, "kotlin.collections.MutableList" => 6, _ => -1,
        };
        // List and Collection views count their mutable parent even when Kotlin inherits the
        // declaration from read-only Collection. The nominal MutableSet ABI has its own Count path.
        if (family < 0 || family >= 4 && member is not ("iterator" or "contains" or "containsAll" or "isEmpty" or "remove" or "add" or "addAll" or "removeAll" or "retainAll")
            && !(family is 5 or 6 && member == "size") && !(family == 6 && member == "get"))
            return null;
        var mutableCursor = family >= 4 || owner.Name == "kotlin.collections.MutableIterable";
        var slot = (member, count) switch {
            ("size", 0) when family != 2 && property == "get" => ProjectedCollectionSlot.Count,
            ("isEmpty", 0) when family != 2 => ProjectedCollectionSlot.Empty,
            ("get", 1) when family is 3 or 6 => ProjectedCollectionSlot.Get,
            ("iterator", 0) when !mutableCursor => ProjectedCollectionSlot.Iterator,
            ("remove", 1) when family >= 4 => ProjectedCollectionSlot.Remove,
            ("add", 1) when projected && family is 4 or 5 => ProjectedCollectionSlot.Add,
            ("addAll", 1) when family >= 4 => ProjectedCollectionSlot.AddAll,
            ("removeAll", 1) when family >= 4 => ProjectedCollectionSlot.RemoveAll,
            ("retainAll", 1) when family >= 4 => ProjectedCollectionSlot.RetainAll,
            ("contains", 1) when family != 2 => ProjectedCollectionSlot.Contains,
            ("containsAll", 1) when family != 2 => ProjectedCollectionSlot.ContainsAll,
            ("indexOf", 1) when family == 3 => ProjectedCollectionSlot.IndexOf,
            ("lastIndexOf", 1) when family == 3 => ProjectedCollectionSlot.LastIndexOf,
            _ => null,
        };
        var helper = slot?.Helper ?? ((member, count) switch {
            ("iterator", 0) when mutableCursor => "clrMutableViewIterator",
            ("listIterator", 0) when family == 3 => "clrProjectedViewListIterator",
            ("listIterator", 1) when family == 3 => "clrProjectedViewListIteratorAt",
            ("subList", 2) when family == 3 => "clrProjectedViewSubList", _ => null,
        });
        if (helper == null || !hasReceiver) return null;
        var native = family switch {
            0 => ReadOnlyCollectionView, 1 => "System.Collections.Generic.IReadOnlySet`1",
            3 => "System.Collections.Generic.IReadOnlyList`1", 4 => "System.Collections.Generic.ISet`1",
            5 => "System.Collections.Generic.ICollection`1", 6 => "System.Collections.Generic.IList`1",
            _ => "System.Collections.Generic.IEnumerable`1",
        };
        var result = member switch {
            "iterator" => new TypeNode.Fqn(mutableCursor ? "kotlin.collections.MutableIterator" : "kotlin.collections.Iterator", new[] { element }),
            "listIterator" => new TypeNode.Fqn("kotlin.collections.ListIterator", new[] { element }),
            "subList" => new TypeNode.Fqn("kotlin.collections.List", new[] { element }),
            "get" => element, "indexOf" or "lastIndexOf" or "size" => new TypeNode.Fqn("kotlin.Int"),
            _ => new TypeNode.Fqn("kotlin.Boolean"),
        };
        return new(slot?.Owner ?? "kotlin.collections.ClrCollectionDefaultsKt", helper, slot == ProjectedCollectionSlot.Count ? null : element,
            family >= 4 ? preferred ?? owner : owner, native, family, Result: result, Direct: slot);
    }

    internal static CollectionOperationPlan SelectCollectionDefault(string member, string property, int count, bool hasReceiver,
        TypeNode.Fqn owner, TypeNode element, bool projected, TypeNode.Fqn preferred)
    {
        if (SelectStaticCollectionOperation(member, property, count, hasReceiver, owner, element, preferred) is { } operation) return operation;
        const string helpers = "kotlin.collections.ClrCollectionDefaultsKt";
        CollectionOperationPlan Plan(string method, bool preference = false, bool defaultIndex = false, string helperOwner = helpers)
            => new(helperOwner, method, projected ? element : OwnerElemArg(owner),
                preference ? preferred ?? owner : null, preference ? "System.Collections.Generic.IList`1" : null, DefaultIndex: defaultIndex);
        if (projected && owner.Name == "kotlin.collections.MutableList")
        {
            var state = (member, count) switch {
                ("listIterator", 0) => "clrProjectedMutableListIterator", ("listIterator", 1) => "clrProjectedMutableListListIterator",
                ("subList", 2) => "clrProjectedMutableListSubList", _ => null,
            };
            if (state != null) return Plan(state, true);
        }
        if (member == "iterator" && count == 0)
        {
            return projected ? Plan("clrProjectedIterator")
                : Plan("iteratorOverEnumerable", helperOwner: "kotlin.collections.ClrIteratorBridgeKt");
        }
        if (member == "listIterator")
        {
            if (owner.Name == "kotlin.collections.MutableList") return Plan("clrMutableListListIterator", defaultIndex: count == 0);
            if (projected) return Plan(count == 0 ? "clrProjectedListIterator" : "clrProjectedListListIterator");
            return Plan("clrListListIterator", defaultIndex: count == 0);
        }
        if (!CollectionDefaults.TryGetValue(member, out var helper)) return null;
        if (helper == "clrListSubList" && owner.Name == "kotlin.collections.MutableList") helper = "clrMutableListSubList";
        else if (projected) helper = helper switch {
            "clrCollIsEmpty" => ProjectedIsEmptyHelper(owner.Name), "clrCollContains" => "clrProjectedCollContains",
            "clrCollContainsAll" => "clrProjectedCollContainsAll", "clrListIndexOf" => "clrProjectedListIndexOf",
            "clrListLastIndexOf" => "clrProjectedListLastIndexOf", "clrListSubList" => "clrProjectedListSubList", _ => helper,
        };
        return Plan(helper);
    }

    internal static TypeNode[] CollectionOperationTypes(CollectionOperationPlan plan)
        => plan.Direct?.Signature() ?? CollectionHelperTypes(plan.Owner, plan.Method);

}
