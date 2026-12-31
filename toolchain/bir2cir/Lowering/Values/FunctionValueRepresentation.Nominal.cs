using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using System.Collections.Immutable;
using ForwardingTarget = KotlinOverrideSlotBridge.ForwardingTarget;

static partial class FunctionValueRepresentation
{
    internal const string FunctionRuntime = "DotKt.Runtime.CompilerServices.NominalFunctionKt";
    const string FunctionSource = "DotKt.Runtime.CompilerServices.KotlinFunctionSource";
    const string CreateView = "dotktCreateFunctionView";
    const string WideFunctionSource = "DotKt.Runtime.CompilerServices.KotlinWideFunctionSource";
    const string CreateWideView = "dotktCreateWideFunctionView";
    static readonly TypeNode Int = new TypeNode.Fqn("kotlin.Int");

    internal static TypeNode WideOperandType(TypeNode type) => type switch {
        TypeNode.Nullable n => WideOperandType(n.Of), TypeNode.Oblivious o => WideOperandType(o.Of),
        TypeNode.Mod m => WideOperandType(m.Of), _ => type,
    };

    // The bound call/declaration supplies selected types before their shared CLR
    // carrier erases arity. A bare open T contributes no function selection.
    static void LowerWideValueEdges(BirGraphValue root, ReferenceMetadataIndex refs)
    {
        void Walk(BirGraphValue node, ImmutableDictionary<BirLocalBinding, TypeNode> locals, TypeNode result)
        {
            if (node == null || node is IBirExecutablePayload or BirAttribute) return;
            result = node switch {
                BirFunctionDeclaration method => method.Ret.OrDefault(), BirClosureDefinition closure => closure.Ret.OrDefault(),
                BirNewSuspendLambda lambda => lambda.SuspendRet.OrDefault(),
                BirConstructor => null, _ => result,
            };
            var next = SourceGraphRewrite.VisitChildren(node, locals, (slot, scope) => {
                Walk(slot.Value, scope, result);
                return slot.Value is BirVariable { Binding.HasValue: true, Type.HasValue: true } variable
                    ? scope.SetItem(variable.Binding.Value, variable.Type.Value) : scope;
            }, parameterFact: type => type);

            TypeNode SelectedType(BirGraphValue value) => value switch {
                BirLocal { Binding.HasValue: true } local when next.TryGetValue(local.Binding.Value, out var type) => type,
                BirCast cast => cast.Type.OrDefault(), BirInstanceOrNull cast => cast.Type.OrDefault(),
                _ => BirGraphStaticType.Surface(value, next),
            };
            if (node is IBirExpression && WideOperandType(SelectedType(node)) is TypeNode.Fn returned
                && BirTypeLowering.IsWideFunction(returned)) node.WideFunctionValueArity = returned.DelegateParams.Length;

            IBirExpression View(IBirExpression value, TypeNode slot)
            {
                if (value is null || WideOperandType(slot) is not TypeNode.Fn selected
                    || !BirTypeLowering.IsWideFunction(selected)) return value;
                if (((BirGraphValue)value).WideFunctionValueArity == selected.DelegateParams.Length) return value;
                return WideFunctionViewCall(value, selected.DelegateParams.Length, refs);
            }
            OptionalField<IBirExpression> Input(OptionalField<IBirExpression> value, TypeNode slot) => value.HasValue
                ? OptionalField<IBirExpression>.Of(View(value.Value, slot)) : value;
            void Vector(IBirExpression[] values, TypeNode[] slots, TypeNode owner = null, TypeNode[] method = null)
            {
                if (values == null || slots == null || values.Length != slots.Length) return;
                for (var i = 0; i < slots.Length; i++) values[i] = View(values[i],
                    PhysicalValueCoercion.Close(slots[i], (owner as TypeNode.Fqn)?.Args, method));
            }
            switch (node)
            {
                case BirCallStatic call when !call.SourceClrBoundary:
                    Vector(call.Args.OrDefault(), call.Sig.OrDefault(), call.CalleeOwner.OrDefault() ?? call.Owner.OrDefault(),
                        call.TypeArgs.OrDefault()); break;
                case BirCallInstance call when !call.SourceClrBoundary:
                    Vector(call.Args.OrDefault(), call.Sig.OrDefault(), call.OwnerType.OrDefault(), call.TypeArgs.OrDefault()); break;
                case BirConstrainedCall call when !call.SourceClrBoundary:
                    Vector(call.Args.OrDefault(), call.Sig.OrDefault(), call.Iface.OrDefault(), call.TypeArgs.OrDefault()); break;
                case BirDelegateInvoke call when call.FuncType.OrDefault() is TypeNode.Fn fn && fn.Clr == null:
                    Vector(call.Args.OrDefault(), fn.DelegateParams);
                    call.Recv = Input(call.Recv, fn); break;
                case BirSamConversion sam: sam.E = Input(sam.E, sam.FuncType.OrDefault()); break;
                case BirNew allocation:
                    Vector(allocation.Args.OrDefault(), allocation.ArgTypes.OrDefault(), allocation.Type.OrDefault()); break;
                case BirVariable variable: variable.Init = Input(variable.Init, variable.Type.OrDefault()); break;
                case BirSetLocal write when write.Binding.HasValue:
                    write.Value = Input(write.Value, locals.GetValueOrDefault(write.Binding.Value)); break;
                case BirFieldDeclaration field: field.Init = Input(field.Init, field.Type.OrDefault()); break;
                case BirSetField write: write.Value = Input(write.Value, write.MemberType.OrDefault()); break;
                case BirFieldSetExpression write: write.Value = Input(write.Value, write.MemberType.OrDefault()); break;
                case BirStaticFieldSet write: write.Value = Input(write.Value, write.MemberType.OrDefault()); break;
                case BirNewArray array: Vector(array.Elems.OrDefault(),
                    array.Elems.OrEmpty().Select(_ => array.Elem.OrDefault()).ToArray()); break;
                case BirSpreadConcat spread:
                    foreach (var part in spread.Parts.OrEmpty())
                        if (!part.Spread.OrDefault()) part.E = Input(part.E, spread.Elem.OrDefault());
                    break;
                case BirArraySet write: write.Value = Input(write.Value, write.Elem.OrDefault()); break;
                case BirReturn exit: exit.Value = Input(exit.Value, result); break;
                case BirReturnExpression exit: exit.Value = Input(exit.Value, result); break;
                case BirValueBlock block: block.Result = Input(block.Result, block.Type.OrDefault()); break;
                case BirConditional conditional:
                    conditional.Then = Input(conditional.Then, conditional.Type.OrDefault());
                    conditional.Else = Input(conditional.Else, conditional.Type.OrDefault()); break;
            }
        }
        Walk(root, ImmutableDictionary<BirLocalBinding, TypeNode>.Empty, null);
    }

    // Arity belongs to the Kotlin type operation, not to the common CLR TypeDef.
    // Consume it while the selected function type is still present.
    static BirGraphValue LowerWideTypeOperation(BirGraphValue node, ReferenceMetadataIndex references)
    {
        if (!KotlinRuntimeTypeWitness.ClassifierOperation.Admits(node)) return node;
        var operation = new KotlinRuntimeTypeWitness.ClassifierOperation(node);
        var target = operation.Type.OrDefault();
        if (WideOperandType(target) is not TypeNode.Fn function || !BirTypeLowering.IsWideFunction(function)) return node;
        var operand = operation.Operand.Value;
        var carrier = references.CompilerRuntimePhysicalDeclaration(BirTypeLowering.WideFunction);
        var boolean = new TypeNode.Fqn("System.Boolean");
        BirConstant Null() => new() { Type = Object, Value = new BirLiteral.NullLiteral() };
        BirBinaryOperation IsNull(IBirExpression value) => new() {
            Op = "===", Lhs = OptionalField<IBirExpression>.Of(value), Rhs = Null(),
        };
        BirUnaryOperation IsPresent(IBirExpression value) => new() { Op = "!", E = IsNull(value) };
        BirCallStatic View(IBirExpression value) => WideFunctionViewCall(value, function.DelegateParams.Length,
            references, function.Reflective == true);
        if (node is BirInstanceOrNull) return View(operand);
        var matchesNull = target is TypeNode.Nullable || node is BirIsInstance test && test.NullMatches.OrDefault();
        if (operation.IsTest && !matchesNull) return IsPresent(View(operand));

        var input = new BirVariable { Type = Object, Init = OptionalField<IBirExpression>.Of(operand) };
        BirLocal Read() => new() { Binding = input.Binding, Sty = Object };
        if (operation.IsTest)
            return new BirValueBlock { Type = boolean, Stmts = new IBirStatement[] { input },
                Result = new BirConditional { Type = boolean, Cond = IsNull(Read()),
                    Then = new BirConstant { Type = boolean, Value = new BirLiteral.BooleanLiteral(true) },
                    Else = IsPresent(View(Read())) } };

        // The ordinary cast's source null check (if any) is already part of
        // the evaluated input. Only a non-null value with no selected view fails here.
        var selected = new BirVariable { Type = carrier, Init = View(Read()) };
        BirLocal Selected() => new() { Binding = selected.Binding, Sty = carrier };
        var failure = new BirIf { Branches = new[] { new BirBranch {
            Cond = new BirConditional { Type = boolean, Cond = IsPresent(Read()), Then = IsNull(Selected()),
                Else = new BirConstant { Type = boolean, Value = new BirLiteral.BooleanLiteral(false) } },
            Body = new IBirStatement[] { new BirThrow { Value = ClrMemberResolution.RuntimeConstruction(references,
                "kotlin.ClassCastException", [], []) } },
        } } };
        return new BirValueBlock { Type = carrier, Stmts = new IBirStatement[] { input, selected, failure }, Result = Selected(),
            WideFunctionValueArity = function.DelegateParams.Length };
    }

    static BirCallStatic WideFunctionViewCall(IBirExpression operand, int arity, ReferenceMetadataIndex references,
        bool reflective = false) =>
        WideFunctionViewCall(operand, KotlinTypeWitness.ConstantValue(arity), references,
            new BirConstant { Type = new TypeNode.Fqn("kotlin.Boolean"), Value = new BirLiteral.BooleanLiteral(reflective) })
            with { WideFunctionValueArity = arity };

    internal static BirCallStatic WideFunctionViewCall(IBirExpression operand, IBirExpression arity,
        ReferenceMetadataIndex references, IBirExpression reflective)
    {
        var carrier = references.CompilerRuntimePhysicalDeclaration(BirTypeLowering.WideFunction);
        var number = new TypeNode.Fqn("System.Int32");
        return LocalRuntimeStaticCalls.KotlinCall(FunctionRuntime, "kotlinWideFunctionView",
            new TypeNode.Fn(false, carrier, [new TypeNode.Fqn("kotlin.Any"), Int, new TypeNode.Fqn("kotlin.Boolean")]),
            carrier, [Object, number, new TypeNode.Fqn("System.Boolean")],
            new BirCast { Type = Object, E = OptionalField<IBirExpression>.Of(operand) }, arity, reflective);
    }

    internal static BirCallStatic PhysicalWideFunctionView(IBirExpression operand, int arity, ReferenceMetadataIndex references)
    {
        var carrier = references.CompilerRuntimePhysicalDeclaration(BirTypeLowering.WideFunction);
        var number = new TypeNode.Fqn("System.Int32");
        var flag = new TypeNode.Fqn("System.Boolean");
        return LocalRuntimeStaticCalls.Call(FunctionRuntime, "kotlinWideFunctionView", carrier, [Object, number, flag],
            !references.OwnsStdlibRuntimeDeclaration(FunctionRuntime),
            new BirCast { Type = Object, E = OptionalField<IBirExpression>.Of(operand) },
            new BirConstant { Type = number, Value = new BirLiteral.IntegerLiteral(arity) },
            new BirConstant { Type = flag, Value = new BirLiteral.BooleanLiteral(false) }) with { WideFunctionValueArity = arity };
    }

    // This destination deliberately stores a selected function view in an
    // erased object slot, not the object obtained by widening to Kotlin Any.
    internal static BirCallStatic WideFunctionStorageCall(IBirExpression operand, int arity, ReferenceMetadataIndex refs)
    {
        var any = new TypeNode.Fqn("kotlin.Any");
        return LocalRuntimeStaticCalls.KotlinCall(FunctionRuntime, "kotlinFunctionView",
            new TypeNode.Fn(false, any, [any, Int]), Object, [Object, new TypeNode.Fqn("System.Int32")],
            new BirCast { Type = Object, E = OptionalField<IBirExpression>.Of(operand) }, KotlinTypeWitness.ConstantValue(arity));
    }

    internal static BirCallStatic WideFunctionClassCall(IBirExpression arity, ReferenceMetadataIndex references) =>
        LocalRuntimeStaticCalls.KotlinCall(FunctionRuntime, "kotlinWideFunctionClass",
            new TypeNode.Fn(false, references.CompilerRuntimeDeclaration("kotlin.reflect.KClass") with { Args = [new TypeNode.Fqn("kotlin.Any")] }, [Int]),
            Object, [new TypeNode.Fqn("System.Int32")], arity);

    internal static BirCallStatic RuntimeViewCall(IBirExpression boxed, int? arity, bool bindExternal)
    {
        var method = arity.HasValue ? "kotlinFunctionView" : "kotlinFunctionObject";
        var obj = new TypeNode.Fqn("System.Object");
        var integer = new TypeNode.Fqn("System.Int32");
        TypeNode[] signature = arity.HasValue ? [obj, integer] : [obj];
        var args = new List<IBirExpression> { boxed };
        if (arity.HasValue) args.Add(new BirConstant { Type = integer, Value = new BirLiteral.IntegerLiteral(arity.Value) });
        return LocalRuntimeStaticCalls.Call(FunctionRuntime, method, obj, signature, bindExternal, args.ToArray());
    }

    sealed record InvokeSlot(TypeNode.Fn Function, TypeNode[] Parameters, TypeNode Return, ForwardingTarget Target);

    // A fake override need not have a MethodDef on this class. The frontend also
    // supplies the implementation selected for inherited class and default methods.
    static IEnumerable<InvokeSlot> InvokeSlots(BirClassDefinition owner, TypeNode.Fqn self)
    {
        static ForwardingTarget Inherited(BirInheritedImplementation impl)
        {
            var owner = (TypeNode.Fqn)impl.Owner.Value;
            return impl.DeclarationId.OrDefault() is { } id
                ? new ForwardingTarget.Kotlin(owner, impl.Member.Value, id)
                : new ForwardingTarget.Native(owner, impl.Member.Value, impl.NativeMethodKey.Value);
        }
        static TypeNode.Fn Function(BirOverride[] overrides) => overrides
            .Where(slot => slot.Kind.OrDefault() == "method" && slot.Member.OrDefault() == "invoke")
            .Select(slot => slot.Owner.OrDefault())
            .OfType<TypeNode.Fn>().FirstOrDefault(fn => !fn.Suspend);
        foreach (var method in owner.Methods.OrEmpty())
            if (Function(method.Overrides.OrEmpty()) is { } fn)
                yield return new(fn, method.Params.OrEmpty().Select(p => p.Type.Value).ToArray(), method.Ret.Value,
                    ForwardingTarget.Local(self, method, method.Name.Value));
        foreach (var method in owner.InheritedClassMethods.OrEmpty())
            if (Function(method.Overrides.OrEmpty()) is { } fn && method.InheritedImplementation.OrDefault() is { } impl)
                yield return new(fn, method.Params.OrEmpty().Select(p => p.Type.Value).ToArray(), method.Ret.Value, Inherited(impl));
        foreach (var method in owner.InheritedDefaultMethods.OrEmpty())
            if (Function(method.Overrides.OrEmpty()) is { } fn && method.Implementation.OrDefault() is { } impl)
                yield return new(fn, method.Params.OrEmpty(), method.Ret.Value, Inherited(impl));
    }

    internal static void MaterializeNominalFunctions(BirFileDeclaration[] roots, ReferenceMetadataIndex references)
    {
        // Neither the object implementing invoke nor a lambda has a common CLR
        // base more specific than Object. Keep the Kotlin bound in its carrier.
        for (var i = 0; i < roots.Length; i++)
            roots[i] = (BirFileDeclaration)SourceConstraintErasure.Apply(roots[i], constraints => {
                var physical = constraints.Where(type => type is not TypeNode.Fn { Suspend: false }).ToArray();
                return (physical, physical.Length != constraints.Length);
            }, includeEmptyBounds: false);
        foreach (var owner in roots.SelectMany(root => root.Types.OrEmpty()).OfType<BirClassDefinition>())
        {
            var arity = owner.TypeParams.OrEmpty().Length + owner.CapturedTypeParams.OrEmpty().Length;
            var self = new TypeNode.Fqn(owner.Name.Value, arity == 0 ? null : Enumerable.Range(0, arity)
                .Select(i => (TypeNode)new TypeNode.Tv("type", i)).ToArray());
            var functions = InvokeSlots(owner, self).ToArray();
            if (functions.Length == 0) continue;
            var methods = owner.Methods.OrEmpty().ToList();
            var narrow = new List<IBirStatement>();
            var wide = new List<IBirStatement>();
            var narrowArity = new BirParameter { Name = "arity", Type = Int };
            var wideArity = new BirParameter { Name = "arity", Type = Int };
            var wideSlots = new HashSet<int>();
            foreach (var (edge, declared, ret, target) in functions)
            {
                var physical = (TypeNode.Fn)RepresentType(edge, references.IsByRefLikeFqn);
                var slots = physical.DelegateParams.ToArray();
                if (slots.Length != declared.Length)
                    throw new InvalidOperationException("Function supertype and invoke parameter counts disagree on " + self.Name);
                var isWide = BirTypeLowering.IsWideFunction(edge);
                if (isWide && !wideSlots.Add(slots.Length))
                    throw new InvalidOperationException("Multiple selected function slots of arity " + slots.Length + " on " + self.Name);
                var name = "dotkt$functionView$" + slots.Length;
                if (isWide) slots = declared;
                var result = isWide ? ret : physical.Ret;
                var parameters = slots.Select((s, i) => new BirParameter { Name = "p" + i, Type = s }).ToArray();
                var args = parameters.Select((p, i) => {
                    var local = new BirLocal { Binding = p.Binding, Sty = p.Type };
                    return isWide ? (IBirExpression)local : new BirCast { Type = declared[i], E = local };
                }).ToArray();
                var invoke = target.SourceCall(declared, args, ret);
                var unit = SignatureValueTypes.IsUnitOrVoid(ret);
                var body = new List<IBirStatement>();
                if (unit) body.Add(new BirExpressionStatement { Expr = invoke });
                body.Add(isWide ? unit ? new BirReturn() : new BirReturn { Value = invoke }
                    : new BirReturn { Value = OptionalField<IBirExpression>.Of(unit
                        ? ClrMemberResolution.RequestUnitSingleton() : new BirCast { Type = result, E = invoke }) });
                var adapter = new BirFunctionDeclaration { Name = name, Generated = true, Vis = "private", Static = false,
                    Params = parameters,
                    Ret = result, Body = body.ToArray(), BodyTerminates = true };
                methods.Add(adapter);
                var capture = new BirNewBoundDelegate { Recv = new BirThis(), OwnerType = self, CalleeOwner = self,
                    Method = name, Virtual = false, Sig = slots, FuncType = physical,
                    LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(adapter) };
                var arityInput = isWide ? wideArity : narrowArity;
                (isWide ? wide : narrow).Add(new BirIf { Branches = new[] { new BirBranch { Cond = new BirBinaryOperation {
                    Op = "==", Lhs = new BirLocal { Binding = arityInput.Binding, Sty = Int },
                    Rhs = new BirConstant { Type = Int, Value = new BirLiteral.IntegerLiteral(slots.Length) } },
                    Body = new IBirStatement[] { new BirReturn { Value = capture } } } } });
            }
            if (narrow.Count != 0) Publish(narrowArity, narrow, FunctionSource, CreateView,
                "DotKt.Runtime.CompilerServices.FunctionDelegate");
            if (wide.Count != 0) Publish(wideArity, wide, WideFunctionSource, CreateWideView, BirTypeLowering.WideFunction);
            owner.Methods = methods.ToArray();

            void Publish(BirParameter input, List<IBirStatement> branches, string source, string method, string resultName)
            {
                var result = new TypeNode.Nullable(references.CompilerRuntimeDeclaration(resultName));
                branches.Add(new BirReturn { Value = new BirConstant { Type = result, Value = new BirLiteral.NullLiteral() } });
                var slot = references.CompilerRuntimeInstanceSlot(source, method, parameters: 1);
                methods.Add(new BirFunctionDeclaration { Name = method == CreateView ? "dotkt$createFunctionView" : "dotkt$createWideFunctionView",
                    Generated = true, Static = false, Virtual = true,
                    Vis = "private", ClrInterfaceSlotBridge = true,
                    ClrInterfaceImpls = new[] { slot.Bind(new BirMethodImpl { Member = method, Arity = 0,
                        Params = new[] { Int }, Ret = result }) },
                    Params = new[] { input }, Ret = result, Body = branches.ToArray(), BodyTerminates = true });
                owner.Interfaces = owner.Interfaces.OrEmpty().Append(slot.Owner).ToArray();
            }
        }
    }
}
