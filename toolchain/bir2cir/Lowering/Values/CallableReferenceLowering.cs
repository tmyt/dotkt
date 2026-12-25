using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// The typed invocation and the reflection view are two representations of
// the same produced Kotlin value. The existing invocation keeps its own
// signature and adaptation; no reflection member is discovered from it.
static class CallableReferenceLowering
{
    static readonly TypeNode.Fqn Object = new("System.Object");
    static readonly TypeNode.Fqn Text = new("System.String");
    static readonly TypeNode.Fqn Integer = new("System.Int32");
    static readonly TypeNode.Fqn Boolean = new("System.Boolean");

    internal static void MaterializeViews(BirFileDeclaration file, ReferenceMetadataIndex refs,
        IReadOnlyDictionary<string, MemberCallSubstitution.LocalIntrinsic> localIntrinsics)
    {
        var reflectionType = refs.PlatformTypeNode("System.Type");
        BirGraphValue Visit(BirGraphValue node)
        {
            if (node is IBirExecutablePayload or BirDefaultCarrier || node == null) return node;
            node.VisitChildSlots(slot => slot.Replace(Visit(slot.Value)));
            if (node is not BirCallableReference reference) return node;
            var invocation = reference.Invocation.Value;
            var shape = (TypeNode.Fn)reference.FuncType.Value;
            var target = reference.Target.Value;
            var token = reference.HasLexicalCaptures.OrDefault() ? Null() : target.Kind.Value switch {
                "kotlinMethod" or "kotlinStaticMethod" or "nativeMethod" => MethodToken(target, refs, localIntrinsics),
                "kotlinConstructor" or "nativeConstructor" => ConstructorToken(target, refs),
                "functionInvoke" => FunctionProtocolToken((TypeNode.Fn)target.Owner.Value),
                "flagsOperation" => FlagsProtocolToken(target.FlagsRole.Value),
                _ => throw new InvalidOperationException("An executable callable reference has no selected target"),
            };
            var bindingInputs = reference.Bound.Value;
            IEnumerable<TypeNode> ownerArguments = target.Owner.OrDefault() switch {
                TypeNode.Fqn enumOwner when target.Kind.Value == "flagsOperation" =>
                    [refs.ResolveFlagsEnum(enumOwner)?.EnumType
                        ?? throw new InvalidOperationException("Callable flags operation has no selected CLR enum")],
                TypeNode.Fqn owner => owner.Args ?? [],
                TypeNode.Fn function => function.DelegateParams.Append(function.Ret),
                _ => [],
            };
            var application = ownerArguments.Concat(target.TypeArgs.OrEmpty())
                .Concat(shape.DelegateParams).Append(shape.Ret);
            var helper = new TypeNode.Fn(false, Object, [Object, Text, Integer, Boolean, Object,
                new TypeNode.Array(reflectionType), new TypeNode.Array(Integer), new TypeNode.Array(Object)]);
            // The delegate can carry an exact byref-like return; the nominal
            // reflection object is a heap value and does not store that result.
            var reflectionResult = shape.Ret is TypeNode.Fqn named && refs.IsByRefLikeFqn(named) ? Object : shape.Ret;
            var call = LocalRuntimeStaticCalls.KotlinGenericCall(FunctionValueRepresentation.FunctionRuntime,
                "kotlinCallableReference", helper, helper, [reflectionResult], Object,
                new BirCast { Type = Object, E = OptionalField<IBirExpression>.Of(invocation) },
                new BirConstant { Type = Text, Value = new BirLiteral.TextLiteral(reference.SourceName.Value) },
                Number(shape.DelegateParams.Length),
                new BirConstant { Type = Boolean, Value = new BirLiteral.BooleanLiteral(shape.Suspend) }, token,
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
    // These selected protocols have no MethodDef. Their disjoint nonpositive
    // keys and exact applications cannot equal a private stdlib row token or
    // a MethodBase. Function invocation uses 0..-3, flags start at -4.
    static BirConstant FunctionProtocolToken(TypeNode.Fn owner) =>
        Number((owner.Suspend ? -2 : 0) + (owner.Reflective == true ? -1 : 0));
    static BirConstant FlagsProtocolToken(string role) =>
        Number(-4 - (ClrFlagsOperationLowering.OperationIndex(role)
            ?? throw new InvalidOperationException($"Unknown callable flags operation '{role}'")));
    static BirNewArray Vector(TypeNode element, IEnumerable<IBirExpression> values) =>
        new() { Elem = element, Elems = values.ToArray() };

    static IBirExpression MethodToken(BirCallableReferenceTarget target, ReferenceMetadataIndex refs,
        IReadOnlyDictionary<string, MemberCallSubstitution.LocalIntrinsic> localIntrinsics)
    {
        if (target.DeclarationId.OrDefault() is { } id && (localIntrinsics.ContainsKey(id) ||
            refs.TryDeclarationClrBinding(id, target.Owner.OrDefault() as TypeNode.Fqn, out _)))
            return ErasedStdlibToken(target, refs);
        if (target.Kind.Value == "kotlinMethod" && target.Owner.OrDefault() is { } owner)
        {
            // These Kotlin operation owners have no corresponding MethodDef of
            // their own. The executable adapter still has the selected meaning.
            if (owner is TypeNode.Array) return ErasedStdlibToken(target, refs);
            if (owner is TypeNode.Fqn alias && (refs.IsAliasedOwner(alias)
                || BirTypeLowering.UsesCompilerVocabulary(alias) && AliasHelperHoist.IsNativeArrayOwner(alias.Name)))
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
        if (refs.ErasedStdlibCallableRow(source) is not { } row) return Null();
        if (useLinkedHelper && !refs.CompilesStdlib
            && refs.EmittedMethodOf(source, requireCounterpart: false) is System.Reflection.MethodInfo physical)
            return RuntimeMethodDefinitions.SelectExternal(physical, refs);
        // Equality only: this boxed row belongs to the matching private stdlib
        // reference image, never an executable member token. The matching
        // runtime stdlib owns the cache; integers cannot equal MethodBase keys.
        return Number(row);
    }

    static IBirExpression ConstructorToken(BirCallableReferenceTarget target, ReferenceMetadataIndex refs)
    {
        if (target.Kind.Value == "kotlinConstructor" && target.Owner.Value is TypeNode.Fqn alias && refs.IsAliasedOwner(alias))
            return refs.ErasedStdlibCallableRow(refs.SelectedCallableReferenceConstructor(alias, target.DeclarationId.Value))
                is { } row ? Number(row) : Null();
        return new BirConstructorDefinition {
            PendingCallableTarget = FreezeSelection(target),
            FromHandleRef = ClrMemberReferences.FromMethodHandle(refs),
            Ret = ClrMemberReferences.ConstructorHandleResult(refs),
        };
    }

    // Read the open definition. The closed application is an independent
    // operand vector, not the declaring TypeDef's value-carrier projection.
    static BirCallableReferenceTarget FreezeSelection(BirCallableReferenceTarget source) => source with {
        DeclarationOwner = source.Owner.OrDefault() is TypeNode.Fqn owner
            ? SourceDeclarationType.Create(owner with {
                Args = owner.Args?.Select((_, index) => (TypeNode)new TypeNode.Tv("type", index)).ToArray(),
            }) : default(OptionalField<SourceDeclarationType>),
        Owner = default,
        TypeArgs = default,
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
