using DotKt.Bir;
using DotKt.Bir.Lowering;

// VALUE-TYPE PLATFORM SLOT ACCESS COERCION (#11/#501): a reference-KLIB-projected property/field
// may expose either a bare CLR value slot or a structural Nullable<V> slot. Kotlin platform flexibility and smart
// casts can feed the opposite representation into it. kotc is .NET-agnostic and emits the source representation; the
// slot vs source mismatch is a Kotlin<->CLR relation fact, so the coercion belongs HERE, not in kotc/ilemit:
//   - a `Nullable<V>` source (a genuine Kotlin `Int?`) into a bare value slot -> unwrap it via the existing
//     `nullableValue` node (ilemit emits `Nullable<V>.get_Value()` — which throws InvalidOperationException at runtime
//     if the source is dynamically `null`, the faithful "no value to store" outcome for a null-less value slot).
//   - a literal `null` source into a bare value slot -> a LOUD emit-time error. A CLR value type has no null
//     representation, so this is a user-code bug; a clear diagnostic beats a silent `default(V)` (0).
//   - a bare V source into a structural Nullable<V> slot -> construct Nullable<V> explicitly.
// On reads, stamp that same selected physical slot onto `ret`/`sty`; a projected `T!` can physically be Nullable<T>
// when the CLR declaration is `T? where T : struct`, and a bare frontend stamp would otherwise corrupt the receiving
// local before any consumer can unwrap it. Reference slots are untouched (a `String!` platform reference has real
// null). Runs after the storage producer has selected a declaration, but
// before general type lowering. A lexical walk supplies the Kotlin operand type.
static partial class ValueSlotNullableWrite
{
    // This is value flow, not binding: close the selected declaration's slot
    // with its own declaring application, never the receiver's view.
    static TypeNode ConcreteValueSlot(BirMemberReference selected, bool write, ReferenceMetadataIndex refs, ValueTypeOracle isValue)
    {
        var slot = ClrMemberResolution.SelectedStorageValueType(selected, write);
        while (slot is TypeNode.Oblivious oblivious) slot = oblivious.Of;
        slot = BirTypeLowering.CanonicalPhysicalSlotType(slot);
        if (slot is TypeNode.Fqn { Name: "System.Nullable`1", Args: [var element], DeclarationAssembly: not null } nominal
            && refs.ResolveSelectedType(nominal) == ClrDeclarationMatching.NullableDef(refs))
            slot = new TypeNode.Nullable(element);
        return slot switch {
            TypeNode.Nullable { Of: TypeNode.Fqn elementType } when isValue(elementType) => slot,
            TypeNode.Fqn type when isValue(type) => slot,
            _ => null,
        };
    }
}
