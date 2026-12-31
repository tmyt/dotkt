using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class FunctionValueRepresentation
{
    // A selected lifted target stays typed. Its private vector entry lives in the
    // same declaration frame, so access, generic substitution and receiver binding
    // use the same rules as for the original delegate. Only the entry takes a vector.
    internal static void MaterializeWideFunctions(BirFileDeclaration[] roots, ReferenceMetadataIndex refs)
    {
        var sites = new List<BirGraphSlot>();
        void Walk(BirGraphValue node)
        {
            if (node is IBirExecutablePayload) return;
            node.VisitOwnChildSlots((_, role, slot) => {
                if (role == BirGenericFrameRole.FrozenSourceFact || slot.Value == null) return;
                Walk(slot.Value);
                if (slot.Value is BirNewDelegate or BirNewClosure or BirNewBoundDelegate
                    && !slot.Value.HasDeclaredDelegateSlot && BirTypeLowering.IsWideFunction(slot.Value.FunctionTypeStamp))
                    sites.Add(slot);
            });
        }
        foreach (var root in roots) Walk(root);
        if (sites.Count == 0) return;

        var targets = new LocalDelegateTargets<BirFunctionDeclaration>();
        foreach (var root in roots)
        {
            foreach (var method in root.Methods.OrEmpty()) targets.Add(root.FileClass.OrDefault(), method, method);
            foreach (var type in root.Types.OrEmpty())
                foreach (var method in type.Methods.OrEmpty()) targets.Add(type.Name.OrDefault(), method, method);
        }
        var bridges = new Dictionary<BirFunctionDeclaration, BirFunctionDeclaration>(ReferenceEqualityComparer.Instance);
        var vector = new TypeNode.Array(Object);
        var entryType = new TypeNode.Fn(false, Object, [Object]);
        var carrier = refs.CompilerRuntimePhysicalDeclaration(BirTypeLowering.WideFunction);
        var obj = new TypeNode.Fqn("System.Object");
        var entrySlot = new TypeNode.Mod(false,
            BirTypeLowering.PhysicalDelegate(obj, [new TypeNode.Array(obj)]),
            BirTypeLowering.PhysicalDelegate(obj, [obj]));
        foreach (var site in sites)
        {
            var value = site.Value;
            var fn = (TypeNode.Fn)value.FunctionTypeStamp;
            var owner = (TypeNode.Fqn)(value switch {
                BirNewClosure closure => closure.ClosureType.Value,
                BirNewDelegate direct => direct.CalleeOwner.Value,
                BirNewBoundDelegate bound => bound.CalleeOwner.OrDefault() ?? bound.OwnerType.Value,
                _ => throw new InvalidOperationException(),
            });
            var selected = targets.Selected((IBirExpression)value)
                ?? throw new InvalidOperationException($"No selected wide function definition for {owner.Name}");
            if (!bridges.TryGetValue(selected, out var bridge))
            {
                bridge = VectorEntry(selected, owner, vector, bridges.Count);
                bridges.Add(selected, bridge);
            }
            value.LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(bridge);
            switch (value)
            {
                case BirNewClosure closure:
                    closure.FuncType = entryType;
                    closure.Method = bridge.Name;
                    break;
                case BirNewDelegate direct:
                    direct.FuncType = entryType;
                    direct.Method = bridge.Name;
                    direct.DeclarationId = default;
                    direct.Sig = new TypeNode[] { Object };
                    break;
                case BirNewBoundDelegate bound:
                    bound.FuncType = entryType;
                    bound.Method = bridge.Name;
                    bound.DeclarationId = default;
                    bound.Sig = new TypeNode[] { Object };
                    break;
            }
            var arity = new BirConstant { Type = Int, Value = new BirLiteral.IntegerLiteral(fn.DelegateParams.Length) };
            site.Replace(LocalRuntimeStaticCalls.Call(FunctionRuntime, "kotlinWideFunction", carrier,
                [new TypeNode.Fqn("System.Int32"), entrySlot],
                true, arity, (IBirExpression)value) with { WideFunctionValueArity = fn.DelegateParams.Length });
        }

        void Publish(BirFunctionDeclaration[] methods, Action<BirFunctionDeclaration[]> assign, BirClassDefinition closure = null)
        {
            var entries = methods.Where(bridges.ContainsKey).Select(m => {
                var entry = bridges[m];
                if (closure?.ClosureInvokeDefinition != null && closure.ClosureInvokeDefinition == m.LocalMethodDefinition)
                    closure.ClosureInvokeDefinition = entry.LocalMethodDefinition;
                return entry;
            }).ToArray();
            if (entries.Length > 0) assign([.. methods, .. entries]);
        }
        foreach (var root in roots)
        {
            Publish(root.Methods.OrEmpty(), methods => root.Methods = methods);
            foreach (var owner in root.Types.OrEmpty())
                Publish(owner.Methods.OrEmpty(), methods => owner.Methods = methods, owner as BirClassDefinition);
        }
    }

    static BirFunctionDeclaration VectorEntry(BirFunctionDeclaration target, TypeNode.Fqn owner, TypeNode.Array vector, int index)
    {
        // A one-argument Kotlin callback has an object slot even when its
        // logical argument is an array. Match the delegate's Invoke exactly.
        var input = new BirParameter { Name = "args", Type = Object };
        var array = new BirVariable { Type = vector, Init = new BirCast {
            Type = vector, E = new BirLocal { Binding = input.Binding, Sty = Object },
        } };
        var signature = target.Params.OrEmpty().Select(p => p.Type.Value).ToArray();
        var args = signature.Select((type, i) => (IBirExpression)new BirCast {
            Type = type, E = new BirArrayGet { Elem = Object, Array = new BirLocal { Binding = array.Binding, Sty = vector },
                Index = new BirConstant { Type = Int, Value = new BirLiteral.IntegerLiteral(i) } },
        }).ToArray();
        var definition = RuntimeMethodDefinitions.IdentityOf(target);
        var typeParameters = target.TypeParams.OrEmpty();
        var variables = typeParameters.Select((_, i) => (TypeNode)new TypeNode.Tv("method", i)).ToArray();
        var self = owner with { Args = owner.Args?.Select((_, i) => (TypeNode)new TypeNode.Tv("type", i)).ToArray() };
        var isStatic = target.Static.OrDefault();
        IBirExpression call = isStatic ? new BirCallStatic {
            Target = BirStaticTarget.Lowered(self), LocalMethodDefinition = definition, Method = target.Name,
            Sig = signature, Args = args, TypeArgs = variables, Ret = target.Ret,
        } : new BirCallInstance {
            Target = BirInstanceTarget.Lowered(self), LocalMethodDefinition = definition, Method = target.Name,
            Virtual = false, Recv = new BirThis(), Sig = signature, Args = args, TypeArgs = variables, Ret = target.Ret,
        };
        var body = new List<IBirStatement> { array };
        if (SignatureValueTypes.IsUnitOrVoid(target.Ret.Value))
        {
            body.Add(new BirExpressionStatement { Expr = OptionalField<IBirExpression>.Of(call) });
            call = ClrMemberResolution.RequestUnitSingleton();
        }
        body.Add(new BirReturn { Value = new BirCast { Type = Object, E = OptionalField<IBirExpression>.Of(call) } });
        return new BirFunctionDeclaration {
            Name = "dotkt$vector$" + index, Vis = "internal", Static = isStatic, Generated = true,
            SemanticOwner = target.SemanticOwner,
            TypeParams = typeParameters.Select(p => (BirTypeParameter)p.DeepClone()).ToArray(),
            Params = new[] { input }, Ret = Object, Body = body.ToArray(), BodyTerminates = true,
        };
    }
}
