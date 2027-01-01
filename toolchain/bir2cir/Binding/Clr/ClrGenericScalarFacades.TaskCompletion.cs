using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

sealed partial class ClrGenericScalarFacades
{
    internal sealed partial class TaskInputs
    {
        // The cold operation tail-calls a normal, compiler-lowered await only
        // after dispatch crossed the CLR boundary. Its caller supplies the
        // original completion, including interception and cancellation context.
        readonly Dictionary<TypeNode, (string Host, MethodDefinitionIdentity Selected)> awaits = new();
        readonly Dictionary<string, (string Host, MethodDefinitionIdentity Selected)> awaitBySource = new(StringComparer.Ordinal);

        internal void PrepareAwait(string id, BirFileDeclaration file, TypeNode result, TypeNode selectedTask, bool valueReturn,
            BirTypeLowering.PhysicalTypeContext context, Func<string, string> allocate,
            Action<BirFileDeclaration, BirClassDefinition> admit, bool referenceBuild)
        {
            if (referenceBuild || !ConcreteScalar(result)) return;
            var refs = context.References;
            var logical = LogicalText.Storage(result);
            var task = selectedTask != null ? (TypeNode.Fqn)SignatureValueTypes.Of(selectedTask)
                : SuspendColdLowering.ReturnsNonGenericTask(logical, logical is TypeNode.Nullable, valueReturn)
                    ? ClrMemberResolution.CoreOwner(refs, "System.Threading.Tasks.Task")
                    : ClrMemberResolution.CoreOwner(refs, "System.Threading.Tasks.Task`1",
                        [BirTypeLowering.LowerPhysicalType(logical, context, typeArg: true)]);
            bool unit = task.Args is not { Length: 1 };
            if (!awaits.TryGetValue(task, out var helper))
            {
                var input = new BirParameter { Name = "operation", Type = task };
                var awaitCall = new BirCallInstance {
                    Target = BirInstanceTarget.Await(task, refs.CoreTaskAwaitProtocol(!unit).Encode(),
                        unit ? logical : new TypeNode.Tv("type", 0)),
                    Method = "await", Recv = new BirLocal { Binding = input.Binding, Sty = task },
                    SuspendCall = true, Sty = logical, Ret = logical,
                    Args = Array.Empty<IBirExpression>(), Sig = Array.Empty<TypeNode>(),
                };
                var entry = new BirFunctionDeclaration {
                    Name = "Await", Static = true, Generated = true, Vis = "internal",
                    Mods = new BirModifiers { Suspend = true }, Params = new[] { input }, Ret = logical,
                    SuspendRet = logical, SuspendResult = logical,
                    Body = new IBirStatement[] { new BirReturn { Value = awaitCall } },
                };
                var owner = new BirClassDefinition {
                    Name = allocate(file.FileClass.OrDefault() + "$taskAwait"), Kind = "class",
                    Abstract = true, Final = true, Generated = true, Vis = "internal",
                    Base = OptionalField<TypeNode>.Null, Interfaces = Array.Empty<TypeNode>(),
                    TypeParams = Array.Empty<BirTypeParameter>(), Fields = Array.Empty<BirFieldDeclaration>(),
                    Ctors = Array.Empty<BirConstructor>(), Methods = new[] { entry },
                };
                helper = (owner.Name.Value, RuntimeMethodDefinitions.IdentityOf(entry));
                file.Types = file.Types.OrEmpty().Append(owner).ToArray();
                admit(file, owner);
                awaits.Add(task, helper);
            }
            awaitBySource.Add(id, helper);
        }

        internal void SelectCold(SuspendColdLowering.SuspendModuleContext module)
        {
            foreach (var id in awaitBySource.Keys)
            {
                var (host, selected) = awaitBySource[id];
                awaitBySource[id] = (host, module.ColdDefinitionOf(selected));
            }
            awaits.Clear();
        }

        internal (string Host, MethodDefinitionIdentity Selected) AwaitMethod(string id) => awaitBySource[id];
    }
}
