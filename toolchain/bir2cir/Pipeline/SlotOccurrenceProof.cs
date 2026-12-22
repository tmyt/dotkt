#nullable enable
using DotKt.Bir;

namespace DotKt.Bir.Lowering;

// Unique per captured source binder row. A representation data structure
// cannot derive an origin from a variable index, spelling or type equality.
internal sealed class SlotBinderOrigin;

internal sealed record SlotDeclarationOrigin(
    string DeclarationId,
    SlotBinderOrigin[] OwnerFrame,
    SlotBinderOrigin[] MethodFrame)
{
    internal bool HasUnchangedSourceFrame(BirTypeParameter[] owner, BirTypeParameter[] method) =>
        KeepsPrefix(OwnerFrame, owner) && KeepsPrefix(MethodFrame, method);

    // A single occurrence depends only on the binders it actually mentions.
    // Moving a static member off a generic owner need not change its result.
    internal bool Preserves(TypeNode type, BirTypeParameter[] owner, BirTypeParameter[] method) =>
        PreservesResult(this, type, owner, method);

    internal static bool IsClosed(TypeNode type) => PreservesResult(null, type, [], []);

    internal static bool PreservesResult(SlotDeclarationOrigin? origin, TypeNode type, BirTypeParameter[] owner, BirTypeParameter[] method)
    {
        if (origin?.HasUnchangedSourceFrame(owner, method) == true) return true;
        bool same = true;
        TypedExecutableFrames.RewriteType(type, variable => {
            same &= origin != null && variable.Scope switch {
                "type" => Matches(origin.OwnerFrame, owner, variable.I),
                "method" => Matches(origin.MethodFrame, method, variable.I),
                _ => false,
            };
            return null;
        });
        return same;

        static bool Matches(SlotBinderOrigin[] source, BirTypeParameter[] physical, int index) =>
            (uint)index < (uint)source.Length && index < physical.Length &&
            ReferenceEquals(source[index], physical[index].SlotBinderOrigin);
    }

    private static bool KeepsPrefix(SlotBinderOrigin[] source, BirTypeParameter[] physical)
    {
        if (physical.Length < source.Length) return false;
        for (var i = 0; i < source.Length; i++)
            if (!ReferenceEquals(source[i], physical[i].SlotBinderOrigin)) return false;
        // Extra implementation variables may be appended without replacing
        // or shifting any source variable. Another source binder may not.
        for (var i = source.Length; i < physical.Length; i++)
            if (physical[i].SlotBinderOrigin is not null) return false;
        return true;
    }
}

internal sealed record SlotOccurrenceProof(SlotDeclarationOrigin Declaration, SlotSourceOccurrence Slot, bool LogicalResultOnly = false);

internal static class NativeSlotProjection
{
    // A private, unlinked slot has no FIR source. Its nominal type may
    // still be exactly the CLI type with the ordinary ClassId annotation.
    internal static bool IsPhysical(TypeNode source, TypeNode? physical,
        Func<TypeNode, TypeNode, bool>? scalar = null)
    {
        if (source is not TypeNode.Fqn { Assembly: not null } exact ||
            physical is not TypeNode.Fqn cli) return false;
        if (cli.Classifier == null && exact.Classifier is { OwnerPath.Length: 0 } path)
        {
            var name = path.PackageName.Length == 0 ? path.Name : path.PackageName + "." + path.Name;
            if (cli.Name != MetadataName(name, exact.Args)) return false;
            exact = exact with { Classifier = null };
        }
        if (exact.Args is not { Length: > 0 } args) return TypeNodeDataEquality.Equal(exact, cli);
        if (cli.Args?.Length != args.Length || !TypeNodeDataEquality.Equal(exact with { Args = null }, cli with { Args = null }))
            return false;
        for (int i = 0; i < args.Length; ++i)
            if (!TypeNodeDataEquality.Equal(args[i], cli.Args[i]) &&
                scalar?.Invoke(args[i], cli.Args[i]) != true && !IsPhysical(args[i], cli.Args[i], scalar))
                return false;
        return true;
    }

    static string MetadataName(string name, TypeNode[]? args) =>
        args is { Length: > 0 } ? name + "`" + args.Length : name;
}
