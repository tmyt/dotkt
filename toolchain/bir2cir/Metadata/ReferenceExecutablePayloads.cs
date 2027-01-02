using DotKt.Bir;
using DotKt.Bir.Lowering;

// Fixed imported executable facts, not live declarations or a reflection service.
// Scan publishes read-only templates; queries return independently owned splice
// ingredients, preserving the existing materialization behavior.
// The index owns this managed-only catalog for its compilation lifetime.
sealed class ReferenceExecutablePayloads
{
    // Borrowed decoded scan facts. The scan writer is complete before lookup;
    // no other declaration facts or mutation capabilities enter the catalog.
    internal sealed record ScanInput(
        IReadOnlyDictionary<string, Dictionary<int, IBirExpression>> KotlinDefaultsByDeclarationId,
        IReadOnlyDictionary<string, BirInlinePayload> InlinePayloadsByDeclarationId);

    readonly Dictionary<string, Dictionary<int, IBirExpression>> defaultsById = new(StringComparer.Ordinal);
    readonly HashSet<string> conflictingDefaultIds = new(StringComparer.Ordinal);
    readonly Dictionary<string, BirInlinePayload> inlineById = new(StringComparer.Ordinal);
    readonly HashSet<string> conflictingInlineIds = new(StringComparer.Ordinal);

    internal ReferenceExecutablePayloads(IEnumerable<ScanInput> inputs)
    {
        foreach (var input in inputs)
        {
            foreach (var (id, source) in input.KotlinDefaultsByDeclarationId)
            {
                if (!defaultsById.TryAdd(id, source) && !ExecutableBirCodec.SameDefaults(defaultsById[id], source))
                    conflictingDefaultIds.Add(id);
            }
            foreach (var (id, source) in input.InlinePayloadsByDeclarationId)
            {
                if (!inlineById.TryAdd(id, source) && !ExecutableBirCodec.SameInline(inlineById[id], source))
                    conflictingInlineIds.Add(id);
            }
        }
    }

    internal Dictionary<int, IBirExpression> DefaultValuesByIdentity(string id)
    {
        if (id != null && conflictingDefaultIds.Contains(id))
            throw new InvalidOperationException($"conflicting defaults for Kotlin declaration identity '{id}'");
        return id == null ? null : CloneDefaults(defaultsById.GetValueOrDefault(id));
    }

    internal BirInlinePayload InlineByIdentity(string id) =>
        InlineTemplate(id) is { } payload ? (BirInlinePayload)payload.DeepClone() : null;

    internal NullableRepresentationDemand.InlineFrame ExpansionFrame(string id) =>
        InlineTemplate(id) is { ExpansionFrame.HasValue: true } template
            ? new(template.ExpansionFrame.Value, template.CapturedDispatch.HasValue) : null;

    BirInlinePayload InlineTemplate(string id)
    {
        if (id != null && conflictingInlineIds.Contains(id))
            throw new InvalidOperationException($"conflicting inline declaration identity '{id}'");
        return id == null ? null : inlineById.GetValueOrDefault(id);
    }

    static Dictionary<int, IBirExpression> CloneDefaults(IReadOnlyDictionary<int, IBirExpression> values) =>
        values?.ToDictionary(pair => pair.Key, pair => (IBirExpression)((BirGraphValue)pair.Value).DeepClone());
}
