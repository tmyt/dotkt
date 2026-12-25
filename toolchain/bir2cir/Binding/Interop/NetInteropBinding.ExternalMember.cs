using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using DotKt.Toolchain;

static partial class NetInteropBinding
{
    static BirValueBlock LowerProjectedComparison(BirCallStatic call, ReferenceMetadataIndex refs, int site)
    {
        var binding = call.ExternalMember.Value;
        var first = call.NativeMethodKey.Value;
        var second = binding.PairedMethodKey.Value;
        string Name(string key) => RawSignatureTypeProvider<object>.MethodKeyName(key);
        var strict = (Name(first), Name(second)) switch {
            ("op_LessThan", "op_GreaterThan") => true,
            ("op_LessThanOrEqual", "op_GreaterThanOrEqual") => false,
            _ => throw new InvalidOperationException("Unknown native comparison pair"),
        };
        var slots = call.ShapeTypes.OrDefault() ?? call.ArgTypes.Value;
        var typeArgs = call.TypeArgs.OrEmpty();
        var statements = new List<IBirStatement>();
        var boolean = new TypeNode.Fqn("System.Boolean");
        var integer = new TypeNode.Fqn("System.Int32");
        string Bind(string role, TypeNode type, IBirExpression value)
        {
            var name = $"dotkt$comparison${site}${role}";
            statements.Add(new BirVariable { Name = name, Type = type, Init = OptionalField<IBirExpression>.Of(value) });
            return name;
        }
        var operands = call.Args.Value.Select((arg, index) => Bind(index.ToString(),
            FBoundStarProjectionErasure.SubstituteMethodTypeArguments(slots[index], typeArgs), arg)).ToArray();
        var readonlyOperands = binding.ReadonlyOperands.OrDefault();
        bool ByAddress(int i) => (readonlyOperands & (1 << i)) != 0;
        OptionalField<TypeNode[]> NativeSignature(OptionalField<TypeNode[]> source) =>
            readonlyOperands == 0 || !source.HasValue ? source : source.Value
                .Select((t, i) => ByAddress(i) ? new TypeNode.ByRef(t) : t).ToArray();
        IBirExpression Invoke(string key)
        {
            // A native ref slot takes its argument's address. Supply the local lvalue,
            // not an expression that has already taken its address.
            var member = Name(key);
            var native = new BirCallStatic {
                Target = BirStaticTarget.Native(key, ownerType: call.OwnerType, externalMember: new BirExternalMemberBinding { Owner = binding.Owner, Member = member }),
                Method = member, Ret = boolean, Sty = boolean,
                Args = operands.Select(n => (IBirExpression)new BirLocal { Name = n }).ToArray(),
                Sig = NativeSignature(call.Sig), ShapeTypes = NativeSignature(call.ShapeTypes),
                ArgTypes = NativeSignature(call.ArgTypes), TypeArgs = call.TypeArgs };
            return (IBirExpression)LowerCall(new SourceCall(native), refs);
        }
        BirConstant Int(int i) => new() { Type = integer, Value = new BirLiteral.IntegerLiteral(i) };
        BirConditional Choose(IBirExpression test, IBirExpression yes, IBirExpression no) => new() {
            Type = integer, Cond = OptionalField<IBirExpression>.Of(test),
            Then = OptionalField<IBirExpression>.Of(yes), Else = OptionalField<IBirExpression>.Of(no) };
        var less = Invoke(first);
        var greater = Invoke(second);
        IBirExpression result;
        if (strict) result = Choose(less, Int(-1), Choose(greater, Int(1), Int(0)));
        else
        {
            var le = Bind("le", boolean, less);
            var ge = Bind("ge", boolean, greater);
            result = new BirBinaryOperation { Op = "-",
                Lhs = Choose(new BirLocal { Name = ge }, Int(1), Int(0)),
                Rhs = Choose(new BirLocal { Name = le }, Int(1), Int(0)) };
        }
        return new BirValueBlock { Stmts = statements.ToArray(), Result = OptionalField<IBirExpression>.Of(result) };
    }

    internal static (TypeNode.Fqn Owner, int MethodArity) SelectedProjectedStaticFrame(
        BirExternalMemberBinding binding, TypeNode[] arguments)
    {
        if (binding.Owner.Value.Type is not TypeNode.Fqn open)
            throw new InvalidOperationException("Projected static member requires a named declaring type");
        var ownerParameters = open.Args ?? [];
        var methodArity = arguments.Length - ownerParameters.Length;
        if (methodArity < 0 || !ownerParameters.Select((argument, index) => argument is TypeNode.Tv { Scope: "method" } tv
                && tv.I == methodArity + index).All(match => match))
            throw new InvalidOperationException("Projected static member owner does not match its declared argument frame");
        return ((TypeNode.Fqn)FBoundStarProjectionErasure.SubstituteMethodTypeArguments(open, arguments), methodArity);
    }

    static void BindProjectedStaticFrame(SourceCall call)
    {
        var binding = call.ExternalMember.Value;
        var arguments = call.TypeArguments.OrEmpty();
        var (owner, methodArity) = SelectedProjectedStaticFrame(binding, arguments);
        var nativeFrame = arguments.Select((_, index) => (TypeNode)(index < methodArity
            ? new TypeNode.Tv("method", index) : new TypeNode.Tv("type", index - methodArity))).ToArray();
        call.Owner = owner;
        call.Method = binding.Member;
        call.TypeArguments = methodArity == 0 ? default : arguments[..methodArity];
        if (call.Shapes.HasValue) call.Shapes = call.Shapes.Value.Select(shape =>
            FBoundStarProjectionErasure.SubstituteMethodTypeArguments(shape, nativeFrame)).ToArray();
        var statik = (BirCallStatic)call.Node;
        statik.Target = statik.Target.WithExternalMember(default);
    }

    static BirConstrainedCall BindProjectedInstanceFrame(SourceCall call, ReferenceMetadataIndex refs)
    {
        var binding = call.ExternalMember.Value;
        if (binding.IteratorProtocol.HasValue)
            throw new InvalidOperationException("Selected CLR iterator protocol was not consumed before native member binding");
        if (!call.NativeMethodKey.HasValue)
            throw new InvalidOperationException("Projected CLR instance call has no selected MethodDef");
        var sourceOwner = call.Owner.OrDefault() as TypeNode.Fqn
            ?? throw new InvalidOperationException("Selected external member has no declaration owner frame");
        var owner = SelectedProjectedInstanceOwner(sourceOwner, binding);
        // A reference receiver can be a subtype of its declaration owner. Its
        // value is interface-compatible, but &Subtype is not &DeclarationOwner.
        if (!refs.IsValueType(sourceOwner))
        {
            call.Owner = owner;
            return null;
        }
        return new BirConstrainedCall {
            Target = BirConstrainedTarget.Native(owner, call.NativeMethodKey), RecvType = sourceOwner,
            Method = DotKt.Toolchain.RawSignatureTypeProvider<object>.MethodKeyName(call.NativeMethodKey.Value), TypeArgs = call.TypeArguments,
            Recv = call.Receiver, Args = call.Arguments, Ret = call.Ret, Sty = call.Sty,
            ResolvedMemberParams = call.Shapes.HasValue ? call.Shapes : call.Signature,
            SuspendCall = call.Suspend, _capturedGenericArgument = call.CapturedArguments,
            _capturedGenericResult = call.CapturedResult,
        };
    }

    // Dispatch and default expansion run at different clocks, but must both
    // apply the exact same selected interface construction.
    internal static TypeNode.Fqn SelectedProjectedInstanceOwner(TypeNode sourceOwner, BirExternalMemberBinding binding)
        => SelectedProjectedInstanceOwner(sourceOwner, binding.Owner.Value);

    internal static TypeNode.Fqn SelectedProjectedInstanceOwner(TypeNode sourceOwner, SourceDeclarationType declarationOwner)
        => SupertypeGraph.SubstOwnerTvs(declarationOwner.Type,
            (sourceOwner as TypeNode.Fqn ?? throw new InvalidOperationException("Selected external member has no declaration owner frame")).Args ?? [])
            as TypeNode.Fqn ?? throw new InvalidOperationException("Selected external member owner is not a named declaration");
}
