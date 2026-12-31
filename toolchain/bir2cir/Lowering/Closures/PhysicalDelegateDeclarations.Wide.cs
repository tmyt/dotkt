using System.Globalization;
using System.Text;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

sealed partial class PhysicalDelegateDeclarations
{
    // Slot owns the nominal CLR application; Delegate describes its exact
    // applied Invoke signature. This is not a canonical Kotlin delegate family.
    internal sealed record WideBinding(TypeNode.Fqn Slot, TypeNode.Fn Delegate,
        BirMemberReference Constructor, BirMemberReference Invoke, CirTypeDeclaration Definition);

    readonly Dictionary<string, CirTypeDeclaration> wideDelegates = new(StringComparer.Ordinal);
    readonly HashSet<string> publishedWideNames = new(StringComparer.Ordinal);
    readonly Dictionary<BirFileDeclaration, List<CirTypeDeclaration>> publishedWideDelegates =
        new(ReferenceEqualityComparer.Instance);

    // Invoke bindings already name exact local MethodDef slots at facade
    // planning time. Do not renumber them if a candidate is later discarded.
    internal int NextWideMethodSlot { get; private set; }

    internal WideBinding WideDelegate(TypeNode.Fn typed, ReferenceMetadataIndex refs, IReadOnlySet<string> occupied)
    {
        // The surface planner supplies the ordered physical Invoke operands;
        // a retained context vector is not a selected CLR signature.
        if (typed.Suspend || typed.Ctx is { Length: > 0 }) return null;
        var parameters = typed.DelegateParams;
        if (parameters.Length <= BirTypeLowering.CanonicalDelegateMaxArity) return null;
        var returnsValue = !IsVoid(typed.Ret);
        var genericArity = parameters.Length + (returnsValue ? 1 : 0);
        // Generic parameter positions and Invoke argument positions must be
        // encodable in metadata, even if Kotlin's variadic carrier is usable.
        if (genericArity > ushort.MaxValue) return null;

        bool AdmitsArgument(TypeNode type) => type switch {
            TypeNode.Fqn name => !IsVoid(name) && !refs.IsByRefLikeFqn(name) && (name.Args?.All(AdmitsArgument) ?? true),
            TypeNode.Array array => AdmitsArgument(array.Elem),
            TypeNode.Nullable nullable => AdmitsArgument(nullable.Of),
            TypeNode.Oblivious oblivious => AdmitsArgument(oblivious.Of),
            // A caller admitting open slots must already have proved their
            // constraints do not allow byref-like arguments.
            TypeNode.Tv => true,
            _ => false,
        };
        if (!parameters.All(AdmitsArgument) || returnsValue && !AdmitsArgument(typed.Ret)) return null;

        var ns = WideDelegateNamespace(refs.OutputAssemblyName);
        var family = returnsValue ? "WideFunc" : "WideAction";
        var stem = ns + "." + family + parameters.Length.ToString(CultureInfo.InvariantCulture);
        var name = stem + "`" + genericArity.ToString(CultureInfo.InvariantCulture);
        if (!wideDelegates.TryGetValue(name, out var definition))
        {
            if (ConflictsWithWideDelegateName(occupied, ns, stem, name)) return null;
            NextWideMethodSlot = Math.Max(NextWideMethodSlot, refs.LocalCanonicalDelegates?.NextMethodSlot ?? 0);
            definition = DefineVariantDelegate(name, parameters.Length, returnsValue, NextWideMethodSlot++);
            wideDelegates.Add(name, definition);
        }

        TypeNode[] arguments = returnsValue ? [.. parameters, typed.Ret] : parameters.ToArray();
        var slot = new TypeNode.Fqn(name, arguments);
        var shape = BirTypeLowering.PhysicalDelegate(typed.Ret, parameters, family: stem);
        return new(slot, shape, SelectLocalMember(definition, slot, constructor: true),
            SelectLocalMember(definition, slot, constructor: false), definition);
    }

    internal void PublishWide(BirFileDeclaration file, WideBinding binding)
    {
        var definition = binding.Definition;
        if (binding.Slot.Name != definition.Name
            || !ReferenceEquals(wideDelegates.GetValueOrDefault(definition.Name), definition))
            throw new InvalidOperationException("A public wide delegate must be published by its allocating module");
        if (!publishedWideNames.Add(definition.Name)) return;
        if (!publishedWideDelegates.TryGetValue(file, out var published))
            publishedWideDelegates.Add(file, published = new());
        published.Add(definition);
    }

    static string WideDelegateNamespace(string assemblyName)
    {
        const string root = "DotKt.Generated.WideDelegates.";
        if (string.IsNullOrEmpty(assemblyName)) return root + "Cli";
        // Escape every non-ASCII-alphanumeric code unit, including the
        // escape delimiter. Distinct assembly names stay distinct CLR/C# names.
        var name = new StringBuilder(root + "Assembly_");
        foreach (var c in assemblyName)
            if (c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9') name.Append(c);
            else name.Append('_').Append(((int)c).ToString("X4", CultureInfo.InvariantCulture)).Append('_');
        return name.ToString();
    }

    static bool ConflictsWithWideDelegateName(IReadOnlySet<string> occupied, string ns, string stem, string name)
    {
        if (occupied.Contains(name) || occupied.Contains(stem)) return true;
        // A type cannot take the name of a namespace, or live under the name
        // of a type. Refuse a collision rather than changing public spellings.
        for (var end = ns.Length; end > 0; end = ns.LastIndexOf('.', end - 1))
            if (occupied.Contains(ns[..end])) return true;
        return occupied.Any(existing => existing.StartsWith(stem + ".", StringComparison.Ordinal));
    }
}
