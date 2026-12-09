using DotKt.Bir;
using DotKt.Bir.Lowering;
using DefaultKey = ReferenceMetadataReader.DefaultKey;
using SignatureKey = ReferenceMetadataReader.SignatureKey;

// Fixed imported executable facts, not live declarations or a reflection service.
// Scan publishes read-only templates; queries return independently owned splice
// ingredients, preserving the existing materialization behavior.
// The index owns this managed-only catalog for its compilation lifetime.
sealed class ReferenceExecutablePayloads
{
    // Borrowed decoded scan facts. The scan writer is complete before lookup;
    // no other declaration facts or mutation capabilities enter the catalog.
    internal sealed record ScanInput(
        IReadOnlyDictionary<DefaultKey, Dictionary<int, IBirExpression>> KotlinDefaults,
        IReadOnlySet<DefaultKey> KotlinDefaultsConflicted,
        IReadOnlyDictionary<string, Dictionary<int, IBirExpression>> KotlinDefaultsByDeclarationId,
        IReadOnlyDictionary<string, BirInlinePayload> InlinePayloadsByDeclarationId);

    readonly Dictionary<DefaultKey, Dictionary<int, IBirExpression>> defaults = new();
    readonly HashSet<DefaultKey> conflictingDefaults = new();
    readonly Dictionary<string, Dictionary<int, IBirExpression>> defaultsById = new(StringComparer.Ordinal);
    readonly HashSet<string> conflictingDefaultIds = new(StringComparer.Ordinal);
    readonly Dictionary<string, Dictionary<int, IBirExpression>> ownerlessDefaults = new(StringComparer.Ordinal);
    readonly HashSet<string> ambiguousDefaults = new(StringComparer.Ordinal);
    readonly Dictionary<string, BirInlinePayload> inlineById = new(StringComparer.Ordinal);
    readonly HashSet<string> conflictingInlineIds = new(StringComparer.Ordinal);

    internal ReferenceExecutablePayloads(IEnumerable<ScanInput> inputs)
    {
        foreach (var input in inputs)
        {
            conflictingDefaults.UnionWith(input.KotlinDefaultsConflicted);
            foreach (var (key, source) in input.KotlinDefaults)
            {
                defaults.TryAdd(key, source);
                // Signature entries do not fold, and construction always states
                // its owner: unrelated constructors never become ownerless calls.
                if (key.Signature != null || key.Method == ReferenceMetadataReader.CtorKeyName) continue;
                var name = key.Method + "|" + key.ParamCount;
                if (ambiguousDefaults.Contains(name)) continue;
                if (input.KotlinDefaultsConflicted.Contains(key)
                    || ownerlessDefaults.TryGetValue(name, out var previous) && !ExecutableBirCodec.SameDefaults(previous, source))
                {
                    ownerlessDefaults.Remove(name);
                    ambiguousDefaults.Add(name);
                }
                else ownerlessDefaults.TryAdd(name, source);
            }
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

    internal Dictionary<int, IBirExpression> DefaultValues(string owner, string method, int parameterCount,
        SignatureKey signature, SignatureKey relaxedSignature)
    {
        if (method == null) return null;
        if (owner == null)
            return CloneDefaults(ownerlessDefaults.GetValueOrDefault(method + "|" + parameterCount));
        if (signature != null)
        {
            var exact = new DefaultKey(owner, method, parameterCount, signature);
            if (defaults.TryGetValue(exact, out var selected) && !conflictingDefaults.Contains(exact))
                return CloneDefaults(selected);
            var relaxed = new DefaultKey(owner, method, parameterCount, relaxedSignature, Relaxed: true);
            if (defaults.TryGetValue(relaxed, out selected) && !conflictingDefaults.Contains(relaxed))
                return CloneDefaults(selected);
        }
        var key = new DefaultKey(owner, method, parameterCount);
        return conflictingDefaults.Contains(key) ? null : CloneDefaults(defaults.GetValueOrDefault(key));
    }

    internal Dictionary<int, IBirExpression> DefaultValuesByIdentity(string id)
    {
        if (id != null && conflictingDefaultIds.Contains(id))
            throw new InvalidOperationException($"conflicting defaults for Kotlin declaration identity '{id}'");
        return id == null ? null : CloneDefaults(defaultsById.GetValueOrDefault(id));
    }

    internal bool DefaultsAmbiguous(string owner, string method, int parameterCount) =>
        method != null && (owner == null ? ambiguousDefaults.Contains(method + "|" + parameterCount)
            : conflictingDefaults.Contains(new DefaultKey(owner, method, parameterCount)));

    internal BirInlinePayload InlineByIdentity(string id)
    {
        if (id != null && conflictingInlineIds.Contains(id))
            throw new InvalidOperationException($"conflicting inline declaration identity '{id}'");
        return id != null && inlineById.TryGetValue(id, out var payload) ? (BirInlinePayload)payload.DeepClone() : null;
    }

    static Dictionary<int, IBirExpression> CloneDefaults(IReadOnlyDictionary<int, IBirExpression> values) =>
        values?.ToDictionary(pair => pair.Key, pair => (IBirExpression)((BirGraphValue)pair.Value).DeepClone());


}
