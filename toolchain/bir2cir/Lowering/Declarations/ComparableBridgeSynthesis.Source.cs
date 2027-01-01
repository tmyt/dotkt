using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Kotlin Comparable<X> supplies only the generic CLR face. Erased consumers and Comparable<*> slots
// also require System.IComparable, so non-reference builds add an explicit implementation of its
// CompareTo(object) slot, forwarding to the class's selected compareTo override. Keep the target's semantic return stamp until normalization: a legal Nothing override
// must terminate this physical Int32 slot rather than return Nothing's CLR object erasure (#321).
static partial class ComparableBridgeSynthesis
{
    // A directly authored non-generic face owns its own map. A collapsed Kotlin
    // face already supplies the interface, but its implicit slot can be displaced.
    static (IReadOnlyList<TypeNode> Arguments, bool Collapsed) ComparableArguments(IEnumerable<TypeNode> interfaces, Func<TypeNode,TypeNode> physical,
        Func<TypeNode.Fqn, bool> isComparable, Func<TypeNode.Fqn, bool> isKotlinComparable, ReferenceMetadataIndex references)
    {
        var arguments = new List<TypeNode>();
        var collapsed = new List<TypeNode>();
        foreach (var type in interfaces)
        {
            if (type is not TypeNode.Fqn face || !isComparable(face)) continue;
            if (face.Args == null) return ([], false);
            if (face.Args is [var argument])
            {
                // CLR IComparable<object> is still a generic native slot.
                // Only the Kotlin alias's application collapses to IComparable.
                if (isKotlinComparable(face)
                    && BirTypeLowering.ComparableApplicationCollapses(physical?.Invoke(argument) ?? argument, references))
                    collapsed.Add(argument);
                else arguments.Add(argument);
            }
        }
        return collapsed.Count != 0 ? (collapsed, true) : (arguments, false);
    }

    // The selected declaration identity decides the role: an override edge implements Comparable's compareTo
    // only when its declaration is the configured stdlib `kotlin.Comparable.compareTo` (or the core
    // `System.IComparable`1.CompareTo` MethodDef for a projected face), never by its owner or member spelling.
    static bool IsComparableOverride(BirOverride edge, IReadOnlyList<TypeNode> arguments, Func<BirOverride, bool> selectsCompareTo)
        => edge.Owner.OrDefault() is TypeNode.Fqn { Args: [var argument] } && arguments.Contains(argument)
            && selectsCompareTo(edge);

    internal static void ApplyAll(IReadOnlyList<BirFileDeclaration> roots, Func<TypeNode,TypeNode> physical,
        Func<TypeNode.Fqn, bool> isComparable, Func<TypeNode.Fqn, bool> isKotlinComparable,
        Func<BirOverride, bool> selectsCompareTo, Func<BirMethodImpl> erasedSlot,
        Action<BirFileDeclaration,IBirTypeDeclaration,BirFunctionDeclaration> onMaterialized,
        ReferenceMetadataIndex references = null, Func<BirOverride, bool> selectsNativeCompareTo = null)
    {
        ArgumentNullException.ThrowIfNull(selectsCompareTo);
        ArgumentNullException.ThrowIfNull(erasedSlot);
        ArgumentNullException.ThrowIfNull(onMaterialized);
        foreach (var file in roots)
        foreach (var declaration in file.Types.OrEmpty())
        {
            if (declaration.Kind.OrDefault() != "class" || !declaration.Interfaces.HasValue) continue;
            var (arguments, collapsed) = ComparableArguments(declaration.Interfaces.Value, physical, isComparable, isKotlinComparable, references);
            if (arguments.Count == 0) continue;
            if (!declaration.Methods.HasValue) declaration.Methods = Array.Empty<BirFunctionDeclaration>();
            var methods = declaration.Methods.Value;
            var name = declaration.Name.OrDefault();
            if (string.IsNullOrEmpty(name)) continue;
            // Only the frontend's Comparable override relation selects the target. A same-name unrelated
            // overload can return Nothing and would give an otherwise returning bridge a false terminator.
            BirFunctionDeclaration[] Targets(Func<BirOverride, bool> selects) => methods.Where(method =>
                method.Params.HasValue && method.Params.Value.Length == 1
                && method.Overrides.OrEmpty().Any(edge => IsComparableOverride(edge, arguments, selects))).ToArray();
            var targets = Targets(selectsCompareTo);
            if (targets.Length == 0 && !collapsed && selectsNativeCompareTo != null)
            {
                // A unique native face can be bridged, but independent native
                // applications are not evidence for a single erased contract.
                var native = Targets(selectsNativeCompareTo);
                if (native.Length == 1) targets = native;
            }
            // An inherited implementation is bridged where it is declared.
            if (targets.Length == 0) continue;
            if (targets.Length != 1 || !targets[0].Params.Value[0].Type.HasValue)
                throw new InvalidOperationException($"bir2cir: '{name}' has no unique selected Comparable.compareTo implementation");
            var target = targets[0];
            var slot = erasedSlot();
            TypeNode OwnerKey(TypeNode type) => ClrMemberResolution.SelectedPhysicalSlotKey(type, references);
            if (methods.SelectMany(method => method.ClrInterfaceImpls.OrEmpty()
                    .Concat(DeclarationSignatureIdentity.SelectedInterfaceSlots(method))).Any(existing =>
                ClrMemberResolution.SameSelectedMethodImplDeclaration(existing, slot, references)
                && OwnerKey(existing.Owner.Value) == OwnerKey(slot.Owner.Value))) continue;
            if (collapsed)
            {
                // CLR lowering already emits this interface. Retain the selected
                // MethodDef for allocation without replacing an ordinary match.
                DeclarationSignatureIdentity.RecordSelectedPhysicalSlot(target, slot, isInterface: true);
                continue;
            }
            var targetParameter = target.Params.Value[0].Type.Value;
            var input = new BirParameter { Name = "obj", Type = new TypeNode.Fqn("kotlin.Any") };
            var call = ClrMemberResolution.SelectedPhysicalInstanceCall(new TypeNode.Fqn(name), target, new BirThis(),
                [new BirCast { Type = BirGraphValue.CopyType(targetParameter),
                    E = OptionalField<IBirExpression>.Of(new BirLocal { Binding = input.Binding }) }],
                [BirGraphValue.CopyType(targetParameter)], default) with {
                ClrOwnerResolved = true,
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
            var bridge = MaterializedExecutable.NormalizeSource(new BirFunctionDeclaration {
                Name = bridgeName, Static = false, Override = false, Virtual = true,
                Abstract = false, Vis = "private", Generated = true, PhysicalSlotBridge = true,
                Params = new[] { input },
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
