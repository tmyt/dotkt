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
        IReadOnlyDictionary<string, List<BirInlinePayload>> InlinePayloads,
        IReadOnlyDictionary<string, BirInlinePayload> InlinePayloadsByDeclarationId);

    readonly Dictionary<string, Dictionary<int, IBirExpression>> defaultsById = new(StringComparer.Ordinal);
    readonly HashSet<string> conflictingDefaultIds = new(StringComparer.Ordinal);
    readonly Dictionary<string, List<BirInlinePayload>> inline = new(StringComparer.Ordinal);
    readonly Dictionary<string, BirInlinePayload> inlineById = new(StringComparer.Ordinal);
    readonly HashSet<string> conflictingInlineIds = new(StringComparer.Ordinal);
    readonly Dictionary<string, List<BirInlinePayload>> ownerlessInline = new(StringComparer.Ordinal);

    internal ReferenceExecutablePayloads(IEnumerable<ScanInput> inputs)
    {
        foreach (var input in inputs)
        {
            foreach (var (id, source) in input.KotlinDefaultsByDeclarationId)
            {
                if (!defaultsById.TryAdd(id, source) && !ExecutableBirCodec.SameDefaults(defaultsById[id], source))
                    conflictingDefaultIds.Add(id);
            }
            foreach (var (key, payloads) in input.InlinePayloads)
            {
                if (!inline.TryGetValue(key, out var candidates)) inline[key] = candidates = new();
                candidates.AddRange(payloads);
            }
            foreach (var (id, source) in input.InlinePayloadsByDeclarationId)
            {
                if (!inlineById.TryAdd(id, source) && !ExecutableBirCodec.SameInline(inlineById[id], source))
                    conflictingInlineIds.Add(id);
            }
        }
        // Preserve the current stdlib-only ownerless candidate policy. The
        // caller's structural selection, not this index, chooses an overload.
        foreach (var (key, payloads) in inline)
        {
            var separator = key.IndexOf('|');
            if (separator < 0 || !key.AsSpan(0, separator).StartsWith("kotlin.")) continue;
            var name = key[(separator + 1)..];
            if (!ownerlessInline.TryGetValue(name, out var candidates)) ownerlessInline[name] = candidates = new();
            candidates.AddRange(payloads);
        }
    }

    internal Dictionary<int, IBirExpression> DefaultValuesByIdentity(string id)
    {
        if (id != null && conflictingDefaultIds.Contains(id))
            throw new InvalidOperationException($"conflicting defaults for Kotlin declaration identity '{id}'");
        return id == null ? null : CloneDefaults(defaultsById.GetValueOrDefault(id));
    }

    internal BirInlinePayload InlineByIdentity(string id)
    {
        if (id != null && conflictingInlineIds.Contains(id))
            throw new InvalidOperationException($"conflicting inline declaration identity '{id}'");
        return id != null && inlineById.TryGetValue(id, out var payload) ? (BirInlinePayload)payload.DeepClone() : null;
    }

    internal IReadOnlyList<BirInlinePayload> InlineCandidates(string owner, string method, int parameters, int arity) =>
        owner == null || method == null ? null : CloneInline(inline.GetValueOrDefault($"{owner}|{method}|{parameters}|{arity}"));

    internal IReadOnlyList<BirInlinePayload> OwnerlessInlineCandidates(string method, int parameters, int arity) =>
        method == null ? null : CloneInline(ownerlessInline.GetValueOrDefault($"{method}|{parameters}|{arity}"));

    static Dictionary<int, IBirExpression> CloneDefaults(IReadOnlyDictionary<int, IBirExpression> values) =>
        values?.ToDictionary(pair => pair.Key, pair => (IBirExpression)((BirGraphValue)pair.Value).DeepClone());

    static IReadOnlyList<BirInlinePayload> CloneInline(IReadOnlyList<BirInlinePayload> payloads) =>
        payloads?.Select(payload => (BirInlinePayload)payload.DeepClone()).ToArray();

}
