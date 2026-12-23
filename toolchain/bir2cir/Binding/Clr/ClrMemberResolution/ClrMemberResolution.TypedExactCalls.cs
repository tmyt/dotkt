using System.Reflection;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Generated calls to selected Kotlin declarations still go through ordinary
// representation and binding. The spelling is not a substitute for the ID.
sealed record SelectedKotlinInstance(TypeNode Owner, string Identity, string Member)
{
    internal BirCallInstance Call(OptionalField<IBirExpression> receiver, TypeNode[] signature,
        IBirExpression[] arguments, OptionalField<TypeNode> result = default, bool virtualDispatch = true) => new() {
            Target = BirInstanceTarget.Kotlin(BirGraphValue.CopyType(Owner), Identity ?? throw new InvalidOperationException($"Missing selected Kotlin declaration for '{Member}'")), Method = Member,
            Virtual = virtualDispatch, Recv = receiver, Sig = signature, Args = arguments, Ret = result,
        };
}

static partial class ClrMemberResolution
{
    internal enum OperandBinding { ExactNative, FinalSlot }

    // Bridge guards compare already-constructed CLR delegates. Select the
    // framework declaration here, where this operation is authored.
    internal static BirCallInstance DelegateTargetEquals(IReadOnlySet<string> localTypes, ReferenceMetadataIndex refs,
        IBirExpression receiver, IBirExpression argument) =>
        CompilerCoreInstanceCall(refs, new TypeNode.Fqn("System.Delegate"), "Equals", receiver,
            [refs.CoreType("System.Object")], [argument], localTypes);

    // These are compiler-authored calls on known core CLR slots. Their
    // operands are already physical; don't insert casts or source stamps.
    internal static BirCallInstance CompilerCoreInstanceCall(ReferenceMetadataIndex refs, TypeNode.Fqn owner,
        string name, IBirExpression receiver, Type[] parameters, IBirExpression[] arguments, IReadOnlySet<string> localTypes = null)
        => SelectedPhysicalInstanceCall(refs, owner, CompilerCoreInstanceMethod(refs, owner.Name, name, parameters),
            receiver, arguments, localTypes);

    internal static BirCallInstance SelectedPhysicalInstanceCall(ReferenceMetadataIndex refs, TypeNode.Fqn owner,
        MethodInfo method, IBirExpression receiver, IBirExpression[] arguments, IReadOnlySet<string> localTypes = null)
    {
        var plan = PlanExactDispatch(localTypes, refs, method, owner, isStatic: false);
        return SelectedPhysicalInstanceCall(plan.Reference, receiver, arguments, plan.Result);
    }

    // Generated virtual calls already have physical operands. Take the name and
    // link from the same declaration; only the result lives in the caller frame.
    internal static BirCallInstance SelectedPhysicalInstanceCall(MemberRefNode reference, IBirExpression receiver,
        IBirExpression[] arguments, TypeNode result) =>
        SelectedPhysicalInstanceCall(BirMemberReference.FromPhysical(reference), receiver, arguments, result)
            with { Sig = reference.ParameterTypes, Virtual = true };

    internal static BirCallInstance SelectedPhysicalInstanceCall(BirMemberReference reference, IBirExpression receiver,
        IBirExpression[] arguments, OptionalField<TypeNode> result) => new() {
            Target = BirInstanceTarget.Lowered(ExactDeclaringOwner(reference)), Method = reference.Name, MemberRef = reference,
            Recv = OptionalField<IBirExpression>.Of(receiver), Args = arguments, Ret = result,
        };

    // Linking the selected MethodDef early must not discard the Kotlin call
    // shape or the generic constraints normally attached by reference binding.
    internal static BirCallInstance SelectedPhysicalInstanceCall(ReferenceMetadataIndex refs, MemberBinding binding,
        TypeNode[] ownerArguments, IBirExpression receiver, IBirExpression[] arguments, TypeNode[] methodArguments)
    {
        var method = refs.SelectedReferenceMethod(binding);
        var link = ClrMemberReferences.MethodOnPhysicalOwner(refs, null, method, method.DeclaringType, ownerArguments);
        var call = SelectedPhysicalInstanceCall(link, receiver, arguments, BirGraphValue.CopyType(link.ReturnType));
        MarkFunctionParameters(call, binding.ParamTypeNodes);
        call._resolvedMethodTypeParams = NativeResolvedMethodTypeParameters(method, methodArguments.Length, refs);
        StampNativeDelegateArgumentTargets(null, refs, arguments, methodArguments, method,
            ((TypeNode.Fqn)link.DeclaringType).Args ?? []);
        return call;
    }

    internal static BirCallInstance SelectedPhysicalInstanceCall(TypeNode owner, BirFunctionDeclaration local,
        IBirExpression receiver, IBirExpression[] arguments, TypeNode[] signature, OptionalField<TypeNode> result,
        bool retainDeclaration = false) => new() {
            Target = retainDeclaration && local.DeclarationId.HasValue ? BirInstanceTarget.Kotlin(BirGraphValue.CopyType(owner), local.DeclarationId)
                : BirInstanceTarget.Lowered(BirGraphValue.CopyType(owner)),
            Method = local.Name, Virtual = true,
            Recv = OptionalField<IBirExpression>.Of(receiver), Args = arguments,
            Sig = signature, Ret = result, LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(local),
        };

    // Forwarding bodies already know their implementation. Keep its graph
    // link and its Kotlin origin together across representation and suspend lowering.
    internal static BirCallInstance LocalForwardingCall(TypeNode owner, BirFunctionDeclaration implementation,
        bool virtualDispatch, IBirExpression[] arguments, TypeNode[] signature, TypeNode result) =>
        SelectedPhysicalInstanceCall(owner, implementation, new BirThis(), arguments, signature, result, retainDeclaration: true) with {
            Virtual = virtualDispatch, ClrOwnerResolved = true,
        };

    // A generated framework slot is an initial binding on its core TypeDef,
    // not a descriptor for a consumer to search across compile references.
    internal static BirMethodImpl CompilerCoreNullaryInterfaceSlot(ReferenceMetadataIndex refs, TypeNode.Fqn owner,
        string member, TypeNode result)
        => CompilerCoreInterfaceSlot(refs, owner, member, Array.Empty<TypeNode>(), result);

    // The bridge may implement the selected declaration's result verbatim.
    // Close that signature in the owner frame instead of naming its CLR type again.
    internal static BirMethodImpl CompilerCoreNullaryInterfaceSlot(ReferenceMetadataIndex refs, TypeNode.Fqn owner, string member)
    {
        var definition = CompilerCoreInterfaceDefinition(refs, owner);
        if (MetadataDeclaredMembers.Methods(definition).Where(method => method.Name == member
            && method.IsPublic && !method.IsStatic && !method.IsGenericMethod
            && method.GetParameters().Length == 0).ToArray() is not [var selected]
            || refs.TryExactLinkMethodSignature(selected) is not { } signature)
            throw new InvalidOperationException($"The framework has no unique interface slot '{definition.FullName}.{member}'");
        var result = SupertypeGraph.SubstOwnerTvs(signature.Return, owner.Args ?? Array.Empty<TypeNode>());
        return CoreInterfaceDescriptor(definition, owner.Args, selected, Array.Empty<TypeNode>(), result);
    }

    internal static TypeNode.Fqn CompilerCoreInterfaceOwner(ReferenceMetadataIndex refs, TypeNode.Fqn owner) =>
        CoreInterfaceApplication(CompilerCoreInterfaceDefinition(refs, owner), owner.Args);

    internal static BirMethodImpl CompilerCoreInterfaceSlot(ReferenceMetadataIndex refs, TypeNode.Fqn owner,
        string member, TypeNode[] parameters, TypeNode result)
    {
        var definition = CompilerCoreInterfaceDefinition(refs, owner);
        if (MetadataDeclaredMembers.Methods(definition).Where(method => method.Name == member
            && method.IsPublic && !method.IsStatic && !method.IsGenericMethod
            && ExternalMethodImplSlotMatches(null, refs, method, definition, owner.Args, parameters, result))
            .ToArray() is not [var selected])
            throw new InvalidOperationException($"The framework has no unique interface slot '{definition.FullName}.{member}'");
        return CoreInterfaceDescriptor(definition, owner.Args, selected, parameters, result);
    }

    static TypeNode.Fqn CoreInterfaceApplication(Type definition, TypeNode[] arguments) =>
        ReferenceMetadataIndex.ClrDefinitionType(definition) with { Args = arguments?.Select(BirGraphValue.CopyType).ToArray() };

    static BirMethodImpl CoreInterfaceDescriptor(Type definition, TypeNode[] arguments, MethodInfo selected,
        TypeNode[] parameters, TypeNode result) => new() {
            Owner = CoreInterfaceApplication(definition, arguments),
            Member = selected.Name, Arity = 0, Params = parameters.Select(BirGraphValue.CopyType).ToArray(), Ret = BirGraphValue.CopyType(result),
            SelectedReferenceMethod = selected,
        };

    static Type CompilerCoreInterfaceDefinition(ReferenceMetadataIndex refs, TypeNode.Fqn owner)
    {
        var metadataName = owner.Name.Contains('`') || owner.Args is not { Length: > 0 }
            ? owner.Name : owner.Name + "`" + owner.Args.Length;
        return refs.CoreType(metadataName) is { IsInterface: true } definition ? definition
            : throw new InvalidOperationException($"The target framework has no '{metadataName}' interface");
    }

    static MethodInfo CompilerCoreInstanceMethod(ReferenceMetadataIndex refs, string owner, string name, Type[] parameters) =>
        refs.CoreType(owner)?.GetMethod(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly,
            null, parameters, null)
        ?? throw new InvalidOperationException($"The target framework has no '{owner}.{name}' declaration");

    internal static BirCallStatic ExactStaticCall(IReadOnlySet<string> bindingLocalTypes, ReferenceMetadataIndex refs, MethodInfo method,
        TypeNode.Fqn declaringOwner, IReadOnlyList<IBirExpression> arguments, OperandBinding operands = OperandBinding.ExactNative)
    {
        var plan = PlanExactDispatch(bindingLocalTypes, refs, method, declaringOwner, isStatic: true);
        var call = new BirCallStatic {
            Target = BirStaticTarget.Lowered(ExactDeclaringOwner(plan.Reference)).Bound(BirMemberReference.FromPhysical(plan.Reference)),
            Method = plan.Name, Virtual = false,
            Sig = plan.Reference.ParameterTypes.Select(BirGraphValue.CopyType).ToArray(),
            Ret = BirGraphValue.CopyType(plan.Result), Sty = BirGraphValue.CopyType(plan.Result),
            Args = ExactArguments(plan, arguments, operands, refs),
        };
        if (plan.Visibility != null)
        {
            call.MemberVisibility = plan.Visibility;
            call.MemberOwnerTypeParams = ExactOwnerParameters(plan);
            call.MemberReturnType = BirGraphValue.CopyType(plan.Reference.ReturnType);
        }
        return call;
    }

    internal static BirCallInstance ExactInstanceCall(IReadOnlySet<string> bindingLocalTypes, ReferenceMetadataIndex refs, MethodInfo method,
        TypeNode.Fqn declaringOwner, IBirExpression receiver, IReadOnlyList<IBirExpression> arguments,
        OperandBinding operands = OperandBinding.ExactNative)
    {
        var plan = PlanExactDispatch(bindingLocalTypes, refs, method, declaringOwner, isStatic: false);
        var call = new BirCallInstance {
            Target = BirInstanceTarget.Lowered(ExactDeclaringOwner(plan.Reference)), Method = plan.Name, Virtual = true,
            Recv = OptionalField<IBirExpression>.Of(plan.Visibility == "protected" && receiver is BirThis
                ? (IBirExpression)((BirGraphValue)receiver).DeepClone()
                : new BirCast { Type = ExactDeclaringOwner(plan.Reference), E = OptionalField<IBirExpression>.Of(receiver) }),
            Sig = plan.Reference.ParameterTypes.Select(BirGraphValue.CopyType).ToArray(),
            Ret = BirGraphValue.CopyType(plan.Result), Sty = BirGraphValue.CopyType(plan.Result),
            Args = ExactArguments(plan, arguments, operands, refs), MemberRef = BirMemberReference.FromPhysical(plan.Reference),
        };
        if (plan.Visibility != null)
        {
            call.MemberVisibility = plan.Visibility;
            call.MemberOwnerTypeParams = ExactOwnerParameters(plan);
            call.MemberReturnType = BirGraphValue.CopyType(plan.Reference.ReturnType);
        }
        return call;
    }

    // A separate type operand (e.g. castclass) needs the same scope as the
    // MemberRef, whose declaring type stores the head and arguments separately.
    internal static TypeNode.Fqn ExactDeclaringOwner(MemberRefNode reference) =>
        ((TypeNode.Fqn)BirGraphValue.CopyType(reference.DeclaringType)) with { Assembly = reference.Assembly };

    internal static TypeNode.Fqn ExactDeclaringOwner(BirMemberReference reference) =>
        reference?.DeclaringType.OrDefault() is TypeNode.Fqn head
            ? ((TypeNode.Fqn)BirGraphValue.CopyType(head)) with { Assembly = reference.Assembly.Value }
            : null;

    // A cast states the closed slot of each argument. An object that implements a function type is not itself
    // the delegate of its slot, so a delegate slot takes the callable view first. A delegate is its own view.
    static IBirExpression[] ExactArguments(ExactDispatchPlan plan, IReadOnlyList<IBirExpression> arguments, OperandBinding operands,
        ReferenceMetadataIndex refs)
        => operands == OperandBinding.FinalSlot ? arguments.ToArray() : arguments.Select((argument, index) => {
            var operand = (IBirExpression)((BirGraphValue)argument).DeepClone();
            if (plan.Arguments[index] is TypeNode.Fqn slot && refs.IsClrDelegate(slot)
                && PhysicalFunctionShape(refs, slot) is { } function)
                operand = FunctionValueRepresentation.RuntimeViewCall(
                    new BirCast { Type = new TypeNode.Fqn("System.Object"), E = OptionalField<IBirExpression>.Of(operand) },
                    function.DelegateParams.Length,
                    bindExternal: !refs.OwnsStdlibRuntimeDeclaration(FunctionValueRepresentation.FunctionRuntime));
            return (IBirExpression)new BirCast { Type = BirGraphValue.CopyType(plan.Arguments[index]), E = OptionalField<IBirExpression>.Of(operand) };
        }).ToArray();

    static OptionalField<BirTypeParameter[]> ExactOwnerParameters(ExactDispatchPlan plan)
        => plan.OwnerParameters == null ? OptionalField<BirTypeParameter[]>.Null
            : OptionalField<BirTypeParameter[]>.Of(plan.OwnerParameters.Select(parameter => (BirTypeParameter)parameter.DeepClone()).ToArray());
}
