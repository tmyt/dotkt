using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using DotKt.Toolchain;
using System.Reflection.Metadata;

// The typed invocation and the reflection view are two representations of
// the same produced Kotlin value. The existing invocation keeps its own
// signature and adaptation; no reflection member is discovered from it.
static class CallableReferenceLowering
{
    static readonly TypeNode.Fqn Object = new("System.Object");
    static readonly TypeNode.Fqn Text = new("System.String");
    static readonly TypeNode.Fqn Integer = new("System.Int32");
    static readonly TypeNode.Fqn Boolean = new("System.Boolean");
    enum ProtocolFamily { FunctionInvoke, Flags, Enum, Primitive, Iterator, Await, Comparison, ProjectedMethod, Adapted, CharacterSequence }
    enum AdaptationArgument { Omitted, Input, Vararg }

    internal static void MaterializeViews(BirFileDeclaration file, ReferenceMetadataIndex refs,
        IReadOnlyDictionary<string, MemberCallSubstitution.LocalIntrinsic> localIntrinsics)
    {
        var reflectionType = refs.PlatformTypeNode("System.Type");
        var lexicalTokens = new Dictionary<string, BirCallableReferenceTarget>(StringComparer.Ordinal);
        BirGraphValue Visit(BirGraphValue node)
        {
            if (node is IBirExecutablePayload or BirDefaultCarrier || node == null) return node;
            node.VisitChildSlots(slot => slot.Replace(Visit(slot.Value)));
            if (node is not BirCallableReference reference) return node;
            var invocation = reference.Invocation.Value;
            var shape = (TypeNode.Fn)reference.FuncType.Value;
            var target = ApplyNativeProjection(reference.Target.Value);
            var iterator = target.Kind.Value == "iterator" ? IteratorSlots(target, refs) : null;
            // Replays lift the same lexical declaration to distinct executable
            // MethodDefs. Reuse a complete selection only for the comparison
            // token; the invocation and application below remain independent.
            var tokenTarget = target;
            if (target.LexicalOrigin.OrDefault() is { } origin)
            {
                lexicalTokens.TryAdd(origin, target);
                tokenTarget = lexicalTokens[origin];
            }
            var token = target.Kind.Value switch {
                "nativeMethod" when target.ExternalMember.OrDefault()?.PairedMethodKey.OrDefault() is { } paired =>
                    ProtocolToken(ProtocolFamily.Comparison,
                        [MethodToken(target, refs, localIntrinsics),
                         MethodToken(target with { NativeKey = paired }, refs, localIntrinsics)]),
                // The selected projected operation is a different Kotlin
                // declaration from a direct reference to its backing MethodDef.
                "nativeMethod" when target.ExternalMember.HasValue =>
                    ProtocolToken(ProtocolFamily.ProjectedMethod, [MethodToken(target, refs, localIntrinsics)]),
                "kotlinMethod" or "kotlinStaticMethod" or "nativeMethod" => MethodToken(tokenTarget, refs, localIntrinsics),
                "stdlibContractMethod" => StdlibDeclarationToken(refs.SelectedStdlibDefinitionKey(target.DeclarationId.Value)),
                "kotlinConstructor" or "nativeConstructor" => ConstructorToken(target, refs),
                "functionInvoke" => FunctionProtocolToken((TypeNode.Fn)target.Owner.Value),
                "flagsOperation" => ProtocolToken(ProtocolFamily.Flags, [TextValue(target.OperationRole.Value)]),
                "enumOperation" => ProtocolToken(ProtocolFamily.Enum, [TextValue(target.OperationRole.Value)]),
                "primitiveOperation" => ProtocolToken(ProtocolFamily.Primitive, [TextValue(target.OperationRole.Value)]),
                "iterator" => MethodProtocolToken(ProtocolFamily.Iterator, iterator.Select(slot => slot.Definition), refs),
                "await" => MethodProtocolToken(ProtocolFamily.Await,
                    refs.AwaitReferenceMethods(AwaitProtocol.Decode(target.AwaitProtocol.Value)), refs),
                _ => throw new InvalidOperationException("An executable callable reference has no selected target"),
            };
            var adaptation = reference.Adaptation.OrDefault();
            if (adaptation != null && token is not BirConstant { Value.Value: BirLiteral.NullLiteral })
                token = AdaptedToken(token, adaptation);
            var bindingInputs = reference.Bound.Value;
            IEnumerable<TypeNode> ownerArguments = target.Owner.OrDefault() switch {
                TypeNode.Fqn enumOwner when target.Kind.Value == "flagsOperation" =>
                    [refs.ResolveFlagsEnum(enumOwner)?.EnumType
                        ?? throw new InvalidOperationException("Callable flags operation has no selected CLR enum")],
                TypeNode.Fqn enumOwner when target.Kind.Value == "enumOperation" => [enumOwner],
                TypeNode.Fqn view when iterator != null => new[] { view }.Concat(iterator.Select(slot => slot.Owner)),
                TypeNode.Fqn owner => owner.Args ?? [],
                TypeNode.Fn function => function.DelegateParams.Append(function.Ret),
                _ => [],
            };
            var application = ownerArguments.Concat(target.TypeArgs.OrEmpty())
                .Concat(shape.DelegateParams).Append(shape.Ret);
            var helper = new TypeNode.Fn(false, Object, [Object, Text, Integer, Boolean, Object, Boolean,
                new TypeNode.Array(reflectionType), new TypeNode.Array(Integer), new TypeNode.Array(Object)]);
            // The delegate can carry an exact byref-like return; the nominal
            // reflection object is a heap value and does not store that result.
            var reflectionResult = shape.Ret is TypeNode.Fqn named && refs.IsByRefLikeFqn(named) ? Object : shape.Ret;
            var call = LocalRuntimeStaticCalls.KotlinGenericCall(FunctionValueRepresentation.FunctionRuntime,
                "kotlinCallableReference", helper, helper, [reflectionResult], Object,
                new BirCast { Type = Object, E = OptionalField<IBirExpression>.Of(invocation) },
                adaptation == null ? TextValue(reference.SourceName.Value) : new BirConstant {
                    Type = Text, Value = new BirLiteral.NullLiteral(),
                },
                Number(shape.DelegateParams.Length),
                BooleanValue(shape.Suspend), token,
                // The declaration is the same across activations, but the
                // invocation must keep the environment from this activation.
                // System.Type cannot distinguish two applications whose
                // nested functions erase to the same IFunctionN. Their
                // declaration can compare equal but their adapters differ.
                BooleanValue(!reference.HasLexicalCaptures.OrDefault()
                    && !application.Any(FunctionValueRepresentation.ContainsWideFunction)),
                Vector(reflectionType, token is BirConstant { Value.Value: BirLiteral.NullLiteral } ? [] :
                    application.Select(type => type is null or TypeNode.Star
                        ? (IBirExpression)new BirConstant { Type = reflectionType, Value = new BirLiteral.NullLiteral() }
                        : new BirClassReference { Type = type })),
                Vector(Integer, bindingInputs.Select(binding => Number(binding.Position.Value))),
                Vector(Object, bindingInputs.Select(binding => binding.Value.Value)));
            return new BirCast { Type = shape, E = call };
        }
        Visit(file);
    }

    static BirConstant Null() => new() { Type = Object, Value = new BirLiteral.NullLiteral() };
    static BirConstant Number(int value) => new() { Type = Integer, Value = new BirLiteral.IntegerLiteral(value) };
    static BirConstant TextValue(string value) => new() { Type = Text, Value = new BirLiteral.TextLiteral(value) };
    static BirConstant BooleanValue(bool value) => new() { Type = Boolean, Value = new BirLiteral.BooleanLiteral(value) };
    static BirNewArray FunctionProtocolToken(TypeNode.Fn owner) =>
        ProtocolToken(ProtocolFamily.FunctionInvoke, [BooleanValue(owner.Suspend), BooleanValue(owner.Reflective == true)]);

    // A compound protocol token is disjoint from scalar keys and other
    // families. It identifies the selected declaration or compiler operation;
    // the separate type vector owns applications.
    static BirNewArray ProtocolToken(ProtocolFamily family, IEnumerable<IBirExpression> identities) =>
        Vector(Object, identities.Prepend(Number((int)family)));

    // A portable declaration key is a scalar string, disjoint from MethodBase and
    // the compound protocol arrays. It also stays scalar when a pending
    // method definition is bound inside an already built adaptation token.
    static BirConstant StdlibDeclarationToken(StdlibDefinitionKey key) => TextValue(key.TokenText());

    static BirNewArray AdaptedToken(IBirExpression token, BirCallableReferenceAdaptation adaptation)
    {
        // Compare one flat vector, including the selected declaration's
        // protocol identity when it has more than one CLR slot.
        IBirExpression[] selection = token is BirNewArray protocol ? protocol.Elems.Value : [token];
        IEnumerable<IBirExpression> Identity()
        {
            yield return Number(selection.Length);
            foreach (var entry in selection) yield return entry;
            yield return BooleanValue(adaptation.DiscardsResult.OrDefault());
            yield return BooleanValue(adaptation.SuspendConversion.OrDefault());
            foreach (var argument in adaptation.Arguments.Value)
            {
                if (argument.Input.HasValue)
                {
                    yield return Number((int)AdaptationArgument.Input);
                    yield return Number(argument.Input.Value);
                }
                else if (argument.Vararg.HasValue)
                {
                    yield return Number((int)AdaptationArgument.Vararg);
                    yield return Number(argument.Vararg.Value.Length);
                    foreach (var element in argument.Vararg.Value)
                    {
                        yield return Number(element.Input.Value);
                        yield return BooleanValue(element.Spread.OrDefault());
                    }
                }
                else yield return Number((int)AdaptationArgument.Omitted);
            }
        }
        return ProtocolToken(ProtocolFamily.Adapted, Identity());
    }

    static BirNewArray MethodProtocolToken(ProtocolFamily family, IEnumerable<System.Reflection.MethodInfo> methods,
        ReferenceMetadataIndex refs) =>
        ProtocolToken(family, methods.Select(method => (IBirExpression)RuntimeMethodDefinitions.SelectExternal(method, refs)));

    static BirCallableReferenceTarget ApplyNativeProjection(BirCallableReferenceTarget target)
    {
        if (target.Kind.Value != "nativeMethod" || target.ExternalMember.OrDefault() is not { } projection) return target;
        // Close the actual selected declaring frame while its Kotlin
        // applications are still available. The receiver is a separate
        // operand and can implement more than one such view.
        if (RawSignatureTypeProvider<object>.MethodKeyIsInstance(target.NativeKey.Value))
            return target with { Owner = NetInteropBinding.SelectedProjectedInstanceOwner(target.Owner.Value, projection) };
        var arguments = target.TypeArgs.OrEmpty();
        var (owner, methodArity) = NetInteropBinding.SelectedProjectedStaticFrame(projection, arguments);
        return target with { Owner = owner, TypeArgs = arguments[..methodArity] };
    }

    static ProjectedNativeIterator.Slot[] IteratorSlots(BirCallableReferenceTarget target, ReferenceMetadataIndex refs)
    {
        var projection = target.ExternalMember.Value;
        var descriptor = NativeIteratorProtocol.Decode((TypeNode.Fqn)projection.Owner.Value.Type,
            projection.Member.Value, projection.IteratorProtocol.Value);
        var protocol = ProjectedNativeIterator.Protocol.Bind(refs, descriptor, ((TypeNode.Fqn)target.Owner.Value).Args ?? []);
        return [protocol.Factory, protocol.Advance, protocol.Current];
    }

    static BirNewArray Vector(TypeNode element, IEnumerable<IBirExpression> values) =>
        new() { Elem = element, Elems = values.ToArray() };

    static IBirExpression MethodToken(BirCallableReferenceTarget target, ReferenceMetadataIndex refs,
        IReadOnlyDictionary<string, MemberCallSubstitution.LocalIntrinsic> localIntrinsics)
    {
        // This slot dispatches over CLR strings and nominal Kotlin receivers;
        // the synthetic CLR interface MethodDef alone does not describe it.
        if (target.Kind.Value == "kotlinMethod" && target.Owner.OrDefault() is TypeNode.Fqn text
            && TypedCharSequenceIdentity.IsPhysicalCharSequence(text)
            && LogicalText.SelectedCharacterSlot(target.DeclarationId.OrDefault()) is { } slot)
            return ProtocolToken(ProtocolFamily.CharacterSequence, [Number((int)slot)]);
        if (target.DeclarationId.OrDefault() is { } id && (localIntrinsics.ContainsKey(id) ||
            refs.TryDeclarationClrBinding(id, target.Owner.OrDefault() as TypeNode.Fqn, out _)))
            return ErasedStdlibToken(target, refs);
        if (target.Kind.Value == "kotlinMethod" && target.Owner.OrDefault() is { } owner)
        {
            // These Kotlin operation owners have no corresponding MethodDef of
            // their own. The executable adapter still has the selected meaning.
            if (owner is TypeNode.Array) return ErasedStdlibToken(target, refs);
            if (owner is TypeNode.Fqn alias && HasErasedOwner(alias, refs))
                target = target with { Kind = "erasedMethod" };
        }
        return new BirMethodDefinition {
            PendingCallableTarget = FreezeSelection(target),
            FromHandleRef = ClrMemberReferences.FromMethodHandle(refs),
            Ret = ClrMemberReferences.MethodHandleResult(refs),
        };
    }

    static IBirExpression ErasedStdlibToken(BirCallableReferenceTarget target, ReferenceMetadataIndex refs,
        bool useLinkedHelper = false)
    {
        var owner = DeclaringOwner(target) ?? target.Owner.OrDefault() as TypeNode.Fqn;
        var source = refs.SelectedCallableReferenceMethod(owner, target.DeclarationId.Value,
            isStatic: target.Kind.Value == "kotlinStaticMethod");
        if (!refs.IsPrivateStdlibCallable(source)) return Null();
        if (useLinkedHelper && !refs.CompilesStdlib
            && refs.EmittedMethodOf(source, requireCounterpart: false) is System.Reflection.MethodInfo physical)
            return RuntimeMethodDefinitions.SelectExternal(physical, refs);
        var key = refs.CompilesStdlib
            ? refs.OwnedStdlibDefinitionKey(HandleKind.MethodDefinition, target.DeclarationId.Value)
            : refs.SelectedStdlibDefinitionKey(ReferenceMetadataReader.ReadMethodDefinitionId(source));
        return StdlibDeclarationToken(key);
    }

    static IBirExpression ConstructorToken(BirCallableReferenceTarget target, ReferenceMetadataIndex refs)
    {
        if (target.Kind.Value == "kotlinConstructor" && target.Owner.Value is TypeNode.Fqn alias && HasErasedOwner(alias, refs))
            // No executable constructor handle describes this selection.
            return StdlibDeclarationToken(refs.CompilesStdlib
                ? refs.OwnedStdlibDefinitionKey(HandleKind.MethodDefinition, target.DeclarationId.Value)
                : refs.SelectedStdlibDefinitionKey(target.DeclarationId.Value));
        return new BirConstructorDefinition {
            PendingCallableTarget = FreezeSelection(target),
            FromHandleRef = ClrMemberReferences.FromMethodHandle(refs),
            Ret = ClrMemberReferences.ConstructorHandleResult(refs),
        };
    }

    static bool HasErasedOwner(TypeNode.Fqn owner, ReferenceMetadataIndex refs) => refs.IsAliasedOwner(owner)
        || BirTypeLowering.UsesCompilerVocabulary(owner) && AliasHelperHoist.IsNativeArrayOwner(owner.Name);

    // Read the open definition. The closed application is an independent
    // operand vector, not the declaring TypeDef's value-carrier projection.
    static BirCallableReferenceTarget FreezeSelection(BirCallableReferenceTarget source) => source with {
        DeclarationOwner = source.Owner.OrDefault() is TypeNode.Fqn owner
            ? SourceDeclarationType.Create(owner with {
                Args = owner.Args?.Select((_, index) => (TypeNode)new TypeNode.Tv("type", index)).ToArray(),
            }) : default(OptionalField<SourceDeclarationType>),
        Owner = default,
        TypeArgs = default,
        ExternalMember = default,
    };

    internal static TypeNode.Fqn DeclaringOwner(BirCallableReferenceTarget target) =>
        target.DeclarationOwner.OrDefault()?.Type as TypeNode.Fqn;

    internal static void BindReferencedTargets(BirFileDeclaration root, ReferenceMetadataIndex refs)
    {
        BirGraphValue Visit(BirGraphValue node)
        {
            if (node is IBirExecutablePayload or BirDefaultCarrier || node == null) return node;
            node.VisitChildSlots(slot => slot.Replace(Visit(slot.Value)));
            if (node is BirConstructorDefinition { PendingCallableTarget.HasValue: true } constructor)
            {
                var ctorTarget = constructor.PendingCallableTarget.Value;
                var ctorOwner = DeclaringOwner(ctorTarget);
                var selected = ctorTarget.Kind.Value == "nativeConstructor"
                    ? refs.SelectedNativeConstructor(refs.ResolveSelectedType(ctorOwner), ctorTarget.NativeKey.Value)
                    : refs.SelectedReferenceConstructor(ctorOwner, ctorTarget.DeclarationId.Value);
                var emitted = (System.Reflection.ConstructorInfo)refs.EmittedMethodOf(selected);
                var declaringType = ClrMemberReferences.OpenDeclarationOf(emitted).DeclaringType;
                var frame = declaringType.GetGenericArguments().Select(parameter =>
                    (TypeNode)new TypeNode.Tv("type", parameter.GenericParameterPosition)).ToArray();
                constructor.MemberRef = ClrMemberReferences.MemberRefOf(refs, null, emitted, MemberRefNode.Kinds.Ctor,
                    declaringType, frame);
                constructor.PendingCallableTarget = default;
                return node;
            }
            if (node is not BirMethodDefinition { PendingCallableTarget.HasValue: true } token) return node;
            var target = token.PendingCallableTarget.Value;
            var owner = DeclaringOwner(target);
            if (target.Kind.Value == "erasedMethod") return (BirGraphValue)ErasedStdlibToken(target, refs, useLinkedHelper: true);
            System.Reflection.MethodInfo declaration;
            if (target.Kind.Value == "nativeMethod")
                declaration = ClrDeclarationMatching.DeclaredForNativeKey(refs, refs.ResolveSelectedType(owner), target.NativeKey.Value);
            else
                declaration = refs.SelectedCallableReferenceMethod(owner, target.DeclarationId.Value,
                    isStatic: target.Kind.Value == "kotlinStaticMethod");
            if (declaration == null)
                throw new InvalidOperationException(
                    $"Callable reference has no declaration for selected {target.Kind.Value} '{target.DeclarationId.OrDefault() ?? target.NativeKey.OrDefault()}' on '{owner?.Name}'");
            token.MemberRef = RuntimeMethodDefinitions.SelectExternal((System.Reflection.MethodInfo)refs.EmittedMethodOf(declaration), refs).MemberRef;
            token.PendingCallableTarget = default;
            return node;
        }
        Visit(root);
    }
}
