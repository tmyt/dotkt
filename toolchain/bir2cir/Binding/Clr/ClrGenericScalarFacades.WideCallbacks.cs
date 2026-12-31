using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

sealed partial class ClrGenericScalarFacades
{
    static CallbackAdapter WideCallback(BirFileDeclaration file, string name, TypeNode.Fn logical,
        PhysicalDelegateDeclarations.WideBinding binding, ReferenceMetadataIndex refs, bool export)
    {
        var arity = logical.DelegateParams.Length;
        if (logical.Suspend || arity != binding.Delegate.DelegateParams.Length)
            throw new InvalidOperationException($"Wide callback in {file.FileClass.OrDefault()} disagrees with its CLR Invoke shape");
        var carrier = refs.CompilerRuntimePhysicalDeclaration(BirTypeLowering.WideFunction);
        var owner = new TypeNode.Fqn(name) { LocalDefinition = true };
        var storage = export ? carrier : binding.Slot;
        var field = new BirFieldDeclaration { Name = "operation", Type = storage, Vis = "private" };
        BirLocal Read(BirParameter p) => new() { Binding = p.Binding, Sty = p.Type };
        BirFieldGet Load() => LocalFieldDefinitions.Select(new BirFieldGet {
            OwnerType = owner, Name = field.Name, Recv = new BirThis(), Ret = storage,
        }, field);
        var operation = new BirParameter { Name = "operation", Type = storage };
        var constructor = name + "|init";
        var adapter = new BirClassDefinition {
            Name = name, Kind = "class", Final = true, Generated = true, Vis = "internal",
            Base = OptionalField<TypeNode>.Null, Interfaces = Array.Empty<TypeNode>(),
            TypeParams = Array.Empty<BirTypeParameter>(), Fields = new[] { field },
            Ctors = new[] { new BirConstructor {
                DeclarationId = constructor, Vis = "internal", Params = new[] { operation },
                ThisArgs = OptionalField<IBirExpression[]>.Null, BaseArgs = OptionalField<IBirExpression[]>.Null,
                Body = new IBirStatement[] { LocalFieldDefinitions.Select(new BirSetField {
                    OwnerType = owner, Name = field.Name, Recv = new BirThis(), Value = Read(operation),
                }, field) },
            } },
        };

        var vector = new TypeNode.Array(Erased);
        var intType = new TypeNode.Fqn("System.Int32");
        BirConstant Integer(int n) => new() { Type = intType, Value = new BirLiteral.IntegerLiteral(n) };
        BirReturn Return(IBirExpression value) => new() { Value = OptionalField<IBirExpression>.Of(value) };
        BirCast Cast(TypeNode type, IBirExpression value) => new() { Type = type, E = OptionalField<IBirExpression>.Of(value) };
        BirExpressionStatement Effect(IBirExpression value) => new() { Expr = OptionalField<IBirExpression>.Of(value) };
        BirFunctionDeclaration Method(string method, bool isStatic, BirParameter[] args, TypeNode result,
            params IBirStatement[] body) => new() {
            Name = method, Vis = "internal", Static = isStatic, Virtual = false, Override = false, Abstract = false,
            Generated = true, Params = args, Ret = result, Body = body,
        };
        var typed = binding.Delegate;
        var returnsVoid = SignatureValueTypes.IsVoid(typed.Ret);
        if (export)
        {
            var args = typed.DelegateParams.Select((type, i) => new BirParameter { Name = "p" + i, Type = type }).ToArray();
            var invoke = refs.CompilerRuntimeInstanceSlot(BirTypeLowering.WideFunction, "Invoke", 1).Reference;
            var member = ClrMemberReferences.MemberRefOf(refs, null, invoke, MemberRefNode.Kinds.Method,
                invoke.DeclaringType, []);
            var call = ClrMemberResolution.SelectedPhysicalInstanceCall(member, Load(), [new BirNewArray {
                Elem = Erased, Elems = args.Select(p => (IBirExpression)Read(p)).ToArray(),
            }], Erased);
            IBirStatement body = returnsVoid ? Effect(call) : Return(Cast(typed.Ret, call));
            var entry = Method("Invoke", false, args, typed.Ret, body);
            RuntimeMethodDefinitions.IdentityOf(entry);
            adapter.Methods = new[] { entry };
            return new(owner, binding.Slot, typed, entry, constructor, binding.Constructor, binding, adapter);
        }

        // The wrapper's physical delegate receives one object, although
        // Kotlin's selected helper signature describes an object[] argument.
        var input = new BirParameter { Name = "arguments", Type = Erased };
        var array = new BirVariable { Type = vector, Init = Cast(vector, Read(input)) };
        var arguments = typed.DelegateParams.Select((type, i) => (IBirExpression)Cast(type, new BirArrayGet {
            Elem = Erased, Array = new BirLocal { Binding = array.Binding, Sty = vector }, Index = Integer(i),
        })).ToArray();
        var callDelegate = new BirDelegateInvoke {
            FuncType = binding.Slot, InvokeRef = (BirMemberReference)binding.Invoke.DeepClone(),
            Recv = Load(), Args = arguments,
        };
        var vectorEntry = returnsVoid
            ? Method("Invoke", false, [input], Erased, array, Effect(callDelegate),
                Return(ClrMemberResolution.RequestUnitSingleton() with { Sty = default }))
            : Method("Invoke", false, [input], Erased, array, Return(Cast(Erased, callDelegate)));

        var incoming = new BirParameter { Name = "operation", Type = binding.Slot };
        var vectorEntryShape = BirTypeLowering.PhysicalDelegate(Erased, [Erased]);
        var vectorEntrySlot = BirTypeLowering.SelectedDelegateCarrier(vectorEntryShape, refs);
        var entryDelegate = new BirNewBoundDelegate {
            Recv = new BirNew { Type = owner, ConstructorDeclarationId = constructor,
                Args = new IBirExpression[] { Read(incoming) }, ArgTypes = new TypeNode[] { binding.Slot } },
            OwnerType = owner, CalleeOwner = owner, Method = vectorEntry.Name,
            LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(vectorEntry),
            FuncType = vectorEntrySlot, Sig = new TypeNode[] { Erased }, CalleeRet = Erased, Virtual = false,
            DelegateCtorRef = ClrMemberResolution.PhysicalDelegateMember(null, refs, vectorEntrySlot, constructor: true),
            InvokeRef = ClrMemberResolution.PhysicalDelegateMember(null, refs, vectorEntrySlot, constructor: false),
            SourceClrBoundary = true,
        };
        var entryAbi = new TypeNode.Mod(false, BirTypeLowering.PhysicalDelegate(Erased, [vector]), vectorEntryShape);
        var wrap = LocalRuntimeStaticCalls.Call(FunctionValueRepresentation.FunctionRuntime,
            "kotlinWideFunction", carrier, [intType, entryAbi], true, Integer(arity), entryDelegate)
            with { WideFunctionValueArity = arity };
        var factory = Method("Import", true, [incoming], carrier, Return(wrap));
        RuntimeMethodDefinitions.IdentityOf(factory);
        adapter.Methods = new[] { vectorEntry, factory };
        return new(owner, binding.Slot, typed, factory, null, null, binding, adapter);
    }
}
