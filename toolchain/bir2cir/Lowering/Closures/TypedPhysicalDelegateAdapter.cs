using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// The final value-flow owner reuses the construction owner's representation
// plan and exact CLR bindings. Only declaration and expression construction is
// different: every occurrence below is an owning typed value, never a DOM view.
sealed class TypedPhysicalDelegateAdapter
{
    readonly ReferenceMetadataIndex references;
    readonly IReadOnlySet<string> localTypes;
    readonly Func<IBirExpression> unitValue;
    readonly PhysicalDelegateDeclarations declarations;
    readonly bool valueFlow;
    readonly Dictionary<string, BirClassDefinition> adapters = new(StringComparer.Ordinal);
    readonly RecursiveDelegateMaps recursiveMaps;
    BirFileDeclaration document;
    string scope;

    internal TypedPhysicalDelegateAdapter(IReadOnlySet<string> localTypes, ReferenceMetadataIndex references, Func<IBirExpression> unitValue,
        PhysicalDelegateDeclarations declarations, bool valueFlow = false)
    {
        this.references = references;
        this.localTypes = localTypes;
        this.unitValue = unitValue;
        this.declarations = declarations;
        this.valueFlow = valueFlow;
        recursiveMaps = new(localTypes, references, scope => declarations.FreshAdapterName(scope, "DelegateMap"));
    }

    internal IBirExpression AdaptUnitDelegateValue(IReadOnlyDictionary<string, string> localCarriers,
        BirFileDeclaration document, IBirExpression expression,
        TypeNode source, TypeNode target)
    {
        var plan = ClrMemberResolution.UnitDelegateValuePlan(references, localCarriers, source, target, out var slot);
        if (plan == null) return null;
        return AdaptValue(document, expression, source, target, slot, plan, null);
    }

    internal IBirExpression AdaptFunctionView(BirFileDeclaration document, IBirExpression view, TypeNode.Fn selected,
        TypeNode.Fqn slot, TypeNode.Fn knownView = null, bool nativeSource = false, bool nativeExport = false)
    {
        var plan = ClrMemberResolution.FunctionViewPlan(references, localTypes, selected, slot, knownView, out var natural, out var compatible, nativeSource, nativeExport);
        if (plan == null) return new BirCast { Type = slot, E = OptionalField<IBirExpression>.Of(view) };
        return AdaptValue(document, view, new TypeNode.Fqn("System.Object"), slot, slot, plan, natural, compatible, nativeExport);
    }

    // Both sides were closed by the declaration planner in the module's
    // physical type context. Re-lowering here would lose local value types.
    internal IBirExpression AdaptCallback(BirFileDeclaration document, IBirExpression operand, CallbackConversionPlan conversion)
    {
        var (selected, from, to, export, wideConstructor) = conversion;
        if (wideConstructor != null)
            return AdaptWideFunctionView(document, operand, references.CompilerRuntimePhysicalDeclaration(BirTypeLowering.WideFunction),
                to, wideConstructor, from, nativeExport: true);
        var plan = ClrMemberResolution.PhysicalFunctionViewPlan(references, localTypes, selected, to, from,
            out var compatible, nativeSource: !export, nativeExport: export);
        if (plan == null) return new BirCast { Type = to, E = OptionalField<IBirExpression>.Of(operand) };
        return AdaptValue(document, operand, new TypeNode.Fqn("System.Object"), to, to,
            plan, from, compatible, export, physicalSlot: true);
    }

    internal IBirExpression AdaptWideFunctionView(BirFileDeclaration document, IBirExpression operand,
        TypeNode.Fqn carrier, TypeNode.Fqn slot, BirMemberReference constructor, TypeNode.Fn target,
        bool nativeExport)
    {
        var runtime = references.CompilerRuntimeInstanceSlot(BirTypeLowering.WideFunction, "Invoke", 1).Reference
            ?? throw new InvalidOperationException("Wide conversion requires the linked Kotlin vector Invoke slot");
        var invoke = BirMemberReference.FromPhysical(ClrMemberReferences.MethodOnPhysicalOwner(
            references, localTypes, runtime, runtime.DeclaringType, []));
        // A closed signature needs no extra generic frame. For an open one,
        // capture whole slots, just as in the ordinary delegate adapter.
        bool open = false;
        BirGraphNameFields.VisitTypeNodes(target, type => open |= type is TypeNode.Tv);
        var plan = open ? ClrMemberResolution.BoxedDelegateAdapterPlan(target, target, references)
            : new ClrMemberResolution.DelegateAdapterPlan(target, target.DelegateParams.Length,
                target.Ret, target.DelegateParams, 0, []);
        plan = plan with {
            PublishReturn = nativeExport && TypedPhysicalValueCoercion.MayHoldArray(target.Ret, references),
            WideInvoke = invoke,
        };
        return AdaptValue(document, operand, carrier, slot, slot, plan, null,
            nativeExport: nativeExport, constructor: constructor);
    }

    internal IBirExpression ImportNestedFunction(BirFileDeclaration document, IBirExpression operand,
        TypeNode.Fn selected, TypeNode physical, TypeNode.Fqn destination = null)
    {
        if (ClrMemberResolution.ReturnedFunctionType(selected) is not { Suspend: false }
            || physical is not TypeNode.Fqn source
            || ClrMemberResolution.PhysicalFunctionShape(references, source) is not {} native) return null;
        var ordinary = ClrMemberResolution.OrdinarySlot(native, localTypes, references);
        if (destination != null && !ClrMemberResolution.SameInterfaceSlotType(destination, ordinary)) return null;
        return AdaptFunctionView(document, operand, selected, ordinary, native, nativeSource: true);
    }

    // An ordinary function can leave Kotlin through an erased object, an event or
    // a ref store. Give the delegate itself the CLR-facing Invoke at construction.
    internal BirNewClosure WithNativeResult(BirFileDeclaration document, TypeNode.Fn natural, IBirExpression raw)
    {
        var slot = BirTypeLowering.SelectedDelegateCarrier(natural, references);
        var plan = ClrMemberResolution.BoxedDelegateAdapterPlan(natural, natural, references) with { PublishReturn = true };
        var adapter = AdapterClass(document, plan);
        return new BirNewClosure { ClosureType = new TypeNode.Fqn(adapter.Name.Value), Method = "invoke",
            LocalMethodDefinition = adapter.ClosureInvokeDefinition,
            Captures = new[] { raw }, FuncType = natural, TypeArgs = plan.Arguments,
            DelegateCtorRef = ClrMemberResolution.DelegateConstructorReference(localTypes, references, slot) };
    }

    internal bool PublishesResult(BirGraphValue node) => node is BirNewClosure closure &&
        closure.ClosureType.OrDefault() is TypeNode.Fqn type && declarations.PublishesResult(type.Name);

    internal IBirExpression AdaptNominalValue(BirFileDeclaration document, IBirExpression expression, TypeNode source,
        TypeNode target, ValueTypeOracle isValue, BirTypeParameter[] owners, BirTypeParameter[] methods)
    {
        var plan = ClrMemberResolution.NominalDelegateValuePlan(references, localTypes, source, target, isValue, owners, methods, out var slot);
        if (plan != null && recursiveMaps.TryMap(document,
                (TypeNode.Fqn)SupertypeGraph.SubstOwnerTvs(plan.NominalSource, plan.Arguments), slot, expression) is {} recursive)
            return recursive;
        return plan == null ? null : AdaptValue(document, expression, source, target, slot, plan, null);
    }

    IBirExpression AdaptValue(BirFileDeclaration document, IBirExpression expression, TypeNode source,
        TypeNode target, TypeNode.Fqn slot, ClrMemberResolution.DelegateAdapterPlan plan, TypeNode.Fn view, TypeNode.Fqn compatible = null,
        bool nativeExport = false, bool physicalSlot = false, BirMemberReference constructor = null)
    {
        var temporary = new BirVariable { Type = source, Init = OptionalField<IBirExpression>.Of(expression) };
        BirLocal Read() => new() { Binding = temporary.Binding };
        var adapter = AdapterClass(document, plan);
        var adapted = new BirNewClosure {
            ClosureType = new TypeNode.Fqn(adapter.Name.Value), Method = "invoke",
            LocalMethodDefinition = adapter.ClosureInvokeDefinition,
            Captures = new IBirExpression[] { view == null ? Read() : new BirCast { Type = view, E = Read() } }, FuncType = slot,
            DelegateCtorRef = constructor ?? (physicalSlot || plan.NominalSource != null
                ? ClrMemberResolution.PhysicalDelegateMember(localTypes, references, slot, constructor: true)
                : ClrMemberResolution.DelegateConstructorReference(localTypes, references, slot)),
        };
        if (plan.Parameters != null || plan.Arguments.Length != 0) adapted.TypeArgs = plan.Arguments.ToArray();
        var obj = new TypeNode.Fqn("System.Object");
        IBirExpression NativeView(bool assignable)
        {
            if (!nativeExport || assignable && !plan.PublishReturn)
                return assignable ? new BirCast { Type = slot, E = Read() } : adapted;
            var lookup = TypedGenericArrayStorageLowering.Runtime(assignable ? "existingNativeResultView" : "cachedNativeDelegateView",
                obj, [obj, references.PlatformTypeNode("System.Type")],
                Read(), new BirClassReference { Type = slot });
            var publish = TypedGenericArrayStorageLowering.Runtime("publishNativeResultView", obj, [obj, obj],
                Read(), (BirNewClosure)adapted.DeepClone());
            var cached = new BirVariable { Type = obj, Init = lookup };
            return new BirValueBlock { Type = slot, Stmts = new IBirStatement[] { cached },
                Result = new BirConditional { Type = slot,
                    Cond = new BirBinaryOperation { Op = "==", Lhs = new BirLocal { Binding = cached.Binding }, Rhs = Null() },
                    Then = new BirCast { Type = slot, E = publish },
                    Else = new BirCast { Type = slot, E = new BirLocal { Binding = cached.Binding } } } };
        }

        // The source is transferred to exactly one initializer. Testing and
        // capturing separate temporary reads preserves effects and nullable values.
        return new BirValueBlock {
            Type = target,
            Stmts = new IBirStatement[] { temporary },
            Result = new BirConditional {
                Type = target,
                Cond = new BirBinaryOperation {
                    Op = "==", Lhs = Read(), Rhs = Null(),
                },
                // CLR covariance can make the outer delegate assignable while
                // its Invoke still returns a native rather than a Kotlin callable.
                Then = Null(), Else = plan.WideInvoke != null ? OptionalField<IBirExpression>.Of(NativeView(false))
                    : view == null && plan.NominalSource == null ? adapted : OptionalField<IBirExpression>.Of(new BirConditional {
                    Type = target, Cond = new BirIsInstance { Type = compatible ?? slot, E = Read() },
                    Then = OptionalField<IBirExpression>.Of(NativeView(true)), Else = OptionalField<IBirExpression>.Of(NativeView(false)) }),
            },
        };
    }

    static BirConstant Null() => new() {
        Type = new TypeNode.Fqn("System.Object"), Value = new BirLiteral.NullLiteral(),
    };

    // Construction and value-flow owners use separate instances, retaining their
    // per-file caches while sharing this exact declaration builder and allocator.
    internal BirClassDefinition AdapterClass(BirFileDeclaration document, ClrMemberResolution.DelegateAdapterPlan plan)
    {
        if (!ReferenceEquals(this.document, document))
        {
            this.document = document;
            adapters.Clear();
            scope = string.Concat((document.FileClass.OrDefault() ?? "File")
                .Select(c => char.IsLetterOrDigit(c) ? c : '_'));
        }
        var key = ClrMemberResolution.DelegateAdapterKey(plan);
        if (adapters.TryGetValue(key, out var existing)) return existing;
        var declaration = declarations.CreateAdapter(localTypes, scope, plan, references, unitValue,
            (value, result) => AdaptFunctionView(document,
                result.Source != null ? value : FunctionValueRepresentation.RuntimeViewCall(
                    new BirCast { Type = new TypeNode.Fqn("System.Object"), E = OptionalField<IBirExpression>.Of(value) },
                    result.Selected.DelegateParams.Length, !references.OwnsStdlibRuntimeDeclaration(FunctionValueRepresentation.FunctionRuntime)),
                result.Selected, result.Slot, result.Source, result.NativeSource), document, valueFlow, key);
        document.Types = document.Types.OrEmpty().Append(declaration).ToArray();
        references?.RegisterLocalEmittedType(declaration.Name.Value);
        adapters[key] = declaration;
        return declaration;
    }

    internal static void SelfTest() => ClrMemberResolution.TypedDelegateValueSelfTest(references =>
    {
        var sourceParameter = new TypeNode.Tv("method", 1);
        var source = new TypeNode.Fn(false, new TypeNode.Fqn("void"), new TypeNode[] { sourceParameter }, Clr: "System.Action");
        var target = new TypeNode.Fn(false, new TypeNode.Fqn("System.Object"),
            new TypeNode[] { new TypeNode.Fqn("System.Object") }, Clr: "System.Func");
        var root = new BirFileDeclaration { FileClass = "Probe.Owner", Types = Array.Empty<IBirTypeDeclaration>() };
        var original = new BirLocal { Binding = new BirLocalBinding() };
        var adapter = new TypedPhysicalDelegateAdapter(null, references,
            () => new BirStaticFieldGet { OwnerType = new TypeNode.Fqn("kotlin.Unit"), Name = "INSTANCE" },
            new PhysicalDelegateDeclarations());
        var first = (BirValueBlock)adapter.AdaptUnitDelegateValue(null, root, original, source, target);
        var variable = (BirVariable)first.Stmts.Value.Single();
        var conditional = (BirConditional)first.Result.Value;
        var construction = (BirNewClosure)conditional.Else.Value;
        var nullTest = (BirBinaryOperation)conditional.Cond.Value;
        if (!ReferenceEquals(variable.Init.Value, original)
            || construction.Captures.Value.Single() is not BirLocal captured
            || captured.Binding.Value != variable.Binding.Value
            || nullTest.Lhs.Value is not BirLocal tested || tested.Binding.Value != variable.Binding.Value
            || ReferenceEquals(captured, tested)
            || conditional.Then.Value is not BirConstant { Value.Value: BirLiteral.NullLiteral }
            || nullTest.Op.OrDefault() != "==" || nullTest.Rhs.Value is not BirConstant { Value.Value: BirLiteral.NullLiteral })
            throw new InvalidOperationException("Typed Unit delegate adapter lost one evaluation or nullable identity");
        var declaration = (BirClassDefinition)root.Types.Value.Single();
        var invoke = declaration.Methods.Value.Single();
        var selected = RuntimeMethodDefinitions.IdentityOf(invoke);
        var invocation = (BirDelegateInvoke)((BirExpressionStatement)invoke.Body.Value[0]).Expr.Value;
        if (declaration.TypeParams.Value.Length != 2
            || declaration.TypeParams.Value.Any(parameter => !parameter.SpecialConstraints.Value.SequenceEqual(new[] { "allowsRefStruct" }))
            || invocation.Args.Value[0] is not BirCast { Type.Value: TypeNode.Tv { Scope: "type", I: 0 } }
            || construction.TypeArgs.Value[0] != sourceParameter
            || construction.TypeArgs.Value[1] != new TypeNode.Fqn("System.Object")
            || construction.DelegateCtorRef.Value.Name.Value != ".ctor"
            || !ReferenceEquals(construction.LocalMethodDefinition, selected)
            || invocation.InvokeRef.Value.Name.Value != "Invoke"
            || invocation.InvokeRef.Value.DeclaringType.Value is not TypeNode.Fqn { Args: [TypeNode.Tv { Scope: "type", I: 0 }] }
            || invoke.Body.Value[1] is not BirReturn { Value.Value: BirStaticFieldGet { Name.Value: "INSTANCE" } })
            throw new InvalidOperationException("Typed Unit delegate adapter lost its exact parameter representation or binding frame");
        var reused = (BirValueBlock)adapter.AdaptUnitDelegateValue(null, root, new BirLocal { Binding = new BirLocalBinding() }, source, target);
        if (root.Types.Value.Length != 1 || ((BirConditional)reused.Result.Value).Else.Value is not BirNewClosure second
            || !ReferenceEquals(second.LocalMethodDefinition, selected))
            throw new InvalidOperationException("Typed Unit delegate adapters did not share a shape within their document");
        var other = new BirFileDeclaration { FileClass = "Other.Owner", Types = Array.Empty<IBirTypeDeclaration>() };
        _ = adapter.AdaptUnitDelegateValue(null, other, new BirLocal { Binding = new BirLocalBinding() }, source, target);
        if (other.Types.Value.Length != 1 || ReferenceEquals(other.Types.Value[0], declaration))
            throw new InvalidOperationException("Typed Unit delegate adapter declarations leaked between documents");
        LocalFieldDefinitions.BindSlots([root, other], 0);
        var storage = declaration.Fields.Value.Single();
        var store = (BirSetField)declaration.Ctors.Value.Single().Body.Value.Single();
        if (!storage.LocalFieldDefinitionSlot.HasValue || store.LocalFieldDefinitionSlot != storage.LocalFieldDefinitionSlot
            || invocation.Recv.Value is not BirFieldGet read || read.LocalFieldDefinitionSlot != storage.LocalFieldDefinitionSlot
            || other.Types.Value[0].Fields.Value.Single().LocalFieldDefinitionSlot == storage.LocalFieldDefinitionSlot)
            throw new InvalidOperationException("Typed Unit delegate adapters did not use their own selected capture storage");
        if (adapter.AdaptUnitDelegateValue(null, other, new BirLocal { Binding = new BirLocalBinding() }, target, target) != null)
            throw new InvalidOperationException("Typed Unit delegate adapter changed a non-void function value");
        Console.WriteLine("[typed Unit delegate values] self-test OK (single evaluation, nulls, exact generic slot frames and document ownership)");
    });
}
