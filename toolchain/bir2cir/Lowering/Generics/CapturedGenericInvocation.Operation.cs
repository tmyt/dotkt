using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class CapturedGenericInvocation
{
    const string OperationContract = "DotKt.Runtime.CompilerServices.CapturedOperation";

    sealed record CapturedOperationSlot(BirMethodImpl Declaration, BirTypeParameter[] Frame);

    static CapturedOperationSlot BindCapturedOperation(ReferenceMetadataIndex refs,
        IReadOnlyDictionary<string, ContainerBinding> localDeclarations)
    {
        var slot = refs.CompilerRuntimeInstanceSlot(OperationContract, "applyCaptured", parameters: 1, methodArity: 1);
        if (slot.Reference is { } selected)
        {
            var reference = ClrMemberReferences.MemberRefOf(refs, null, selected, MemberRefNode.Kinds.Method,
                selected.DeclaringType, []);
            var frame = refs.EmittedMethodOf(selected).GetGenericArguments().Select(refs.SelectedNativeTypeParameter).ToArray();
            return new(new BirMethodImpl {
                Owner = ClrMemberResolution.ExactDeclaringOwner(reference), Member = reference.Name,
                Arity = reference.GenericArity, Params = reference.ParameterTypes.ToArray(), Ret = reference.ReturnType,
                MemberRef = BirMemberReference.FromPhysical(reference),
            }, frame);
        }

        // Metadata preparation transferred the source ID to this continuing
        // declaration. Bind that ID once, then carry only its physical slot.
        var method = localDeclarations[slot.Owner.Name].Type.Methods.Value.Single(candidate =>
            candidate.RoundtripDeclarationIdentity.OrDefault()?.DeclarationId.OrDefault() == slot.Identity);
        return new(new BirMethodImpl {
            Owner = slot.Owner, Member = method.Name, Arity = method.TypeParams.Value.Length,
            Params = method.Params.Value.Select(FunctionSignatureIdentity.SignatureType).ToArray(), Ret = method.Ret,
            LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(method),
        }, method.TypeParams.Value);
    }

    // Dynamic closure is needed only for the independent capture. All other
    // slots, including the caller's owner and method frame, are authored.
    static IBirExpression CapturedOperation(string helper, string lexicalOwner, BirFunctionDeclaration invoke,
        CaptureRow[] rows, TypeNode[] authored, List<IBirTypeDeclaration> generated, ReferenceMetadataIndex refs,
        Func<CapturedOperationSlot> bindOperation)
    {
        var frame = invoke.TypeParams.Value;
        // A single capture can fill several physical slots (for example
        // the ordinary and element roles of Array<T>). Share the executor
        // only when the very same witness supplies every such slot.
        var slots = rows.Select(row => row.Slot).Distinct().ToArray();
        if (rows.Any(row => row.Nullable >= 0)
            || slots.Length > 1 && rows.Any(row => (row with { Slot = rows[0].Slot }) != rows[0])
            || slots.Any(i => frame[i].SpecialConstraints.OrEmpty().Length != 0 || frame[i].Constraints.OrEmpty().Length != 0)
            || frame.Any(p => p.Constraints.OrEmpty().Any(bound => ContainsCapturedSlot(bound, slots))))
            return Null();

        // The generic virtual method supplies exactly one variable. Its
        // surrounding class closes the remaining independent variables.
        var nextFixed = 0;
        var arguments = Enumerable.Range(0, frame.Length).Select(i => (TypeNode)(slots.Contains(i)
            ? new TypeNode.Tv("method", 0) : new TypeNode.Tv("type", nextFixed++))).ToArray();
        TypeNode Close(TypeNode type) => Map(type, variable => arguments[variable.I]);
        var fixedFrame = frame.Where((_, i) => !slots.Contains(i)).Select(p => CloneParameter(p, Close)).ToArray();
        var fixedTypes = authored.Where((_, i) => !slots.Contains(i)).ToArray();
        var operation = bindOperation();
        var declaration = (BirMethodImpl)operation.Declaration.DeepClone();
        var input = new BirParameter { Name = "arguments", Type = BirGraphValue.CopyType(declaration.Params.Value.Single()) };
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
        var apply = Method(declaration.Member.Value, operation.Frame.Select(parameter => (BirTypeParameter)parameter.DeepClone()).ToArray(),
            [], BirGraphValue.CopyType(declaration.Ret.Value), body.ToArray(), false, "public");
        apply.Params = new[] { input };
        apply.Virtual = true;
        apply.ClrInterfaceImpls = new[] { declaration };

        var name = helper + "$operation";
        generated.Add(new BirClassDefinition {
            Name = name, Kind = "class", Generated = true, Vis = "internal", NestedIn = lexicalOwner,
            TypeParams = fixedFrame, Interfaces = new[] { BirGraphValue.CopyType(declaration.Owner.Value) },
            Fields = Array.Empty<BirFieldDeclaration>(), Attrs = Array.Empty<BirAttribute>(),
            Ctors = new[] { new BirConstructor { Vis = "public", Params = Array.Empty<BirParameter>(),
                BaseArgs = OptionalField<IBirExpression[]>.Null, Body = Array.Empty<IBirStatement>() } },
            Methods = new[] { apply },
        });
        return new BirNew { Type = new TypeNode.Fqn(name, fixedTypes.Length == 0 ? null : fixedTypes),
            Args = Array.Empty<IBirExpression>(), ArgTypes = Array.Empty<TypeNode>(), LocalCtorIndex = 0 };
    }
}
