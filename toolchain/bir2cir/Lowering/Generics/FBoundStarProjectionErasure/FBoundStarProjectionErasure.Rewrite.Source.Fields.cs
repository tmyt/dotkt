using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class FBoundStarProjectionErasure
{
    static BirCallInstance LocalFieldAccessor(TypeNode.Fqn owner, MethodDefinitionIdentity definition, string name,
        string role, IBirExpression receiver, IBirExpression[] arguments, TypeNode result) => new() {
            Target = BirInstanceTarget.Lowered(BirGraphValue.CopyType(owner)), Method = name, LocalMethodDefinition = definition,
            Recv = OptionalField<IBirExpression>.Of(receiver), Args = arguments, Virtual = true,
            Ret = BirGraphValue.CopyType(result), PropertyName = name, PropertyAccessor = role,
        };

    static TypeNode.Fqn ProtectedFieldQualifier(BirGraphValue node, IBirExpression receiver, TypeNode.Fqn owner,
        SourceBodyScope scope, SourceRewriteState state)
    {
        var visibility = node switch {
            BirFieldGet n => n.MemberVisibility.OrDefault(),
            BirSetField n => n.MemberVisibility.OrDefault(),
            BirFieldSetExpression n => n.MemberVisibility.OrDefault(),
            BirLateinitGet n when !n.Static.OrDefault() => n.MemberVisibility.OrDefault(),
            _ => null,
        };
        if (visibility != "protected" || receiver is not BirGraphValue value || receiver is BirThis
            || SourceExactOuter(value) && !state.SharedOuters.Contains(owner.Name))
            return null;
        var source = StripSourceNullability(value.ErasedValueVariableFact.OrDefault() ?? SourceCarrierExpressionType(value));
        if (source is TypeNode.Fqn nominal)
        {
            // A closed Kotlin construction can still use its carrier as an
            // ordinary value. Preserve the selected nominal frame for the
            // storage slot, but do not rewrite an exact physical receiver.
            var recorded = state.ProjectedType(value);
            var selected = recorded ?? nominal;
            var lowered = StripSourceNullability(state.Projection.Rewrite(nominal));
            return (recorded != null || lowered is TypeNode.Fqn projected && state.Projection.IsCarrierOf(selected, projected))
                && !ContainsExistentialProjection(selected) && state.ProjectArguments(selected, owner) != null
                ? selected : null;
        }
        if (source is not TypeNode.Tv variable) return null;
        var matches = new Dictionary<string, TypeNode.Fqn>(StringComparer.Ordinal);
        void Consider(TypeNode.Fqn bound)
        {
            // The erased companion bound is not an additional qualifying class.
            if (!ContainsExistentialProjection(bound) && state.ProjectArguments(bound, owner) != null)
                matches.TryAdd(SupertypeGraph.TypeKey(bound), bound);
        }
        VisitConstraintBounds(variable, scope.TypeParameters, scope.MethodParameters, Consider);
        if (matches.Count == 0)
        {
            // A lifted capture can already be read through a physical
            // storage companion. Use that slot's original parameter and
            // remap the frozen bound into the current closure frame.
            GenericArrayStorageLowering.SourceTypeOperationFrame Frame(string kind) => kind switch {
                "type" => scope.OwnerFrame, "method" => scope.MethodFrame, _ => null,
            };
            var seen = new HashSet<(string, int)>();
            void Visit(TypeNode.Tv captured)
            {
                var declaration = Frame(captured.Scope);
                var frame = declaration?.Frame;
                if (frame != null && (captured.I < 0 || captured.I >= frame.PhysicalArity)) return;
                var sourceIndex = frame?.PhysicalSlot(captured.I).SourceIndex ?? captured.I;
                if (!seen.Add((captured.Scope, sourceIndex)) || declaration?.SourceBounds?.GetValueOrDefault(sourceIndex) is not { } bounds)
                    return;
                foreach (var bound in bounds)
                    switch (TypedExecutableFrames.RewriteType(bound, argument => {
                        var argumentFrame = Frame(argument.Scope)?.Frame;
                        return argumentFrame != null && argument.I >= 0 && argument.I < argumentFrame.SourceArity
                            ? argumentFrame.Variable(argument, NullableRepresentationFrame.Role.Ordinary) : null;
                    }))
                    {
                        case TypeNode.Fqn named: Consider(named); break;
                        case TypeNode.Tv parameter: Visit(parameter); break;
                    }
            }
            Visit(variable);
        }
        return matches.Count == 1 ? matches.Values.Single() : null;
    }

    static TypeNode.Fqn ProtectedFieldHost(TypeNode.Fqn qualifier, TypeNode.Fqn owner,
        SourceBodyScope scope, SourceRewriteState state)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        for (var name = scope.ThisType?.Name; name != null && visited.Add(name)
            && state.Definition(name) is { } type; name = type.SemanticOwner.OrDefault() ?? type.NestedIn.OrDefault())
        {
            if (type.Kind.OrDefault() != "class") continue;
            var slots = TypeParameterFrame.Count(type);
            var host = new TypeNode.Fqn(name, slots == 0 ? null :
                Enumerable.Range(0, slots).Select(i => (TypeNode)new TypeNode.Tv("type", i)).ToArray());
            if (state.ProjectArguments(host, owner) != null && state.ProjectArguments(qualifier, host) != null)
                return host;
        }
        return null;
    }

    static BirGraphValue BindProjectedFieldStorageSource(BirGraphValue node, SourceRewriteState state,
        SourceBodyScope scope = null)
    {
        var (ownerType, name, receiver, value, result) = node switch {
            BirFieldGet field => (field.OwnerType.OrDefault(), field.Name.OrDefault(), field.Recv.OrDefault(),
                (IBirExpression)null, field.Ret.OrDefault() ?? field.MemberType.OrDefault() ?? field.Sty.OrDefault()),
            BirLateinitGet field => (field.OwnerType.OrDefault(), field.Name.OrDefault(), field.Recv.OrDefault(),
                (IBirExpression)null, field.Ret.OrDefault() ?? field.MemberType.OrDefault() ?? field.Sty.OrDefault()),
            BirFieldSetExpression field => (field.OwnerType.OrDefault(), field.Name.OrDefault(), field.Recv.OrDefault(),
                field.Value.OrDefault(), field.Ret.OrDefault() ?? field.MemberType.OrDefault()),
            BirSetField field => (field.OwnerType.OrDefault(), field.Name.OrDefault(), field.Recv.OrDefault(),
                field.Value.OrDefault(), field.MemberType.OrDefault()),
            _ => (null, null, null, null, null),
        };
        if (ownerType is not TypeNode.Fqn owner || name == null || receiver == null) return node;
        var originalReceiver = receiver;
        var qualifier = scope == null ? null : ProtectedFieldQualifier(node, receiver, owner, scope, state);
        var host = qualifier == null ? null : ProtectedFieldHost(qualifier, owner, scope, state);
        BirGraphValue BindProtected() => qualifier is { Args.Length: > 0 } && host is { Args.Length: > 0 }
            ? BindProjectedProtectedStorageSource(node, owner, originalReceiver, value, result, qualifier, host, state)
            : node;
        if (qualifier != null)
        {
            var direct = qualifier.Args is not { Length: > 0 } ? qualifier : host is { Args: null } ? host : null;
            var qualified = new BirCast { Type = BirGraphValue.CopyType(direct ?? qualifier), E = OptionalField<IBirExpression>.Of(receiver) };
            // A nominal class proves family access for the actual storage. A
            // projected receiver is usable only by the selected carrier slot;
            // do not change the operand of a surviving direct field access.
            if (direct != null)
                ConstrainedTypeParameterReceiverBinding.SetSourceReceiver(node, qualified);
            else
                state.ProjectionFact(qualified, qualifier);
            receiver = qualified;
        }
        if (node is BirFieldGet addressed && addressed._nativeFieldAddress.OrDefault())
            return BindProtected();
        if (SourceExactOuter(node) || receiver is BirThis && (owner.DeclarationAssembly == null || owner.Args == null ||
                state.References.OwnerConstructorPlan(owner) == null)
            || SourceExactOuter((BirGraphValue)receiver) && !state.SharedOuters.Contains(owner.Name)) return node;
        var setter = node is BirFieldSetExpression or BirSetField;
        var role = setter ? "set" : "get";
        IBirExpression[] arguments = setter ? [value] : [];
        var returnType = setter ? new TypeNode.Fqn("kotlin.Unit") : result;
        BirCallInstance call;
        BirGraphValue bound;
        if (owner.DeclarationAssembly == null)
        {
            var storage = node.LocalFieldDefinition;
            var target = setter ? storage?.ProjectedSetter : storage?.ProjectedGetter;
            if (target == null) return BindProtected();
            call = LocalFieldAccessor(owner, target, name, role, receiver, arguments, returnType);
            bound = BindInheritedStarMemberSource(call, state);
            // Only a successful projection replaces the selected field accessor
            // with its interface slot. That slot can be assembly-private.
            if (call.LocalMethodDefinition == target) return BindProtected();
        }
        else
        {
            var (member, fieldKey) = node switch {
                BirFieldGet read => (read.MemberRef.OrDefault(), read.NativeFieldKey.OrDefault()),
                BirFieldSetExpression write => (write.MemberRef.OrDefault(), write.NativeFieldKey.OrDefault()),
                BirSetField write => (write.MemberRef.OrDefault(), write.NativeFieldKey.OrDefault()),
                BirLateinitGet read => (read.FieldRef.OrDefault(), null),
                _ => default,
            };
            if (member is { Kind.HasValue: true } && member.Kind.Value != MemberRefNode.Kinds.Field) return node;
            var field = member != null ? state.References.ResolveSelectedField(member, isStatic: false)
                : fieldKey != null ? NetInteropBinding.SelectedProjectedField(state.References, owner, fieldKey, false, out _, out _)
                : LocalFieldDefinitions.PublishedFieldId(node, owner) is { } id
                    ? state.References.ReadPublishedField(state.References.ResolveSelectedType(owner), id, isStatic: false) : null;
            var projection = state.References.ProjectedFieldSlot(field, setter);
            // A lexical receiver can inherit a different implementation of
            // this FieldDef. The published carrier accessor covers both.
            if (projection == null || (receiver is BirThis ? owner.Args :
                ProjectedReceiverArguments(owner, receiver, null, state)) is not { } ownerArguments)
                return BindProtected();
            var slot = projection.Slot;
            var signature = slot.SignatureParameters ?? slot.ParamTypeNodes;
            if (projection.DeclarationResult.Equals(returnType))
                returnType = CloseDeclarationType(projection.DeclarationResult, owner.Args, []);
            call = new SelectedKotlinInstance(projection.Owner, slot.PublishedPhysicalId, slot.Name)
                .Call(OptionalField<IBirExpression>.Of(receiver), signature.Select(BirGraphValue.CopyType).ToArray(),
                    arguments, BirGraphValue.CopyType(returnType)) with {
                        PropertyName = name, PropertyAccessor = role,
                        CalleeParams = signature.Select(BirGraphValue.CopyType).ToArray(),
                    };
            bound = AlignProjectedInvocation(call, state.References.ProjectedInvocationResult(slot) ?? slot.ReturnType,
                projection.DeclarationResult, ownerArguments, [], state);
        }
        // Result conversion can wrap the accessor in an arbitrary expression.
        // Only the call itself carries the selected slot.
        if (owner.DeclarationAssembly != null && (call.OwnerType.OrDefault() is not TypeNode.Fqn physical
            || !IsExistentialPhysicalCarrier(physical, state.Owners, state.References))) return BindProtected();
        // The receiver and assigned value move into the selected call. A
        // statement write remains a statement; no executable operand is cloned.
        return node is BirSetField ? new BirExpressionStatement { Expr = OptionalField<IBirExpression>.Of((IBirExpression)bound) } : bound;
    }

    // Record a source getter's exact storage while its body still describes
    // Kotlin access. Representation casts later in that body do not reselect it.
    internal static void CaptureCanonicalSourceFieldGetters(IReadOnlyList<BirFileDeclaration> files)
    {
        foreach (var type in files.SelectMany(file => file.Types.OrEmpty()))
            foreach (var getter in type.Methods.OrEmpty())
                if (KotlinPropertyAccessors.TryIdentity(getter, out var property, out var role) && role == "get"
                    && getter.Params.OrEmpty().Length == 0 && getter.TypeParams.OrEmpty().Length == 0
                    && getter.Body.OrEmpty().Where(statement => statement is not BirSourcePoint).Take(2).ToArray() is [BirReturn result]
                    && CanonicalSourceGetterField(result.Value.OrDefault()) is { Recv.HasValue: true } field
                    && field.Recv.Value is BirThis && field.Name.OrDefault() == property
                    && field.LocalFieldDefinition is { } storage
                    && type.Fields.OrEmpty().Any(declaration => declaration.LocalFieldDefinition == storage))
                    storage.CanonicalGetter = RuntimeMethodDefinitions.IdentityOf(getter);
    }

    static BirGraphValue BindStarFieldThroughCanonicalGetterSource(BirGraphValue node, SourceRewriteState state)
    {
        if (node is not BirFieldGet field || field.Outer.OrDefault() || field._nativeFieldAddress.OrDefault()) return node;
        var generatedEquals = field.GeneratedEqualsFieldRead.OrDefault();
        field.GeneratedEqualsFieldRead = default;
        if (field.Name.OrDefault() is not string name || field.OwnerType.OrDefault() is not TypeNode.Fqn { Args: { } } owner) return node;
        (Owner Owner, SourceSlot Slot)? canonical = null;
        var definition = field.LocalFieldDefinition?.CanonicalGetter;
        if (definition != null && state.Owners.TryGetLocalOwner(owner, out var start) && start.Needed)
            canonical = FindDeclaringSourceOwner(start, 0, 0, null, definition, state.Demand, state.Declarations);
        if (canonical is not { } selectedGetter || selectedGetter.Owner.Name != owner.Name
            || selectedGetter.Slot.Declaration.Virtual.OrDefault() && !generatedEquals)
            return node;
        var result = field.MemberType.OrDefault() ?? field.Sty.OrDefault() ?? selectedGetter.Slot.Declaration.Ret.OrDefault();
        if (!field.Recv.HasValue || result == null) return node;
        var receiver = field.Recv.Value;
        // Tentative binding must not stamp the live field receiver when the
        // getter selection fails. A local read has no declaration children.
        if (generatedEquals && receiver is BirLocal read && state.Owners.TryGetLocalOwner(owner, out var equalityOwner) && equalityOwner.Needed)
            receiver = read with { Sty = new TypeNode.Fqn(equalityOwner.ErasedName) };
        if (KotlinPropertyAccessors.TryIdentity(selectedGetter.Slot.Declaration, out var property, out _))
            name = property;
        var call = LocalFieldAccessor(owner, definition, name, "get", receiver, [], result) with {
            Virtual = false, Sig = Array.Empty<TypeNode>(), Sty = field.Sty.HasValue ? BirGraphValue.CopyType(field.Sty.Value) : default,
        };
        var bound = BindInheritedStarMemberSource(call, state, alignResult: false);
        if (bound is not BirCallInstance selected || selected.OwnerType.OrDefault() is not TypeNode.Fqn physical
            || !IsExistentialPhysicalCarrier(physical, state.Owners, state.References)) return node;
        if (selectedGetter.Slot.Declaration.Ret.OrDefault() is TypeNode getterResult)
        {
            var physicalResult = EraseOwnerTv(getterResult, state.Owners, state.References);
            selected.Ret = BirGraphValue.CopyType(physicalResult);
            if (field.Sty.HasValue) selected.Sty = BirGraphValue.CopyType(physicalResult);
        }
        return selected;
    }

    static BirFieldGet CanonicalSourceGetterField(IBirExpression value)
    {
        if (value is BirFieldGet direct) return direct;
        if (value is not BirValueBlock block || block.Stmts.OrDefault() is not [BirVariable variable]
            || block.Result.OrDefault() is not BirConditional conditional
            || variable.Binding.OrDefault() is not BirLocalBinding binding || variable.Init.OrDefault() is not BirFieldGet field
            || conditional.Cond.OrDefault() is not BirUnaryOperation not || not.Op.OrDefault() != "!"
            || !IsSourceNullGuard(not.E.OrDefault(), binding)
            || conditional.Then.OrDefault() is not BirLocal then || then.Binding.OrDefault() != binding
            || conditional.Else.OrDefault() is not BirThrowExpression) return null;
        return field;
    }

    static bool IsSourceNullGuard(IBirExpression test, BirLocalBinding local)
    {
        // The source guard is still Kotlin object equality when the FieldDef
        // is captured. Only the comparison against null is referential.
        var (left, right) = test switch {
            BirObjectEquals equals => (equals.Lhs.OrDefault(), equals.Rhs.OrDefault()),
            BirBinaryOperation equals when equals.Op.OrDefault() == "===" => (equals.Lhs.OrDefault(), equals.Rhs.OrDefault()),
            _ => (null, null),
        };
        return SourceReferenceGuardOperand(left) is BirLocal value && value.Binding.OrDefault() == local
            && KotlinEqualityLowering.IsNull(SourceReferenceGuardOperand(right));
    }

    static IBirExpression SourceReferenceGuardOperand(IBirExpression operand)
    {
        if (operand is not BirCast cast) return operand;
        var type = cast.Type.OrDefault();
        if (type is TypeNode.Nullable nullable) type = nullable.Of;
        return type is TypeNode.Fqn { Name: "kotlin.Any" or "System.Object" or "object" } ? cast.E.OrDefault() : operand;
    }
}
