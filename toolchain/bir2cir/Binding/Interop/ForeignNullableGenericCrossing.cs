using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using static ReferenceMetadataIndex;

// THE ONE SHAPE CARRIER-ARGUMENT ERASURE CANNOT MEET (#86).
//
// Kotlin's `X?` for a possibly-value `X` is `System.Object` in every reified ARGUMENT, so a Kotlin `List<Int?>` is an
// `IReadOnlyList<object>` and there is no Kotlin type whose physical form is `List<Nullable<int32>>`. A .NET API may
// nevertheless DECLARE one — `List<int?>`, `Dictionary<string, int?>`, `int?[]`, `Func<int?, string>` — and a
// resolved foreign declaration is authoritative: NullableGenericErasure does not restate what a CLR member declares.
//
// The two therefore do not meet, and neither side can be bent to the other:
//   * `List<object>` and `List<Nullable<int32>>` are unrelated INVARIANT reified generics; no `castclass` joins them
//     (one throws) and no covariance relates them, because a reified value-type argument has none.
//   * Adapting silently — copying into a fresh `List<int?>` at the call, or wrapping — would give the argument
//     different identity and different mutation semantics than the Kotlin source says it has. An adapter that
//     changes what `xs.add(1)` does to the caller's list is a wrong program, not a bridge.
//
// So the crossing is REFUSED, naming the member and the slot. That is the same discipline as the other refusals in
// this family: a program with no valid CIL lowering owes its author an actionable message rather than a silently
// different meaning. The refusal is narrow by construction — it needs a .NET member whose signature genuinely nests
// a `Nullable<V>` inside a reified argument, which the BCL surface almost never does — and a DIRECT `Nullable<V>`
// parameter or return is untouched, because a Kotlin scalar `Int?` IS a `System.Nullable<int32>` and crosses exactly.
//
// WHICH NODES ARE ASKED is the presence of a stamped .NET declaration (`resolvedMemberParams`/`resolvedMemberReturn`), not a list of node
// kinds: those keys exist on exactly the nodes ClrMemberResolution resolved, so the trigger cannot drift from the
// stamping. That reaches a bound method reference, an event accessor and an accessor-backed external field — each of
// which carries a declaration and none of which a kind list assembled by hand had included.
//
// WHICH POSITIONS COUNT is not decided here. `NullableGenericErasure.ErasureWouldMove` answers it, beside the `Erase`
// it has to agree with position for position: a delegate PARAMETER keeps a concrete `V?` in that rule, so a foreign
// `Func<int?, string>` parameter is inhabited exactly and is NOT a crossing, while a delegate RETURN, a type argument
// and an array element are. A second copy of that walk lived here and said the opposite about delegate parameters,
// which refused programs Kotlin runs.
//
// Runs on the LOWERED tree, where `resolvedMemberParams`/`ret` are the final CLR signature: earlier the same node may still be
// mid-resolution and a Kotlin-vocabulary `Nullable(Tv)` would be read as a foreign declaration it is not.
static partial class ForeignNullableGenericCrossing
{
    public static void Check(BirGraphValue root, string file) => Walk(root, file);

    // THE SAME CROSSING AT THE IMPLEMENTING POSITION. A call is not the only way to meet an uninhabitable slot: a
    // Kotlin class can DERIVE from a .NET type that declares one — `class C : ITake` for a C# `interface ITake {
    // string Take(List<int?> xs); }` — and there the crossing is in the slot the class must fill, not in anything it
    // calls. Nothing above sees it, because no node resolves against a member; the class compiled clean and died at
    // load with "Signature of the body and declaration in a method implementation do not match", or, for the
    // abstract base twin, "does not have an implementation".
    //
    // FILLING THE SLOT FROM THE REFLECTED DECLARATION IS NOT A FIX, though the reflected signature is right there to
    // copy. A method emitted with the declaration's own `List<Nullable<int32>>` parameter would still have a Kotlin
    // BODY, and that body reads its parameter as the `List<object>` Kotlin says it is — the identical pair of
    // unrelated invariant reified generics the call-side refusal exists to prevent, except silent rather than
    // load-time. Our body model has no way to state a body whose parameter type no Kotlin expression inhabits: the
    // author would be writing an override they cannot name their own argument in, so they are owed the message
    // rather than a TypeLoadException with our type's name on it.
    //
    // ASKED OF EVERY PROVENANCE. The carrier machinery that repairs erased slots reads DotKt metadata and so covers
    // only DotKt-authored supertypes; a plain BCL or third-party interface has none, which is exactly the column
    // that fell through. This asks the REFLECTED declaration, which every referenced assembly has.
    //
    // OVER THE WHOLE GRAPH, AND OVER THE WHOLE COMPILATION. `SupertypeGraph` is the same walk the override-slot
    // bridge uses, so a .NET interface reached only through another .NET interface (`class C : IDerived`, the slot
    // on `IBase`) and one reached only through a Kotlin interface declared in a sibling FILE are both reached. Only
    // a walk over every root at once can do the second, which is why this half does not run per file the way the
    // call-side sweep below does.
    //
    // The selected override carries identity; the raw nullable-erasure stash
    // does not. Retire that stash after the boundary check. The typed pending
    // declaration slots, not the raw fields, own any metadata output.
    public static void CheckImplementedSlots(IReadOnlyList<(BirFileDeclaration Root, string File)> roots,
        ReferenceMetadataIndex refs)
    {
        var defs = SupertypeGraph.CollectSource(roots.Select(r => r.Root));
        var selected = new Dictionary<string, BirGraphValue>(StringComparer.Ordinal);
        var reflectedSlots = new Dictionary<Type, Slot[]>();
        foreach (var (root, _) in roots)
            foreach (var declaration in root.Types.OrEmpty())
            {
                var type = ReadType(declaration);
                if (type.Name != null) selected[type.Name] = type.Declaration;
            }
        foreach (var (root, file) in roots)
            foreach (var declaration in root.Types.OrEmpty())
            {
                var type = ReadType(declaration);
                if (type.Name != null && ReferenceEquals(selected.GetValueOrDefault(type.Name), type.Declaration))
                    CheckTypeSlots(type, defs, refs, reflectedSlots, file);
            }
        foreach (var (root, _) in roots) DropSlotRecords(root);
    }

    static void CheckTypeSlots(TypeView type, IReadOnlyDictionary<string, SupertypeGraph.Def> defs,
        ReferenceMetadataIndex refs, Dictionary<Type, Slot[]> reflectedSlots, string file)
    {
        if (!defs.TryGetValue(type.Name, out var cls))
            return;

        // WHO IS OBLIGED TO FILL AN ABSTRACT SLOT. Only a type that must be instantiable: a Kotlin `interface KI :
        // ITake` and an `abstract class KA : BTake()` inherit the obligation without discharging it, and refusing
        // them refuses a program that has a perfectly good lowering — they emit no body at all. Their concrete
        // subclasses are asked instead, and reach the same slot through this walk.
        var mustFillAbstract = type.Kind != "interface" && !type.Abstract;

        // A declaration belongs to a specific CLR TypeDef application. Sibling
        // methods with identical names and signatures are still different slots.
        var owners = new HashSet<MetadataInterfaceOwner>();
        var interfaces = new List<MetadataInterfaceOwner>();
        MetadataInterfaceOwner nativeBase = null;
        var crossings = new List<(MetadataMethodSlot Identity, Slot Shape, string Where, TypeNode Type)>();
        foreach (var (spec, isInterface) in SupertypeGraph.Reachable(cls, defs, refs))
        {
            if (spec.DeclarationAssembly == null && defs.ContainsKey(spec.Name)) continue;
            var definition = ClrMemberResolution.ResolveOwnerType(spec, refs);
            if (definition == null) continue;
            var supArgs = spec.Args ?? Array.Empty<TypeNode>();
            var owner = refs.MetadataInterfaceRoot(definition, supArgs);
            if (!owners.Add(owner)) continue;
            if (isInterface) interfaces.Add(owner);
            else nativeBase ??= owner;
            foreach (var m in ReflectedSlots(definition, refs, reflectedSlots))
            {
                var slot = m with {
                    Params = m.Params.Select(p => SupertypeGraph.SubstOwnerTvs(p, supArgs)).ToArray(),
                    Ret = m.Ret == null ? null : SupertypeGraph.SubstOwnerTvs(m.Ret, supArgs),
                };
                if (Crossing(slot) is { } crossing)
                    crossings.Add((new(owner, m.Declaration), slot, crossing.Where, crossing.Type));
            }
        }

        foreach (var (identity, slot, where, positionType) in crossings)
        {
            if (!(mustFillAbstract && !refs.NativeSlotHasBody(identity, nativeBase, interfaces))
                && !Declares(type.Methods, identity, refs)) continue;
            throw RefuseSlot(file, type.Name ?? "<type>", slot.Owner, slot.Name, where, positionType);
        }
    }

    sealed record Slot
    {
        public MethodInfo Declaration;
        public string Name;
        public string Owner;
        public TypeNode[] Params;
        public TypeNode Ret;
        public bool SuspendResult;
    }

    // Cache slots on the selected open TypeDef in this reference universe.
    // Several deriving types can share it; same-name definitions cannot.
    //
    // EVERY VIRTUAL MEMBER IS A SLOT, accessors included — a C# `List<int?> Items { get; }` is a virtual `get_Items`
    // carrying IsSpecialName, and so are `add_E`/`remove_E` for an event and `get_Item` for an indexer. Skipping
    // special names left a Kotlin property override emitting the mismatched slot and dying at load exactly as a
    // method override did, and the same is true of the other two.
    //
    // Each edge exposes only its own declarations. Inherited methods are read
    // separately in their own owner frame by the supertype walk.
    static Slot[] ReflectedSlots(Type open, ReferenceMetadataIndex refs, Dictionary<Type, Slot[]> cache)
    {
        if (cache.TryGetValue(open, out var cached)) return cached;
        var result = new List<Slot>();
        MethodInfo[] members;
        try { members = open.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly); }
        catch (NotSupportedException) { return cache[open] = []; }
        foreach (var m in members)
        {
            if (!m.IsVirtual || refs.IsReabstractingNativeInterfaceBody(m)) continue;
            try
            {
                result.Add(new Slot
                {
                    Declaration = m,
                    Name = m.Name,
                    Owner = DeclaringName(m, refs) ?? open.FullName,
                    Params = m.GetParameters().Select(p => ClrDeclarationMatching.MemberSigOf(refs, p.ParameterType)).ToArray(),
                    Ret = m.ReturnType == typeof(void) ? null : ClrDeclarationMatching.MemberSigOf(refs, m.ReturnType),
                    SuspendResult = refs.HasLogicalSuspendResult(m),
                });
            }
            catch (Exception e) when (e is NotSupportedException or TypeLoadException or FileNotFoundException) { }
        }
        return cache[open] = result.ToArray();
    }

    static string DeclaringName(MethodInfo m, ReferenceMetadataIndex refs)
    {
        try
        {
            return m.DeclaringType != null
                   && ClrDeclarationMatching.MemberSigOf(refs, m.DeclaringType) is TypeNode.Fqn f
                ? f.Name : null;
        }
        catch (Exception e) when (e is NotSupportedException or TypeLoadException or FileNotFoundException)
        {
            return null;
        }
    }

    // The first position of this slot the erasure moves, if any — the one the message names.
    static (string Where, TypeNode Type)? Crossing(Slot slot)
    {
        for (var i = 0; i < slot.Params.Length; i++)
            if (NullableGenericErasure.ErasureWouldMove(slot.Params[i]))
                return ("parameter " + i, slot.Params[i]);
        // A trusted suspend MethodDef wraps its result in Task as compiler ABI. The result remains a Kotlin
        // return slot, not a Kotlin-authored generic argument; nullable values are representable in that slot.
        var result = slot.SuspendResult && slot.Ret is TypeNode.Fqn
            { Name: "System.Threading.Tasks.Task" or "System.Threading.Tasks.Task`1", Args.Length: 1 } task
                ? task.Args[0] : slot.Ret;
        if (result != null && NullableGenericErasure.ErasureWouldMove(result)) return ("return", result);
        return null;
    }

    // Only a body whose recorded override or final MethodImpl names this
    // declaration can make an already-occupied native slot this type's problem.
    static bool Declares(IReadOnlyList<BirFunctionDeclaration> methods, MetadataMethodSlot selected, ReferenceMetadataIndex refs)
    {
        foreach (var method in methods)
        {
            if (method.Static.OrDefault() || method.Abstract.OrDefault()
                || method.Body.OrDefault() is not { Length: > 0 }) continue;
            if (method.ClrInterfaceImpls.OrEmpty().Any(impl => impl.SelectedInterfaceDeclaration is { } target
                && target.Method.Module == selected.Method.Module && target.Method.MetadataToken == selected.Method.MetadataToken
                && MatchingOwner(target.Owner, selected, refs))) return true;
            var exact = method.ClrInterfaceImpls.OrEmpty().Concat(method.ClrBaseImpls.OrEmpty())
                .Select(impl => impl.MemberRef.OrDefault()).Prepend(method.ClrOverrideRef.OrDefault());
            if (exact.Any(reference => reference != null && ExplicitlyOverrides(reference, selected, refs))) return true;
            if (method.SelectedNativeOverrides is { } overrides && overrides.Any(edge =>
                edge.Member == selected.Method.Name && MatchingOwner(edge.Owner, selected, refs)
                && refs.MatchesNativeMethod(selected.Method, edge.Key))) return true;
        }
        return false;
    }

    static bool MatchingOwner(TypeNode type, MetadataMethodSlot slot, ReferenceMetadataIndex refs) =>
        type is TypeNode.Fqn owner && ClrMemberResolution.ResolveOwnerType(owner, refs) == slot.Owner.Definition
        && refs.MetadataInterfaceRoot(slot.Owner.Definition, owner.Args ?? []).Equals(slot.Owner);

    static bool ExplicitlyOverrides(BirMemberReference reference, MetadataMethodSlot slot, ReferenceMetadataIndex refs)
    {
        if (reference.Name.OrDefault() != slot.Method.Name || reference.GenericArity.OrDefault() != slot.Method.GetGenericArguments().Length
            || reference.DeclaringType.OrDefault() is not TypeNode.Fqn owner
            || !MatchingOwner(owner with { Assembly = reference.Assembly.OrDefault() ?? owner.Assembly }, slot, refs)) return false;
        return refs.IsSelectedNativeSlotSignature(reference, slot.Method);
    }

    static InvalidOperationException RefuseSlot(string file, string type, string owner, string member, string slot,
        TypeNode t)
        => new(
            $"bir2cir: {file}: '{type}' derives from '{owner}', whose member '{member}' declares '{Render(t)}' at its "
            + $"{slot} — a slot NO Kotlin expression inhabits. A nullable value type inside a generic argument, an "
            + "array element or a delegate return is System.Object in Kotlin; the Kotlin physical image is '"
            + Render(NullableGenericErasure.ErasedLoweredSlot(t)) + "', and it and the declared type are unrelated "
            + "CLR types that no conversion relates. Emitting the declaration's own "
            + "signature would not help: no Kotlin type states that position, so the body could not name the value "
            + "it is handed and the mismatch would move from load time into the body. Change the .NET surface "
            + "(a slot whose argument is object-typed, or whose element is not a nullable value type), or implement "
            + "this interface on the .NET side.");


    static void Walk(BirGraphValue node, string file)
    {
        // Presence of the selected declaration, not the operation's kind,
        // triggers the crossing check. Keep the producer's saved return until
        // this read; the caller's result and memberRef are not replacements.
        if (ForeignDeclarationFacts.Read(node) is { } declaration
            && (declaration.MemberRef != null || declaration.DeclaredReturn != null)) CheckCall(node, declaration, file);
        ForeignDeclarationFacts.ClearDeclaredReturn(node);
        node.VisitChildren(child => Walk(child, file));
    }


    /// <summary>
    /// A reference spells a value type's nullability the way METADATA does — `System.Nullable`1&lt;V&gt;` — while the
    /// erasure question is asked of the document's `nullable` wrapper. Same fact, two vocabularies; this is where
    /// they meet, so this is where the bridge belongs rather than inside the erasure rule.
    /// </summary>
    static TypeNode AsDocumentNullable(TypeNode t) => t switch
    {
        TypeNode.Fqn { Args: { Length: 1 } a } f when IsNullableName(f.Name) =>
            new TypeNode.Nullable(AsDocumentNullable(a[0])),
        // A lowered function type read back as its delegate. The document calls it `fn`, and the erasure rule is
        // positional: a function type's parameters and return are method slots, an ordinary generic's arguments
        // are storage. Restoring the shape is what keeps the question the same one `resolvedMemberParams` used to ask.
        TypeNode.Fqn { Args: { Length: > 0 } fa } f when BirTypeLowering.IsLoweredFunctionType(StripArity(f.Name)) =>
            // An Action has no return: every argument is a parameter. A Func's last argument is its return.
            StripArity(f.Name).EndsWith("Action", StringComparison.Ordinal)
                ? new TypeNode.Fn(false, UnitReturn, fa.Select(AsDocumentNullable).ToArray())
                : new TypeNode.Fn(false, AsDocumentNullable(fa[^1]),
                    fa.Take(fa.Length - 1).Select(AsDocumentNullable).ToArray()),
        TypeNode.Fqn { Args: not null } f =>
            f with { Args = f.Args.Select(AsDocumentNullable).ToArray() },
        TypeNode.Array arr => arr.SzArray
            ? new TypeNode.Array(AsDocumentNullable(arr.Elem))
            : TypeNode.Array.General(AsDocumentNullable(arr.Elem), arr.Rank),
        TypeNode.ByRef b => new TypeNode.ByRef(AsDocumentNullable(b.Of)),
        _ => t,
    };

    static readonly TypeNode UnitReturn = new TypeNode.Fqn("kotlin.Unit");

    static string StripArity(string s) { var i = s.IndexOf('`'); return i >= 0 ? s[..i] : s; }

    static bool IsNullableName(string name) =>
        name is "System.Nullable" or "System.Nullable`1";

    static void CheckCall(BirGraphValue node, ForeignDeclarationFacts declaration, string file)
    {
        // The parameter vector comes off the resolved reference — the declaration's own, which is the whole point:
        // the node's argument types are the caller's Kotlin view and would hide the crossing.
        if (declaration.MemberRef?.ParameterTypes.OrDefault() is { } parameters)
            CheckParameters(parameters, file, declaration.Owner, declaration.Member, TypedPhysicalValueCoercion.Arguments(node));
        // The RETURN is read off the stamped FOREIGN declaration, never off the node's own `ret`: that one is the
        // caller's Kotlin view and has already been erased as a Kotlin slot, so it says `List<object>` for a member
        // declaring `List<int?>` and the crossing would be invisible.
        if (declaration.DeclaredReturn is TypeNode ret
            && NullableGenericErasure.ErasureWouldMove(ret)
            && !(BottomCollectionNativeViews.TryNullableTarget(ret, out _)
                && BottomCollectionNativeViews.SameView(ret, node.OpaqueCollectionResult)))
            throw Refuse(file, declaration.Owner, declaration.Member, "return", ret);
    }

    // One declaration-parameter policy for the DOM member lane and owning
    // applied-attribute constructors resolved after that lane has completed.
    internal static void CheckParameters(IReadOnlyList<TypeNode> parameters, string file, string owner, string member,
        IReadOnlyList<IBirExpression> arguments = null)
    {
        for (var index = 0; index < parameters.Count; index++)
            if (parameters[index] is { } parameter)
            {
                var documentType = AsDocumentNullable(parameter);
                if (NullableGenericErasure.ErasureWouldMove(documentType)
                    && !(BottomCollectionNativeViews.TryNullableTarget(parameters[index], out _)
                        && arguments?.Count == parameters.Count && arguments[index] is BirGraphValue value
                        && BottomCollectionNativeViews.SameView(value.ExportedCollectionView, parameters[index])))
                    throw Refuse(file, owner, member, "parameter " + index, documentType);
            }
    }

    // WHAT THE MESSAGE MAY OFFER is only what actually works. Constructing the .NET type by hand does NOT: a Kotlin
    // `System.Collections.Generic.List<Int?>()` erases its own argument the same way and builds a `List<object>`, so
    // there is no expression in the language whose physical type is `List<Nullable<Int32>>`. Naming that as a remedy
    // sends the author around a loop that ends where it started, so the refusal names the two things that do move:
    // a different .NET surface, or keeping the value on the .NET side of the boundary.
    static InvalidOperationException Refuse(string file, string owner, string member, string slot, TypeNode t)
        => new(
            $"bir2cir: {file}: the .NET member '{owner}.{member}' declares '{Render(t)}' at its {slot}, which NO "
            + "Kotlin expression inhabits. A nullable value type inside a generic argument, an array element or a "
            + "delegate return is System.Object in Kotlin; the Kotlin physical image is '"
            + Render(NullableGenericErasure.ErasedLoweredSlot(t)) + "', and it and the declared type are unrelated "
            + "CLR types that no conversion relates. Constructing the .NET type from Kotlin erases its argument "
            + "the same way. "
            + "Change the .NET surface (an overload whose argument is object-typed, or whose element is not a "
            + "nullable value type), or build and pass the value entirely on the .NET side.");


    static string Render(TypeNode t) => t switch
    {
        TypeNode.Nullable n => "System.Nullable<" + Render(n.Of) + ">",
        TypeNode.Oblivious o => Render(o.Of),
        TypeNode.Array a => Render(a.Elem) + ArraySuffix(a),
        TypeNode.ByRef b => "ref " + Render(b.Of),
        TypeNode.Fqn { Args: { } args } fa => DisplayName(fa.Name) + "<" + string.Join(", ", args.Select(Render)) + ">",
        TypeNode.Fqn f => DisplayName(f.Name),
        TypeNode.Tv tv => (tv.Scope == "method" ? "!!" : "!") + tv.I,
        TypeNode.Fn fn => "(" + string.Join(", ", fn.Params.Select(Render)) + ") -> " + Render(fn.Ret),
        _ => t.ToString(),
    };

    static string ArraySuffix(TypeNode.Array a) => a.SzArray
        ? "[]"
        : a.Rank == 1 ? "[*]" : "[" + new string(',', a.Rank - 1) + "]";

    // Metadata arity is identity, but the diagnostic already prints the closed argument list. Keep the human-facing
    // spelling consistent between memberRef (`List`1`) and document (`List`) sources, including nested segments.
    static string DisplayName(string name)
    {
        var result = new StringBuilder(name.Length);
        for (var i = 0; i < name.Length; i++)
        {
            if (name[i] == '`')
            {
                while (i + 1 < name.Length && char.IsDigit(name[i + 1])) i++;
                continue;
            }
            result.Append(name[i]);
        }
        return result.ToString();
    }

}
