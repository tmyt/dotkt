using System;
using System.Collections.Generic;

// A normalized Kotlin or CLR spelling is a lookup key, not an owner identity.
// Preserve the assembly that supplied each metadata fact. Compiler vocabulary
// without a scope can use a unique fact, but may not choose one of two owners.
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

    internal bool TryGetValue(string key, string assembly, out string owner, out T value)
    {
        owner = assembly;
        value = default;
        if (key == null || !facts.TryGetValue(key, out var owners)) return false;
        if (assembly != null) return owners.TryGetValue(assembly, out value);
        if (owners.Count != 1) return false;
        foreach (var entry in owners)
        {
            (owner, value) = entry;
            return true;
        }
        return false;
    }

    internal bool TryGetValue(string key, out T value) => TryGetValue(key, null, out _, out value);
}
