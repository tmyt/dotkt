using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ClosureSynthesis
{
    // The final allocation and function-pointer operands use the same owner application.
    internal static void LowerClosureConstructions(IEnumerable<BirFileDeclaration> roots)
    {
        var constructors = roots.SelectMany(root => root.Types.OrEmpty().OfType<BirClassDefinition>())
            .Where(type => type.ClosureInvokeDefinition != null)
            .ToDictionary(type => type.ClosureInvokeDefinition!);
        foreach (var root in roots) Walk(root);

        void Walk(BirGraphValue node)
        {
            if (node is null or IBirExecutablePayload) return;
            node.VisitOwnChildSlots((_, role, slot) => {
                if (role == BirGenericFrameRole.FrozenSourceFact) return;
                Walk(slot.Value);
                if (slot.Value is not BirNewClosure closure) return;
                var selected = closure.LocalMethodDefinition
                    ?? throw new InvalidOperationException($"Closure '{closure.ClosureType.OrDefault()}' has no selected invoke declaration");
                var owner = (TypeNode.Fqn)closure.ClosureType.Value;
                var arguments = closure.TypeArgs.OrEmpty();
                var application = owner with { Args = arguments.Length == 0 ? null : arguments };
                if (!constructors.TryGetValue(selected, out var declaration) || declaration.Name.Value != owner.Name
                    || declaration.Ctors.OrEmpty() is not [var constructor]
                    || constructor.Params.OrEmpty().Length != closure.Captures.OrEmpty().Length)
                    throw new InvalidOperationException("bir2cir: closure allocation disagrees with its selected declaration");
                var parameters = constructor.Params.OrEmpty()
                    .Select(parameter => SupertypeGraph.SubstOwnerTvs(FunctionSignatureIdentity.SignatureType(parameter), arguments)).ToArray();
                slot.Replace(new BirNewBoundDelegate {
                    FuncType = closure.FuncType, DelegateCtorRef = closure.DelegateCtorRef,
                    OwnerType = application, CalleeOwner = application, Method = closure.Method, Virtual = false,
                    Recv = new BirNew { Type = application, LocalCtorIndex = 0, Args = closure.Captures, ArgTypes = parameters },
                    LocalMethodDefinition = selected,
                });
            });
        }
    }
}
