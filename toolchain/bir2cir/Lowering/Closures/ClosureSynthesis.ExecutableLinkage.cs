using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ClosureSynthesis
{
    // The final allocation and function-pointer operands use the same owner application.
    internal static void LowerClosureConstructions(IEnumerable<BirFileDeclaration> roots)
    {
        var classes = roots.SelectMany(root => root.Types.OrEmpty().OfType<BirClassDefinition>()).ToArray();
        var constructors = classes
            .Where(type => type.ClosureInvokeDefinition != null)
            .ToDictionary(type => type.ClosureInvokeDefinition!);
        var localTypes = new Dictionary<string, BirClassDefinition>(StringComparer.Ordinal);
        foreach (var type in classes)
            if (type.Name.HasValue) localTypes.TryAdd(type.Name.Value, type);
        foreach (var root in roots) Walk(root);

        void Walk(BirGraphValue node)
        {
            if (node is null or IBirExecutablePayload) return;
            node.VisitOwnChildSlots((_, role, slot) => {
                if (role == BirGenericFrameRole.FrozenSourceFact) return;
                Walk(slot.Value);
                if (slot.Value is BirNewSam sam)
                {
                    if (sam.SamType.OrDefault() is not TypeNode.Fqn { DeclarationAssembly: null, ProducerRelative: not true } samOwner
                        || !localTypes.TryGetValue(samOwner.Name, out var samDeclaration)
                        || !sam.LocalCtorIndex.HasValue)
                        throw new InvalidOperationException("bir2cir: SAM allocation has no selected local constructor");
                    slot.Replace(Allocate(samOwner, sam.TypeArgs.OrEmpty(), samDeclaration, sam.LocalCtorIndex.Value, sam.Captures.OrEmpty()));
                    return;
                }
                if (slot.Value is not BirNewClosure closure) return;
                var selected = closure.LocalMethodDefinition
                    ?? throw new InvalidOperationException($"Closure '{closure.ClosureType.OrDefault()}' has no selected invoke declaration");
                var owner = (TypeNode.Fqn)closure.ClosureType.Value;
                var arguments = closure.TypeArgs.OrEmpty();
                if (!constructors.TryGetValue(selected, out var declaration) || declaration.Name.Value != owner.Name
                    || declaration.Ctors.OrEmpty() is not [_])
                    throw new InvalidOperationException("bir2cir: closure allocation disagrees with its selected declaration");
                var allocation = Allocate(owner, arguments, declaration, 0, closure.Captures.OrEmpty());
                slot.Replace(new BirNewBoundDelegate {
                    FuncType = closure.FuncType, DelegateCtorRef = closure.DelegateCtorRef,
                    OwnerType = allocation.Type, CalleeOwner = allocation.Type, Method = closure.Method, Virtual = false,
                    Recv = allocation,
                    LocalMethodDefinition = selected,
                });
            });
        }
    }

    static BirNew Allocate(TypeNode.Fqn owner, TypeNode[] arguments, BirClassDefinition declaration,
        int index, IBirExpression[] captures)
    {
        var constructors = declaration.Ctors.OrEmpty();
        if ((uint)index >= (uint)constructors.Length || constructors[index].Params.OrEmpty().Length != captures.Length)
            throw new InvalidOperationException($"bir2cir: allocation of '{owner.Name}' disagrees with its selected constructor");
        var parameters = constructors[index].Params.OrEmpty()
            .Select(parameter => SupertypeGraph.SubstOwnerTvs(FunctionSignatureIdentity.SignatureType(parameter), arguments)).ToArray();
        return new BirNew { Type = owner with { Args = arguments.Length == 0 ? null : arguments },
            LocalCtorIndex = index, Args = captures, ArgTypes = parameters };
    }
}
