using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class NetInteropBinding
{
    static BirValueBlock LowerProjectedConversion(BirCallStatic original, ReferenceMetadataIndex refs)
    {
        if (original.Args.OrDefault() is not { Length: 2 } operands || !original.NativeMethodKey.HasValue ||
            original.ExternalMember.Value.Member.Value is not ("op_Implicit" or "op_Explicit" or "op_CheckedExplicit"))
            throw new InvalidOperationException("A projected conversion lost its exact declaration or target selector");
        // Sig is in the selected declaration's frame. Use-site argTypes in a
        // lifted reference can already be remapped into its adapter's frame.
        var inputSignature = original.Sig.OrDefault() ?? original.ShapeTypes.OrDefault() ?? original.ArgTypes.Value;
        var sourceType = FBoundStarProjectionErasure.SubstituteMethodTypeArguments(inputSignature[0], original.TypeArgs.OrEmpty());
        MarkSourceReferenceOperands(operands, inputSignature);
        IBirExpression source = SignatureValueTypes.Of(sourceType) is TypeNode.ByRef
            ? new BirByRefOf { Inner = OptionalField<IBirExpression>.Of(operands[0]) } : operands[0];
        // The marker's expression is an ordinary Kotlin argument: retain its
        // evaluation after the source, including exceptions and nested callables.
        // Only its physical parameter disappears. Do not clone either operand.
        var name = CallEvalLowering.FreshBindingId();
        OptionalField<TypeNode[]> PhysicalOperands(OptionalField<TypeNode[]> types) => !types.HasValue ? types
            : types.Value.Length == 2 ? OptionalField<TypeNode[]>.Of(types.Value[..1])
            : throw new InvalidOperationException("A projected conversion source signature lost its target selector");
        original.Args = new IBirExpression[] { new BirLocal { Name = name, Sty = sourceType } };
        original.Sig = PhysicalOperands(original.Sig);
        original.ShapeTypes = PhysicalOperands(original.ShapeTypes);
        original.ArgTypes = PhysicalOperands(original.ArgTypes);
        original.MemberSignature = PhysicalOperands(original.MemberSignature);
        original.CalleeParams = PhysicalOperands(original.CalleeParams);
        if (original._capturedGenericArgument.HasValue)
            original._capturedGenericArgument = original._capturedGenericArgument.Value
                .Where(argument => argument.Argument.Value == 0).ToArray();
        original.ExternalMember.Value.ConversionTarget = default;
        // The ordinary native binder consumes this exact return-bearing key at
        // its existing clock. The source signature is never used to reselect a
        // return-only conversion here, nor reconstructed downstream in ilemit.
        var result = LowerCall(new SourceCall(original), refs);
        if (ReferenceEquals(result, original))
            throw new InvalidOperationException("A selected conversion did not produce its native call");
        result.SourceClrBoundary = true;
        return new BirValueBlock {
            Type = original.Sty.HasValue ? original.Sty : original.Ret,
            Stmts = new IBirStatement[] {
                new BirVariable { Name = name, Type = sourceType, Init = OptionalField<IBirExpression>.Of(source) },
                new BirExpressionStatement { Expr = OptionalField<IBirExpression>.Of(operands[1]) },
            },
            Result = OptionalField<IBirExpression>.Of((IBirExpression)result),
        };
    }
}
