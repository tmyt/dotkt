using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// One compilation owns adapter declaration names across construction and value-flow consumers.
// Consumers retain their own per-file caches and publish the returned declaration as before.
sealed partial class PhysicalDelegateDeclarations
{
    readonly Dictionary<(string Scope, string Role), int> nextAdapter = new();
    internal HostedDefinitionOrigins Origins { get; init; }
    internal Func<string, string> AllocateTypeName { get; init; } = static name => name;
    readonly HashSet<string> nativeResultTargets = new(StringComparer.Ordinal);
    internal bool PublishesResult(string name) => nativeResultTargets.Contains(name);

    // A new template must not rename unrelated generated types (for example,
    // the dispatch delegates) in the next compilation of the same module.
    internal string FreshAdapterName(string scope, string role)
    {
        var key = (scope, role);
        int index = nextAdapter.GetValueOrDefault(key);
        nextAdapter[key] = index + 1;
        return AllocateTypeName($"dotkt${scope}${role}{index}");
    }

    internal BirClassDefinition CreateAdapter(IReadOnlySet<string> localTypes, string scope, ClrMemberResolution.DelegateAdapterPlan plan,
        ReferenceMetadataIndex references, Func<IBirExpression> unitValue,
        Func<IBirExpression, ClrMemberResolution.ReturnedFunction, IBirExpression> adaptResult,
        BirFileDeclaration document, bool valueFlow, string key)
    {
        var name = FreshAdapterName(scope, "UnitDelegateAdapter");
        var arity = plan.GenericArity ?? plan.Arity;
        var self = new TypeNode.Fqn(name, arity == 0 ? null : Enumerable.Range(0, arity)
            .Select(i => (TypeNode)new TypeNode.Tv("type", i)).ToArray());
        TypeNode captured = plan.WideInvoke?.SelectedOwner() ?? (TypeNode)plan.NominalSource ?? plan.Frame;
        var storage = new BirFieldDeclaration { Name = "d", Type = captured, Vis = "private" };
        var capture = new BirParameter { Name = "d", Type = captured };
        var parameters = Enumerable.Range(0, plan.Arity).Select(i => new BirParameter {
            Name = "p" + i, Type = plan.Parameters?[i] ?? new TypeNode.Tv("type", i),
        }).ToArray();
        var arguments = parameters.Select(parameter => (IBirExpression)new BirLocal { Binding = parameter.Binding }).ToArray();
        // The physical value-flow pass visits new nominal adapters. Let it convert
        // each invocation edge (including a nested delegate) in its own direction.
        if (plan.Parameters != null && plan.NominalSource == null)
            for (var i = 0; i < arguments.Length; i++)
                if (plan.UnsignedArrayBoundary?.Parameters[i] is { } unsigned)
                    arguments[i] = new BirCast { Type = plan.Frame.DelegateParams[i], BoxPhysical = true,
                        E = new BirCast { Type = unsigned.Native, E = OptionalField<IBirExpression>.Of(arguments[i]),
                            DirectUnsignedArrayView = unsigned } };
                else if (!plan.Frame.DelegateParams[i].Equals(plan.Parameters[i]))
                    arguments[i] = new BirCast { Type = plan.Frame.DelegateParams[i], E = OptionalField<IBirExpression>.Of(arguments[i]) };
        var receiver = LocalFieldDefinitions.Select(new BirFieldGet {
            OwnerType = self, Recv = new BirThis(), Name = storage.Name,
        }, storage);
        var invokeRef = plan.WideInvoke != null ? (BirMemberReference)plan.WideInvoke.DeepClone()
            : plan.NominalSource is {} named
            ? ClrMemberResolution.PhysicalDelegateMember(localTypes, references, named, constructor: false)
            : ClrMemberResolution.DelegateInvokeReference(localTypes, references, captured);
        IBirExpression call = plan.WideInvoke != null
            ? ClrMemberResolution.SelectedPhysicalInstanceCall(invokeRef, receiver,
                [new BirNewArray { Elem = new TypeNode.Fqn("System.Object"), Elems = arguments }], invokeRef.ReturnType)
                with { Virtual = true, Sig = invokeRef.ParameterTypes }
            : plan.NominalSource != null ? new BirNativeInstance {
            Type = plan.NominalSource, Method = "Invoke", MemberRef = invokeRef, Recv = receiver,
            Dispatch = "callvirt", ArgTypes = plan.Frame.DelegateParams, Ret = plan.Frame.Ret, Args = arguments,
        } : new BirDelegateInvoke {
            FuncType = plan.Frame,
            SourceClrBoundary = plan.PublishArguments,
            Recv = receiver,
            Args = arguments,
            InvokeRef = invokeRef,
        };
        if (plan.NominalSource != null && SignatureValueTypes.Of(plan.Return) is TypeNode.ByRef)
            call = new BirByRefOf { Inner = OptionalField<IBirExpression>.Of(call) };
        if (plan.UnsignedArrayBoundary?.Result is { } unsignedResult)
            call = new BirValueBlock { Type = unsignedResult.Native, DirectUnsignedArrayView = unsignedResult,
                Stmts = Array.Empty<IBirStatement>(), Result = new BirCast {
                    Type = unsignedResult.Native, BoxPhysical = true, E = OptionalField<IBirExpression>.Of(call),
                } };
        IBirStatement[] body;
        if (plan.Parameters == null)
            body = new IBirStatement[] {
                new BirExpressionStatement { Expr = OptionalField<IBirExpression>.Of(call) }, new BirReturn { Value = OptionalField<IBirExpression>.Of(unitValue()) },
            };
        else if (IsVoid(plan.Return))
            body = new IBirStatement[] {
                new BirExpressionStatement { Expr = OptionalField<IBirExpression>.Of(call) }, new BirReturn(),
            };
        else if (IsVoid(plan.Frame.Ret))
            body = new IBirStatement[] {
                new BirExpressionStatement { Expr = OptionalField<IBirExpression>.Of(call) }, new BirReturn { Value = OptionalField<IBirExpression>.Of(unitValue()) },
            };
        else
            body = new IBirStatement[] { new BirReturn {
                Value = OptionalField<IBirExpression>.Of(plan.ResultFunction is {} result ? adaptResult(call, result)
                    : plan.WideInvoke == null && (plan.NominalSource != null || plan.Frame.Ret.Equals(plan.Return)) ? call
                    : new BirCast { Type = plan.Return, E = OptionalField<IBirExpression>.Of(call) }),
            } };
        var invoke = new BirFunctionDeclaration {
            Name = "invoke", Vis = "internal", Static = false, Override = false, Virtual = false,
            Params = parameters,
            Ret = plan.Return, Body = body, BodyTerminates = true, SourceClrBoundary = plan.PublishReturn,
        };
        var constructor = new BirConstructor {
            Vis = "internal", Params = new[] { capture },
            BaseArgs = OptionalField<IBirExpression[]>.Null,
            Body = new IBirStatement[] { LocalFieldDefinitions.Select(new BirSetField {
                OwnerType = self, Recv = new BirThis(), Name = storage.Name, Value = new BirLocal { Binding = capture.Binding },
            }, storage) },
        };
        BirFunctionDeclaration entry = null;
        var declaration = new BirClassDefinition {
            Name = name, Kind = "class", Generated = true, Vis = "internal",
            Base = OptionalField<TypeNode>.Null, Interfaces = Array.Empty<TypeNode>(),
            Fields = new[] { storage },
            Ctors = new[] { constructor },
            Methods = new[] { invoke },
            ClosureInvokeDefinition = RuntimeMethodDefinitions.IdentityOf(invoke),
        };
        if (plan.PublishReturn)
        {
            nativeResultTargets.Add(name);
            declaration.Interfaces = new TypeNode[] { references.CompilerRuntimePhysicalDeclaration(
                "DotKt.Runtime.CompilerServices.KotlinCallbackEntry") };
            entry = new BirFunctionDeclaration {
                Name = "dotktKotlinEntry", Vis = "public", Virtual = true, ClrFinal = true,
                Params = Array.Empty<BirParameter>(), Ret = new TypeNode.Fqn("System.Object"),
                Body = new IBirStatement[] { new BirReturn { Value = (BirFieldGet)receiver.DeepClone() } }, BodyTerminates = true,
            };
            declaration.Methods = new[] { invoke, entry };
        }
        if (arity != 0)
            declaration.TypeParams = plan.LexicalFrame ?? Enumerable.Range(0, arity).Select(i => new BirTypeParameter {
                Name = "T" + i, SpecialConstraints = plan.WideInvoke == null ? new[] { "allowsRefStruct" } : Array.Empty<string>(),
            }).ToArray();
        Origins?.MaterializeAdapter(document, valueFlow, key, declaration, storage, constructor, invoke, entry);
        return declaration;
    }

    static bool IsVoid(TypeNode type) => SignatureValueTypes.IsVoid(type);
}
