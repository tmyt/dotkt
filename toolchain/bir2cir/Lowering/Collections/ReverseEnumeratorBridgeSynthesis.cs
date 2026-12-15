using System;
using System.Collections.Generic;
using System.Linq;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// THE REVERSE ENUMERATOR BRIDGE, stated as ordinary CIR.
//
// A Kotlin class implementing `Iterable`/`Collection`/`List`/`MutableList`/`Set`/… reaches the CLR as a type whose
// supertype graph contains one of the BCL enumerable faces (`IEnumerable<E>`, `IReadOnlyList<E>`, `IList<E>`, …).
// Every one of them obliges `IEnumerator<E> GetEnumerator()`, and the class has only Kotlin's
// `iterator(): Iterator<E>` (hasNext/next). Deciding what that Kotlin meaning becomes physically is this layer's
// job, so BOTH halves of the answer are authored here as ordinary declarations, bodies and MethodImpl descriptors:
//
//   * `dotkt$EnumeratorOverKotlinIterator<T>` — a sealed, module-internal, compiler-owned adapter class that wraps a
//     Kotlin iterator's existential carrier as a BCL `IEnumerator<T>`. Kotlin source cannot express it: `IEnumerator<T>` and the
//     non-generic `IEnumerator` each declare a `Current` slot and the two differ only in return type, which is not a
//     Kotlin overload. It is emitted ONCE PER MODULE rather than shared from the runtime stdlib, because its CLR
//     identity never appears in a signature — every use of an instance is already behind `IEnumerator<E>` — so a
//     module-private copy and a shared one are indistinguishable to every consumer.
//   * on each qualifying class, a public `GetEnumerator()` returning `IEnumerator<E>` and a private
//     `dotkt$NonGenericGetEnumerator()` returning the non-generic `IEnumerator`, each carrying the exact
//     `clrInterfaceImpls` MethodImpl descriptor of the slot it fills.
//
// ilemit consequently emits a TypeDef, its fields, its methods, their bodies and their MethodImpl rows one-to-one,
// and decides nothing: no adapter name, no layout, no qualifying-class predicate, no slot selection.
//
// Runs module-wide (a class's enumerable face can be inherited through a base declared in a sibling file) and after
// every pass that can still add such a face — in particular `ReadOnlyCollectionViewInterfaces`, which states the
// read-only sibling of a mutable face. Non-ref builds only: the reference surface keeps the Kotlin faces, so no type
// in it implements a BCL enumerable interface and nothing there is owed a `GetEnumerator`.
// General override allocation queries this protocol's slot ownership earlier, using the same provider/element
// rule and physical interface identities, so it cannot install a competing foreign-base forwarding bridge.
static partial class ReverseEnumeratorBridgeSynthesis
{
    // #68: `dotkt$…` uses Kotlin's own unspeakable `$`, so a compiler-owned name can never collide with source.
    public const string AdapterName = "dotkt$EnumeratorOverKotlinIterator";
    const string NonGenericBridgeName = "dotkt$NonGenericGetEnumerator";
    const string GetEnumeratorName = "GetEnumerator";
    // The collision-free physical spelling of the generic bridge, for the class that already declares a nullary
    // `GetEnumerator` of its own. `$` is Kotlin's own unspeakable marker, so this can never collide with source.
    const string AliasGetEnumeratorName = "dotkt$GenericGetEnumerator";

    // The Kotlin iteration protocol the adapter wraps. `Iterable<T>.iterator(): Iterator<T>` — the member NAME is
    // part of that Kotlin contract, not a guess about a physical spelling.
    const string IteratorMember = "iterator";
    const string KotlinIterator = "kotlin.collections.Iterator";

    const string IEnumeratorT = "System.Collections.Generic.IEnumerator";
    const string IEnumerableT = "System.Collections.Generic.IEnumerable";
    const string IEnumerator = "System.Collections.IEnumerator";
    const string IEnumerable = "System.Collections.IEnumerable";
    const string IDisposable = "System.IDisposable";

    // The BCL faces that oblige `IEnumerable<E>`: `IEnumerable<E>` itself and every collection interface that derives
    // from it. Keyed on the LOWERED CLR interface identity — the Kotlin collection types that reach them were already
    // consumed by the @ClrTypeAlias substitution — so the rule holds for any source that lands on such a face.
    static readonly string[] EnumerableFaces =
    {
        IEnumerableT,
        CollectionViewFaces.IReadOnlyList,
        CollectionViewFaces.IReadOnlyCollection,
        CollectionViewFaces.IList,
        CollectionViewFaces.ICollection,
        CollectionViewFaces.ISet,
    };

    // Reserve exactly the slots this pass will materialize. Earlier override allocation must not map a
    // foreign base's enumeration onto them when Kotlin's selected iterator owns the iteration protocol.
    // The comparison uses constructed physical signatures, not generated bridge names or method names alone.
    // A raw-only reservation has no generic element and owns only IEnumerable.GetEnumerator.
    public sealed record SlotReservation(TypeNode[] Elements)
    {
        internal ReservedProvider Provider { get; init; }
        public bool Owns(TypeNode.Fqn owner, string member, int arity, TypeNode[] parameters,
            TypeNode result, Func<TypeNode, TypeNode> physical, ReferenceMetadataIndex refs)
        {
            if (member != GetEnumeratorName || arity != 0 || parameters.Length != 0
                || physical(owner) is not TypeNode.Fqn face || physical(result) is not TypeNode.Fqn ret)
                return false;
            // A referenced Kotlin interface can inherit the CLR slot without declaring it. Resolve the exact
            // physical owner for this ownership query only; do not replace the general override pass's Kotlin
            // signature facts (notably a logical suspend result) with reflected physical return types.
            if (Bare(face.Name) is not (IEnumerable or IEnumerableT))
            {
                if (!ClrMemberResolution.TryResolveAliasedInterfaceSlot(null, refs, face, member, arity,
                        Array.Empty<TypeNode>(), null, face.Args ?? Array.Empty<TypeNode>(),
                        out var declarationOwner, out _, out _, out _, wantedReturn: ret)) return false;
                face = declarationOwner;
            }
            if (Bare(face.Name) == IEnumerable && face.Args is not { Length: > 0 })
                return Bare(ret.Name) == IEnumerator && ret.Args is not { Length: > 0 };
            return Bare(face.Name) == IEnumerableT && face.Args is { Length: 1 } args
                && Bare(ret.Name) == IEnumeratorT && ret.Args is { Length: 1 } retArgs
                && Elements.Any(element => ClrMemberResolution.SameInterfaceSlotType(args[0], element)
                    && ClrMemberResolution.SameInterfaceSlotType(retArgs[0], element));
        }
    }

    internal static SlotReservation ReserveSlots(SupertypeGraph.Def def,
        IReadOnlyDictionary<string, SupertypeGraph.Def> defs, ReferenceMetadataIndex refs,
        IReadOnlyDictionary<string, IBirTypeDeclaration> declarations, IDictionary<string, SlotReservation> reservations = null)
    {
        if (Plan(def, defs, refs, declarations) is not { } plan) return null;
        var slot = new SlotReservation(plan.Elements) {
            Provider = new(plan.Iterator.Owner, plan.Iterator.Local == null ? null : RuntimeMethodDefinitions.IdentityOf(plan.Iterator.Local),
                plan.Iterator.Reference, NodeType.IsNothing(plan.Iterator.SemanticReturn)),
        };
        if (reservations != null) reservations[def.Name] = slot;
        return slot;
    }

    internal sealed record ReservedProvider(TypeNode.Fqn Owner, MethodDefinitionIdentity Local, MemberBinding Reference, bool Bottom);

    static bool OverridesRawMember(BirFunctionDeclaration method, string name, ReferenceMetadataIndex refs) =>
        method.Overrides.OrEmpty().Any(edge => edge.Member.OrDefault() == name
            && edge.Owner.OrDefault() is TypeNode.Fqn { Name: IEnumerable } face && refs?.HasRawEnumerableFace(face) == true);

    // Kotlin collection aliases are terminal in the source hierarchy reader;
    // each also carries the Kotlin iteration contract. Native collection faces
    // do not establish that contract.
    static bool KotlinIterationProtocol(string name) => Bare(name) is
        "kotlin.collections.Iterable" or "kotlin.collections.MutableIterable" or
        "kotlin.collections.Collection" or "kotlin.collections.MutableCollection" or
        "kotlin.collections.List" or "kotlin.collections.MutableList" or
        "kotlin.collections.Set" or "kotlin.collections.MutableSet" or "kotlin.sequences.Sequence";

    static (IteratorProvider Iterator, TypeNode[] Elements)? Plan(SupertypeGraph.Def def,
        IReadOnlyDictionary<string, SupertypeGraph.Def> defs, ReferenceMetadataIndex refs,
        IReadOnlyDictionary<string, IBirTypeDeclaration> declarations, IReadOnlyDictionary<string, SlotReservation> reserved = null)
    {
        if (def.Kind != "class") return null;
        var reservation = reserved?.GetValueOrDefault(def.Name);
        var iterator = reservation?.Provider is { } selected
            ? ContinueProvider(def, selected, defs, refs, declarations)
            : FindIteratorProvider(def, defs, refs, declarations);
        if (iterator == null) return null;
        if (reservation != null) return (iterator, reservation.Elements);
        var elements = IterationElements(def, defs, refs, iterator, declarations[def.Name]);
        if (elements.Length != 0) return (iterator, elements);
        // A raw CLR slot has no element argument. Only a declaration overriding
        // the projected slot can replace its inherited native implementation.
        return iterator.Owner.Name == def.Name && iterator.RawOverride &&
            !declarations[def.Name].Methods.OrEmpty().Any(m => OverridesRawMember(m, GetEnumeratorName, refs))
            ? (iterator, Array.Empty<TypeNode>()) : null;
    }

    // One selected implementation can satisfy several Kotlin protocols. Preserve
    // each construction before aliases erase the distinction from native faces.
    static TypeNode[] IterationElements(SupertypeGraph.Def def, IReadOnlyDictionary<string, SupertypeGraph.Def> defs,
        ReferenceMetadataIndex refs, IteratorProvider iterator, IBirTypeDeclaration receiver)
    {
        var projection = new BirTypeLowering.PhysicalTypeContext(refs,
            localTypes: defs.Keys.ToHashSet(StringComparer.Ordinal), includeFrames: false);
        TypeNode Physical(TypeNode type) => BirTypeLowering.LowerPhysicalType(type, projection, typeArg: true);
        TypeNode Key(TypeNode type) => ClrMemberResolution.SelectedPhysicalSlotKey(type, refs, valueShape: true);
        var elements = new List<TypeNode>();
        void Add(TypeNode type)
        {
            var physical = Physical(type);
            if (!elements.Any(existing => Key(existing) == Key(physical)))
                elements.Add(physical);
        }
        var faces = SupertypeGraph.Reachable(def, defs, refs, sourceFrames: true, physicalSourceApplications: true)
            .Where(edge => edge.isInterface).Select(edge => edge.spec).ToArray();
        foreach (var face in faces)
            if (KotlinIterationProtocol(face.Name) && face.Args is { Length: 1 }) Add(face.Args[0]);

        // Override edges retain source frames and may also name a native iterator.
        // They select a body, not a physical enumeration obligation.
        if (elements.Count == 0 && faces.Any(face => face.Name == KotlinCollectionIdentitySynthesis.IterableIdentity)
            && IteratorElement(iterator.SemanticReturn, receiver, defs, refs) is { } provided)
        {
            var element = Physical(provided);
            foreach (var face in faces)
                if (face.Args is { Length: 1 } && Array.IndexOf(EnumerableFaces, Bare(face.Name)) >= 0
                    && ClrMemberResolution.SameInterfaceSlotType(Physical(face.Args[0]), element))
                    Add(face.Args[0]);
        }
        return elements.ToArray();
    }

    // Kotlin declaration facts choose the iteration protocol. The physical
    // call uses the local declaration's return or the selected CLR signature.
    sealed record IteratorProvider(TypeNode.Fqn Owner, string Name, TypeNode LocalReturn, TypeNode SemanticReturn, bool Abstract,
        bool RawOverride = false, BirFunctionDeclaration Local = null, MemberBinding Reference = null);

    static IteratorProvider ContinueProvider(SupertypeGraph.Def def, ReservedProvider selected,
        IReadOnlyDictionary<string, SupertypeGraph.Def> defs, ReferenceMetadataIndex refs,
        IReadOnlyDictionary<string, IBirTypeDeclaration> declarations)
    {
        // The type graph now has the physical frame. Resolve the construction
        // of the already-selected declaring type, never its member name.
        TypeNode.Fqn CurrentApplication()
        {
            if (selected.Local != null && selected.Owner.Name == def.Name)
                return (TypeNode.Fqn)SelfOwner(def.Name, def.Arity);
            var externalOwner = selected.Reference == null ? null : refs.SelectedReferenceMethod(selected.Reference).DeclaringType;
            var applications = SupertypeGraph.Reachable(def, defs, refs).Select(edge => edge.spec)
                .Where(type => selected.Local != null
                    ? type.DeclarationAssembly == null && type.Name == selected.Owner.Name
                    : refs.DefinitionOf(type) == externalOwner).ToArray();
            if (applications.Length == 1) return applications[0];
            // A CLR interface can occur at multiple constructions. Compare
            // the selected construction in the current physical vocabulary.
            var projection = new BirTypeLowering.PhysicalTypeContext(refs, localTypes: defs.Keys.ToHashSet(StringComparer.Ordinal));
            TypeNode[] Arguments(TypeNode.Fqn type) => (type.Args ?? []).Select(argument =>
                ClrMemberResolution.SelectedPhysicalSlotKey(BirTypeLowering.LowerPhysicalType(argument, projection, typeArg: true), refs)).ToArray();
            var expected = Arguments(selected.Owner);
            return applications.Single(application => Arguments(application).SequenceEqual(expected));
        }
        var owner = CurrentApplication();
        var current = selected.Local != null
            ? LocalProvider(owner, defs[owner.Name], declarations[owner.Name], declarations[owner.Name].Methods.OrEmpty()
                .Single(method => ReferenceEquals(method.LocalMethodDefinition, selected.Local)), refs)
            : ReferencedProvider(owner, selected.Reference, refs);
        return selected.Bottom ? current with { SemanticReturn = new TypeNode.Fqn("kotlin.Nothing") } : current;
    }

    // The frontend selected this class's `iterator()` implementation: kotc's `iteratorImplementation` fact names the
    // declaration (declared here, inherited from a class, or an interface default) by its identity. Bind that declaration
    // at its construction in the receiver's own type-parameter frame; no member is searched for by name. A construction
    // at which the selected declaration does not return an iterator (or an abstract interface member) supplies no
    // provider; two constructions that both do are ambiguous.
    static IteratorProvider FindIteratorProvider(SupertypeGraph.Def cls,
        IReadOnlyDictionary<string, SupertypeGraph.Def> defs, ReferenceMetadataIndex refs,
        IReadOnlyDictionary<string, IBirTypeDeclaration> declarations)
    {
        if (declarations.GetValueOrDefault(cls.Name) is not BirClassDefinition { IteratorImplementation.HasValue: true } declaration)
            return null;
        var selected = declaration.IteratorImplementation.Value;
        var selectedOwner = selected.Owner.OrDefault() as TypeNode.Fqn
            ?? throw new InvalidOperationException($"bir2cir: iterator implementation of '{cls.Name}' has no owner");
        var identity = selected.DeclarationId.OrDefault();
        var local = selectedOwner.DeclarationAssembly == null && defs.TryGetValue(selectedOwner.Name, out var localOwner)
            && declarations.ContainsKey(selectedOwner.Name) ? localOwner : null;
        if (local == null && (refs == null || identity == null)) return null; // an imported MethodDef is not a Kotlin body
        var id = identity ?? throw new InvalidOperationException(
            $"bir2cir: iterator implementation of '{cls.Name}' on '{selectedOwner.Name}' has no declaration identity");
        BirFunctionDeclaration method = null;
        if (local != null)
        {
            var methods = declarations[selectedOwner.Name].Methods.OrEmpty().Where(candidate => !candidate.Static.OrDefault()
                && (candidate.DeclarationId.OrDefault() ?? candidate.RoundtripDeclarationIdentity.OrDefault()?.DeclarationId.OrDefault()) == id).ToArray();
            if (methods.Length != 1)
                throw new InvalidOperationException($"bir2cir: '{selectedOwner.Name}' declares {methods.Length} methods with iterator identity '{id}'");
            method = methods[0];
            if (!method.Params.HasValue || method.Params.Value.Length != 0 || !method.Ret.HasValue) return null;
        }
        var applications = local != null && selectedOwner.Name == cls.Name
            ? new[] { (TypeNode.Fqn)SelfOwner(cls.Name, cls.Arity) }
            : SupertypeGraph.Reachable(cls, defs, refs).Select(edge => edge.spec)
                .Where(KotlinOverrideSlotBridge.InheritedOwnerMatcher(selectedOwner, refs))
                .GroupBy(SupertypeGraph.TypeKey).Select(group => group.First()).ToArray();
        var providers = new List<IteratorProvider>();
        foreach (var application in applications)
        {
            IteratorProvider provider;
            bool interfaceOwned;
            if (local != null)
            {
                if (SupertypeGraph.EffectiveArgs(application, local.Arity) == null) continue;
                provider = LocalProvider(application, local, declarations[selectedOwner.Name], method, refs);
                interfaceOwned = local.Kind == "interface";
            }
            else
            {
                if (refs.SelectedDeclaredKotlinInstanceMethod(application, id) is not { ParamCount: 0 } binding) continue;
                provider = ReferencedProvider(application, binding, refs);
                interfaceOwned = refs.IsInterfaceType(application);
            }
            if (provider.Abstract && interfaceOwned) continue;
            if (provider.RawOverride || NodeType.IsNothing(provider.SemanticReturn)
                || IteratorElement(provider.SemanticReturn, declaration, defs, refs) != null) providers.Add(provider);
        }
        if (providers.Count > 1)
            throw new InvalidOperationException($"bir2cir: '{cls.Name}' reaches its iterator owner '{selectedOwner.Name}' at {providers.Count} constructions");
        return providers.SingleOrDefault();
    }

    static IteratorProvider LocalProvider(TypeNode.Fqn owner, SupertypeGraph.Def definition, IBirTypeDeclaration declaration,
        BirFunctionDeclaration method, ReferenceMetadataIndex refs)
    {
        var args = SupertypeGraph.EffectiveArgs(owner, definition.Arity);
        var physical = SupertypeGraph.SubstOwnerTvs(method.Ret.Value, args);
        var frame = NullableRepresentationViews.TypeFacts((BirGraphValue)declaration)?.NullableFrame;
        var semantic = method.RetKotlinType.HasValue
            ? SupertypeGraph.SubstOwnerTvs(method.RetKotlinType.Value, frame?.OrdinaryArguments(args) ?? args) : physical;
        return new(owner, method.Name.Value, physical, semantic, method.Abstract.OrDefault(),
            OverridesRawMember(method, IteratorMember, refs), Local: method);
    }

    static IteratorProvider ReferencedProvider(TypeNode.Fqn owner, MemberBinding method, ReferenceMetadataIndex refs) =>
        new(owner, method.Name, null,
            method.KotlinReturnType is { } source
                ? SupertypeGraph.SubstOwnerTvs(source, refs.SourceArgumentsOfPhysicalOwner(owner))
                : SupertypeGraph.SubstOwnerTvs(method.ReturnTypeNode, owner.Args ?? []),
            method.IsAbstract, Reference: method);

    // Resolve the actual `Iterator<E>` face of the provider's declared return. The return may itself be Iterator<E>,
    // but it may equally be a non-generic primitive iterator, a user non-generic cursor, or a generic subtype whose
    // own first argument is unrelated to E. Preserve construction through every local/reference supertype edge and
    // accept exactly one E; guessing from the returned type's own arity would mis-state the adapter constructor ABI.
    static TypeNode IteratorElement(TypeNode iteratorReturn, IBirTypeDeclaration receiver,
        IReadOnlyDictionary<string, SupertypeGraph.Def> defs, ReferenceMetadataIndex refs)
    {
        var queue = new Queue<TypeNode>();
        queue.Enqueue(iteratorReturn);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var elements = new Dictionary<string, TypeNode>(StringComparer.Ordinal);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (current == null || !seen.Add(SupertypeGraph.TypeKey(current))) continue;
            // LocalProvider and ReferencedProvider have already substituted the
            // selected owner's arguments. Remaining !N slots belong to the receiver.
            if (current is TypeNode.Tv { Scope: "type" } variable)
            {
                var source = NullableRepresentationViews.TypeFacts((BirGraphValue)receiver);
                var frame = source?.NullableFrame;
                var index = frame?.PhysicalSlot(variable.I).SourceIndex ?? variable.I;
                if (source?.Bounds.GetValueOrDefault(index) is { } saved)
                {
                    var args = frame == null ? null : frame.OrdinaryArguments(((TypeNode.Fqn)SelfOwner(receiver.Name.Value, frame.PhysicalArity)).Args);
                    foreach (var bound in saved) queue.Enqueue(args == null ? bound : SupertypeGraph.SubstOwnerTvs(bound, args));
                }
                else
                {
                    var parameter = TypeParameterFrame.Declarations(receiver).ElementAt(frame?.SourcePosition(index) ?? index);
                    foreach (var bound in parameter.Constraints.OrEmpty()) queue.Enqueue(bound);
                }
                continue;
            }
            if (current is not TypeNode.Fqn spec) continue;
            var bare = Bare(spec.Name);
            if (bare == KotlinIterator && spec.Args is { Length: 1 } iteratorArgs)
            {
                elements.TryAdd(SupertypeGraph.TypeKey(iteratorArgs[0]), iteratorArgs[0]);
                continue;
            }

            if (spec.DeclarationAssembly == null && (defs.TryGetValue(spec.Name, out var def) || defs.TryGetValue(bare, out def))
                && SupertypeGraph.EffectiveArgs(spec, def.Arity) is { } localArgs)
            {
                foreach (var parent in def.Interfaces)
                    if (SupertypeGraph.SubstOwnerTvs(parent, localArgs) is TypeNode.Fqn constructed)
                        queue.Enqueue(constructed);
                if (def.Base != null
                    && SupertypeGraph.SubstOwnerTvs(def.Base, localArgs) is TypeNode.Fqn constructedBase)
                    queue.Enqueue(constructedBase);
                continue;
            }

            if (refs == null) continue;
            var referencedArgs = spec.Args ?? Array.Empty<TypeNode>();
            foreach (var (parent, _) in refs.ReferencedSupertypes(spec))
                if (SupertypeGraph.SubstOwnerTvs(parent, referencedArgs) is TypeNode.Fqn constructed)
                    queue.Enqueue(constructed);
        }
        return elements.Count == 1 ? elements.Values.Single() : null;
    }

    static string Bare(string name) => ReferenceMetadataIndex.BareOwnerFqn(name);

    // The constructed self `Owner<!0,…,!n-1>` of a generic declaration, else the bare owner: a self-call must name
    // the instantiation `this` actually has, or the callee resolves on the open definition and mismatches it.
    static TypeNode SelfOwner(string owner, int arity) =>
        arity == 0
            ? new TypeNode.Fqn(owner)
            : new TypeNode.Fqn(owner, Enumerable.Range(0, arity).Select(i => (TypeNode)new TypeNode.Tv("type", i)).ToArray());

    static TypeNode.Fqn Constructed(string name, TypeNode arg) => new(name, new[] { arg });

    static TypeNode Tv0 => new TypeNode.Tv("type", 0);
    const string NonGenericCurrentName = "dotkt$NonGenericCurrent";
}
