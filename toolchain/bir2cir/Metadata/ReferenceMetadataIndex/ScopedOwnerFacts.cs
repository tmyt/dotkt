using System;
using System.Collections.Generic;
using System.Linq;

// A normalized Kotlin or CLR spelling is a lookup key, not an owner identity. Each fact keeps the assembly that
// supplied it. A scoped read takes that assembly's fact. An unscoped read is compiler vocabulary: it may read only
// the assemblies `vocabulary` admits for the spelling (VocabularyNames.Candidates), and it fails instead of
// choosing when two assemblies publish it or when only another reference has the fact (the producer dropped the scope).
// A null `vocabulary` is a spelling this module declares itself, which no reference fact describes.
sealed class ScopedOwnerFacts<T>
{
    readonly Dictionary<string, Dictionary<string, T>> facts = new(StringComparer.Ordinal);

    internal void Add(string assembly, string key, T value)
    {
        if (!facts.TryGetValue(key, out var owners))
            facts.Add(key, owners = new(StringComparer.OrdinalIgnoreCase));
        if (!owners.TryAdd(assembly, value) && !EqualityComparer<T>.Default.Equals(owners[assembly], value))
            throw new InvalidOperationException($"Conflicting owner facts for '{key}' in '{assembly}'");
    }

    internal bool TryGetValue(string key, string assembly, Func<string, bool> vocabulary, out string owner, out T value)
    {
        owner = assembly;
        value = default;
        if (key == null || !facts.TryGetValue(key, out var owners)) return false;
        if (assembly != null) return owners.TryGetValue(assembly, out value);
        if (vocabulary == null) return false;
        var admitted = owners.Where(entry => vocabulary(entry.Key)).ToArray();
        if (admitted.Length == 0)
        {
            if (owners.Count == 0) return false;
            throw new InvalidOperationException($"bir2cir: unscoped owner spelling '{key}' has facts only in another reference "
                + $"({string.Join(", ", owners.Keys.OrderBy(name => name, StringComparer.Ordinal))}); the producer dropped its assembly scope");
        }
        // The producer is part of the fact: equal spellings of two carrier TypeDefs are not equal declarations.
        if (admitted.Length > 1)
            throw new InvalidOperationException($"bir2cir: unscoped owner spelling '{key}' has facts from multiple assemblies: "
                + $"{string.Join(", ", admitted.Select(entry => entry.Key).OrderBy(name => name, StringComparer.Ordinal))}; "
                + "the consumer must carry the declaration's assembly");
        (owner, value) = admitted[0];
        return true;
    }
}
