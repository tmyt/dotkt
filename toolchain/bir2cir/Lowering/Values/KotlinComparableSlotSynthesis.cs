using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Attach an invariant CLR entry to the Kotlin override where it is introduced.
// An inherited bridge calls the same virtual Kotlin implementation, even when
// a CLR subtype introduces a different, contravariantly applicable interface.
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
        // declaration. A Kotlin star view would erase its invariant key.
        declaration.Generated = true;
    }

    internal static void Apply(IReadOnlyList<BirFileDeclaration> roots, Func<TypeNode, bool> isComparable,
        Func<string> comparableSlot, Func<TypeNode, bool> hasExactArgument, Func<ReferenceMetadataIndex.RuntimeInstanceSlot> select)
    {
        foreach (var type in roots.SelectMany(root => root.Types.OrEmpty()))
        {
            if (type.Kind.OrDefault() is not ("class" or "interface") || !type.Name.HasValue) continue;
            var methods = type.Methods.OrEmpty();
            foreach (var method in methods)
            {
                if (!method.DeclarationId.HasValue || method.Static.OrDefault()
                    || method.Params.OrEmpty() is not [{ Type.HasValue: true } parameter]) continue;
                var contracts = method.Overrides.OrEmpty().Where(edge => edge.Kind.OrDefault() == "method"
                    && isComparable(edge.Owner.OrDefault()) && edge.DeclarationId.OrDefault() == comparableSlot())
                    .Select(edge => edge.Owner.Value).OfType<TypeNode.Fqn>().SelectMany(owner => owner.Args ?? [])
                    .DistinctBy(SupertypeGraph.TypeKey).ToArray();
                if (contracts.Length == 0) continue;
                if (contracts is not [var argument])
                    throw new InvalidOperationException($"bir2cir: '{type.Name.Value}' comparison has multiple Kotlin contracts");
                if (!hasExactArgument(argument)) continue;
                var slot = select();
                var face = slot.Owner with { Args = [BirGraphValue.CopyType(argument)] };
                var own = Enumerable.Range(0, TypeParameterFrame.Count(type))
                    .Select(index => (TypeNode)new TypeNode.Tv("type", index)).ToArray();
                var self = new TypeNode.Fqn(type.Name.Value, own.Length == 0 ? null : own);
                var input = new BirParameter { Name = "other", Type = BirGraphValue.CopyType(Transport) };
                var call = new SelectedKotlinInstance(self, method.DeclarationId.Value, method.Name.Value)
                    .Call(new BirThis(), [BirGraphValue.CopyType(parameter.Type.Value)],
                        [new BirCast { Type = BirGraphValue.CopyType(parameter.Type.Value),
                            E = new BirLocal { Binding = input.Binding } }], method.Ret) with { Sty = method.Ret };
                var names = type.Methods.OrEmpty().SelectMany(member => new[] {
                    member.Name.OrDefault(), member.ExplicitClrName.OrDefault(),
                }).ToHashSet(StringComparer.Ordinal);
                var suffix = 0;
                string name;
                do { name = "$kotlinCompareTo$" + suffix++; } while (names.Contains(name));
                var descriptor = (slot with { Owner = face }).Bind(new BirMethodImpl {
                    Member = slot.Member, Arity = 0, Params = new[] { BirGraphValue.CopyType(Transport) }, Ret = Result,
                });
                var bridge = new BirFunctionDeclaration {
                    Name = name, Static = false, Override = false, Virtual = true, ClrFinal = true,
                    Abstract = false, Vis = "private", Generated = true, PhysicalSlotBridge = true,
                    Params = new[] { input }, Ret = Result,
                    Body = new IBirStatement[] { new BirReturn { Value = call } },
                    ClrInterfaceImpls = new[] { descriptor },
                };
                type.Interfaces = type.Interfaces.OrEmpty().Append(face).ToArray();
                type.Methods = type.Methods.OrEmpty().Append(bridge).ToArray();
            }
        }
    }
}
