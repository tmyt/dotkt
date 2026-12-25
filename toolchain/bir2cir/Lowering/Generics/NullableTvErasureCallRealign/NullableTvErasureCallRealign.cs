using System;
using System.Collections.Generic;
using System.Linq;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// NULLABLE-Tv ERASURE call-site realignment (#4; the value-type-array-nullability / generic-boundary
// read family — #113/#117/#120/#142, READ side).
//
// A generic class `Box<T>` with a member typed `…Ref<T?>…` (a constructed generic whose arg is the
// nullable type-VARIABLE `T?`) has that `Nullable(Tv)` erased to `object` on the DECLARATION side by
// NullableGenericErasure.EraseNullableTv — `object` is the only uniform CLR storage that carries a
// real null for BOTH a reference and a value instantiation of the unconstrained T. So Box's emitted
// field/getter/`elem` all return `Ref<object>` (…[]). That erasure is correct (#142) and mandatory.
//
// But a CALL site is emitted by kotc with T ALREADY substituted to the concrete argument — e.g.
// `Box<Int>.get_a()` carries `Array<Ref<Nullable(kotlin.Int)>>`, NOT a bare `Nullable(Tv)`. The blanket
// EraseNullableTv sweep cannot see it (there is no `Tv` left), so it lowers to `Ref<Nullable<int32>>`,
// contradicting the member's ACTUAL erased return `Ref<object>`. `Ref<object>` and `Ref<Nullable<int32>>`
// are UNRELATED invariant reified generics (generic variance is interfaces/delegates only) — no castclass
// reconciles them (a castclass throws), so the read must be typed `Ref<object>` THROUGHOUT. Left alone this
// is an ilverify StackUnexpected (found `Ref`1<object>` expected `Ref`1<Nullable`1<int32>>`) at the element
// read / slot store.
//
// This pass re-derives each local generic call's return by SUBSTITUTING its class/method type-args into the
// EraseNullableTv-applied declaration — the callsite return then equals what the emitted method actually
// returns, BY CONSTRUCTION. This includes ownerless top-level generic functions such as #28's
// `fun <T> boxes(x: T): List<T?>`. A rewrite fires ONLY when the derived type is the object-ERASURE of the
// stamped type (IsObjectErasureOf) — i.e. it differs solely by `object` appearing where the callsite has a
// `Nullable(value)`/concrete arg. This is precisely the erasure boundary and nothing else: a directly-written
// `Ref<Int?>` (whose `Ref` declaration has NO `Nullable(Tv)`, so the derived type equals the stamped one)
// is untouched, and a genuine widen/narrow (not an object-erasure) never matches the gate. The corrected
// receiver type then flows through a per-method forward type-env so a chained `…[i].v` re-stamps `get_v`'s
// owner (`Ref<object>`) and return (`object`) too. A `var` whose declared type is the erasure counterpart of
// its init is retyped when the difference sits inside a constructed-generic arg (irreconcilable), or its init
// is wrapped in a `cast`->declared when the whole value erased to a TOP-LEVEL `object` (ilemit's unbox.any
// reconciles a boxed value / genuine null). Runs in BIR-space (kotlin.* names) right after the DEF-side
// EraseNullableTv, before BirTypeLowering. Body-only, so naturally inert in the ref build.
//
// SCOPE (#4/#28/#86): every USE position of an object-erased slot, read and write alike.
//   READ  — a local generic call into a `var`, a chained `…[i].v` receiver, collection member dispatch
//           (`List<T?>.size` / iterator), an array element read, a field read, a value-typed consumer
//           (`val x: Int? = …`).
//   WRITE — the positions where a value flows INTO a fixed slot, which is the other half of the same formula:
//           `setLocal`, `setField`, `arraySet`, `return`, an `if/else` value-join, and every call/ctor ARGUMENT
//           (whose target is the callee's `Subst(Erase(declared param))`, sig included). See the Writes half.
// REFERENCED declarations are read the same way (#86 D1): the producing assembly states each erased slot's pre-erasure
// Kotlin type on its `[KotlinNullableGeneric]` carrier, and its physical signature — which IS `Erase(declared)`, with
// generic parameters retained — states the rest. So a cross-module call's return, arguments and constructor slots are
// DERIVED from the real declaration exactly as a local one's are, rather than guessed from the call site. The
// declaration is the one the use selected (its id, its override edge, its native MethodDef key, or the shipped helper a
// lowering named); it is never re-found by name, so an overload set has no sibling to pick.
static partial class NullableTvErasureCallRealign
{
    // The pre-erasure declaration of one member: its return AND its parameter vector. A use is typed
    // `Subst(Erase(<the matching component>), typeArgs)` — never `Erase(Subst(...))`.
    public sealed class DeclSig
    {
        public TypeNode Ret;
        public TypeNode[] Params;
        // True only when UnsafeAccessor selected a declaration from this compilation after declaration-side
        // nullable erasure. Its physical object slot is then not evidence of THIS contract unless the selected
        // declaration's nullable carrier says so; it may belong to another ABI such as unchecked-cast deferral.
        public bool NullableErasureOwnershipKnown;
        // Parameter positions whose declaration the REFERENCED reader deliberately would not state (#86 D1). Null for
        // a same-compilation declaration, which has nothing to refuse. A refused position is NOT the same as an
        // absent one: an absent declaration falls back to the call's own descriptor, a refused one must not, because
        // the descriptor is that same erasure written in the call's substituted vocabulary.
        public bool[] ParamsRefused;
    }

    // Snapshot declarations before per-file erasure. Keep unmodified slots as
    // well: an applied owner frame may still use their open type variables.
    // Source IDs and local MethodDefs address the same captured facts.
    public sealed class DeclIndex
    {
        readonly DeclIndex _canonical;
        readonly Dictionary<string, int> _admittedOwners;
        readonly int? _visibleThrough;
        int _admission;

        public DeclIndex()
        {
            _canonical = this;
            _admittedOwners = new(StringComparer.Ordinal);
            ByDeclarationOwner = new(StringComparer.Ordinal);
            FileClasses = new(StringComparer.Ordinal);
            Ctors = new(StringComparer.Ordinal);
            FieldSlots = new();
            MethodSlots = new();
        }

        DeclIndex(DeclIndex index)
        {
            _canonical = index._canonical;
            _admittedOwners = _canonical._admittedOwners;
            _visibleThrough = index._visibleThrough ?? _canonical._admission;
            SourceApplicationOrder = index.SourceApplicationOrder?.CaptureView();
            IsByRefLike = index.IsByRefLike;
            ByDeclarationOwner = index.ByDeclarationOwner;
            FileClasses = index.FileClasses;
            Ctors = index.Ctors;
            FieldSlots = index.FieldSlots;
            MethodSlots = index.MethodSlots;
        }

        // A view owns no declaration table. It pins visibility of the same
        // captured facts while the canonical index admits later files' types.
        internal DeclIndex BindSourceVisibility() => new(this);
        internal bool IsVisibleOwner(string owner) => _visibleThrough is not { } through
            || owner == null || !_admittedOwners.TryGetValue(owner, out var admitted) || admitted <= through;
        internal void AdvanceSourceAdmission()
        {
            if (!ReferenceEquals(_canonical, this))
                throw new InvalidOperationException("A declaration visibility view cannot admit source facts");
            _admission++;
        }
        internal void RecordOwnerAdmission(string owner) => _canonical._admittedOwners.Add(owner, _canonical._admission);

        internal InnerApplicationOrder SourceApplicationOrder;
        // Bodies hold Kotlin function values in their ordinary carrier. A captured slot states the same
        // carrier; its source function type would become a cast that no stored function value satisfies.
        internal ValueTypeOracle IsByRefLike = _ => false;
        internal TypeNode CaptureSlot(TypeNode type)
            => BirGraphValue.CopyType(FunctionValueRepresentation.RepresentType(type, IsByRefLike));
        public readonly Dictionary<string, Dictionary<string, DeclSig>> ByDeclarationOwner;
        // File facades are local owners but have no constructor rows.
        public readonly HashSet<string> FileClasses;
        // Exact declaration order, including rows with no usable parameter facts.
        internal readonly Dictionary<string, ConstructorSnapshot[]> Ctors;
        internal readonly Dictionary<FieldDefinitionIdentity, FieldSlot> FieldSlots;
        internal readonly Dictionary<MethodDefinitionIdentity, MethodSlot> MethodSlots;
        internal void AdmitField(FieldDefinitionIdentity identity, TypeNode type)
            => FieldSlots.TryAdd(identity, new(type, _canonical._admission));
        internal TypeNode FieldStorage(FieldDefinitionIdentity identity)
            => identity != null && FieldSlots.TryGetValue(identity, out var field)
                && (_visibleThrough is not { } through || field.Admission <= through) ? field.Type : null;
        internal void AdmitMethod(MethodDefinitionIdentity identity, string owner, DeclSig signature,
            bool retainEarlierSnapshot = false)
        {
            var slot = new MethodSlot(owner, signature, _canonical._admission);
            if (retainEarlierSnapshot && MethodSlots.TryGetValue(identity, out var earlier) && earlier.Owner == owner) return;
            MethodSlots.Add(identity, slot);
        }
        internal void MoveMethods(BirFileDeclaration source, IReadOnlyList<TypeOwnershipLowering.SourceMethodMove> moves)
        {
            foreach (var move in moves)
                if (move.Method.LocalMethodDefinition is { } identity && MethodSlots.TryGetValue(identity, out var slot))
                {
                    if (slot.Owner != source.FileClass.OrDefault())
                        throw new InvalidOperationException("Moved nullable MethodDef does not belong to its recorded source owner");
                    // Ownership placement moves the existing occurrence. Keep
                    // its captured declaration facts rather than rereading
                    // its adapted body/signature at the destination.
                    var destination = move.Destination.Name.Value;
                    MethodSlots[identity] = slot with { Owner = destination };
                    if (slot.Owner != null && move.Method.DeclarationId.OrDefault() is { } sourceId
                        && ByDeclarationOwner.TryGetValue(slot.Owner, out var published)
                        && ReferenceEquals(published.GetValueOrDefault(sourceId), slot.Signature))
                    {
                        published.Remove(sourceId);
                        AddDeclarationIdentity(this, destination, sourceId, slot.Signature);
                    }
                }
        }
        internal DeclSig SelectedMethod(MethodDefinitionIdentity identity, TypeNode.Fqn owner)
            => MethodSlots.TryGetValue(identity, out var method)
                && (_visibleThrough is not { } through || method.Admission <= through)
                && (owner == null || owner.DeclarationAssembly == null && owner.Name == method.Owner)
                ? method.Signature : null;
    }

    internal readonly record struct FieldSlot(TypeNode Type, int Admission);
    internal readonly record struct MethodSlot(string Owner, DeclSig Signature, int Admission);

    // The declaration snapshot outlives source application order. Transition its constructed slots with
    // the live declarations, before physical-use flow substitutes owner variables into those same slots.
    public static void ProjectDeclarationApplications(DeclIndex index)
    {
        var order = index.SourceApplicationOrder
            ?? throw new InvalidOperationException("Declaration applications already use physical order");
        TypeNode Project(TypeNode type) => type switch {
            TypeNode.Fqn named => named with { Args = order.DeclarationArguments(
                named with { Args = named.Args?.Select(Project).ToArray() }) },
            TypeNode.Nullable nullable => new TypeNode.Nullable(Project(nullable.Of)),
            TypeNode.Oblivious platform => new TypeNode.Oblivious(Project(platform.Of)),
            TypeNode.Projection projection => new TypeNode.Projection(projection.Variance, Project(projection.Of)),
            TypeNode.Array array => new TypeNode.Array(Project(array.Elem), array.Rank, array.SzArray),
            TypeNode.ByRef reference => new TypeNode.ByRef(Project(reference.Of)),
            TypeNode.Fn function => new TypeNode.Fn(function.Suspend, Project(function.Ret),
                function.Params.Select(Project).ToArray(), function.Recv == null ? null : Project(function.Recv),
                function.Clr, function.Ctx?.Select(Project).ToArray()),
            _ => type,
        };
        var signatures = index.ByDeclarationOwner.Values.SelectMany(entries => entries.Values)
            .Concat(index.MethodSlots.Values.Select(method => method.Signature))
            .Where(signature => signature != null).Distinct();
        foreach (var signature in signatures)
        {
            signature.Ret = Project(signature.Ret);
            signature.Params = signature.Params.Select(Project).ToArray();
        }
        foreach (var identity in index.FieldSlots.Keys.ToArray())
        {
            var slot = index.FieldSlots[identity];
            index.FieldSlots[identity] = slot with { Type = Project(slot.Type) };
        }
        foreach (var constructors in index.Ctors.Values)
            for (var slot = 0; slot < constructors.Length; slot++)
                if (constructors[slot].Parameters is { } parameters)
                    constructors[slot] = constructors[slot] with { Parameters = parameters.Select(Project).ToArray() };
        index.SourceApplicationOrder = null;
    }


    // Capture storage can change after the original declaration snapshot. Update the exact already-owned
    // field and constructor slot together; otherwise later use alignment would restore a stale closed T cast.
    internal static void RebindGeneratedCapture(DeclIndex index, string owner, FieldDefinitionIdentity field, int position,
        int constructorSlot, TypeNode storage)
    {
        if (!index.FieldSlots.TryGetValue(field, out var selected)
            || !index.Ctors.TryGetValue(owner, out var constructors) || (uint)constructorSlot >= (uint)constructors.Length
            || constructors[constructorSlot].Parameters is not { } parameters
            || position < 0 || position >= parameters.Length)
            throw new InvalidOperationException($"Generated capture {position} of '{owner}' has no indexed storage slot");
        index.FieldSlots[field] = selected with { Type = storage };
        parameters[position] = storage;
    }


    internal sealed record MethodSnapshot(string Identity, DeclSig Signature, MethodDefinitionIdentity Definition);


    static void AddMethodSnapshot(DeclIndex index, string owner, MethodSnapshot method)
    {
        var signature = method.Signature;
        index.AdmitMethod(method.Definition, owner, signature);
        AddDeclarationIdentity(index, owner, method.Identity, signature);
    }


    static DeclSig ReadSignature(TypeNode physicalReturn, Func<TypeNode> nullableCarrier,
        Func<TypeNode> sourceReturn, bool ownershipKnown, Func<bool, TypeNode[]> parameters)
    {
        // An explicit non-nullable scalar source carrier owns an independent
        // object transport seam, not nullable erasure. Keep concrete use hints.
        ownershipKnown |= physicalReturn is TypeNode.Fqn { Name: "object" or "System.Object" }
            && sourceReturn() is TypeNode.Tv;
        if (ReadDeclaredSlot(physicalReturn, nullableCarrier, ownershipKnown) is not TypeNode rt) return null;
        return parameters(ownershipKnown) is TypeNode[] ps
            ? new DeclSig { Ret = rt, Params = ps, NullableErasureOwnershipKnown = ownershipKnown }
            : null;
    }


    static TypeNode ReadDeclaredSlot(TypeNode physical, Func<TypeNode> carrier, bool preferCarrier)
    {
        if (preferCarrier && carrier() is TypeNode.Nullable { Of: TypeNode.Tv } scalarNullable)
            return scalarNullable;
        return physical;
    }


    static TypeNode[] ReadParameterVector(int count, Func<int, TypeNode> parameter)
    {
        var result = new TypeNode[count];
        for (var index = 0; index < count; index++)
            if (parameter(index) is TypeNode type) result[index] = type;
            else return null;
        return result;
    }

    // Conflicting snapshots of the same published source ID supply no facts.
    static void AddUnambiguous(Dictionary<string, DeclSig> entries, string key, DeclSig sig)
    {
        if (!entries.TryGetValue(key, out var prior)) { entries[key] = sig; return; }
        if (prior == null) return;                                          // already fully poisoned
        if (!prior.Ret.Equals(sig.Ret) || !SameVector(prior.Params, sig.Params)) entries[key] = null;
    }

    static void AddDeclarationIdentity(DeclIndex index, string owner, string identity, DeclSig signature)
    {
        if (owner == null || identity == null) return;
        if (!index.ByDeclarationOwner.TryGetValue(owner, out var declarations))
            index.ByDeclarationOwner[owner] = declarations = new(StringComparer.Ordinal);
        AddUnambiguous(declarations, identity, signature);
    }

    // The frontend has already selected this overload. Keep its source declaration slot,
    // rather than dropping it when another overload shares the name and argument count.
    // The owner axis prevents applying a base declaration's generic frame as a derived frame.
    static DeclSig LookupDeclarationIdentity(string identity, TypeNode.Fqn owner, DeclIndex index)
    {
        if (owner == null || owner.DeclarationAssembly != null || !index.IsVisibleOwner(owner.Name)
            || !index.ByDeclarationOwner.TryGetValue(owner.Name, out var declarations)) return null;
        return declarations.GetValueOrDefault(identity);
    }

    static bool SameVector(TypeNode[] a, TypeNode[] b)
    {
        if (a.Length != b.Length) return false;
        for (var i = 0; i < a.Length; i++) if (!a[i].Equals(b[i])) return false;
        return true;
    }

    // The struct-ness oracle, needed by the WRITE axis to tell an `object` seam that genuinely needs a conversion
    // (a value / type-variable slot) from one that is plain reference assignment.
    static ValueTypeOracle _isValue = _ => false;
    // The REFERENCED declarations (#86 D1). A slot whose declaration is not in this compilation is read off the
    // producing assembly instead — its `[KotlinNullableGeneric]` carrier where the erasure recorded one, its physical
    // signature otherwise — and typed by the identical formula. Null when the build has no references.
    static ReferenceMetadataIndex _refs;
    static InnerApplicationOrder _sourceApplicationOrder;

    internal static void ResetModule()
    {
        _isValue = _ => false;
        _refs = null;
        _sourceApplicationOrder = null;
    }

    static TypeNode[] OwnerArguments(TypeNode.Fqn owner) =>
        _sourceApplicationOrder?.DeclarationArguments(owner) ?? owner?.Args;


    // The per-method type environment: local/param slot types, plus the method's own (already-erased) return type,
    // which is the target of every `return` in the body.
    sealed class Ctx
    {
        public readonly Dictionary<string, TypeNode> Env = new(StringComparer.Ordinal);
        public DeclIndex Idx;
        public TypeNode Ret;
        public NullableRepresentationFrame OwnerNullableFrame;
        public NullableRepresentationFrame MethodNullableFrame;

        public bool IsNullableCompanion(TypeNode type)
        {
            if (type is not TypeNode.Tv variable) return false;
            var frame = variable.Scope == "type" ? OwnerNullableFrame : MethodNullableFrame;
            return frame != null && variable.I >= 0 && variable.I < frame.PhysicalArity
                && frame.PhysicalSlot(variable.I).Representation is
                    NullableRepresentationFrame.Role.Nullable or NullableRepresentationFrame.Role.NullableStorage or NullableRepresentationFrame.Role.NullableElement;
        }
    }


    static bool CanNarrowReferenceArrayProjection(TypeNode physical, TypeNode semantic)
        => CanNarrowReferenceArrayProjection(physical, semantic, _isValue);

    static bool CanNarrowReferenceArrayProjection(TypeNode physical, TypeNode semantic, ValueTypeOracle isValue)
        => ReferenceArrayShape(physical) is TypeNode.Array { Elem: TypeNode.Fqn { Name: "object", Args: null } } pa
           && ReferenceArrayShape(semantic) is TypeNode.Array sa
           && pa.Rank == sa.Rank && pa.SzArray == sa.SzArray
           && !IsSemanticObjectElement(sa.Elem)
           && !NeedsObjectSeam(sa.Elem, isValue);

    // Nullable/oblivious wrappers on a reference array are NRT annotations, not CLR containers. Preserve the full
    // authored type on the cast node (BirTypeLowering records its nullable flags), but compare the physical array
    // shape beneath those wrappers. This is intentionally array-only: a structural Nullable<V> never contains an
    // array, so no value-type nullability can be erased by this projection test.
    static TypeNode ReferenceArrayShape(TypeNode type) => type switch
    {
        TypeNode.Array => type,
        TypeNode.Nullable n => ReferenceArrayShape(n.Of),
        TypeNode.Oblivious o => ReferenceArrayShape(o.Of),
        _ => null,
    };

    static bool IsSemanticObjectElement(TypeNode type) => type switch
    {
        TypeNode.Nullable n => IsSemanticObjectElement(n.Of),
        TypeNode.Oblivious o => IsSemanticObjectElement(o.Of),
        TypeNode.Fqn { Args: null, Name: "object" or "System.Object" or "kotlin.Any" } => true,
        _ => false,
    };


    // Read the nullable component of the already selected reference declaration.
    static DeclSig LookupReferencedDeclaration(UseSelection selection, TypeNode.Fqn owner,
        bool isStatic, int argCount, int methodArity)
        => _refs != null && owner != null && _refs.TryNullableSlotsOfSelectedDeclaration(owner,
            selection.Identity, selection.AccessorKind, isStatic, argCount, methodArity,
            out var ret, out var parameters, out var refused)
                ? ReferencedSignature(ret, parameters, refused) : null;

    // A producer's metadata states source function types; uses need the carrier of the current bodies.
    static DeclSig ReferencedSignature(TypeNode ret, TypeNode[] parameters, bool[] refused) => new() {
        Ret = ReferencedSlot(ret), Params = parameters?.Select(ReferencedSlot).ToArray(), ParamsRefused = refused };

    static TypeNode ReferencedSlot(TypeNode type)
        => type == null ? null : FunctionValueRepresentation.RepresentType(type, _refs.IsByRefLikeFqn);

    // Fake override edges and native MethodDef keys are exact selections, too.
    static SelectedUse SelectReachedUse(UseSelection selection, TypeNode.Fqn owner, bool isStatic, int argCount,
        int methodArity)
    {
        var ownerArguments = OwnerArguments(owner);
        if (_refs == null || owner == null) return new(null, false, ownerArguments);
        TypeNode ret = null;
        TypeNode[] ps = null;
        bool[] refused = null;
        ReferenceMetadataIndex.ReachedDeclaration declaring = null;
        var found = selection.NativeKey != null
            ? _refs.TryNullableSlotsOfNativeDeclaration(owner, selection.NativeKey, selection.AccessorKind, isStatic,
                argCount, methodArity, includeClosedPropertyReturn: false, includeUnchanged: false,
                out ret, out ps, out refused, out declaring)
            : selection.Reached is { Length: > 0 } reached
                ? _refs.TryNullableSlotsOfReachedDeclaration(owner, reached, selection.AccessorKind, isStatic,
                    argCount, methodArity, includeClosedPropertyReturn: false, includeUnchanged: false,
                    out ret, out ps, out refused, out declaring)
                : false;
        return found ? new(ReferencedSignature(ret, ps, refused), selection.Property, ownerArguments,
            DeclaringArguments: declaring.AppliedArguments(ownerArguments)) : new(null, false, ownerArguments);
    }

    // Substitute class-scope `tv{type,i}` with `typeArgs[i]` and method-scope `tv{method,i}` with `methodArgs[i]`,
    // recursively. Returns null when a needed binding is unavailable (caller skips the rewrite).
    static TypeNode Subst(TypeNode t, TypeNode[] typeArgs, TypeNode[] methodArgs)
    {
        switch (t)
        {
            case TypeNode.Tv { Scope: "type" } tv:
                return typeArgs != null && tv.I >= 0 && tv.I < typeArgs.Length ? typeArgs[tv.I] : null;
            case TypeNode.Tv { Scope: "method" } tv:
                return methodArgs != null && tv.I >= 0 && tv.I < methodArgs.Length ? methodArgs[tv.I] : null;
            case TypeNode.Fqn { Args: { } a } f:
            {
                var na = new TypeNode[a.Length];
                for (var i = 0; i < a.Length; i++)
                    if (Subst(a[i], typeArgs, methodArgs) is TypeNode s) na[i] = s; else return null;
                return f with { Args = na };
            }
            case TypeNode.Fqn f:
                return f;
            case TypeNode.Nullable n:
                return Subst(n.Of, typeArgs, methodArgs) is TypeNode i0 ? new TypeNode.Nullable(i0) : null;
            case TypeNode.Oblivious o:
                return Subst(o.Of, typeArgs, methodArgs) is TypeNode i1 ? new TypeNode.Oblivious(i1) : null;
            case TypeNode.Projection p:
                // This helper authors concrete use-site CIR storage/casts. Projection controls assignability at the
                // Kotlin boundary but is not itself a reifiable CLR type, so substitute through the wrapper.
                return Subst(p.Of, typeArgs, methodArgs);
            case TypeNode.Array ar:
                return Subst(ar.Elem, typeArgs, methodArgs) is TypeNode i2
                    ? new TypeNode.Array(i2, ar.Rank, ar.SzArray)
                    : null;
            case TypeNode.ByRef br:
                return Subst(br.Of, typeArgs, methodArgs) is TypeNode i3 ? new TypeNode.ByRef(i3) : null;
            case TypeNode.Fn fn:
            {
                if (Subst(fn.Ret, typeArgs, methodArgs) is not TypeNode ret) return null;
                var ps = new TypeNode[fn.Params.Length];
                for (var i = 0; i < ps.Length; i++)
                    if (Subst(fn.Params[i], typeArgs, methodArgs) is TypeNode s) ps[i] = s; else return null;
                TypeNode recv = null;
                if (fn.Recv != null)
                {
                    if (Subst(fn.Recv, typeArgs, methodArgs) is not TypeNode r) return null;
                    recv = r;
                }
                TypeNode[] ctx = null;
                if (fn.Ctx != null)
                {
                    ctx = new TypeNode[fn.Ctx.Length];
                    for (var i = 0; i < ctx.Length; i++)
                        if (Subst(fn.Ctx[i], typeArgs, methodArgs) is TypeNode s) ctx[i] = s; else return null;
                }
                return new TypeNode.Fn(fn.Suspend, ret, ps, recv, fn.Clr, ctx);
            }
            default:
                return t;
        }
    }

    internal static void SelfTest()
    {
        SourceSnapshotSelfTest();
        UnsafeSourceSelfTest();
        var roleFrame = new NullableRepresentationFrame(1, new[] { 0 }, new[] { 2, 5, 0, 6, 3, 7, 4, 1 },
            storageIndices: new[] { 0 }, nullableStorageIndices: new[] { 0 }, elementIndices: new[] { 0 },
            nullableElementIndices: new[] { 0 }, nonNullElementIndices: new[] { 0 }, nonNullIndices: new[] { 0 });
        var methodRoleFrame = new NullableRepresentationFrame(1, new[] { 0 }, new[] { 1, 4, 3, 0, 5, 2, 6, 7 },
            storageIndices: new[] { 0 }, nullableStorageIndices: new[] { 0 }, elementIndices: new[] { 0 },
            nullableElementIndices: new[] { 0 }, nonNullElementIndices: new[] { 0 }, nonNullIndices: new[] { 0 });
        var roleContext = new Ctx { OwnerNullableFrame = roleFrame, MethodNullableFrame = methodRoleFrame };
        foreach (var scope in new[] { "type", "method" })
            foreach (var role in Enum.GetValues<NullableRepresentationFrame.Role>())
                if (roleContext.IsNullableCompanion((scope == "type" ? roleFrame : methodRoleFrame)
                        .Variable(new TypeNode.Tv(scope, 0), role))
                    != (role is NullableRepresentationFrame.Role.Nullable or NullableRepresentationFrame.Role.NullableStorage or NullableRepresentationFrame.Role.NullableElement))
                    throw new InvalidOperationException("Nullable result realignment confused a storage companion with a nullable slot");

        var innerDeclaration = new BirClassDefinition {
            Name = "Outer.Middle", Kind = "class", SemanticOwner = "Outer",
            Mods = new BirModifiers { Inner = true }, OuterTypeParamCount = 2,
        };
        var declarationIndex = CollectDeclaredMemberRets(new[] { new BirFileDeclaration {
            Types = new IBirTypeDeclaration[] { innerDeclaration },
        } });
        var sourceApplication = new TypeNode.Fqn("Outer.Middle", new TypeNode[] {
            new TypeNode.Tv("type", 2), new TypeNode.Tv("type", 3),
            new TypeNode.Tv("type", 0), new TypeNode.Tv("type", 1),
        });
        var physicalApplication = new TypeNode.Fqn("Outer.Middle", new TypeNode[] {
            new TypeNode.Tv("type", 0), new TypeNode.Tv("type", 1),
            new TypeNode.Tv("type", 2), new TypeNode.Tv("type", 3),
        });
        var signature = new DeclSig {
            Ret = sourceApplication,
            Params = new TypeNode[] { new TypeNode.ByRef(TypeNode.Array.General(sourceApplication, 2)) },
        };
        declarationIndex.ByDeclarationOwner["Leaf"] = new() { ["identity"] = signature };
        declarationIndex.AdmitMethod(new MethodDefinitionIdentity(), "Leaf", signature);
        var outerField = new FieldDefinitionIdentity();
        var valueField = new FieldDefinitionIdentity();
        declarationIndex.AdmitField(outerField, sourceApplication);
        declarationIndex.AdmitField(valueField, new TypeNode.Tv("type", 3));
        declarationIndex.Ctors["Leaf"] = [new(null, [sourceApplication])];
        ProjectDeclarationApplications(declarationIndex);
        if (signature.Ret != physicalApplication
            || signature.Params[0] != new TypeNode.ByRef(TypeNode.Array.General(physicalApplication, 2))
            || declarationIndex.FieldStorage(outerField) != physicalApplication
            || declarationIndex.FieldStorage(valueField) != new TypeNode.Tv("type", 3)
            || declarationIndex.Ctors["Leaf"][0].Parameters[0] != physicalApplication
            || declarationIndex.SourceApplicationOrder != null)
            throw new InvalidOperationException("Declaration snapshot lost physical inner order or projected a shared signature twice");

        var sourceFunction = new TypeNode.Fn(false, new TypeNode.Nullable(new TypeNode.Fqn("kotlin.Int")),
            new TypeNode[] { new TypeNode.Nullable(new TypeNode.Fqn("kotlin.Int")) });
        var physicalCallbackResult = new TypeNode.Fn(false, new TypeNode.Fqn("object"),
            new TypeNode[] { new TypeNode.Fqn("object") }, null, "System.Func");
        var stampedCall = new BirCallStatic { Sty = sourceFunction };
        if (!ReferenceEquals(SourceDerivedCall(stampedCall, physicalCallbackResult, stampedCall.ResultTypeStamp,
                false, false, false, out var flowedResult), stampedCall) || flowedResult != physicalCallbackResult
            || stampedCall.Ret.Value != physicalCallbackResult || stampedCall.Sty.Value != physicalCallbackResult)
            throw new InvalidOperationException("A sty-only function call lost its materialized physical result");
        var callerResult = new TypeNode.Fqn("Result", new TypeNode[] { new TypeNode.Tv("type", 6) });
        var declarationResult = new TypeNode.Fqn("Result", new TypeNode[] { new TypeNode.Tv("type", 2) });
        var resultStamps = new BirCallInstance { Sty = callerResult, Ret = declarationResult, DynRet = physicalCallbackResult };
        if (resultStamps.ResultTypeStamp != callerResult)
            throw new InvalidOperationException("Nullable result flow ignored the instantiated caller-frame stamp");
        resultStamps.Sty = default;
        if (resultStamps.ResultTypeStamp != declarationResult)
            throw new InvalidOperationException("Nullable result flow ignored its declared-result fallback");
        resultStamps.Ret = default;
        if (resultStamps.ResultTypeStamp != physicalCallbackResult || new BirCallInstance().ResultTypeStamp != null)
            throw new InvalidOperationException("Nullable result flow lost its dynamic or unstamped fallback");
        var companionReturn = new TypeNode.Fqn("Box", new TypeNode[] { new TypeNode.Tv("type", 1) });
        var sourceReturn = new TypeNode.Fqn("Box", new TypeNode[] {
            new TypeNode.Nullable(new TypeNode.Tv("type", 0)) });
        if (ReadDeclaredSlot(companionReturn, () => sourceReturn, true) != companionReturn)
            throw new InvalidOperationException("Late accessor re-erased its materialized nullable companion");
        var scalarReturn = new TypeNode.Nullable(new TypeNode.Tv("type", 0));
        if (ReadDeclaredSlot(new TypeNode.Fqn("object"), () => scalarReturn, true) != scalarReturn)
            throw new InvalidOperationException("Late accessor lost scalar nullable-erasure ownership");
        var scalarCall = new BirCallStatic { Ret = new TypeNode.Fqn("object"), Sty = new TypeNode.Fqn("kotlin.String") };
        SourceDerivedCall(scalarCall, new TypeNode.Fqn("object"), new TypeNode.Fqn("object"),
            true, false, false, out _);
        if (scalarCall.Sty.Value != scalarCall.Ret.Value)
            throw new InvalidOperationException("An already-erased scalar descriptor kept its semantic result stamp");
        var typeArgs = new TypeNode[] { new TypeNode.Fqn("System.Int32") };
        var methodArgs = new TypeNode[] { new TypeNode.Fqn("System.String") };

        var arrays = new TypeNode[]
        {
            TypeNode.Array.General(new TypeNode.Tv("type", 0), 2),
            TypeNode.Array.General(new TypeNode.Tv("method", 0), 1),
        };
        var expectedArrays = new TypeNode[]
        {
            TypeNode.Array.General(typeArgs[0], 2),
            TypeNode.Array.General(methodArgs[0], 1),
        };
        for (var i = 0; i < arrays.Length; i++)
            if (Subst(arrays[i], typeArgs, methodArgs) != expectedArrays[i])
                throw new InvalidOperationException(
                    "NullableTvErasureCallRealign self-test dropped a general-array rank/vector facet");

        var function = new TypeNode.Fn(
            Suspend: true,
            Ret: new TypeNode.Tv("type", 0),
            Params: new TypeNode[] { new TypeNode.Tv("method", 0) },
            Recv: new TypeNode.Tv("type", 0),
            Clr: "System.Func",
            Ctx: new TypeNode[]
            {
                new TypeNode.Tv("method", 0),
                TypeNode.Array.General(new TypeNode.Tv("type", 0), 2),
            });
        var expectedFunction = new TypeNode.Fn(
            Suspend: true,
            Ret: typeArgs[0],
            Params: new[] { methodArgs[0] },
            Recv: typeArgs[0],
            Clr: "System.Func",
            Ctx: new TypeNode[]
            {
                methodArgs[0],
                TypeNode.Array.General(typeArgs[0], 2),
            });
        if (Subst(function, typeArgs, methodArgs) != expectedFunction)
            throw new InvalidOperationException(
                "NullableTvErasureCallRealign self-test dropped a function CLR family or context frame");

        var physicalFunction = new TypeNode.Fn(
            false, new TypeNode.Fqn("object"), Array.Empty<TypeNode>(), Clr: "System.Func");
        if (IsObjectErasureOf(
                TypeNode.Array.General(new TypeNode.Fqn("object"), 2),
                new TypeNode.Array(new TypeNode.Fqn("System.String")))
            || IsObjectErasureOf(
                physicalFunction,
                new TypeNode.Fn(false, new TypeNode.Fqn("System.String"), Array.Empty<TypeNode>(),
                    Clr: "kotlin.jvm.functions.Function0"))
            || !IsObjectErasureOf(
                physicalFunction,
                new TypeNode.Fn(false, new TypeNode.Fqn("System.String"), Array.Empty<TypeNode>())))
            throw new InvalidOperationException(
                "NullableTvErasureCallRealign self-test misclassified physical facets during object erasure");

        var receiverFunction = new TypeNode.Fn(false, new TypeNode.Fqn("object"),
            Array.Empty<TypeNode>(), Recv: new TypeNode.Fqn("object"));
        var flattenedFunction = new TypeNode.Fn(false, new TypeNode.Fqn("System.String"),
            new TypeNode[] { new TypeNode.Nullable(new TypeNode.Fqn("System.Int32")) });
        if (!IsObjectErasureOf(receiverFunction, flattenedFunction)
            || IsObjectErasureOf(receiverFunction, flattenedFunction with { Params = Array.Empty<TypeNode>() }))
            throw new InvalidOperationException(
                "NullableTvErasureCallRealign self-test misaligned an extension receiver's physical slot");

        var unitFunction = flattenedFunction with { Ret = new TypeNode.Fqn("kotlin.Unit") };
        var actionFunction = receiverFunction with { Ret = new TypeNode.Fqn("System.Void"), Clr = "System.Action" };
        if (!IsObjectErasureOf(actionFunction, unitFunction)
            || IsObjectErasureOf(actionFunction, unitFunction with { Clr = "System.Func" })
            || IsObjectErasureOf(actionFunction, unitFunction with { Ret = new TypeNode.Nullable(unitFunction.Ret) }))
            throw new InvalidOperationException(
                "NullableTvErasureCallRealign self-test confused void and value-bearing Unit delegate returns");

        Console.WriteLine("[nullable-generic substitution] self-test OK (general arrays + function facets)");
    }

    // Late call-shape consumers use the same declaration-to-use formula as this pass without duplicating its
    // substitution grammar. In particular, constrained dispatch learns its constructed owner only after Apply.
    internal static TypeNode EraseAndSubstituteOwnerSlot(
        TypeNode declared, TypeNode[] ownerArgs, ValueTypeOracle isValue)
        => Subst(NullableGenericErasure.EraseNullableTv(declared, isValue), ownerArgs, null);

    // Whether `candidate` is `expected` with one or more sub-positions collapsed to the erased `object` — i.e.
    // `candidate` == `expected` except that where `expected` has a non-`object` type, `candidate` may have
    // `object`. True for `object` vs anything (a leaf erasure), and structurally through Fqn args / array elem /
    // nullable / byref / fn. This is the exact "object-erasure of" relation that gates every rewrite here.
    static bool IsObjectErasureOf(TypeNode candidate, TypeNode expected)
    {
        if (candidate.Equals(expected)) return true;
        if (candidate is TypeNode.Fqn { Name: "object", Args: null }) return true;
        return (candidate, expected) switch
        {
            (TypeNode.Fqn { Args: { } ca } cf, TypeNode.Fqn { Args: { } ea } ef)
                when SameClassifier(cf, ef) && ca.Length == ea.Length
                => ca.Zip(ea, IsObjectErasureOf).All(x => x),
            (TypeNode.Array c, TypeNode.Array e) when c.Rank == e.Rank && c.SzArray == e.SzArray
                => IsObjectErasureOf(c.Elem, e.Elem),
            (TypeNode.Nullable c, TypeNode.Nullable e) => IsObjectErasureOf(c.Of, e.Of),
            (TypeNode.Oblivious c, TypeNode.Oblivious e) => IsObjectErasureOf(c.Of, e.Of),
            (TypeNode.Projection c, TypeNode.Projection e) when c.Variance == e.Variance
                => IsObjectErasureOf(c.Of, e.Of),
            (TypeNode.ByRef c, TypeNode.ByRef e) => IsObjectErasureOf(c.Of, e.Of),
            (TypeNode.Fn c, TypeNode.Fn e)
                // A function value's physical first parameter may be spelled as Recv in its declaration
                // and as Params[0] at the invocation. Compare physical slots, retaining context and ABI checks.
                when c.DelegateParams.Length == e.DelegateParams.Length && c.Suspend == e.Suspend
                    && (c.Clr == null || e.Clr == null || c.Clr == e.Clr)
                    && ContextIsObjectErasureOf(c.Ctx, e.Ctx)
                => IsObjectErasureOf(PhysicalDelegateReturn(c), PhysicalDelegateReturn(e))
                   && c.DelegateParams.Zip(e.DelegateParams, IsObjectErasureOf).All(x => x),
            _ => false,
        };
    }

    // Reflection names System.Void; Kotlin function-return lowering uses the equivalent void token.
    static TypeNode PhysicalDelegateReturn(TypeNode.Fn fn)
        => BirTypeLowering.DelegateReturnSlot(fn) is TypeNode.Fqn { Args: null, Name: "System.Void" }
            ? new TypeNode.Fqn("void") : BirTypeLowering.DelegateReturnSlot(fn);

    static bool ContextIsObjectErasureOf(TypeNode[] candidate, TypeNode[] expected)
    {
        candidate ??= Array.Empty<TypeNode>();
        expected ??= Array.Empty<TypeNode>();
        return candidate.Length == expected.Length && candidate.Zip(expected, IsObjectErasureOf).All(x => x);
    }

    // Current-format ClrExternal classifiers carry their exact CLR TypeDef identity, while nullable-generic
    // declaration carriers retain the Kotlin classifier spelling they describe. They name the same generic head only
    // when the reference index can project that semantic spelling to one unique exact TypeDef. An ambiguous flattened
    // nested identity deliberately has no answer here and therefore never participates in an erasure rewrite.
    static bool SameClassifier(TypeNode.Fqn left, TypeNode.Fqn right)
        => SameClassifier(left, right, _refs);

    static bool SameClassifier(TypeNode.Fqn left, TypeNode.Fqn right, ReferenceMetadataIndex refs)
    {
        if (left.DeclarationAssembly != null || right.DeclarationAssembly != null)
        {
            if (left.Name == right.Name && left.Assembly == right.Assembly && left.KotlinAssembly == right.KotlinAssembly)
                return true;
            return refs?.DefinitionOf(left) is { } definition && refs.DefinitionOf(right) == definition;
        }
        if (left.Name == right.Name) return true;
        if (refs == null) return false;
        if (refs.TryExactPhysicalTypeName(left.Name, left.Args?.Length ?? 0, out var leftExact)
            && leftExact != null && leftExact == right.Name)
            return true;
        return refs.TryExactPhysicalTypeName(right.Name, right.Args?.Length ?? 0, out var rightExact)
            && rightExact != null && rightExact == left.Name;
    }


}
