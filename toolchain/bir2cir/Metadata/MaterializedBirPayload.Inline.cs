using DotKt.Bir.Lowering;

static partial class MaterializedBirPayload
{
    // The envelope is intentionally opaque to ordinary whole-file visitors.
    // Admission explicitly opens its executable/declaration occurrences once.
    internal static BirInlinePayload Normalize(BirInlinePayload payload)
    {
        payload.VisitChildSlots(slot => slot.Replace(ObjectSlotRename.Apply(slot.Value)));
        return payload;
    }

    // Admission of an inline payload: its representation entry, then the
    // selection custody every admitted operand owes before any rewrite.
    internal static BirInlinePayload AdmitInline(BirInlinePayload payload, string path)
    {
        Normalize(payload);
        DeclarationSelectionCustody.Admit(payload, path);
        return payload;
    }

    // Admission of a default payload, the same contract as an inline one.
    internal static IBirExpression AdmitDefault(IBirExpression payload, string path)
    {
        var admitted = (IBirExpression)ObjectSlotRename.Apply((BirGraphValue)payload);
        DeclarationSelectionCustody.Admit((BirGraphValue)admitted, path);
        return admitted;
    }
}
