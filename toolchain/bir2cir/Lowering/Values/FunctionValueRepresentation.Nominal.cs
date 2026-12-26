using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using ForwardingTarget = KotlinOverrideSlotBridge.ForwardingTarget;

static partial class FunctionValueRepresentation
{
    internal const string FunctionRuntime = "DotKt.Runtime.CompilerServices.NominalFunctionKt";
    const string FunctionSource = "DotKt.Runtime.CompilerServices.KotlinFunctionSource";
    const string CreateView = "dotktCreateFunctionView";
    static readonly TypeNode Int = new TypeNode.Fqn("kotlin.Int");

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
            var branches = new List<IBirStatement>();
            var arityInput = new BirParameter { Name = "arity", Type = Int };
            var delegateType = new TypeNode.Nullable(references.CompilerRuntimeDeclaration(
                "DotKt.Runtime.CompilerServices.FunctionDelegate"));
            foreach (var (edge, declared, ret, target) in functions)
            {
                var physical = (TypeNode.Fn)RepresentType(edge, references.IsByRefLikeFqn);
                var slots = physical.DelegateParams.ToArray();
                if (slots.Length != declared.Length)
                    throw new InvalidOperationException("Function supertype and invoke parameter counts disagree on " + self.Name);
                var name = "dotkt$functionView$" + slots.Length;
                var parameters = slots.Select((s, i) => new BirParameter { Name = "p" + i, Type = s }).ToArray();
                var args = parameters.Select((p, i) => (IBirExpression)new BirCast { Type = declared[i],
                    E = new BirLocal { Binding = p.Binding, Sty = p.Type } }).ToArray();
                var invoke = target.SourceCall(declared, args, ret);
                var unit = SignatureValueTypes.IsUnitOrVoid(ret);
                var body = new List<IBirStatement>();
                if (unit) body.Add(new BirExpressionStatement { Expr = invoke });
                body.Add(new BirReturn { Value = OptionalField<IBirExpression>.Of(unit
                    ? ClrMemberResolution.RequestUnitSingleton()
                    : new BirCast { Type = physical.Ret, E = invoke }) });
                var adapter = new BirFunctionDeclaration { Name = name, Generated = true, Vis = "private", Static = false,
                    Params = parameters,
                    Ret = physical.Ret, Body = body.ToArray(), BodyTerminates = true };
                methods.Add(adapter);
                var capture = new BirNewBoundDelegate { Recv = new BirThis(), OwnerType = self, CalleeOwner = self,
                    Method = name, Virtual = false, Sig = slots, FuncType = physical,
                    LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(adapter) };
                branches.Add(new BirIf { Branches = new[] { new BirBranch { Cond = new BirBinaryOperation {
                    Op = "==", Lhs = new BirLocal { Binding = arityInput.Binding, Sty = Int },
                    Rhs = new BirConstant { Type = Int, Value = new BirLiteral.IntegerLiteral(slots.Length) } },
                    Body = new IBirStatement[] { new BirReturn { Value = capture } } } } });
            }
            branches.Add(new BirReturn { Value = new BirConstant { Type = delegateType, Value = new BirLiteral.NullLiteral() } });
            var slot = references.CompilerRuntimeInstanceSlot(FunctionSource, CreateView, parameters: 1);
            var contract = slot.Owner;
            methods.Add(new BirFunctionDeclaration { Name = "dotkt$createFunctionView", Generated = true, Static = false, Virtual = true,
                Vis = "private", ClrInterfaceSlotBridge = true,
                ClrInterfaceImpls = new[] { slot.Bind(new BirMethodImpl { Member = CreateView, Arity = 0,
                    Params = new[] { Int }, Ret = delegateType }) },
                Params = new[] { arityInput }, Ret = delegateType,
                Body = branches.ToArray(), BodyTerminates = true });
            owner.Interfaces = owner.Interfaces.OrEmpty().Append(contract).ToArray();
            owner.Methods = methods.ToArray();
        }
    }
}
