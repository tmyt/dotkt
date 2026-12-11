using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using DotKt.Bir;

// Bind source-native member identities to their CLR representation on owning
// records. The owning adapter and scalar selection policy live in partials;
// these reflection helpers also serve actual late member/override consumers.
// Every call/read reshape retains its source result stamps. Dynamic-dispatch
// instructions do not travel onto a bound CLR slot; final member resolution
// authors the exact physical reference that ilemit emits one-to-one.
static partial class NetInteropBinding
{
    // A projected static on a generic CLR TypeDef has no enclosing type argument in Kotlin syntax, but its CIL
    // MemberRef parent must still be a TypeSpec. Close the selected exact reflected owner, rather than using a
    // name-only arity table (Task and Task<T>, for example, deliberately share the same source FQN).
    internal static TypeNode CloseStaticOwner(TypeNode ownerType, Type netType)
    {
        if (ownerType is not TypeNode.Fqn { Args: null } owner ||
            netType == null || !netType.IsGenericTypeDefinition)
            return DotKt.Bir.Lowering.BirGraphValue.CopyType(ownerType);
        var arity = netType.GetGenericArguments().Length;
        if (arity == 0) return DotKt.Bir.Lowering.BirGraphValue.CopyType(ownerType);
        return owner with { Args = Enumerable.Repeat<TypeNode>(new TypeNode.Fqn("kotlin.Any"), arity).ToArray() };
    }

    // NRT on a variable does not change the CLR signature. A nullable value
    // in the selected native owner's struct-constrained slot, however, is a
    // constructed CLR type even before the caller supplies its arguments.
    static TypeNode NormSigTv(TypeNode t, Type[] ownerParameters)
    {
        TypeNode Normalize(TypeNode node) => node switch {
            TypeNode.Oblivious o => Normalize(o.Of),
            TypeNode.Nullable { Of: TypeNode.Tv { Scope: "type" } v } when (uint)v.I < (uint)ownerParameters.Length
                && ownerParameters[v.I].IsGenericParameter && (ownerParameters[v.I].GenericParameterAttributes
                    & GenericParameterAttributes.NotNullableValueTypeConstraint) != 0
                => new TypeNode.Fqn("System.Nullable`1", new TypeNode[] { v }),
            TypeNode.Nullable n => Normalize(n.Of) is TypeNode.Tv tv ? tv : new TypeNode.Nullable(Normalize(n.Of)),
            TypeNode.Fqn { Args: { } fa } f => f with { Args = fa.Select(Normalize).ToArray() },
            TypeNode.Array a => new TypeNode.Array(Normalize(a.Elem), a.Rank, a.SzArray),
            TypeNode.ByRef b => new TypeNode.ByRef(Normalize(b.Of)),
            TypeNode.Fn fn => new TypeNode.Fn(fn.Suspend, Normalize(fn.Ret), fn.Params.Select(Normalize).ToArray(),
                fn.Recv == null ? null : Normalize(fn.Recv), fn.Clr, fn.Ctx?.Select(Normalize).ToArray()),
            _ => node,
        };
        return Normalize(t);
    }

    // Peel Nullable/Oblivious/ByRef wrappers off an owner type slot to reach the underlying .NET Fqn (name + type-args),
    // so a `List<Item>?`/`T!`/byref receiver resolves its open .NET definition.
    static TypeNode.Fqn UnwrapFqn(TypeNode t)
    {
        while (true)
            switch (t)
            {
                case TypeNode.Fqn f: return f;
                case TypeNode.Nullable nu: t = nu.Of; break;
                case TypeNode.Oblivious ob: t = ob.Of; break;
                case TypeNode.ByRef br: t = br.Of; break;
                default: return null;
            }
    }

    // True iff the resolved owner is a .NET `enum` type (#107) — its members (name/ordinal) bind to the CLR enum
    // semantics rather than the plain property-accessor path. IsEnum is available on a MetadataLoadContext type.
    static bool IsNetEnum(Type type) { try { return type.IsEnum; } catch { return false; } }

    // The .NET DEFAULT INDEXED PROPERTY's `get_`/`set_` accessor slot name (A2 step 4). kotc's old hardcode was always
    // `get_Item`/`set_Item`; reflecting the type's `DefaultMemberAttribute` (which `[IndexerName("X")]` sets) honors a
    // custom-named indexer (e.g. `get_Chars`). A declared (possibly inherited) default restricts this lookup to
    // that property's overloads, just as it restricts DLL -> KLIB operator projection.
    internal static string DefaultIndexerAccessor(Type type, bool isSet)
    {
        const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance
            | BindingFlags.Static | BindingFlags.DeclaredOnly;
        var seen = new HashSet<Type>();
        var stack = new Stack<Type>();
        stack.Push(type);
        while (stack.Count > 0)
        {
            var cur = stack.Pop();
            if (cur == null || !seen.Add(cur)) continue;
            try
            {
                var defaultMember = MetadataDeclaredMembers.DefaultMemberName(cur);
                foreach (var p in cur.GetProperties(Flags))
                {
                    if (p.GetIndexParameters().Length == 0 || defaultMember != null && p.Name != defaultMember) continue;
                    // Overloaded indexers need not expose both accessors on every overload.
                    if ((isSet ? p.SetMethod : p.GetMethod) is { } acc) return acc.Name;
                }
            }
            catch { /* metadata-load edge on a malformed member table — keep walking */ }
            Type baseType = null; try { baseType = cur.BaseType; } catch { }
            if (baseType != null) stack.Push(baseType);
            try { foreach (var i in cur.GetInterfaces()) stack.Push(i); } catch { }
        }
        return null;
    }

    // True iff the .NET type (or a base/interface) declares a method of this name (any arity), public OR protected —
    // a Kotlin class can override a PROTECTED VIRTUAL .NET member (the WinUI OnLaunched pattern: `override fun Tag()`
    // over a protected `Base.Tag`). Used by DeclarationRename's dll2klib-override slot resolution (A2 step 5) to
    // confirm a Kotlin override binds a REAL .NET method before it keeps the identity slot — dll2klib injects the
    // Kotlin method identity EQUAL to the .NET name. NonPublic covers the protected/family case.
    internal static bool DeclaresPublicMethodNamed(Type type, string name)
    {
        const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        var seen = new HashSet<Type>();
        var stack = new Stack<Type>();
        stack.Push(type);
        while (stack.Count > 0)
        {
            var cur = stack.Pop();
            if (cur == null || !seen.Add(cur)) continue;
            try { if (cur.GetMethods(Flags).Any(m => m.Name == name)) return true; }
            catch { /* metadata-load edge — keep walking */ }
            Type baseType = null; try { baseType = cur.BaseType; } catch { }
            if (baseType != null) stack.Push(baseType);
            try { foreach (var i in cur.GetInterfaces()) stack.Push(i); } catch { }
        }
        return false;
    }

    // True iff this resolved call is the owner's `Comparable<Self>.compareTo(Self)` slot. Both halves are load-bearing:
    // the reflected owner must implement IComparable with ITSELF (not merely some unrelated T), and the frontend's
    // resolved one-parameter signature must name that same owner. A sibling `compareTo(Int)` therefore remains
    // lowercase even though the class also has the PascalCase CLR self slot (#182).
    static bool IsComparableSelfCall(Type type, TypeNode.Fqn owner, IReadOnlyList<TypeNode> sig)
    {
        if (sig is not { Count: 1 } || sig[0] is not TypeNode argType
            || NormSigTv(argType, type.GetGenericArguments()) is not TypeNode.Fqn arg
            || arg != owner)
            return false;
        try
        {
            return type.GetInterfaces().Any(i =>
            {
                if (!i.IsGenericType || i.GetGenericTypeDefinition().FullName != "System.IComparable`1") return false;
                var target = i.GetGenericArguments()[0];
                if (target == type) return true;
                if (!type.IsGenericTypeDefinition || !target.IsGenericType
                    || target.GetGenericTypeDefinition() != type) return false;
                return target.GetGenericArguments().SequenceEqual(type.GetGenericArguments());
            });
        }
        catch { return false; }
    }

}
