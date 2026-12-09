using System.Reflection;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ClrMemberResolution
{
    static void ResolveNativeTemplatesSource(IReadOnlySet<string> bindingLocalTypes, ReferenceMetadataIndex bindingReferences, BirGraphValue node)
    {
        switch (node)
        {
            case BirSpreadConcat value: ResolveNativeSpread(bindingLocalTypes, bindingReferences, value); break;
            case BirEventAccessorBody value: ResolveNativeEventBody(bindingLocalTypes, bindingReferences, value); break;
            case BirNullableNull value:
                if (!value.CtorRef.IsPresent) value.CtorRef = NativeNullableReference(bindingLocalTypes, bindingReferences, value.Elem.OrDefault(), "nullableNull");
                break;
            case BirNullableWrap or BirNullableValue:
                BindNullableValueConversion(bindingLocalTypes, bindingReferences, node);
                break;
            case BirNullableHasValue value:
                if (!value.HasValueRef.IsPresent) value.HasValueRef = NativeNullableReference(bindingLocalTypes, bindingReferences, value.Elem.OrDefault(), "nullableHasValue");
                break;
            case BirSafeValueCast value:
                if (!value.CtorRef.IsPresent) value.CtorRef = NativeNullableReference(bindingLocalTypes, bindingReferences, value.Elem.OrDefault(), "nullableWrap");
                break;
            case BirDelegateInvoke value:
                if (!value.InvokeRef.IsPresent)
                    value.InvokeRef = NativeInvokeReference(bindingLocalTypes, bindingReferences, value.FuncType.OrDefault(), "funcType");
                break;
            case BirNewArrayInit value:
                if (!value.InvokeRef.IsPresent)
                {
                    value.InvokeRef = NativeInvokeReference(bindingLocalTypes, bindingReferences, value.FuncType.OrDefault()
                        ?? NativeInitializerFunction(value.Init.OrDefault() as BirGraphValue), "init");
                    if (value.InvokeRef.Value.LocalDelegateSlot.HasValue && !value.FuncType.HasValue)
                        value.FuncType = value.InvokeRef.Value.DeclaringType;
                }
                break;
            case BirNewDelegate value:
                if (!value.DelegateCtorRef.IsPresent)
                    value.DelegateCtorRef = NativeDelegateConstructor(bindingLocalTypes, bindingReferences, value.FuncType.OrDefault(), "funcType");
                break;
            case BirNewClosure value:
                if (!value.DelegateCtorRef.IsPresent)
                    value.DelegateCtorRef = NativeDelegateConstructor(bindingLocalTypes, bindingReferences, value.FuncType.OrDefault(), "funcType");
                break;
            case BirNewBoundDelegate value:
                if (!value.DelegateCtorRef.IsPresent)
                    value.DelegateCtorRef = NativeDelegateConstructor(bindingLocalTypes, bindingReferences, value.FuncType.OrDefault(), "funcType");
                if (!value.InvokeRef.IsPresent)
                    value.InvokeRef = NativeInvokeReference(bindingLocalTypes, bindingReferences, value.FuncType.OrDefault(), "funcType");
                break;
            case BirBoundClrDelegate value:
                if (!value.DelegateCtorRef.IsPresent)
                    value.DelegateCtorRef = NativeDelegateConstructor(bindingLocalTypes, bindingReferences, value.FuncType.OrDefault()
                        ?? value.ClrType.OrDefault() ?? value.Type.OrDefault(), "type");
                break;
            case BirClrStaticDelegate value:
                if (!value.DelegateCtorRef.IsPresent)
                    value.DelegateCtorRef = NativeDelegateConstructor(bindingLocalTypes, bindingReferences, value.FuncType.OrDefault()
                        ?? value.ClrType.OrDefault() ?? value.Type.OrDefault(), "type");
                break;
        }
    }

    // Late value-flow rewriting binds its new conversion at construction.
    // The original call's selected declaration is already closed and unchanged.
    internal static void BindNullableValueConversion(IReadOnlySet<string> localTypes, ReferenceMetadataIndex refs, BirGraphValue node)
    {
        switch (node)
        {
            case BirNullableWrap wrap:
                if (!wrap.CtorRef.IsPresent) wrap.CtorRef = NativeNullableReference(localTypes, refs, wrap.Elem.OrDefault(), "nullableWrap");
                break;
            case BirNullableValue value:
                if (!value.ValueRef.IsPresent) value.ValueRef = NativeNullableReference(localTypes, refs, value.Elem.OrDefault(), "nullableValue");
                break;
            default: throw new ArgumentException("Expected a CLR Nullable<T> value conversion", nameof(node));
        }
    }

    static void ResolveNativeSpread(IReadOnlySet<string> bindingLocalTypes, ReferenceMetadataIndex bindingReferences, BirSpreadConcat node)
    {
        if (node.CtorRef.IsPresent) return;
        var element = node.Elem.OrDefault() ?? throw new InvalidOperationException(
            "bir2cir: spreadConcat states no readable elem and so names no accumulator type");
        var arguments = new[] { element };
        var open = ResolveOwnerType(new TypeNode.Fqn(SpreadOwner, arguments), refs: bindingReferences)
            ?? throw new InvalidOperationException(
                $"bir2cir: spreadConcat accumulates into '{SpreadOwner}', which does not resolve to a .NET type");
        var constructors = open.GetConstructors(BindingFlags.Public | BindingFlags.Instance)
            .Where(candidate => candidate.GetParameters().Length == 0).ToList();
        node.CtorRef = NativeReference(bindingLocalTypes, bindingReferences, ClrDeclarationMatching.TryPickUniqueCtor(bindingReferences, constructors, new List<TypeNode>(), arguments)
            ?? throw Missing(SpreadOwner, ".ctor"), MemberRefNode.Kinds.Ctor, open, arguments);
        var slot = new TypeNode.Tv("type", 0);
        node.AddRef = NativeSpreadMember(bindingLocalTypes, bindingReferences, open, arguments, "Add", new List<TypeNode> { slot });
        node.AddRangeRef = NativeSpreadMember(bindingLocalTypes, bindingReferences, open, arguments, "AddRange", new List<TypeNode> {
            new TypeNode.Fqn("System.Collections.Generic.IEnumerable", new TypeNode[] { slot }),
        });
        node.ToArrayRef = NativeSpreadMember(bindingLocalTypes, bindingReferences, open, arguments, "ToArray", new List<TypeNode>());
    }

    static BirMemberReference NativeSpreadMember(IReadOnlySet<string> bindingLocalTypes, ReferenceMetadataIndex bindingReferences, Type open, TypeNode[] arguments, string name, List<TypeNode> signature)
    {
        var candidates = open.GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(method => method.Name == name && method.GetParameters().Length == signature.Count).ToList();
        return NativeReference(bindingLocalTypes, bindingReferences, ClrDeclarationMatching.TryPickUnique(bindingReferences, candidates, signature, arguments) ?? throw Missing(SpreadOwner, name),
            MemberRefNode.Kinds.Method, open, arguments);
    }

    static void ResolveNativeEventBody(IReadOnlySet<string> bindingLocalTypes, ReferenceMetadataIndex bindingReferences, BirEventAccessorBody node)
    {
        if (node.Kind.OrDefault() == "raise")
        {
            if (!node.InvokeRef.IsPresent) node.InvokeRef = NativeInvokeReference(bindingLocalTypes, bindingReferences, node.DelegateType.OrDefault(), "delegateType");
            return;
        }
        if (node.CombineRef.IsPresent || node.Kind.OrDefault() is not ("add" or "remove") || !node.DelegateType.HasValue) return;
        var delegateType = new TypeNode.Fqn("System.Delegate");
        var open = ResolveOwnerType(delegateType, refs: bindingReferences) ?? throw new InvalidOperationException(
            "bir2cir: 'System.Delegate' does not resolve to a .NET type");
        var signature = new List<TypeNode> { delegateType, delegateType };
        BirMemberReference Select(string name)
        {
            var candidates = open.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Where(method => method.Name == name && method.GetParameters().Length == 2).ToList();
            var selected = ClrDeclarationMatching.TryPickUnique(bindingReferences, candidates, signature, Array.Empty<TypeNode>()) ?? throw new InvalidOperationException(
                $"bir2cir: 'System.Delegate.{name}(Delegate, Delegate)' does not resolve to one declaration");
            return NativeReference(bindingLocalTypes, bindingReferences, selected, MemberRefNode.Kinds.Method, open, Array.Empty<TypeNode>());
        }
        node.CombineRef = Select("Combine");
        node.RemoveRef = Select("Remove");
        var interlocked = ResolveOwnerType(new TypeNode.Fqn("System.Threading.Interlocked"), refs: bindingReferences)
            ?? throw new InvalidOperationException("bir2cir: 'System.Threading.Interlocked' does not resolve");
        var exchange = interlocked.GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(method => method.Name == "CompareExchange" && method.IsGenericMethodDefinition
                && method.GetGenericArguments().Length == 1 && method.GetParameters().Length == 3).ToList();
        if (exchange.Count != 1) throw new InvalidOperationException(
            $"bir2cir: 'Interlocked.CompareExchange<T>' resolves to {exchange.Count} declarations, not one");
        node.CompareExchangeRef = NativeReference(bindingLocalTypes, bindingReferences, exchange[0], MemberRefNode.Kinds.Method, interlocked, Array.Empty<TypeNode>());
    }

    static OptionalField<BirMemberReference> NativeNullableReference(IReadOnlySet<string> bindingLocalTypes, ReferenceMetadataIndex bindingReferences, TypeNode element, string kind)
    {
        if (element == null) return default;
        var arguments = new[] { element };
        var open = ResolveOwnerType(new TypeNode.Fqn(NullableFqn, arguments), refs: bindingReferences) ?? throw new InvalidOperationException(
            $"bir2cir: {kind} wraps '{NullableFqn}', which does not resolve to a .NET type");
        if (kind is "nullableNull" or "nullableWrap")
        {
            var constructors = open.GetConstructors(BindingFlags.Public | BindingFlags.Instance)
                .Where(candidate => candidate.GetParameters().Length == 1).ToList();
            var selected = ClrDeclarationMatching.TryPickUniqueCtor(bindingReferences, constructors, new List<TypeNode> { new TypeNode.Tv("type", 0) }, arguments)
                ?? throw new InvalidOperationException($"bir2cir: '{NullableFqn}' has no unique one-argument constructor for {kind}");
            return NativeReference(bindingLocalTypes, bindingReferences, selected, MemberRefNode.Kinds.Ctor, open, arguments);
        }
        var name = kind == "nullableHasValue" ? "get_HasValue" : "get_Value";
        var candidates = open.GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(method => method.Name == name && method.GetParameters().Length == 0).ToList();
        var accessor = ClrDeclarationMatching.TryPickUnique(bindingReferences, candidates, new List<TypeNode>(), arguments) ?? throw new InvalidOperationException(
            $"bir2cir: '{NullableFqn}.{name}' does not resolve to one declaration for {kind}");
        return NativeReference(bindingLocalTypes, bindingReferences, accessor, MemberRefNode.Kinds.PropertyAccessor, open, arguments);
    }

    static BirMemberReference NativeInvokeReference(IReadOnlySet<string> bindingLocalTypes, ReferenceMetadataIndex bindingReferences, TypeNode type, string key)
        => type == null ? throw new InvalidOperationException(
            $"bir2cir: a function-type call states no type under funcType/clrType/{key}")
            : DelegateInvokeReference(bindingLocalTypes, bindingReferences, type);

    static BirMemberReference NativeDelegateConstructor(IReadOnlySet<string> bindingLocalTypes, ReferenceMetadataIndex bindingReferences, TypeNode type, string key)
        => type == null ? throw new InvalidOperationException(
            $"bir2cir: a delegate construction states no function type under funcType/clrType/{key}")
            : DelegateConstructorReference(bindingLocalTypes, bindingReferences, type);

    // This is solely the old array-initializer's own funcType -> own sty read.
    // It is not a general expression type inference or executable subtree walk.
    static TypeNode NativeInitializerFunction(BirGraphValue initializer)
    {
        TypeNode function = null, stamp = null;
        initializer?.VisitOwnTypeFields((field, type) => {
            if (field == "funcType") function = type;
            if (field == "sty") stamp = type;
        });
        return function ?? stamp;
    }

    static BirMemberReference NativeReference(IReadOnlySet<string> bindingLocalTypes, ReferenceMetadataIndex bindingReferences, MethodBase selected, string kind, Type owner, TypeNode[] arguments)
        => BirMemberReference.FromPhysical(ClrMemberReferences.MemberRefOf(bindingReferences, bindingLocalTypes, selected, kind, owner, arguments));
}
