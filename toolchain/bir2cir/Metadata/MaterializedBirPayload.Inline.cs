using DotKt.Bir.Lowering;

static partial class MaterializedBirPayload
{
    internal static BirInlinePayload InstantiateDetachedInline(BirInlinePayload payload)
    {
        ExecutableLocalBindings.Freshen(payload);
        return Normalize(payload);
    }

    // The envelope is intentionally opaque to ordinary whole-file visitors.
    // Admission explicitly opens its executable/declaration occurrences once.
    internal static BirInlinePayload Normalize(BirInlinePayload payload)
    {
        payload.VisitChildSlots(slot => slot.Replace(ObjectSlotRename.Apply(slot.Value)));
        return payload;
    }
}
