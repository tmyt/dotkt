using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Kotlin Comparable<X> supplies only the generic CLR face. Erased consumers and Comparable<*> slots
// also require System.IComparable, so non-reference builds add an explicit implementation of its
// CompareTo(object) slot, forwarding to the class's selected compareTo override. Keep the target's semantic return stamp until normalization: a legal Nothing override
// must terminate this physical Int32 slot rather than return Nothing's CLR object erasure (#321).
static partial class ComparableBridgeSynthesis
{
    // Preserve vector order: the last non-collapsing application is the selected argument,
    // while ANY already non-generic/collapsing face suppresses this additional bridge.
    static TypeNode SelectComparableArgument(IEnumerable<TypeNode> interfaces, Func<TypeNode,TypeNode> physical,
        Func<TypeNode.Fqn, bool> isComparable, ReferenceMetadataIndex references)
    {
        TypeNode argument = null;
        var nonGeneric = false;
        foreach (var type in interfaces)
        {
            if (type is not TypeNode.Fqn face || !isComparable(face)) continue;
            if (face.Args == null) nonGeneric = true;
            else if (face.Args is { Length:1 })
            {
                if (BirTypeLowering.ComparableApplicationCollapses(physical?.Invoke(face.Args[0]) ?? face.Args[0], references)) nonGeneric = true;
                else argument = face.Args[0];
            }
        }
        return nonGeneric ? null : argument;
    }

    // The selected declaration identity decides the role: an override edge implements Comparable's compareTo
    // only when its declaration is the configured stdlib `kotlin.Comparable.compareTo` (or the core
    // `System.IComparable`1.CompareTo` MethodDef for a projected face), never by its owner or member spelling.
    static bool IsComparableOverride(BirOverride edge, TypeNode argument, Func<BirOverride, bool> selectsCompareTo)
        => edge.Owner.OrDefault() is TypeNode.Fqn { Args.Length: 1 } face && face.Args[0].Equals(argument)
            && selectsCompareTo(edge);

    internal static void ApplyAll(IReadOnlyList<BirFileDeclaration> roots, Func<TypeNode,TypeNode> physical,
        Func<TypeNode.Fqn, bool> isComparable, Func<BirOverride, bool> selectsCompareTo, Func<BirMethodImpl> erasedSlot,
        Action<BirFileDeclaration,IBirTypeDeclaration,BirFunctionDeclaration> onMaterialized,
        ReferenceMetadataIndex references = null)
    {
        ArgumentNullException.ThrowIfNull(selectsCompareTo);
        ArgumentNullException.ThrowIfNull(erasedSlot);
        ArgumentNullException.ThrowIfNull(onMaterialized);
        foreach (var file in roots)
        foreach (var declaration in file.Types.OrEmpty())
        {
            if (declaration.Kind.OrDefault() != "class" || !declaration.Interfaces.HasValue) continue;
            var selfArgument = SelectComparableArgument(declaration.Interfaces.Value, physical, isComparable, references);
            if (selfArgument == null) continue;
            if (!declaration.Methods.HasValue) declaration.Methods = Array.Empty<BirFunctionDeclaration>();
            var methods = declaration.Methods.Value;
            var name = declaration.Name.OrDefault();
            if (string.IsNullOrEmpty(name)) continue;
            // Only the frontend's Comparable override relation selects the target. A same-name unrelated
            // overload can return Nothing and would give an otherwise returning bridge a false terminator.
            var targets = methods.Where(method => method.Params.HasValue && method.Params.Value.Length == 1
                && method.Overrides.OrEmpty().Any(edge => IsComparableOverride(edge, selfArgument, selectsCompareTo))).ToArray();
            // An inherited implementation is bridged where it is declared.
            if (targets.Length == 0) continue;
            if (targets.Length != 1 || !targets[0].Params.Value[0].Type.HasValue)
                throw new InvalidOperationException($"bir2cir: '{name}' has no unique selected Comparable.compareTo implementation");
            var target = targets[0];
            var targetParameter = target.Params.Value[0].Type.Value;
            var call = new BirCallInstance {
                OwnerType = new TypeNode.Fqn(name), Virtual = true, ClrOwnerResolved = true,
                Recv = new BirThis(), Method = target.Name,
                LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(target),
                Sig = new[] { BirGraphValue.CopyType(targetParameter) },
                Args = new IBirExpression[] { new BirCast {
                    Type = BirGraphValue.CopyType(targetParameter), E = OptionalField<IBirExpression>.Of(new BirLocal { Name="obj" }),
                } },
                // Nothing's semantic result is essential here: later termination must not return its
                // object erasure from this physical Int32 bridge. Only an actual return value supplies a stamp.
                Sty = target.Ret.HasValue ? OptionalField<TypeNode>.Of(BirGraphValue.CopyType(target.Ret.Value)) : default,
            };
            // The erased slot is an explicit implementation of the selected core MethodDef under a name no
            // declaration uses, so a same-spelled ordinary member (`fun CompareTo(o: Any)`) is neither
            // mistaken for the slot nor collides with it.
            var used = methods.Select(method => method.Name.OrDefault()).ToHashSet(StringComparer.Ordinal);
            var suffix = 0;
            string bridgeName;
            do { bridgeName = "$comparableCompareTo$" + suffix++; } while (used.Contains(bridgeName));
            var slot = erasedSlot();
            var bridge = MaterializedExecutable.NormalizeSource(new BirFunctionDeclaration {
                Name = bridgeName, Static = false, Override = false, Virtual = true,
                Abstract = false, Vis = "private", Generated = true, PhysicalSlotBridge = true,
                Params = new[] { new BirParameter { Name="obj", Type=new TypeNode.Fqn("kotlin.Any") } },
                Ret = new TypeNode.Fqn("kotlin.Int"),
                Body = new IBirStatement[] { new BirReturn { Value=OptionalField<IBirExpression>.Of(call) } },
                ClrInterfaceImpls = new[] { slot },
            });
            declaration.Interfaces = declaration.Interfaces.Value.Append(BirGraphValue.CopyType(slot.Owner.Value)).ToArray();
            declaration.Methods = methods.Append(bridge).ToArray();
            onMaterialized(file,declaration,bridge);
        }
    }
}
