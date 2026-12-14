using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// An erased Kotlin iterator read uses the protocol of the selected stdlib slot.
// The consumer, not the iterator adapter, owns extraction into a native T.
sealed class KotlinIteratorValueBinding
{
    static readonly TypeNode ObjectType = new TypeNode.Fqn("object");
    readonly ReferenceMetadataIndex _references;

    internal enum Direction { Next, Previous }
    internal readonly record struct SelectedRead(TypeNode.Tv Element, Direction Direction);

    internal KotlinIteratorValueBinding(ReferenceMetadataIndex references) => _references = references;

    internal SelectedRead? Select(BirGraphValue node)
    {
        if (node is not BirCallInstance call || call.Super.OrDefault() || call.ClrOwnerResolved.OrDefault()
            || call.Args.OrDefault() is not { Length: 0 } || call.TypeArgs.OrEmpty().Length != 0
            || (call.Sty.OrDefault() ?? call.DynRet.OrDefault()) is not TypeNode.Tv element
            || _references == null) return null;

        bool Reaches(string ownerName, string member)
        {
            var owner = _references.CompilerRuntimeDeclaration(ownerName);
            bool IsOwner(TypeNode type) => type is TypeNode.Fqn selected && _references.SameNominalTypeDefinition(owner, selected);
            bool IsDeclaration(TypeNode type, string id) => id != null && IsOwner(type)
                && id == _references.CompilerRuntimeInstanceSlot(ownerName, member, 0, ownerArity: 1).Identity;

            if (IsDeclaration(call.OwnerType.OrDefault(), call.DeclarationId.OrDefault())) return true;
            return call.Overrides.OrEmpty().Any(edge => edge.Kind.OrDefault() == "method"
                && (IsDeclaration(edge.Owner.OrDefault(), edge.DeclarationId.OrDefault())
                    || edge.InheritedTargets.OrEmpty().Any(target => !target.Indirect.OrDefault()
                        && IsDeclaration(target.Owner.OrDefault(), target.DeclarationId.OrDefault()))));
        }

        var next = Reaches("kotlin.collections.Iterator", "next");
        var previous = Reaches("kotlin.collections.ListIterator", "previous");
        if (next && previous)
            throw new InvalidOperationException("A Kotlin iterator read selects both next and previous declarations");
        return next ? new(element, Direction.Next) : previous ? new(element, Direction.Previous) : null;
    }

    internal BirValueBlock Bind(BirCallInstance read, Direction direction)
    {
        var previous = direction == Direction.Previous;
        var member = previous ? "dotktPreviousValue" : "dotktNextValue";
        var slot = _references.CompilerRuntimeInstanceSlot("DotKt.Runtime.CompilerServices."
            + (previous ? "KotlinListIteratorValueSlot" : "KotlinIteratorValueSlot"), member, 0);
        var name = CallEvalLowering.FreshBindingId();
        BirLocal Local() => new() { Name = name };
        var receiver = read.Recv.HasValue ? read.Recv.Value
            : throw new InvalidOperationException("Iterator value read has no receiver");
        // The caller's flow plan still owns nested reads in this exact receiver.
        // Move it into one binding, never clone it into both conditional arms.
        read.Recv = default;
        var direct = (BirCallInstance)read.DeepClone();
        direct.Recv = Local();
        direct.Sty = ObjectType;
        return new BirValueBlock {
            Stmts = new IBirStatement[] { new BirVariable { Name = name, Type = ObjectType,
                Init = OptionalField<IBirExpression>.Of(receiver) } },
            Result = new BirConditional {
                Type = ObjectType, Cond = new BirIsInstance { Type = BirGraphValue.CopyType(slot.Owner), E = Local() },
                Then = new BirCallInstance { OwnerType = BirGraphValue.CopyType(slot.Owner), Virtual = true,
                    Method = member, DeclarationId = slot.Identity, Recv = Local(),
                    Sig = Array.Empty<TypeNode>(), Args = Array.Empty<IBirExpression>(),
                    Ret = new TypeNode.Nullable(new TypeNode.Fqn("kotlin.Any")) },
                Else = direct,
            },
            Type = ObjectType, Sty = ObjectType,
        };
    }
}
