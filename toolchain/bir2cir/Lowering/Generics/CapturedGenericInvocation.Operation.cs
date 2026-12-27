using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class CapturedGenericInvocation
{
    const string OperationContract = "DotKt.Runtime.CompilerServices.CapturedOperation";

    // Dynamic closure is needed only for the independent capture. All other
    // slots, including the caller's owner and method frame, are authored.
    static IBirExpression CapturedOperation(string helper, string lexicalOwner, BirFunctionDeclaration invoke,
        CaptureRow[] rows, TypeNode[] authored, List<IBirTypeDeclaration> generated, ReferenceMetadataIndex refs)
    {
        var frame = invoke.TypeParams.Value;
        var slot = rows[0].Slot;
        if (rows.Any(row => row.Slot != slot || row.Nullable >= 0) ||
            frame[slot].SpecialConstraints.OrEmpty().Length != 0 || frame[slot].Constraints.OrEmpty().Length != 0 ||
            frame.Any(p => p.Constraints.OrEmpty().Any(bound => ContainsCapturedSlot(bound, [slot]))))
            return Null();

        // The generic virtual method supplies exactly one variable. Its
        // surrounding class closes the rest, without interpreting storage
        // slots as nullable companions or filling them with guessed types.
        var arguments = Enumerable.Range(0, frame.Length).Select(i => (TypeNode)(i == slot
            ? new TypeNode.Tv("method", 0) : new TypeNode.Tv("type", i < slot ? i : i - 1))).ToArray();
        TypeNode Close(TypeNode type) => Map(type, variable => arguments[variable.I]);
        var fixedFrame = frame.Where((_, i) => i != slot).Select(p => CloneParameter(p, Close)).ToArray();
        var fixedTypes = authored.Where((_, i) => i != slot).ToArray();
        var input = new BirParameter { Name = "arguments", Type = new TypeNode.Array(Object) };
        var signature = invoke.Params.Value.Select(p => p.Type.Value).ToArray();
        IBirExpression Operand(TypeNode type, int index)
        {
            IBirExpression value = new BirArrayGet { Array = Local(input), Index = Number(index), Elem = Object };
            var destination = Close(SignatureValueTypes.Of(type));
            if (IsObject(destination)) return value;
            // Match the reflected entry's conversions for nominal functions
            // and native arrays using the selected closed parameter.
            return Cast(destination, LocalRuntimeStaticCalls.Call(FunctionValueRepresentation.FunctionRuntime,
                "kotlinGenericSlot", Object, [Object, refs.PlatformTypeNode("System.Type")],
                null, value, ClassRef(destination)));
        }
        var call = new BirCallStatic {
            Target = BirStaticTarget.Lowered(new TypeNode.Fqn(helper)), Method = invoke.Name,
            LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(invoke),
            TypeArgs = arguments, Sig = signature, Args = signature.Select(Operand).ToArray(),
            Ret = invoke.Ret, CalleeRet = invoke.Ret,
        };
        var unit = IsVoid(invoke.Ret.Value);
        var body = new List<IBirStatement>();
        if (unit) body.Add(new BirExpressionStatement { Expr = call });
        body.Add(new BirReturn { Value = OptionalField<IBirExpression>.Of(unit ? Null() : call) });
        var apply = Method("applyCaptured", [new BirTypeParameter { Name = "T" }], [], Object, body.ToArray(), false, "public");
        apply.Params = new[] { input };
        apply.Virtual = true;

        var name = helper + "$operation";
        generated.Add(new BirClassDefinition {
            Name = name, Kind = "class", Generated = true, Vis = "internal", NestedIn = lexicalOwner,
            TypeParams = fixedFrame, Interfaces = new TypeNode[] { refs.CompilerRuntimePhysicalDeclaration(OperationContract) },
            Fields = Array.Empty<BirFieldDeclaration>(), Attrs = Array.Empty<BirAttribute>(),
            Ctors = new[] { new BirConstructor { Vis = "public", Params = Array.Empty<BirParameter>(),
                BaseArgs = OptionalField<IBirExpression[]>.Null, Body = Array.Empty<IBirStatement>() } },
            Methods = new[] { apply },
        });
        return new BirNew { Type = new TypeNode.Fqn(name, fixedTypes.Length == 0 ? null : fixedTypes),
            Args = Array.Empty<IBirExpression>(), ArgTypes = Array.Empty<TypeNode>(), LocalCtorIndex = 0 };
    }
}
