using System.Reflection;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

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
    {
        var definition = refs.CoreType(owner.Name);
        var method = definition?.GetMethod(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly,
            null, parameters, null)
            ?? throw new InvalidOperationException($"The target framework has no '{owner.Name}.{name}' declaration");
        var plan = PlanExactDispatch(localTypes, refs, method, owner, isStatic: false);
        return new BirCallInstance {
            OwnerType = ExactDeclaringOwner(plan.Reference), Method = plan.Name, Recv = OptionalField<IBirExpression>.Of(receiver),
            Virtual = true, Ret = plan.Result, Sig = plan.Reference.ParameterTypes, Args = arguments,
            MemberRef = BirMemberReference.FromPhysical(plan.Reference),
        };
    }

    internal static BirCallStatic ExactStaticCall(IReadOnlySet<string> bindingLocalTypes, ReferenceMetadataIndex refs, MethodInfo method,
        TypeNode.Fqn declaringOwner, IReadOnlyList<IBirExpression> arguments, OperandBinding operands = OperandBinding.ExactNative)
    {
        var plan = PlanExactDispatch(bindingLocalTypes, refs, method, declaringOwner, isStatic: true);
        var call = new BirCallStatic {
            Owner = ExactDeclaringOwner(plan.Reference), Method = plan.Name, Virtual = false,
            Sig = plan.Reference.ParameterTypes.Select(BirGraphValue.CopyType).ToArray(),
            Ret = BirGraphValue.CopyType(plan.Result), Sty = BirGraphValue.CopyType(plan.Result),
            Args = ExactArguments(plan, arguments, operands), MemberRef = BirMemberReference.FromPhysical(plan.Reference),
            DotktDeclarationIdentityBound = true,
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
            OwnerType = ExactDeclaringOwner(plan.Reference), Method = plan.Name, Virtual = true,
            Recv = OptionalField<IBirExpression>.Of(plan.Visibility == "protected" && receiver is BirThis
                ? (IBirExpression)((BirGraphValue)receiver).DeepClone()
                : new BirCast { Type = ExactDeclaringOwner(plan.Reference), E = OptionalField<IBirExpression>.Of(receiver) }),
            Sig = plan.Reference.ParameterTypes.Select(BirGraphValue.CopyType).ToArray(),
            Ret = BirGraphValue.CopyType(plan.Result), Sty = BirGraphValue.CopyType(plan.Result),
            Args = ExactArguments(plan, arguments, operands), MemberRef = BirMemberReference.FromPhysical(plan.Reference),
            DotktDeclarationIdentityBound = true,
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

    static IBirExpression[] ExactArguments(ExactDispatchPlan plan, IReadOnlyList<IBirExpression> arguments, OperandBinding operands)
        => operands == OperandBinding.FinalSlot ? arguments.ToArray() : arguments.Select((argument, index) => (IBirExpression)new BirCast {
            Type = BirGraphValue.CopyType(plan.Arguments[index]),
            E = OptionalField<IBirExpression>.Of((IBirExpression)((BirGraphValue)argument).DeepClone()),
        }).ToArray();

    static OptionalField<BirTypeParameter[]> ExactOwnerParameters(ExactDispatchPlan plan)
        => plan.OwnerParameters == null ? OptionalField<BirTypeParameter[]>.Null
            : OptionalField<BirTypeParameter[]>.Of(plan.OwnerParameters.Select(parameter => (BirTypeParameter)parameter.DeepClone()).ToArray());
}
