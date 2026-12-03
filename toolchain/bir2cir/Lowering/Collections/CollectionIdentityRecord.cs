using System;
using System.Collections.Generic;
using System.Linq;
using DotKt.Bir;

// Retain source collection types on declaration edges in the shared
// KotlinSupertypes record. A physical CLR interface need not uniquely
// identify a Kotlin collection protocol or the source generic arguments.
static partial class CollectionIdentityRecord
{
    static readonly HashSet<string> ReadonlyCollections = new(StringComparer.Ordinal)
    {
        "kotlin.collections.List",
        "kotlin.collections.Set",
        "kotlin.collections.Collection",
    };
    static bool ContainsNestedReadonly(TypeNode t) => Scan(t, typeArg: false);

    static bool Scan(TypeNode t, bool typeArg) => t switch
    {
        TypeNode.Fqn f =>
            (typeArg && ReadonlyCollections.Contains(f.Name))
            || (f.Args?.Any(a => Scan(a, typeArg: true)) ?? false),
        TypeNode.Array a => Scan(a.Elem, typeArg: false),
        TypeNode.ByRef b => Scan(b.Of, typeArg: false),
        TypeNode.Nullable n => Scan(n.Of, typeArg: false),
        // Oblivious nullability leaves the wrapped node in the same position.
        TypeNode.Oblivious ob => Scan(ob.Of, typeArg),
        TypeNode.Fn fn =>
            Scan(fn.Ret, typeArg: false)
            || fn.Params.Any(p => Scan(p, typeArg: false))
            || (fn.Recv != null && Scan(fn.Recv, typeArg: false)),
        _ => false,
    };
}
