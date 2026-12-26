using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// THE DELEGATE A LAMBDA OR CALLABLE REFERENCE PHYSICALLY CONSTRUCTS.
//
// A Kotlin lambda has a NATURAL delegate — the family `BirTypeLowering` picked for its function type
// (`System.Action`/`System.Func`, or the wide `KAction`/`KFunc`). The slot it fills often declares a DIFFERENT
// delegate: a custom .NET delegate (`ThreadStart`, `Cbk.GenericResult<T>`), or another construction of the same
// family whose return was erased (`Func<string,object>` for a `Func<string,string>` value). Which delegate a
// construction physically builds is a CLR representation decision, so it is made here and stated in CIR; the
// emitter used to make it from the reflected parameter type at the call site, and to author the reconciling
// adapter itself.
//
// Two outcomes, one rule — compare the natural delegate with the slot's:
//
//   * SAME delegate                      -> nothing to state; the construction already builds it.
//   * DIFFERENT, and both are bindable    -> RETARGET: the construction's `funcType` becomes the slot's delegate
//                                           and its `delegateCtorRef` is resolved against that delegate.
//                                           ECMA-335 II.14.6 delegate compatibility covers the residual
//                                           reference covariance/contravariance between the two.
//   * DIFFERENT because the lambda is VOID-returning and the slot's `Invoke` returns a value -> ADAPT: no
//     method pointer is delegate-compatible with that slot (a `void` return is assignable to nothing), so the
//     value has to be produced. bir2cir authors an adapter CLASS holding the natural delegate, whose `invoke`
//     calls it and returns the `Unit` singleton, and the construction becomes an ordinary `newClosure` over it.
//   * DIFFERENT because the target method returns a VALUE and the slot returns VOID -> ADAPT: call the natural
//     value-returning delegate once and discard its result. Binding its method directly to Action is invalid IL.
//
// The adapter class is generic in the delegate's PARAMETER TYPES, not in the enclosing frame's type variables:
// `Adapter<T0..Tn-1>` holds an `Action<T0..Tn-1>` and declares `invoke(T0..Tn-1)`. The site instantiates it with
// the actual parameter types, whatever they mention. That is what frees the adapter from POSITIVE constraints: a
// delegate family declares none on its own parameters, so whatever is legal as `Action<X>`'s argument is legal as
// `Adapter<X>`'s, and any bound `X` itself owes was already satisfied where `X` was written. Generalizing over the
// frame's type variables instead would have to re-declare their constraints, because a constrained construction
// (`Constrained<T> where T : IMarker`) appearing INSIDE a parameter would then be spelled over an unconstrained
// parameter of the adapter. The one attribute the position DOES owe is the byref-like ANTI-constraint: a delegate
// parameter may be a `ref struct` (`Action<Span<int>>` is a legal delegate), and a parameter standing for it has
// to admit that instantiation — see `TypedPhysicalDelegateAdapter.AdapterClass`.
//
// A SLOT is any declared position a construction fills: an argument's parameter, a delegate-typed property
// setter's parameter, a public delegate field, an event's handler. All four take the one rule, because "which
// delegate does this lambda build" is the same question in each.
//
// The decision is MARKED during resolution — where the selected member and its declared type are known — and
// MATERIALIZED once every resolution pass has run, so a construction is rewritten after the passes that read its
// Kotlin-shaped `funcType` are done with it.
static partial class ClrMemberResolution
{
    // Transient: the delegate this construction's SLOT declares, as the resolved physical `fqn`. Consumed by
    // MaterializeDelegateSlots and never written to CIR.
    // Record the selected slot, not adaptation before funcType is final. Later
    // resolution may retarget the operation, so the last selected slot wins.
    const string DelegateSlotKey = "dotktDelegateSlot";

    static TypeNode CloseDelegateArgumentSlot(TypeNode parameter, TypeNode[] ownerArgs, TypeNode[] methodArgs)
        => TypedExecutableFrames.SubstituteType(parameter, methodArgs ?? [], methodArgs?.Length ?? 0,
            ownerArgs, typeScope: true);

    // The physical delegate a declaration slot IS, or null when the slot is not a delegate.
    //
    // The slot is read off the resolved declaration, so it speaks the REFERENCE universe's vocabulary — a stdlib
    // reference assembly declares `kotlin.Any`/`kotlin.Boolean` verbatim, and a Kotlin collection face is not yet
    // its BCL twin. It has to reach the same physical spelling every member reference states, so it goes through
    // the SAME configured lowering `PhysicalOwnerArg` uses rather than the unconfigured one; otherwise the
    // construction's `funcType` and its own `delegateCtorRef` would name two different delegates.
    // A delegate's arguments are METHOD slots (Root-H), the same classification the reference carrier makes for
    // them, so they are lowered in that position and not as storage.
    static TypeNode.Fqn DelegateFqnOfSlot(TypeNode slotType, ReferenceMetadataIndex refs,
        IReadOnlySet<string> localTypes, bool metadataBuild = false)
    {
        if (refs == null)
            throw new InvalidOperationException("bir2cir: delegate slot resolution has no reference universe");
        var shape = slotType;
        while (shape is TypeNode.Nullable nullable) shape = nullable.Of;
        while (shape is TypeNode.Oblivious oblivious) shape = oblivious.Of;
        var physical = BirTypeLowering.LowerPhysicalType(shape,
            new BirTypeLowering.PhysicalTypeContext(refs, refBuild: metadataBuild, localTypes: localTypes),
            typeArg: false);
        if (physical is TypeNode.Fn fn) physical = BirTypeLowering.SelectedDelegateCarrier(fn, refs);
        if (physical is not TypeNode.Fqn named) return null;
        if (refs.LocalCanonicalDelegate(named) != null) return named;
        var open = ResolveOwnerType(named, refs);
        return open != null && refs.IsDelegateType(open, requireSubclass: true) ? named : null;
    }

    // ---- materialization -----------------------------------------------------------------------

    // Local function slots use Fn; exact imported CLR signatures use the equivalent named Func/Action.
    // Read the latter's physical Invoke and close its owner parameters, without folding the Unit class to void.
    internal static TypeNode.Fn PhysicalFunctionShape(ReferenceMetadataIndex bindingReferences, TypeNode type, bool includeNominal = false)
    {
        if (type is TypeNode.Fn fn) return fn;
        if (type is not TypeNode.Fqn named) return null;
        var args = named.Args ?? Array.Empty<TypeNode>();
        TypeNode Close(TypeNode type) => CloseDelegateArgumentSlot(type, args, []);
        if (bindingReferences.LocalCanonicalDelegate(named) is { } local)
        {
            var selected = local.Methods.Value.Single();
            var localFamily = ClrDeclarationMatching.IsVoidNode(selected.Ret)
                ? "DotKt.Runtime.CompilerServices.KAction" : "DotKt.Runtime.CompilerServices.KFunc";
            return new TypeNode.Fn(false, Close(selected.Ret),
                selected.Params.Select(parameter => Close(parameter.Type)).ToArray(), null, localFamily);
        }
        if (ResolveOwnerType(named, refs: bindingReferences) is not Type owner || !bindingReferences.IsDelegateType(owner, requireSubclass: true)) return null;
        var family = ClrDeclarationMatching.CanonicalDelegateFamily(bindingReferences, owner);
        if (family == null && !includeNominal) return null;
        var invoke = owner.GetMethod("Invoke");
        if (invoke == null) return null;
        var signature = bindingReferences.LinkMethodSignature(invoke, required: true);
        var ret = Close(signature.Return);
        return new TypeNode.Fn(false, ret,
            signature.Parameters.Select(Close).ToArray(), null, family);
    }

    static TypeNode DelegateSlotCore(TypeNode type) => type switch {
        TypeNode.Nullable nullable => DelegateSlotCore(nullable.Of),
        TypeNode.Oblivious oblivious => DelegateSlotCore(oblivious.Of),
        _ => type,
    };

    static bool HasRepresentationSlotSeam(ReferenceMetadataIndex bindingReferences, IReadOnlyDictionary<string, string> localCarriers,
        TypeNode.Fn natural, TypeNode.Fn target)
    {
        static bool IsObject(TypeNode type) => type is TypeNode.Fqn { Args: null, Name: "object" or "System.Object" };
        bool Seam(TypeNode left, TypeNode right) => !SameDelegate(left, right, bindingReferences)
            // Distinct physical type variables are not delegate-compatible just
            // because they represent the same source parameter. Native witnesses
            // and storage companions cross through the ordinary value adapter.
            && (IsObject(left) || IsObject(right) || left is TypeNode.Tv || right is TypeNode.Tv);
        static bool NeedsNominalDowncast(ReferenceMetadataIndex references, IReadOnlyDictionary<string, string> localCarriers,
            TypeNode value, TypeNode destination) =>
            DelegateSlotCore(destination) is TypeNode.Fqn { Args: { Length: > 0 } } exact
            && DelegateSlotCore(value) is TypeNode.Fqn carrier
            && (exact.DeclarationAssembly == null && carrier.DeclarationAssembly == null
                && localCarriers?.TryGetValue(exact.Name, out var local) == true && local == carrier.Name
                || references?.IsReferenceExistentialCarrierOf(exact, carrier) == true);
        if (natural.DelegateParams.Length != target.DelegateParams.Length)
            throw new InvalidOperationException("Delegate slot parameter count differs from its construction");
        // Returns flow from the natural method to the destination delegate; parameters flow in reverse.
        // Exact->carrier reference covariance/contravariance is already delegate-compatible. Only the proven
        // carrier->exact direction needs the value adapter's checked conversion, never a byref conversion.
        return natural.DelegateParams.Zip(target.DelegateParams,
                (source, destination) => Seam(source, destination) || NeedsNominalDowncast(bindingReferences, localCarriers, destination, source))
            .Any(seam => seam)
            || Seam(natural.Ret, target.Ret) || NeedsNominalDowncast(bindingReferences, localCarriers, natural.Ret, target.Ret);
    }

    static bool NeedsSlotAdapter(ReferenceMetadataIndex bindingReferences, IReadOnlyDictionary<string, string> localCarriers, TypeNode.Fn natural, TypeNode.Fn target) =>
        HasRepresentationSlotSeam(bindingReferences, localCarriers, natural, target)
        || ((SignatureValueTypes.IsVoid(natural.Ret))
            != (SignatureValueTypes.IsVoid(target.Ret)));

    // Capture the natural delegate once. The adapter's Invoke owns the destination signature, and its body
    // crosses each representation seam explicitly. Generic parameters stand for complete slot types rather
    // than borrowing the enclosing method's frame or reproducing its constraints.
    internal sealed record DelegateAdapterPlan(TypeNode.Fn Frame, int Arity, TypeNode Return,
        TypeNode[] Parameters, int? GenericArity, TypeNode[] Arguments, bool PublishReturn = false,
        ReturnedFunction ResultFunction = null, bool PublishArguments = false,
        TypeNode.Fqn NominalSource = null, BirTypeParameter[] LexicalFrame = null,
        UnsignedArrayCallableBoundary UnsignedArrayBoundary = null);
    internal sealed record ReturnedFunction(TypeNode.Fn Selected, TypeNode.Fqn Slot, TypeNode.Fn Source, bool NativeSource);

    internal static UnsignedArrayCallableBoundary SelectUnsignedArrayCallbackBoundary(ReferenceMetadataIndex refs,
        UnsignedArrayCallableBoundary source, TypeNode.Fn natural, TypeNode.Fn target)
    {
        if (source == null || natural == null || target == null || source.Parameters.Length != natural.DelegateParams.Length
            || source.Parameters.Length != target.DelegateParams.Length) return null;
        bool Crosses(UnsignedArrayView view, TypeNode direct, TypeNode opaque) => view != null
            && SameDelegate(direct, view.Native, refs)
            && (refs.UnsignedView(opaque) == view || DelegateSlotCore(opaque) is TypeNode.Fqn {
                Args: null, Name: "object" or "System.Object" });
        var result = Crosses(source.Result, natural.Ret, target.Ret) ? source.Result : null;
        var parameters = source.Parameters.Select((view, i) => Crosses(view, natural.DelegateParams[i], target.DelegateParams[i])
            ? view : null).ToArray();
        return result != null || parameters.Any(view => view != null) ? new(result, parameters) : null;
    }

    // This is representation policy over immutable TypeNodes, shared by the
    // owning construction and final value-flow consumers.
    internal static DelegateAdapterPlan BoxedDelegateAdapterPlan(TypeNode.Fn natural, TypeNode.Fn target, ReferenceMetadataIndex refs = null)
    {
        var sourceParameters = natural.DelegateParams;
        var targetParameters = target.DelegateParams;
        var arity = sourceParameters.Length;
        var producesUnit = SignatureValueTypes.IsVoid(natural.Ret)
            && !SignatureValueTypes.IsVoid(target.Ret);
        if (producesUnit && target.Ret is not TypeNode.Fqn { Args: null, Name: "kotlin.Unit" or "object" or "System.Object" })
            throw new InvalidOperationException("Delegate return slot cannot receive the Unit singleton");
        var arguments = new List<TypeNode>();
        TypeNode Lift(TypeNode type)
        {
            // Void is a return-slot shape, not a CLR generic argument or a value to box.
            if (SignatureValueTypes.IsVoid(type)) return type;
            // A managed reference is a slot shape, never a generic argument. Equal slots share a variable,
            // preserving byref identity and avoiding box/unbox on unchanged (possibly byref-like) values.
            if (type is TypeNode.ByRef byRef) return new TypeNode.ByRef(Lift(byRef.Of));
            var index = arguments.FindIndex(argument => SameDelegate(argument, type, refs));
            if (index < 0) { index = arguments.Count; arguments.Add(type); }
            return new TypeNode.Tv("type", index);
        }
        var sourceFrame = new TypeNode.Fn(false, Lift(natural.Ret),
            sourceParameters.Select(Lift).ToArray(), null, natural.Clr);
        var targetFrame = targetParameters.Select(Lift).ToArray();
        var targetReturn = producesUnit ? target.Ret : Lift(target.Ret);
        return new(sourceFrame, arity, targetReturn, targetFrame, arguments.Count, arguments.ToArray());
    }

    // ONE delegate, TWO vocabularies. The natural side is spelled as the document spells a type — an arity-free
    // dotted name, a `nullable` wrapper, a function type still an `fn` — while the slot side was read off metadata,
    // where a generic name carries its arity backtick, `Nullable<T>` is an ordinary construction and a function type
    // is already its delegate. Comparing the two spellings directly answers "different" for every external
    // `Func`/`Action` parameter a Kotlin lambda fills, which would send the whole population down the retarget arm
    // and put a second spelling of the same type into CIR. Compare on a key that erases the vocabulary difference
    // and nothing else, so only a REAL difference of delegate identity is acted on.
    internal static bool SameDelegate(TypeNode natural, TypeNode slot, ReferenceMetadataIndex refs = null) =>
        PhysicalSlotIdentityKey(natural, refs, eraseOblivious: true) == PhysicalSlotIdentityKey(slot, refs, eraseOblivious: true);

    // Drop every `\u0060N` arity group, keeping the rest of the name — including `+` nesting, which truncating at the
    // first backtick would destroy and which distinguishes two different nested declarations.
    static string WithoutArity(string name)
    {
        if (name.IndexOf('\u0060') < 0) return name;
        var text = new System.Text.StringBuilder(name.Length);
        for (var i = 0; i < name.Length; i++)
        {
            if (name[i] != '\u0060') { text.Append(name[i]); continue; }
            i++;
            while (i < name.Length && char.IsAsciiDigit(name[i])) i++;
            i--;
        }
        return text.ToString();
    }

    // The declared return of a delegate's `Invoke`, in the instantiation the slot names. ECMA-335 II.14.6 gives a
    // delegate exactly one `Invoke`, so there is no candidate set; its return is read off the open declaration and
    // substituted positionally, exactly as the constructed type would report it.
    static TypeNode SlotInvokeReturn(ReferenceMetadataIndex bindingReferences, TypeNode.Fqn slot)
    {
        if (bindingReferences.LocalCanonicalDelegate(slot) is { } local)
            return CloseDelegateArgumentSlot(local.Methods.Value.Single().Ret, slot.Args ?? [], []);
        var open = ResolveOwnerType(slot, refs: bindingReferences);
        if (open == null) return null;
        var invoke = open.GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(m => m.Name == "Invoke").ToList();
        if (invoke.Count != 1)
            throw new InvalidOperationException(
                $"bir2cir: the delegate '{slot.Name}' has {invoke.Count} Invoke declarations, not one");
        return CloseDelegateArgumentSlot(bindingReferences.LinkMethodSignature(invoke[0], required: true).Return,
            slot.Args ?? [], []);
    }

    internal const string UnitFqn = "kotlin.Unit";

    // Replace the void-returning construction with a `newClosure` over an adapter that produces the Unit value the
    // slot's Invoke has to return. The original construction becomes the adapter's single capture, so its own
    // resolved constructor and Invoke keep describing the natural delegate.
    static DelegateAdapterPlan VoidDelegateAdapterPlan(ReferenceMetadataIndex bindingReferences, IReadOnlyDictionary<string, string> localCarriers,
        TypeNode.Fn naturalFn, TypeNode.Fqn slot, TypeNode slotReturn)
    {
        if (PhysicalFunctionShape(bindingReferences, slot, includeNominal: true) is TypeNode.Fn target
            && HasRepresentationSlotSeam(bindingReferences, localCarriers, naturalFn, target))
            return BoxedDelegateAdapterPlan(naturalFn, target, bindingReferences);
        // The value the adapter returns is the `Unit` singleton, so the slot's Invoke must be able to receive it.
        // Kotlin resolution only fills such a slot from a `Unit` lambda, so anything else is a producer defect
        // rather than a program this rule has to accept.
        if (slotReturn is not TypeNode.Fqn { Args: null } returnName
            || (returnName.Name != UnitFqn && returnName.Name != "object" && returnName.Name != "System.Object"))
            throw new InvalidOperationException(
                $"bir2cir: a Unit lambda fills '{slot.Name}', whose Invoke returns "
                + $"{TypeNode.ToJson(slotReturn)} — no Unit value can be produced for that slot");

        var parameters = naturalFn.DelegateParams;
        var frame = new TypeNode.Fn(false, new TypeNode.Fqn("void"),
            Enumerable.Range(0, parameters.Length).Select(i => (TypeNode)new TypeNode.Tv("type", i)).ToArray(),
            null, naturalFn.Clr);
        return new(frame, parameters.Length, slotReturn, null, null, parameters);
    }

    internal static string DelegateAdapterKey(DelegateAdapterPlan plan) =>
        DelegateAdapterKey(plan.Frame, plan.Arity, plan.Return, plan.Parameters, plan.GenericArity)
        + (plan.NominalSource is {} source ? "|nominal:" + TypeNode.ToJson(source) + "|" +
            string.Join(";", plan.LexicalFrame.Select(p => string.Join(",", p.SpecialConstraints.OrEmpty()) + ":" +
                string.Join(",", p.Constraints.OrEmpty().Select(TypeNode.ToJson)))) : "")
        + (plan.ResultFunction is {} result ? "|function-result:" + result.NativeSource + ":" + TypeNode.ToJson(result.Selected) : "")
        + (plan.UnsignedArrayBoundary is { } unsigned ? "|unsigned-array:" + Unsigned(unsigned.Result) + ":" +
            string.Join(";", unsigned.Parameters.Select(Unsigned)) : "")
        + (plan.PublishReturn ? "|native-array-return" : "") + (plan.PublishArguments ? "|native-array-arguments" : "");

    static string Unsigned(UnsignedArrayView view) => view == null ? "" : TypeNode.ToJson(view.Classifier);

    static string DelegateAdapterKey(TypeNode.Fn frame, int arity, TypeNode slotReturn,
        TypeNode[] slotParameters, int? genericArity) =>
        $"{TypeNode.ToJson(frame)}|{arity}|{genericArity}|{TypeNode.ToJson(slotReturn)}|"
            + (slotParameters == null ? "unit" : string.Join(";", slotParameters.Select(TypeNode.ToJson)));
}
