using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Attach a separate CLR entry to the selected Kotlin override. It calls the
// same virtual implementation even when a CLR subtype adds a different
// contravariantly applicable comparison interface.
static class KotlinComparableSlotSynthesis
{
    internal const string Face = "DotKt.Runtime.CompilerServices.KotlinComparableSlot";
    static readonly TypeNode Result = new TypeNode.Fqn("kotlin.Int");
    static readonly TypeNode Transport = new TypeNode.Nullable(new TypeNode.Fqn("kotlin.Any"));

    internal static void OwnPhysicalInterface(IReadOnlyList<BirFileDeclaration> roots,
        ReferenceMetadataIndex.RuntimeInstanceSlot slot)
    {
        var declaration = roots.SelectMany(root => root.Types.OrEmpty()).OfType<BirInterfaceDefinition>()
            .Single(type => type.Name.OrDefault() == slot.Owner.Name
                && type.Methods.OrEmpty().Any(method => method.DeclarationId.OrDefault() == slot.Identity));
        // This is a CLR carrier even though Kotlin platform source names its
        // declaration. A Kotlin star view would erase its constructed key.
        declaration.Generated = true;
        declaration.OwnsPhysicalVariance = true;
    }

    sealed record Target(SelectedKotlinInstance Method, TypeNode Argument, TypeNode Parameter, TypeNode[] Signature, TypeNode Return);

    internal static void Apply(IReadOnlyList<BirFileDeclaration> roots, ReferenceMetadataIndex references,
        Func<TypeNode, bool> isComparable, Func<string> comparableSlot, Func<ReferenceMetadataIndex.RuntimeInstanceSlot> select)
    {
        var hierarchy = SupertypeGraph.CollectSource(roots);
        var order = new InnerApplicationOrder(roots, references);
        foreach (var type in roots.SelectMany(root => root.Types.OrEmpty()))
        {
            if (type.Kind.OrDefault() is not ("class" or "interface") || !type.Name.HasValue) continue;
            var name = type.Name.Value;
            var own = Enumerable.Range(0, TypeParameterFrame.Count(type))
                .Select(index => (TypeNode)new TypeNode.Tv("type", index)).ToArray();
            var self = new TypeNode.Fqn(name, own.Length == 0 ? null : own);
            self = self with { Args = order.SemanticArguments(self) };

            // An abstract interface declaration is an obligation, not a
            // default body. An abstract class MethodDef, on the other hand,
            // owns a virtual slot that a CLR subclass may implement.
            var targets = type.Methods.OrEmpty().Where(method => method.DeclarationId.HasValue
                && !method.Static.OrDefault() && (!method.Abstract.OrDefault()
                    || type is BirClassDefinition && !method.FakeOverride.OrDefault())
                && method.Params.OrEmpty() is [{ Type.HasValue: true }])
                .Select(method => (Method: method, Argument: ComparisonArgument(method.Overrides.OrEmpty())))
                .Where(selection => selection.Argument != null)
                .Select(selection => {
                    var method = selection.Method;
                    var parameter = method.Params.Value[0].Type.Value;
                    return new Target(new(self, method.DeclarationId.Value, method.Name.Value), selection.Argument,
                        parameter, [parameter], method.Ret.Value);
                }).ToArray();
            if (targets.Length > 1)
                throw new InvalidOperationException($"bir2cir: '{name}' has multiple selected Kotlin comparison implementations");
            var target = targets.SingleOrDefault();
            if (target == null && type is BirClassDefinition cls)
                target = InheritedTarget(cls, hierarchy[name]);
            if (target == null) continue;

            // Keep the source argument, including an open nullable use, until
            // generic representation materializes the constructed witness.
            var slot = select();
            var face = slot.Owner with { Args = [BirGraphValue.CopyType(target.Argument)] };
            var input = new BirParameter { Name = "other", Type = BirGraphValue.CopyType(Transport) };
            var call = target.Method.Call(new BirThis(), target.Signature.Select(BirGraphValue.CopyType).ToArray(),
                [new BirCast { Type = BirGraphValue.CopyType(target.Parameter),
                    E = new BirLocal { Binding = input.Binding } }], target.Return) with { Sty = target.Return };
            var descriptor = (slot with { Owner = face }).Bind(new BirMethodImpl {
                Member = slot.Member, Arity = 0, Params = new[] { BirGraphValue.CopyType(Transport) }, Ret = Result,
            });
            var bridge = new BirFunctionDeclaration {
                Name = "$kotlinCompareTo$0",
                DeclarationId = DeclarationIdentityBinding.PhysicalOnlyId(target.Method.Identity, "kotlin-comparison:" + name),
                Static = false, Override = false, Virtual = true, ClrFinal = true,
                Abstract = false, Vis = "private", Generated = true, GeneratedNameCanMove = true, PhysicalSlotBridge = true,
                Params = new[] { input }, Ret = Result,
                Body = new IBirStatement[] { new BirReturn { Value = call } },
                ClrInterfaceImpls = new[] { descriptor },
            };
            type.Interfaces = type.Interfaces.OrEmpty().Append(face).ToArray();
            type.Methods = type.Methods.OrEmpty().Append(bridge).ToArray();

            TypeNode ComparisonArgument(BirOverride[] edges)
            {
                var contracts = edges.Where(edge => edge.Kind.OrDefault() == "method"
                        && isComparable(edge.Owner.OrDefault()) && edge.DeclarationId.OrDefault() == comparableSlot())
                    .Select(edge => edge.Owner.Value).OfType<TypeNode.Fqn>().SelectMany(owner => owner.Args ?? [])
                    .DistinctBy(SupertypeGraph.TypeKey).ToArray();
                if (contracts.Length > 1)
                    throw new InvalidOperationException($"bir2cir: '{name}' comparison has multiple Kotlin contracts");
                return contracts.SingleOrDefault();
            }

            Target InheritedTarget(BirClassDefinition cls, SupertypeGraph.Def definition)
            {
                var inherited = cls.InheritedClassMethods.OrEmpty()
                    .Where(method => method.InheritedImplementation.OrDefault()?.DeclarationId.HasValue == true)
                    .Select(method => (Fact: method, Argument: ComparisonArgument(method.Overrides.OrEmpty())))
                    .Where(selection => selection.Argument != null).ToArray();
                if (inherited.Length == 0) return null;
                if (inherited is not [{ Fact: var fact, Argument: var argument }])
                    throw new InvalidOperationException($"bir2cir: '{name}' has multiple inherited Kotlin comparison implementations");

                // A class with the same inherited Kotlin contract already
                // has the witness. Only add one where the class first matches
                // the interface with its selected inherited implementation.
                var reached = SupertypeGraph.Reachable(new SupertypeGraph.Def { Base = definition.Base }, hierarchy, references,
                    sourceFrames: true, sourceOrder: order).ToArray();
                if (reached.Any(edge => edge.isInterface && isComparable(edge.spec))) return null;
                var implementation = fact.InheritedImplementation.Value;
                var selectedOwner = (TypeNode.Fqn)implementation.Owner.Value;
                var matchesOwner = KotlinOverrideSlotBridge.InheritedOwnerMatcher(selectedOwner, references);
                var owner = reached.Where(edge => !edge.isInterface && matchesOwner(edge.spec))
                    .Select(edge => edge.spec).Single();
                return new(new(owner, implementation.DeclarationId.Value, implementation.Member.Value), argument,
                    fact.Params.Value.Single().Type.Value, implementation.Sig.Value, fact.Ret.Value);
            }
        }
    }
}
