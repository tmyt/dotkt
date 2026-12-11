using System.Reflection;
using DotKt.Bir;

static partial class NetInteropBinding
{
    enum NativeCallKind { Restricted, Generic, EnumName, EnumOrdinal, EnumCompare, PropertyGet, PropertySet, ReceiverAsArgument, Method }
    sealed record CallSelection(TypeNode Owner, Type NativeType, string Method, bool Static, NativeCallKind Kind,
        bool ClearProperty = false, MethodInfo EnumApi = null, string NativeKey = null);
    sealed record Signatures(TypeNode[] Declaration, TypeNode[] Declared, TypeNode[] Generic, TypeNode[] Operator);

    static Signatures SelectSignatures(TypeNode[] arguments, TypeNode[] shapes, TypeNode[] signature)
        => new(arguments ?? shapes ?? signature, signature ?? shapes ?? arguments ?? Array.Empty<TypeNode>(),
            shapes ?? signature ?? Array.Empty<TypeNode>(), arguments ?? signature ?? Array.Empty<TypeNode>());

    internal static TypeNode[] NormalizeSignature(IReadOnlyList<TypeNode> signature, Type owner = null)
    {
        var parameters = owner?.GetGenericArguments() ?? Type.EmptyTypes;
        return signature?.Select(type => NormSigTv(type, parameters)).ToArray() ?? Array.Empty<TypeNode>();
    }

    // These decisions consume only declaration/metadata facts. Graph mutation
    // stays in the owning adapter; late users share the reflection helpers.
    static CallSelection SelectCall(ReferenceMetadataIndex refs, TypeNode ownerType, string method, bool staticCall,
        bool companionCall, string property, string visibility, int argumentCount, bool generic,
        IReadOnlyList<TypeNode> declarationArgs, IReadOnlyList<TypeNode> comparableSignature, string declarationIdentity,
        string nativeMethodKey)
    {
        var owner = UnwrapFqn(ownerType);
        if (owner == null) return null;
        var bare = ReferenceMetadataIndex.BareOwnerFqn(owner.Name);
        var reflectedOwner = refs.TryCompanionMetadataCarrier(owner, out var metadataCarrier) ? metadataCarrier : owner;
        bool? companionStatic = companionCall && refs.TryCompanionIsStatic(owner, out var resolvedStatic) ? resolvedStatic : null;
        var selected = refs.SelectedCallOwner(declarationIdentity, owner);
        var native = selected == null ? refs.ResolveNetType(owner) : null;
        if (selected == null && native == null && method == "invoke" && refs.IsClrDelegate(owner))
            native = ClrMemberResolution.ResolveOwnerType(owner, refs);
        Type emitted = selected ?? (reflectedOwner.KotlinAssembly != null ? refs.ResolveSelectedType(reflectedOwner) : null);
        if (emitted == null && native == null && companionStatic != null)
            emitted = refs.ResolveRefType(reflectedOwner);
        else if (emitted == null && native == null && refs.HasDotKtOwner(bare))
            emitted = refs.ResolveRefType(reflectedOwner);
        if (companionCall && companionStatic == null && method != null
            && ReferenceMetadataIndex.KotlinRichEnumStaticApi(emitted ?? native, method, declarationArgs.Count) is { } enumMethod)
            return new(ownerType, enumMethod.DeclaringType, enumMethod.Name, true, NativeCallKind.Method, EnumApi: enumMethod);
        if (companionCall && companionStatic == null)
            throw new InvalidOperationException($"DotKt companion call owner '{bare}' has no trusted companion carrier");
        if (companionStatic == false) return null;
        if (companionStatic != null)
        {
            native = emitted ?? native ?? refs.ResolveRefType(reflectedOwner)
                ?? throw new InvalidOperationException($"companion call owner '{bare}' is absent from the selected references");
            if (metadataCarrier != null && ownerType is TypeNode.Fqn direct)
                ownerType = metadataCarrier with { Args = direct.Args };
        }
        if (native == null && emitted?.IsEnum == true) native = emitted;
        if (native == null && !staticCall && method == "compareTo" && emitted is Type comparable
            && DeclaresPublicMethodNamed(comparable, "CompareTo") && IsComparableSelfCall(comparable, owner, comparableSignature))
            native = comparable;
        if (native == null) return null;
        if (nativeMethodKey != null)
        {
            // A projected member view can consume its receiver as the first
            // operand of an already selected static CLR declaration.
            var exactStatic = companionStatic ?? staticCall;
            var exactKind = visibility is "private" or "protected" or "internal" ? NativeCallKind.Restricted
                : !exactStatic && !DotKt.Toolchain.RawSignatureTypeProvider<object>.MethodKeyIsInstance(nativeMethodKey)
                    ? NativeCallKind.ReceiverAsArgument
                : generic ? NativeCallKind.Generic : NativeCallKind.Method;
            return new(exactStatic ? CloseStaticOwner(ownerType, native) : ownerType, native,
                DotKt.Toolchain.RawSignatureTypeProvider<object>.MethodKeyName(nativeMethodKey), exactStatic, exactKind,
                ClearProperty: property != null);
        }
        // Without the frontend's selected native key, only operations the
        // owner's own kind defines are bound here: a delegate's one Invoke, the
        // Comparable<T> self comparison, enum name/ordinal/comparison, and a
        // CLR property. Any other keyless member is a dropped selection.
        if (!staticCall && method == "invoke" && refs.IsClrDelegate(owner))
            return new(ownerType, native, "Invoke", false, NativeCallKind.Method,
                NativeKey: refs.NativeMethodKeyOf(DelegateInvoke(native)));
        var isStatic = companionStatic ?? (staticCall || native.IsAbstract && native.IsSealed
            || property is "get" or "set" && MemberIsStaticPropertyOrField(native, method));
        // A restricted member selected by its Kotlin declaration identity keeps
        // that identity; its referenced binding links it later.
        if (visibility is "private" or "protected" or "internal" && declarationIdentity != null)
        {
            var clearProperty = false;
            if (property is "index-get" or "index-set" && DefaultIndexerAccessor(native, property == "index-set") is { } accessor)
            { method = accessor; clearProperty = true; }
            return new(isStatic ? CloseStaticOwner(ownerType, native) : ownerType, native, method, isStatic, NativeCallKind.Restricted, clearProperty);
        }
        if (!isStatic && IsNetEnum(native) && property == "get" && method is "name" or "ordinal")
            return new(ownerType, native, method, false, method == "name" ? NativeCallKind.EnumName : NativeCallKind.EnumOrdinal);
        if (!isStatic && IsNetEnum(native) && method == "compareTo" && argumentCount == 1)
            return new(ownerType, native, method, false, NativeCallKind.EnumCompare);
        if (property is "get" or "set" && visibility is not ("private" or "protected" or "internal")
            && method != null && MemberIsPropertyOrField(native, method))
            return new(isStatic ? CloseStaticOwner(ownerType, native) : ownerType, native, method, isStatic,
                property == "get" ? NativeCallKind.PropertyGet : NativeCallKind.PropertySet);
        if (!isStatic && method == "compareTo" && IsComparableSelfCall(native, owner, comparableSignature))
            return new(ownerType, native, "CompareTo", false, NativeCallKind.Method,
                NativeKey: ClrMemberResolution.AuthoredMethodKey(refs, ownerType, "CompareTo", true, 0, comparableSignature));
        throw new InvalidOperationException($"bir2cir: CLR call '{bare}.{method}' carries no selected native method; "
            + "its frontend selection was not recorded");
    }

    // A CLR delegate type declares exactly one Invoke.
    static MethodInfo DelegateInvoke(Type type) =>
        ClrDeclarationMatching.SafeDef(type).GetMethod("Invoke", BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            ?? throw new InvalidOperationException($"bir2cir: delegate '{type.FullName}' declares no Invoke");

    static bool CompanionEventStatic(ReferenceMetadataIndex refs, TypeNode owner)
    {
        if (owner is not TypeNode.Fqn named) throw new InvalidOperationException("companion event has no owner");
        if (!refs.TryCompanionIsStatic(named, out var isStatic))
            throw new InvalidOperationException($"DotKt companion event owner '{named.Name}' has no trusted companion carrier");
        return isStatic;
    }

    static void ValidateSuspendCompanion(ReferenceMetadataIndex refs, TypeNode owner)
    {
        if (owner is not TypeNode.Fqn named || !refs.TryCompanionIsStatic(named, out var isStatic) || isStatic)
            throw new InvalidOperationException($"external companion callable reference owner '{owner}' has no trusted instance carrier");
    }

}
