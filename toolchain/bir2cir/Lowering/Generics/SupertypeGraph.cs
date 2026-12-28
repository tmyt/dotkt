using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// ONE TRANSITIVE SUPERTYPE WALK, SHARED BY EVERY PASS THAT ASKS "WHAT DOES THIS TYPE INHERIT?".
//
// Two passes need the same graph and would answer differently if each walked its own. `KotlinOverrideSlotBridge`
// walks it to find the slots an erased override must fill; `ForeignNullableGenericCrossing` walks it to find the
// slots a .NET supertype declares that no Kotlin body can fill. A second copy of the walk is not a duplication of
// convenience — the first round of this work had one, it saw only DIRECT supertypes, and a class deriving from a
// .NET interface that merely EXTENDED the declaring one compiled clean and died at load. So the walk lives here
// once, and a pass that needs it asks rather than reimplements.
//
// The graph spans BOTH provenances, because a chain crosses freely between them: a Kotlin `interface KI : ITake`
// declared in this compilation is a hop on the way to a .NET declaration, and a referenced `IDerived : IBase` is a
// hop on the way to another referenced one. A LOCAL type answers from its own BIR declaration; a REFERENCED one
// answers from `ReferenceMetadataIndex.ReferencedSupertypes`, which reads the reflected shape (`GetInterfaces()`,
// already transitive, plus the direct base) of the producing assembly.
//
// Every supertype is yielded as a CONSTRUCTED spec in the STARTING type's own type-parameter frame: each hop
// substitutes the declared supertype arguments, so `class C : Derived<Int>` where `Derived<T> : Sink<T>` reaches
// `Sink<Int>` and not `Sink<T>`. A MethodImpl names the type that DECLARES the slot, so that framing is what makes
// the descriptor resolvable; a pass that only needs the NAME simply ignores the arguments.
static class SupertypeGraph
{
    // A type DECLARED IN THIS COMPILATION, indexed by its BIR name. Collect supplies
    // live Node/Methods for mutable DOM consumers; CollectSource supplies only the
    // typed declaration shape used by source reachability, with no DOM pointers.
    public sealed class Def
    {
        public string Name;
        public string Kind;
        public int Arity;
        public TypeNode.Fqn Base;
        public TypeNode.Fqn[] Interfaces = Array.Empty<TypeNode.Fqn>();
        public JsonObject Node;
        public JsonArray Methods;
    }

    // Every type declared across the given roots, nested types included. Later roots win on a name collision, which
    // cannot happen in a well-formed compilation and is not a decision this walk gets to make.
    public static Dictionary<string, Def> Collect(IEnumerable<JsonNode> roots)
    {
        var result = new Dictionary<string, Def>(StringComparer.Ordinal);
        foreach (var root in roots) CollectFrom(root, result);
        return result;
    }

    // Reachability needs only the declaration-owned type shape, not mutable
    // declaration addresses. This reader leaves Node/Methods unset.
    internal static Dictionary<string, Def> CollectSource(IEnumerable<BirFileDeclaration> roots)
    {
        var result = new Dictionary<string, Def>(StringComparer.Ordinal);
        foreach (var declaration in roots.SelectMany(root => root.Types.OrEmpty()))
        {
            var (name, kind, arity, baseType, interfaces) = declaration switch {
                BirClassDefinition type => (type.Name.OrDefault(), type.Kind.OrDefault(),
                    type.CapturedTypeParams.OrEmpty().Length + type.TypeParams.OrEmpty().Length,
                    type.Base.OrDefault(), type.Interfaces.OrEmpty()),
                BirInterfaceDefinition type => (type.Name.OrDefault(), type.Kind.OrDefault(),
                    type.CapturedTypeParams.OrEmpty().Length + type.TypeParams.OrEmpty().Length,
                    type.Base.OrDefault(), type.Interfaces.OrEmpty()),
                BirEnumDefinition type => (type.Name.OrDefault(), type.Kind.OrDefault(),
                    type.CapturedTypeParams.OrEmpty().Length + type.TypeParams.OrEmpty().Length,
                    type.Base.OrDefault(), type.Interfaces.OrEmpty()),
                _ => throw new InvalidOperationException("Unaccounted source hierarchy owner: " + declaration.GetType().Name),
            };
            if (name != null) result[name] = new Def { Name = name, Kind = kind, Arity = arity,
                Base = BirGraphValue.CopyType(baseType) as TypeNode.Fqn,
                Interfaces = interfaces.OfType<TypeNode.Fqn>()
                    .Select(edge => (TypeNode.Fqn)BirGraphValue.CopyType(edge)).ToArray() };
        }
        return result;
    }

    // A Kotlin SAM implements a single direct interface. Record the pair in the
    // admitted owner's frame, not under the pre-inline recipe's name.
    internal static void AdmitSyntheticSlotOwner(BirClassDefinition type, Dictionary<string, Def> hierarchy,
        NullableEdgeProjections projections)
    {
        if (type.Interfaces.OrEmpty() is not [TypeNode.Fqn physical]) return;
        var facts = type.KotlinSupertypesPre.OrDefault();
        // Both the selected override and the authored supertype use source
        // indices. Only the reached interface has physical companion slots.
        var source = facts?.Interfaces is [TypeNode.Fqn original] ? original : physical;
        var name = type.Name.Value;
        if (!hierarchy.TryAdd(name, new Def { Name = name, Kind = type.Kind.OrDefault(),
            Arity = type.TypeParams.OrEmpty().Length, Interfaces = [source] })) return;
        if (projections.Physical(name, source) != physical) projections.Record(name, source, physical);
    }

    static void CollectFrom(JsonNode node, Dictionary<string, Def> result)
    {
        if (node is not JsonObject obj || obj["types"] is not JsonArray types) return;
        foreach (var type in types.OfType<JsonObject>())
        {
            if (Str(type["name"]) is not string name) continue;
            result[name] = new Def
            {
                Name = name,
                Kind = Str(type["kind"]),
                Arity = TypeParameterFrame.Count(type),
                Base = TypeJson.Read(type["base"]) as TypeNode.Fqn,
                Interfaces = (type["interfaces"] as JsonArray)?.Select(TypeJson.Read)
                    .OfType<TypeNode.Fqn>().ToArray() ?? Array.Empty<TypeNode.Fqn>(),
                Node = type,
                Methods = type["methods"] as JsonArray ?? new JsonArray(),
            };
            CollectFrom(type, result);
        }
    }

    // Every supertype this type reaches, as a CONSTRUCTED spec in its own type-parameter frame: the interface graph
    // (transitively, so a base interface's redeclared slot is reached) and the base-class chain. Bounded by a visited
    // set keyed on the constructed spec, so cyclic or repeated metadata terminates.
    public static IEnumerable<(TypeNode.Fqn spec, bool isInterface)> Reachable(Def cls,
        IReadOnlyDictionary<string, Def> defs, ReferenceMetadataIndex refs, bool sourceFrames = false,
        bool physicalSourceApplications = false, bool linkedDefinitions = false, InnerApplicationOrder sourceOrder = null,
        bool includeInterfaces = true)
    {
        var queue = new Queue<(TypeNode.Fqn, bool, bool)>();
        if (includeInterfaces)
            foreach (var i in cls.Interfaces) queue.Enqueue((i, true, physicalSourceApplications));
        if (cls.Base != null) queue.Enqueue((cls.Base, false, physicalSourceApplications));
        foreach (var edge in Walk(queue, defs, refs, sourceFrames, linkedDefinitions, sourceOrder, includeInterfaces)) yield return edge;
    }

    internal static bool SameLocalApplication(TypeNode selected, TypeNode.Fqn application) =>
        application.DeclarationAssembly == null && selected is TypeNode.Fqn { DeclarationAssembly: null } local
        && local.Name == application.Name && (local.Args ?? []).SequenceEqual(application.Args ?? []);

    internal static bool SelectsLocalMethodSlot(BirOverride edge, string identity, TypeNode.Fqn application,
        Func<TypeNode, TypeNode, bool> projectedApplication = null)
        => identity != null && (edge.PhysicalDeclarationId.OrDefault() ?? edge.DeclarationId.OrDefault()) == identity
            && SelectsLocalApplication(edge, application, projectedApplication);

    internal static bool SelectsLocalApplication(BirOverride edge, TypeNode.Fqn application,
        Func<TypeNode, TypeNode, bool> projectedApplication)
    {
        if (edge.Owner.OrDefault() is not TypeNode.Fqn { DeclarationAssembly: null } owner
            || application.DeclarationAssembly != null || owner.Name != application.Name) return false;
        var selected = edge.SourceOverrideApplication ?? owner;
        return SameLocalApplication(selected, application) || projectedApplication?.Invoke(selected, application) == true;
    }

    // The establishing lowering records the actual projection of each changed
    // direct edge. Consumers must not reapply erasure to a closed ancestor.
    internal sealed class NullableEdgeProjections(InnerApplicationOrder sourceOrder = null)
    {
        readonly Dictionary<(string Owner, TypeNode.Fqn Source), TypeNode.Fqn> edges = new();
        internal InnerApplicationOrder SourceOrder { get; } = sourceOrder;
        internal bool IsEmpty => edges.Count == 0;
        internal void Record(string owner, TypeNode.Fqn source, TypeNode.Fqn physical) => edges.Add((owner, source), physical);
        internal TypeNode.Fqn Physical(string owner, TypeNode.Fqn source) => edges.GetValueOrDefault((owner, source), source);

        // A later representation pass can rewrite an edge already expanded by the first.
        internal NullableEdgeProjections Then(NullableEdgeProjections next)
        {
            if (IsEmpty && SourceOrder == null) return next;
            if (next.IsEmpty) return this;
            var result = new NullableEdgeProjections(SourceOrder ?? next.SourceOrder);
            foreach (var (edge, physical) in next.edges) result.edges.Add(edge, physical);
            foreach (var (edge, physical) in edges) result.edges[edge] = next.Physical(edge.Owner, physical);
            return result;
        }
    }

    internal static Func<TypeNode, TypeNode, bool> SelectedNullableInterfaceProjection(string name,
        IReadOnlyDictionary<string, Def> hierarchy, ReferenceMetadataIndex references, NullableEdgeProjections projections,
        Func<TypeNode, TypeNode> key, IReadOnlyDictionary<string, Def> physicalHierarchy = null,
        bool includeBaseClasses = false, InnerApplicationOrder physicalOwnFirstOrder = null,
        Func<TypeNode, TypeNode> sourceKey = null)
    {
        if (projections is not { IsEmpty: false } || hierarchy?.GetValueOrDefault(name) is not { } authored) return null;
        HashSet<(TypeNode Source, TypeNode Physical)> projected = null;
        sourceKey ??= key;
        return (source, physical) =>
        {
            projected ??= NullableProjectedSupertypes(authored, hierarchy, references, projections, physicalHierarchy,
                    includeBaseClasses, physicalOwnFirstOrder)
                .Select(pair => (sourceKey(pair.Source), key(pair.Physical))).ToHashSet();
            return projected.Contains((sourceKey(source), key(physical)));
        };
    }

    // Follow the same path through both graphs. Referenced Kotlin edges
    // carry their own declaration-relative source and physical frames.
    static IEnumerable<(TypeNode.Fqn Source, TypeNode.Fqn Physical)> NullableProjectedSupertypes(
        Def owner, IReadOnlyDictionary<string, Def> authored, ReferenceMetadataIndex refs, NullableEdgeProjections projections,
        IReadOnlyDictionary<string, Def> physicalHierarchy, bool includeBaseClasses, InnerApplicationOrder physicalOwnFirstOrder)
    {
        var queue = new Queue<(TypeNode.Fqn Source, TypeNode.Fqn Physical, bool Interface)>();
        var seen = new HashSet<(TypeNode.Fqn, TypeNode.Fqn, bool)>();
        void Follow(TypeNode.Fqn edge, bool isInterface, TypeNode[] fromSource, TypeNode[] fromPhysical, string localOwner = null)
        {
            var physical = localOwner != null ? projections.Physical(localOwner, edge) : edge;
            queue.Enqueue(((TypeNode.Fqn)SubstOwnerTvs(edge, fromSource),
                (TypeNode.Fqn)SubstOwnerTvs(physical, fromPhysical), isInterface));
        }
        void Local(Def definition, TypeNode[] fromSource, TypeNode[] fromPhysical)
        {
            foreach (var edge in definition.Interfaces) Follow(edge, true, fromSource, fromPhysical, definition.Name);
            if (definition.Base != null) Follow(definition.Base, false, fromSource, fromPhysical, definition.Name);
        }
        int PhysicalArity(Def declaration) => physicalHierarchy?.GetValueOrDefault(declaration.Name)?.Arity ?? declaration.Arity;
        static TypeNode[] OpenFrame(int arity) => Enumerable.Range(0, arity).Select(index => (TypeNode)new TypeNode.Tv("type", index)).ToArray();
        Local(owner, OpenFrame(owner.Arity), OpenFrame(PhysicalArity(owner)));
        while (queue.TryDequeue(out var entry))
        {
            var (source, physical, isInterface) = entry;
            if (!seen.Add(entry)) continue;
            if ((isInterface || includeBaseClasses) && source != physical) yield return (source, physical);
            // A source application retains Kotlin's own-first arguments; the
            // next declaration indexes its enclosing parameters first. Keep
            // the original application on the edge and reorder only substitution.
            var sourceFrame = projections.SourceOrder == null ? source
                : source with { Args = projections.SourceOrder.DeclarationArguments(source) };
            var physicalFrame = physicalOwnFirstOrder == null ? physical
                : physical with { Args = physicalOwnFirstOrder.DeclarationArguments(physical) };
            if (source.DeclarationAssembly == null && authored.TryGetValue(source.Name, out var local))
            {
                var fromSource = EffectiveArgs(sourceFrame, local.Arity);
                var fromPhysical = EffectiveArgs(physicalFrame, PhysicalArity(local));
                if (fromSource != null && fromPhysical != null) Local(local, fromSource, fromPhysical);
                continue;
            }
            // A referenced Kotlin declaration can have additional physical slots.
            // Substitute each side of the same declared edge in its own frame.
            if (physicalHierarchy != null && source.KotlinAssembly != null &&
                refs.TryReferenceSourceTypeShape(source, out _, out _, out _, (from, to, parentIsInterface) =>
                    queue.Enqueue(((TypeNode.Fqn)SubstOwnerTvs(from, sourceFrame.Args ?? []),
                        (TypeNode.Fqn)SubstOwnerTvs(to, physicalFrame.Args ?? []), parentIsInterface))))
                continue;
            foreach (var (parent, parentIsInterface) in refs.ReferencedSupertypes(source))
                Follow(parent, parentIsInterface, sourceFrame.Args ?? [], physicalFrame.Args ?? []);
        }
    }

    internal static TypeNode.Fqn[] SelectedOverrideOwners(Def owner, IReadOnlyDictionary<string, Def> hierarchy, ReferenceMetadataIndex refs,
        IReadOnlyList<(string Id, TypeNode.Fqn Owner)> selections, string id, string declaringOwner, System.Reflection.MethodInfo reference)
    {
        // The selected MethodDef identifies the TypeDef across reference spellings;
        // the Kotlin override edge distinguishes applications of that declaration.
        // Reachable edges resolve in the reference universe. The shipped twin
        // owns the physical proof rows, not the identity of this metadata edge.
        var definition = reference?.DeclaringType;
        bool Declares(TypeNode.Fqn s) => definition == null ? s.DeclarationAssembly == null && s.Name == declaringOwner :
            (s.DeclarationAssembly != null || !hierarchy.ContainsKey(s.Name))
                && ClrMemberResolution.ResolveOwnerType(s, refs) == definition;
        var candidates = Reachable(owner, hierarchy, refs).Select(e => e.spec).Where(Declares)
            .Select(s => s with { Name = declaringOwner }).Distinct().ToArray();
        if (candidates.Length == 1) return candidates;
        var selected = (selections ?? []).Where(e => e.Id == id && Declares(e.Owner))
            .Select(e => e.Owner with { Name = declaringOwner }).Distinct().ToArray();
        if (selected.Length == 0 || selected.Any(s => !candidates.Contains(s)))
            throw new InvalidOperationException($"Selected override of '{declaringOwner}' has no matching constructed supertype on '{owner.Name}'");
        return selected;
    }

    public static IEnumerable<(TypeNode.Fqn spec, bool isInterface)> ReachableFromClass(TypeNode.Fqn construction,
        IReadOnlyDictionary<string, Def> defs, ReferenceMetadataIndex refs)
    {
        var queue = new Queue<(TypeNode.Fqn, bool, bool)>();
        queue.Enqueue((construction, false, false));
        foreach (var edge in Walk(queue, defs, refs, sourceFrames: false)) yield return edge;
    }

    static IEnumerable<(TypeNode.Fqn spec, bool isInterface)> Walk(Queue<(TypeNode.Fqn, bool, bool)> queue,
        IReadOnlyDictionary<string, Def> defs, ReferenceMetadataIndex refs, bool sourceFrames, bool linkedDefinitions = false,
        InnerApplicationOrder sourceOrder = null, bool includeInterfaces = true)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (queue.Count > 0)
        {
            var (spec, isInterface, physicalApplication) = queue.Dequeue();
            if (!seen.Add(TypeKey(spec))) continue;
            yield return (spec, isInterface);
            if (spec.DeclarationAssembly == null && defs.TryGetValue(spec.Name, out var def))
            {
                var args = EffectiveArgs(spec, def.Arity);
                if (args == null) continue;
                // Local source edges name lexical binders in declaration order;
                // reference source shapes below already restore own-first binders.
                if (!physicalApplication && sourceOrder != null)
                    args = sourceOrder.DeclarationArguments(spec) ?? args;
                if (includeInterfaces)
                    foreach (var parent in def.Interfaces) queue.Enqueue(((TypeNode.Fqn)SubstOwnerTvs(parent, args), true, physicalApplication));
                if (def.Base != null) queue.Enqueue(((TypeNode.Fqn)SubstOwnerTvs(def.Base, args), false, physicalApplication));
                continue;
            }
            // A REFERENCED supertype's own graph continues the walk, so a slot DECLARED one level up is reached as a
            // spec of its own. That matters twice: a MethodImpl names the type that declares the slot, so a directive
            // naming the intermediate type is looked up under a spec the emitter never asks about; and a .NET
            // interface that merely EXTENDS the declaring one hands over none of its base's members to reflection.
            if (refs == null) continue;
            // Before frame materialization, Kotlin applications must follow the producer-authored source edges,
            // not the physical graph's extra storage parameters. Late callers retain the physical graph below.
            if (sourceFrames)
            {
                if (!refs.TryReferenceSourceTypeShape(spec, out var arity, out var baseType, out var interfaces))
                    continue;
                var sourceArgs = physicalApplication ? refs.SourceArgumentsOfPhysicalOwner(spec) : EffectiveArgs(spec, arity);
                if (sourceArgs == null) continue;
                if (includeInterfaces)
                    foreach (var parent in interfaces)
                        queue.Enqueue(((TypeNode.Fqn)SubstOwnerTvs(parent, sourceArgs), true, false));
                if (baseType != null) queue.Enqueue(((TypeNode.Fqn)SubstOwnerTvs(baseType, sourceArgs), false, false));
                continue;
            }
            var refArgs = spec.Args ?? Array.Empty<TypeNode>();
            foreach (var (parent, parentIsInterface) in refs.ReferencedSupertypes(spec, linkedDefinitions))
                if ((includeInterfaces || !parentIsInterface) && SubstOwnerTvs(parent, refArgs) is TypeNode.Fqn constructed)
                    queue.Enqueue((constructed, parentIsInterface, physicalApplication));
        }
    }

    // A native class slot already selects a MethodDef and thus its exact
    // declaring TypeDef. Take its arguments from the physical class path, not
    // from a separately lowered source view of the same declaration.
    internal sealed class PhysicalBaseApplications(IReadOnlyList<BirFileDeclaration> roots, ReferenceMetadataIndex refs)
    {
        readonly Lazy<Dictionary<string, Def>> definitions = new(() => CollectSource(roots));
        readonly Dictionary<BirClassDefinition, Dictionary<Type, TypeNode.Fqn>> owners = new(ReferenceEqualityComparer.Instance);

        internal TypeNode.Fqn Require(BirClassDefinition owner, Type selectedDefinition)
        {
            if (owner != null)
            {
                if (!owners.TryGetValue(owner, out var instances))
                {
                    owners.Add(owner, instances = new());
                    var type = new Def { Base = owner.Base.OrDefault() as TypeNode.Fqn };
                    foreach (var (spec, _) in Reachable(type, definitions.Value, refs, linkedDefinitions: true, includeInterfaces: false))
                        if (spec.Assembly != null && refs.LinkedSlotDefinition(spec) is { IsGenericTypeDefinition: true } definition)
                            instances.Add(definition, spec);
                }
                if (refs.LinkedSlotType(selectedDefinition) is { } linked && instances.TryGetValue(linked, out var application)
                    && EffectiveArgs(application, linked.GetGenericArguments().Length) != null)
                    return application;
            }
            throw new InvalidOperationException(
                $"bir2cir: selected generic override owner '{selectedDefinition}' is not on the physical base path of '{owner?.Name.OrDefault() ?? "<no class>"}'");
        }
    }

    // Declaration reachability ignores construction arguments, matching an override marker to the declaration family
    // it names while retaining exact current-format owner spelling and flattened arity. Current-format external
    // markers carry that arity in the CLR name even when they omit construction args.
    public static bool ReachesDeclaration(TypeNode.Fqn from, TypeNode.Fqn owner,
        IReadOnlyDictionary<string, Def> defs, ReferenceMetadataIndex refs) =>
        ReachesCore(from, owner, defs, refs, exactConstruction: false);

    // CLI family access follows class inheritance only; an implemented interface grants no protected access.
    public static bool ReachesClassDeclaration(TypeNode.Fqn from, TypeNode.Fqn owner,
        IReadOnlyDictionary<string, Def> defs, ReferenceMetadataIndex refs) =>
        ReachesCore(from, owner, defs, refs, exactConstruction: false, includeInterfaces: false);

    // Constructed reachability is used when authorization depends on the exact direct-interface instance. A class may
    // inherit `I<string>` through its base while directly re-listing only `I<int>`; matching names there would grant
    // the new declaration a MethodImpl for the wrong constructed slot.
    public static bool Reaches(TypeNode.Fqn from, TypeNode.Fqn owner,
        IReadOnlyDictionary<string, Def> defs, ReferenceMetadataIndex refs, bool linkedDefinitions = false) =>
        ReachesCore(from, owner, defs, refs, exactConstruction: true, linkedDefinitions: linkedDefinitions);

    static bool ReachesCore(TypeNode.Fqn from, TypeNode.Fqn owner,
        IReadOnlyDictionary<string, Def> defs, ReferenceMetadataIndex refs, bool exactConstruction,
        bool includeInterfaces = true, bool linkedDefinitions = false)
    {
        var queue = new Queue<TypeNode.Fqn>();
        queue.Enqueue(from);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var ownerKey = TypeKey(owner);
        var localOwner = owner.DeclarationAssembly == null ? defs.GetValueOrDefault(owner.Name) : null;
        while (queue.Count > 0)
        {
            var spec = queue.Dequeue();
            if (!seen.Add(TypeKey(spec))) continue;
            // This graph already knows its own declarations. A referenced namesake cannot answer for a local
            // endpoint, even when its spelling would otherwise be eligible for a vocabulary lookup.
            var localSpec = spec.DeclarationAssembly == null ? defs.GetValueOrDefault(spec.Name) : null;
            if (exactConstruction ? TypeKey(spec) == ownerKey
                : localSpec != null || localOwner != null
                    ? ReferenceEquals(localSpec, localOwner) && DeclarationArity(spec) == DeclarationArity(owner)
                : spec.DeclarationAssembly != null && owner.DeclarationAssembly != null
                    // The hierarchy edge and override marker may name the same
                    // TypeDef through different reference scopes or vocabularies.
                    ? refs?.SameNominalTypeDefinition(spec, owner) == true
                    : SameDeclaration(spec, owner, refs)) return true;
            if (!exactConstruction && localSpec == null && localOwner == null
                && refs?.SameNativeDeclaration(spec, owner) == true) return true;
            if (localSpec is { } def)
            {
                var args = EffectiveArgs(spec, def.Arity);
                if (args == null) continue;
                foreach (var parent in includeInterfaces ? def.Interfaces : Array.Empty<TypeNode.Fqn>())
                    if (SubstOwnerTvs(parent, args) is TypeNode.Fqn constructed)
                        queue.Enqueue(constructed);
                if (def.Base != null && SubstOwnerTvs(def.Base, args) is TypeNode.Fqn baseType)
                    queue.Enqueue(baseType);
                continue;
            }
            if (refs == null) continue;
            var refArgs = spec.Args ?? Array.Empty<TypeNode>();
            foreach (var (parent, isInterface) in refs.ReferencedSupertypes(spec, linkedDefinitions))
                if ((includeInterfaces || !isInterface) && SubstOwnerTvs(parent, refArgs) is TypeNode.Fqn constructed)
                    queue.Enqueue(constructed);
        }
        return false;
    }

    internal static bool SameDeclaration(TypeNode.Fqn left, TypeNode.Fqn right, ReferenceMetadataIndex refs)
    {
        if ((left.DeclarationAssembly == null) != (right.DeclarationAssembly == null))
        {
            var vocabulary = left.DeclarationAssembly == null ? left : right;
            var scoped = left.DeclarationAssembly == null ? right : left;
            // Only the configured vocabulary may establish that a scoped reference and an
            // unscoped spelling both name the same declaration. The strings alone cannot.
            return refs != null && !refs.IsLocalEmittedTypeName(vocabulary.Name)
                && DeclarationArity(vocabulary) == DeclarationArity(scoped)
                && refs.ReferenceTypeOf(vocabulary, DeclarationArity(vocabulary)) is { } selected
                && selected == refs.SelectedTypeKey(scoped);
        }
        if (left.DeclarationAssembly != null && right.DeclarationAssembly != null
            && !string.Equals(left.DeclarationAssembly, right.DeclarationAssembly, StringComparison.OrdinalIgnoreCase)) return false;
        // Source metadata and projected override edges can name the same declaration in different vocabularies.
        // Only the recorded declaration-to-TypeDef map establishes that identity: a scoped head reads its own
        // reference's catalog, an unscoped one the compiler vocabulary. CLR aliases are not identity mappings (two
        // distinct Kotlin classifiers may share one CLR representation).
        string Identity(TypeNode.Fqn type) => refs == null ? type.Name
            : type.DeclarationAssembly != null ? refs.SelectedMetadataName(type) ?? type.Name
            : refs.Vocabulary.PhysicalTypeNames.TryGetValue(type.Name, out var physical) ? physical : type.Name;
        return Identity(left) == Identity(right) && DeclarationArity(left) == DeclarationArity(right);
    }

    static int DeclarationArity(TypeNode.Fqn type) => type.Name.Contains('`')
        ? MemberRefNode.ArityOfName(type.Name)
        : type.Args?.Length ?? 0;

    internal static void SelfTestDeclarationIdentity()
    {
        var argument = new TypeNode.Fqn("kotlin.Unit");
        // Two references declare the same Kotlin spelling for different TypeDefs; each scoped head reads its own.
        using var refs = ReferenceMetadataIndex.CatalogTestIndex(
            ("identity-a", new ReferenceDotKtMetadata().Declare("probe.Source`1", arity: 1, kotlin: true, sourceName: "probe.Source")
                .Declare("probe.Other`1", arity: 1, kotlin: true)),
            ("identity-b", new ReferenceDotKtMetadata().Declare("probe.Renamed`1", arity: 1, kotlin: true, sourceName: "probe.Source")));
        TypeNode.Fqn In(string scope, string name, params TypeNode[] args) => new(name, args) { KotlinAssembly = scope };
        var source = In("identity-a", "probe.Source", argument);
        var physical = In("identity-a", "probe.Source`1", argument);
        if (!SameDeclaration(source, physical, refs) || !SameDeclaration(physical, source, refs)
            || SameDeclaration(source, physical, null)
            || SameDeclaration(source, In("identity-a", "probe.Other`1", argument), refs)
            || SameDeclaration(source, In("identity-a", "probe.Source"), refs)
            || SameDeclaration(source, In("identity-b", "probe.Source", argument), refs)
            || SameDeclaration(In("identity-b", "probe.Source", argument), physical, refs)
            || !SameDeclaration(In("identity-b", "probe.Source", argument), In("identity-b", "probe.Renamed`1", argument), refs))
            throw new InvalidOperationException("Supertype declaration matching lost recorded identity, scope or arity");
        var local = source with { KotlinAssembly = null };
        var declarations = new Dictionary<string, Def> { [local.Name] = new() { Arity = 1 } };
        if (!ReachesClassDeclaration(local, local, declarations, refs)
            || !ReachesClassDeclaration(source, source, declarations, refs)
            || ReachesClassDeclaration(local, source, declarations, refs)
            || ReachesClassDeclaration(source, local, declarations, refs))
            throw new InvalidOperationException("A scoped reference and a local namesake shared a hierarchy identity");
        Console.WriteLine("[supertype declarations] self-test OK (recorded identity, scope, arity, unrelated declarations)");
    }

    public static TypeNode[] EffectiveArgs(TypeNode.Fqn spec, int arity)
    {
        if (arity == 0) return Array.Empty<TypeNode>();
        return spec.Args is { } args && args.Length == arity ? args : null;
    }

    public static TypeNode SubstOwnerTvs(TypeNode type, TypeNode[] args) => type switch
    {
        TypeNode.Tv { Scope: "type" } tv when tv.I >= 0 && tv.I < args.Length => TypedExecutableFrames.ApplyVariableUse(tv, args[tv.I]),
        TypeNode.Fqn f when f.Args is not null => f with { Args = f.Args.Select(a => SubstOwnerTvs(a, args)).ToArray() },
        TypeNode.Projection p => new TypeNode.Projection(p.Variance, SubstOwnerTvs(p.Of, args)),
        TypeNode.Nullable n => new TypeNode.Nullable(SubstOwnerTvs(n.Of, args)),
        TypeNode.Oblivious o => new TypeNode.Oblivious(SubstOwnerTvs(o.Of, args)),
        TypeNode.Array a => new TypeNode.Array(SubstOwnerTvs(a.Elem, args), a.Rank, a.SzArray),
        TypeNode.ByRef r => new TypeNode.ByRef(SubstOwnerTvs(r.Of, args)),
        TypeNode.Ptr p => new TypeNode.Ptr(SubstOwnerTvs(p.Of, args)),
        TypeNode.Mod m => new TypeNode.Mod(m.Req, SubstOwnerTvs(m.M, args), SubstOwnerTvs(m.Of, args)),
        TypeNode.FnPtr pointer => pointer with {
            Ret = SubstOwnerTvs(pointer.Ret, args), Params = pointer.Params.Select(p => SubstOwnerTvs(p, args)).ToArray(),
        },
        TypeNode.Fn fn => fn with {
            Ret = SubstOwnerTvs(fn.Ret, args), Params = fn.Params.Select(p => SubstOwnerTvs(p, args)).ToArray(),
            Recv = SubstOwnerTvs(fn.Recv, args), Ctx = fn.Ctx?.Select(p => SubstOwnerTvs(p, args)).ToArray(),
        },
        _ => type,
    };

    public static string TypeKey(TypeNode t) => TypeJson.Write(t).ToJsonString();

    static string Str(JsonNode n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
}
