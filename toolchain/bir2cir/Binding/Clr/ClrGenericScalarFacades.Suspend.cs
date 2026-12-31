using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Generate the two ordinary inputs suspend lowering already understands:
// a named suspend entry for invoking a Kotlin value, and a suspend lambda
// awaiting a CLR delegate. Neither converting nor storing a value starts it.
sealed partial class ClrGenericScalarFacades
{
    sealed record CallbackAdapter(TypeNode.Fqn Owner, TypeNode.Fqn Slot, TypeNode.Fn Delegate,
        BirFunctionDeclaration Entry, string Constructor, BirMemberReference DelegateConstructor,
        PhysicalDelegateDeclarations.WideBinding Wide = null, BirClassDefinition Adapter = null)
    {
        internal bool Export => DelegateConstructor != null;

        // The Task is never nullable. The Kotlin markers apply to the outer
        // delegate, its arguments and the result inside Task<T>, respectively.
        internal TypeNode Annotated(TypeNode source) => source switch {
            TypeNode.Nullable n => n with { Of = Annotated(n.Of) },
            TypeNode.Oblivious o => o with { Of = Annotated(o.Of) },
            TypeNode.Fn fn when Wide != null => Slot with {
                Args = SignatureValueTypes.IsVoid(Delegate.Ret) ? fn.DelegateParams : [..fn.DelegateParams, fn.Ret]
            },
            TypeNode.Fn fn when Delegate.Ret is TypeNode.Fqn task => Slot with {
                Args = [..fn.DelegateParams, task.Args is { Length: 1 } ? task with { Args = [fn.Ret] } : task]
            },
            _ => throw new InvalidOperationException("Expected selected suspend function and Task signature"),
        };
    }

    readonly Dictionary<(string Id, int Position), CallbackAdapter> taskCallbacks = new();

    internal void PrepareTaskCallbacks(BirFileDeclaration[] roots,
        BirTypeLowering.PhysicalTypeContext context, Func<string, string> allocateTypeName,
        Action<BirFileDeclaration, BirClassDefinition> admit)
    {
        int ordinal = 0;
        foreach (var owner in Owners(roots).ToArray())
        foreach (var method in owner.Methods)
        {
            if (owner.Type != null && TypeParameterFrame.Count(owner.Type) != 0
                || method.DeclarationId.OrDefault() is not { } id
                || !concrete.TryGetValue(id, out var signature)) continue;
            var slots = signature.Parameters.Append(signature.Return).ToArray();
            var functions = slots.Select(ClrMemberResolution.FunctionTypeOf).ToArray();
            if (!functions.Any(fn => fn?.Suspend == true)) continue;
            // Never materialize a state machine for a slot which cannot be
            // exposed. Validate all delegate storage before admitting any type.
            var shapes = functions.Select(fn => fn == null ? null : CallbackSlots(fn, context)).ToArray();
            if (slots.Where((slot, i) => functions[i] != null ? shapes[i] == null
                : !Scalar(slot) && slot is not TypeNode.Fqn { Args.Length: > 0 }).Any()) continue;
            for (int i = 0; i < slots.Length; i++)
            {
                if (functions[i] is not { Suspend: true }) continue;
                var (stored, typed) = shapes[i];
                bool export = i == signature.Parameters.Count;
                var refs = context.References;
                var task = SignatureValueTypes.IsVoid(typed.Ret) ? ClrMemberResolution.CoreOwner(refs, "System.Threading.Tasks.Task")
                    : ClrMemberResolution.CoreOwner(refs, "System.Threading.Tasks.Task`1", [typed.Ret]);
                var function = BirTypeLowering.PhysicalDelegate(task, typed.DelegateParams);
                var slot = BirTypeLowering.SelectedDelegateCarrier(function, refs);
                var name = allocateTypeName(owner.File.FileClass.OrDefault() + "$taskCallback$" + ordinal++);
                var receiver = new TypeNode.Fqn(name) { LocalDefinition = true };
                // Import only hosts a static factory. Describing a static class
                // also prevents the CLR builder from adding an implicit .ctor.
                var adapter = new BirClassDefinition { Name = name, Kind = "class",
                    Abstract = !export, Final = true, Generated = true,
                    Vis = "internal", Base = OptionalField<TypeNode>.Null, Interfaces = Array.Empty<TypeNode>(),
                    TypeParams = Array.Empty<BirTypeParameter>(), Fields = Array.Empty<BirFieldDeclaration>(),
                    Ctors = Array.Empty<BirConstructor>() };
                // These methods enter after logical-text lowering. Bind the
                // same storage contract on both sides of the delegate.
                var entry = export ? Export(adapter, receiver, stored) : Import(stored, slot, task, context);
                RuntimeMethodDefinitions.IdentityOf(entry);
                adapter.Methods = new[] { entry };
                owner.File.Types = owner.File.Types.OrEmpty().Append(adapter).ToArray();
                admit(owner.File, adapter);
                taskCallbacks.Add((id, i), new(receiver, slot, function, entry,
                    export ? adapter.Ctors.Value[0].DeclarationId.Value : null,
                    export ? ClrMemberResolution.PhysicalDelegateMember(context.LocalNames, refs, slot, constructor: true) : null));
            }
        }
    }

    static readonly TypeNode.Fqn Erased = new("System.Object");

    static BirFunctionDeclaration Export(BirClassDefinition adapter, TypeNode.Fqn owner, TypeNode.Fn fn)
    {
        var field = new BirFieldDeclaration { Name = "operation", Type = Erased, Vis = "private" };
        var value = new BirParameter { Name = "operation", Type = Erased };
        adapter.Fields = new[] { field };
        adapter.Ctors = new[] { new BirConstructor { DeclarationId = owner.Name + "|init", Vis = "internal",
            Params = new[] { value }, ThisArgs = OptionalField<IBirExpression[]>.Null,
            BaseArgs = OptionalField<IBirExpression[]>.Null, Body = new IBirStatement[] {
                LocalFieldDefinitions.Select(new BirSetField { OwnerType = owner, Name = field.Name, Recv = new BirThis(),
                    Value = new BirLocal { Binding = value.Binding } }, field) } } };
        var parameters = fn.DelegateParams.Select((p, i) => new BirParameter { Name = "p" + i, Type = p }).ToArray();
        var call = new BirFunctionInvoke {
            InvokedType = fn, Sty = fn.Ret,
            Recv = LocalFieldDefinitions.Select(new BirFieldGet {
                OwnerType = owner, Name = field.Name, Recv = new BirThis(), Sty = fn }, field),
            Args = parameters.Select(p => (IBirExpression)new BirLocal { Binding = p.Binding, Sty = p.Type }).ToArray(),
        };
        return new BirFunctionDeclaration { Name = "Invoke", Static = false, Virtual = false,
            Override = false, Abstract = false, Generated = true, Vis = "public",
            Mods = new BirModifiers { Suspend = true }, Params = parameters, Ret = fn.Ret,
            SuspendRet = fn.Ret, SuspendResult = fn.Ret,
            Body = new IBirStatement[] { new BirReturn { Value = OptionalField<IBirExpression>.Of(call) } } };
    }

    static BirFunctionDeclaration Import(TypeNode.Fn fn, TypeNode.Fqn slot, TypeNode.Fqn task,
        BirTypeLowering.PhysicalTypeContext context)
    {
        var refs = context.References;
        var input = new BirParameter { Name = "operation", Type = slot };
        var capture = new BirCaptureDescriptor { Name = "operation", Type = slot, Binding = new BirLocalBinding() };
        var parameters = fn.DelegateParams.Select((p, i) => new BirLambdaParameter { Name = "p" + i, Type = p }).ToArray();
        var invoke = new BirDelegateInvoke {
            FuncType = slot, InvokeRef = ClrMemberResolution.PhysicalDelegateMember(context.LocalNames, refs, slot, constructor: false),
            Sty = task, Recv = new BirLocal { Binding = capture.Binding, Sty = slot },
            Args = parameters.Select(p => (IBirExpression)new BirLocal { Binding = p.Binding, Sty = p.Type }).ToArray(),
        };
        bool returnsValue = task.Args is { Length: 1 };
        var operation = new BirCallInstance {
            Target = BirInstanceTarget.Await(task, refs.CoreTaskAwaitProtocol(returnsValue).Encode(),
                // AwaitResult is the Kotlin result, not GetResult's physical return.
                returnsValue ? new TypeNode.Tv("type", 0) : fn.Ret),
            Method = "await", Recv = invoke, SuspendCall = true, Sty = fn.Ret, Ret = fn.Ret,
            Args = Array.Empty<IBirExpression>(), Sig = Array.Empty<TypeNode>(),
        };
        var lambda = new BirNewSuspendLambda {
            Params = parameters, Captures = new[] { capture }, CapValues = new IBirExpression[] { new BirLocal { Binding = input.Binding } },
            Arity = parameters.Length, TypeParams = Array.Empty<BirTypeParameter>(), FuncType = fn, SuspendRet = fn.Ret,
            Body = new IBirStatement[] { new BirReturn { Value = OptionalField<IBirExpression>.Of(operation) } },
        };
        return new BirFunctionDeclaration { Name = "Import", Static = true, Generated = true, Vis = "internal",
            Params = new[] { input }, Ret = Erased,
            Body = new IBirStatement[] { new BirReturn { Value = OptionalField<IBirExpression>.Of(lambda) } } };
    }

    static IBirExpression ConvertCallback(IBirExpression value, CallbackAdapter callback)
    {
        var storage = callback.Wide == null ? Erased : callback.Export
            ? callback.Adapter.Ctors.Value[0].Params.Value[0].Type.Value : callback.Entry.Ret.Value;
        var temp = new BirVariable { Type = callback.Export ? storage : callback.Slot,
            Init = OptionalField<IBirExpression>.Of(value) };
        BirLocal Read() => new() { Binding = temp.Binding };
        var result = callback.Export ? callback.Slot : storage;
        var entry = callback.Entry;
        IBirExpression adapted = callback.Export
            ? new BirNewBoundDelegate {
                Recv = new BirNew { Type = callback.Owner, ConstructorDeclarationId = callback.Constructor,
                    Args = new IBirExpression[] { Read() }, ArgTypes = new TypeNode[] { storage } },
                OwnerType = callback.Owner, CalleeOwner = callback.Owner, Method = entry.Name,
                LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(entry),
                FuncType = (TypeNode)callback.Wide?.Slot ?? callback.Delegate, Sig = callback.Delegate.Params,
                CalleeRet = callback.Delegate.Ret, Virtual = false,
                DelegateCtorRef = callback.DelegateConstructor,
                InvokeRef = callback.Wide == null ? default : OptionalField<BirMemberReference>.Of(
                    (BirMemberReference)callback.Wide.Invoke.DeepClone()),
                SourceClrBoundary = true,
            }
            : new BirCallStatic { Target = BirStaticTarget.Lowered(callback.Owner), Method = entry.Name,
                LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(entry), TypeArgs = Array.Empty<TypeNode>(),
                Sig = new TypeNode[] { callback.Slot }, Args = new IBirExpression[] { Read() }, Ret = storage };
        BirConstant Null() => new() { Type = Erased, Value = new BirLiteral.NullLiteral() };
        return new BirValueBlock { Type = result, Stmts = new IBirStatement[] { temp },
            Result = new BirConditional { Type = result, Cond = new BirBinaryOperation { Op = "==", Lhs = Read(), Rhs = Null() },
                Then = Null(), Else = OptionalField<IBirExpression>.Of(adapted) } };
    }
}
