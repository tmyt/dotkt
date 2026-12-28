#nullable enable

namespace DotKt.Bir.Lowering;

// A declaration occurrence. Equality is object identity; the transport
// ordinal and the eventual executable method slot are not its identity.
internal sealed class BirLocalBinding { }

internal enum BirLocalBindingRole { Binder, Use }

internal static class BirLocalBindings
{
    internal sealed class Reader(string? hostedInputName = null)
    {
        internal string? HostedInputName { get; } = hostedInputName;
        Dictionary<int, BirLocalBinding>? bindings;

        internal BirLocalBinding Intern(int ordinal)
        {
            if (ordinal < 0) throw new FormatException();
            var current = bindings ??= new();
            if (!current.TryGetValue(ordinal, out var binding))
                current.Add(ordinal, binding = new());
            return binding;
        }
    }

    internal sealed class Writer
    {
        Dictionary<BirLocalBinding, int>? ordinals;

        internal int Ordinal(BirLocalBinding binding)
        {
            var current = ordinals ??= new(ReferenceEqualityComparer.Instance);
            if (!current.TryGetValue(binding, out var ordinal))
                current.Add(binding, ordinal = current.Count);
            return ordinal;
        }
    }
}
