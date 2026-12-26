using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class PropertyReferenceFunctionLowering
{
    sealed record AdapterShape(int Arity, TypeNode.Fqn Interface, TypeNode[] Parameters,
        TypeNode Return, TypeNode[] Actuals, bool[] AllowsRefStruct);

    static AdapterShape PlanAdapter(TypeNode.Fqn authoredIface, TypeNode.Fn target)
    {
        if (authoredIface.Args is not { Length: > 0 } ifaceArgs)
            throw new InvalidOperationException("bir2cir: propertyFunction interface has no value argument");
        var arity = ifaceArgs.Length - 1;
        if (target.DelegateParams.Length != arity)
            throw new InvalidOperationException($"bir2cir: KProperty{arity} cannot fill function slot with {target.DelegateParams.Length} parameter(s)");
        var actuals = new List<TypeNode>();
        var allowsRefStruct = new List<bool>();
        TypeNode Dense(TypeNode actual, bool propertyArgument)
        {
            if (!MentionsTypeVariable(actual)) return actual;
            var index = actuals.FindIndex(t => t.Equals(actual));
            if (index < 0)
            {
                index = actuals.Count;
                actuals.Add(actual);
                allowsRefStruct.Add(!propertyArgument);
            }
            else if (propertyArgument) allowsRefStruct[index] = false;
            return new TypeNode.Tv("type", index);
        }
        var iface = new TypeNode.Fqn($"kotlin.reflect.KProperty{arity}", ifaceArgs.Select(t => Dense(t, true)).ToArray());
        var parameters = target.DelegateParams.Select(t => Dense(t, false)).ToArray();
        var ret = Dense(target.Ret, false);
        return new(arity, iface, parameters, ret, actuals.ToArray(), allowsRefStruct.ToArray());
    }

    sealed partial class SourcePass
    {
        BirCallInstance PropertyInvoke(AdapterShape plan, BirFieldGet receiver, IBirExpression[] arguments)
        {
            var owner = plan.Interface;
            var applied = BirGraphValue.CopyType(owner);
            var call = owner.KotlinAssembly != null
                ? new BirCallInstance { Target = BirInstanceTarget.Kotlin(applied, refs.SelectedStdlibProtocolMethod(owner, "invoke", plan.Arity)) }
                : new BirCallInstance { Target = BirInstanceTarget.Lowered(applied),
                    LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(localInvokeSlots[owner.Name]) };
            call.Virtual = true;
            call.Recv = Of(receiver);
            call.Method = "invoke";
            call.Sig = Enumerable.Range(0, plan.Arity).Select(i => (TypeNode)new TypeNode.Tv("type", i)).ToArray();
            call.Args = arguments;
            return call;
        }

        BirNewClosure Adapt(IBirExpression construction, TypeNode.Fqn authoredIface, TypeNode.Fn target, OptionalField<string> owner)
        {
            var plan = PlanAdapter(authoredIface, target);
            // Select the readonly capture interface once. Fields, constructors
            // and the invoke slot must all refer to that same declaration.
            if (authoredIface.KotlinAssembly != null)
                plan = plan with { Interface = refs.SelectedStdlibKotlinType(plan.Interface.Name, plan.Interface.Args) };
            string name;
            do name = $"dotkt${scope}$PropertyFunctionAdapter{nextAdapter++}";
            while (typeNames.Contains(name));
            typeNames.Add(name);
            var self = new TypeNode.Fqn(name);
            var field = new BirFieldDeclaration { Name = "p", Type = BirGraphValue.CopyType(plan.Interface) };
            var parameters = plan.Parameters.Select((type, i) => new BirParameter {
                Name = "p" + i, Type = BirGraphValue.CopyType(type),
            }).ToArray();
            var arguments = parameters.Select((parameter, i) => {
                IBirExpression argument = new BirLocal { Binding = parameter.Binding };
                if (!parameter.Type.Value.Equals(plan.Interface.Args[i]))
                    argument = new BirCast { Type = BirGraphValue.CopyType(plan.Interface.Args[i]), E = Of(argument) };
                return argument;
            }).ToArray();
            var call = PropertyInvoke(plan, LocalFieldDefinitions.Select(new BirFieldGet {
                OwnerType = self, Recv = Of(new BirThis()), Name = field.Name,
            }, field), arguments);
            IBirExpression result = call;
            if (!plan.Interface.Args[^1].Equals(plan.Return) && plan.Return is TypeNode.Tv)
                result = new BirCast { Type = BirGraphValue.CopyType(plan.Return), E = Of(call) };
            var invoke = new BirFunctionDeclaration {
                Name = "invoke", Static = false, Override = false, Virtual = false,
                Params = parameters,
                Ret = BirGraphValue.CopyType(plan.Return),
                Body = new IBirStatement[] {
                    target.Ret is TypeNode.Fqn { Name: "kotlin.Unit" }
                        ? new BirExpressionStatement { Expr = Of(call) }
                        : new BirReturn { Value = Of(result) },
                },
            };
            var capture = new BirParameter { Name = "p", Type = BirGraphValue.CopyType(plan.Interface) };
            var ctor = new BirConstructor {
                Params = new[] { capture },
                BaseArgs = OptionalField<IBirExpression[]>.Null,
                Body = new IBirStatement[] { LocalFieldDefinitions.Select(new BirSetField {
                    OwnerType = self, Recv = Of(new BirThis()), Name = field.Name, Value = Of(new BirLocal { Binding = capture.Binding }),
                }, field) },
            };
            var adapter = new BirClassDefinition {
                // The adapter needs lexical access but has its own dense parameters,
                // not a captured prefix of the enclosing generic declaration.
                Name = name, NestedIn = owner, Kind = "class", Generated = true, Base = OptionalField<TypeNode>.Null,
                Interfaces = Array.Empty<TypeNode>(), Fields = new[] { field }, Ctors = new[] { ctor }, Methods = new[] { invoke },
                ClosureInvokeDefinition = RuntimeMethodDefinitions.IdentityOf(invoke),
            };
            if (plan.Actuals.Length != 0)
                adapter.TypeParams = plan.Actuals.Select((_, i) => new BirTypeParameter {
                    Name = "T" + i,
                    SpecialConstraints = plan.AllowsRefStruct[i]
                        ? OptionalField<string[]>.Of(new[] { "allowsRefStruct" }) : default,
                }).ToArray();
            adapters.Add(adapter);

            // This copy replaces the construction once, within the same caller frame.
            var captured = ((BirGraphValue)construction).DeepClone();
            if (captured is BirNew original) ConsumePropertyFunction(original);
            var closure = new BirNewClosure {
                ClosureType = plan.Actuals.Length == 0 ? self : new TypeNode.Fqn(name, plan.Actuals.Select(BirGraphValue.CopyType).ToArray()),
                Captures = new[] { (IBirExpression)captured }, Method = "invoke", FuncType = BirGraphValue.CopyType(target),
                LocalMethodDefinition = adapter.ClosureInvokeDefinition,
            };
            if (plan.Actuals.Length != 0) closure.TypeArgs = plan.Actuals.Select(BirGraphValue.CopyType).ToArray();
            return closure;
        }
    }
}
