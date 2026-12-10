using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

internal sealed record LocalRangeAccessors(TypeNode.Fqn Owner, MethodDefinitionIdentity First,
    MethodDefinitionIdentity Last, MethodDefinitionIdentity Step);

// Local stdlib ranges retain the explicit accessor contract. Referenced
// IntRange values become a counter loop over one captured range expression.
static class RangeForLowering
{
    static int _tmp;
    internal static LocalRangeAccessors SelectLocalAccessors(IReadOnlyList<BirFileDeclaration> roots)
    {
        var declaration = roots.SelectMany(root => root.Types.OrEmpty())
            .Single(type => type.Name.OrDefault() == ForInLowering.IntProgressionFqn);
        MethodDefinitionIdentity Getter(string role) => RuntimeMethodDefinitions.IdentityOf(declaration.Methods.OrEmpty()
            .Single(method => method.PropertyAccessor.OrDefault() == "get" && method.PropertyName.OrDefault() == role
                && !method.Static.OrDefault() && method.Params.OrEmpty().Length == 0 && method.TypeParams.OrEmpty().Length == 0));
        return new(new TypeNode.Fqn(declaration.Name.Value), Getter("first"), Getter("last"), Getter("step"));
    }

    public static BirFileDeclaration Apply(BirFileDeclaration root,
        System.Func<string, ReferenceMetadataIndex.RuntimeInstanceSlot> selectProgressionGetter,
        System.Func<LocalRangeAccessors> localAccessors = null)
    {
        Walk(root);
        return root;
        BirGraphValue Walk(BirGraphValue node)
        {
            if (node == null || node is IBirExecutablePayload) return node;
            if (node is BirForRange { Range.HasValue: true, AccessOwner.HasValue: false } loop)
            {
                if (localAccessors != null) {
                    var selected = localAccessors();
                    loop.RangeType = default;
                    loop.AccessOwner = selected.Owner;
                    loop.SelectedRangeAccessors = selected;
                } else node = AppForm(loop, selectProgressionGetter);
            }
            node.VisitChildSlots(slot => slot.Replace(Walk(slot.Value)));
            return node;
        }
    }

    static BirBlock AppForm(BirForRange loop,
        System.Func<string, ReferenceMetadataIndex.RuntimeInstanceSlot> selectProgressionGetter)
    {
        var name = "__rng$" + System.Threading.Interlocked.Increment(ref _tmp);
        IBirExpression Access(string property)
        {
            var getter = selectProgressionGetter(property);
            return new BirCallInstance {
                OwnerType = getter.Owner, Virtual = true, DeclarationId = getter.Identity,
                Recv = OptionalField<IBirExpression>.Of(new BirLocal { Name = name }),
                Method = property, Prop = "get", Sig = System.Array.Empty<TypeNode>(), Args = System.Array.Empty<IBirExpression>(),
            };
        }
        return new BirBlock { Body = new IBirStatement[] {
            new BirVariable {
                Name = name, Type = loop.RangeType.IsPresent ? loop.RangeType : OptionalField<TypeNode>.Null,
                Init = loop.Range,
            },
            new BirFor {
                Label = loop.Label.IsPresent ? loop.Label : OptionalField<string>.Null,
                Var = loop.Var.IsPresent ? loop.Var : OptionalField<string>.Null,
                From = OptionalField<IBirExpression>.Of(Access("first")),
                To = OptionalField<IBirExpression>.Of(Access("last")), Cmp = "<=", Step = 1,
                Body = loop.Body.HasValue ? loop.Body : OptionalField<IBirStatement[]>.Of(System.Array.Empty<IBirStatement>()),
            },
        } };
    }
}
