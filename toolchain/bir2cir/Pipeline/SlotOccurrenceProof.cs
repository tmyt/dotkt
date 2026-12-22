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

// FIR owns the classifier and its logical arguments. An already selected
// native declaration supplies the CLR identity, never a candidate lookup.
// Both directions use the same join: a writer may omit only its exact output.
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

    internal static DeclarationIdentitySignature Signature(DeclarationIdentitySignature source,
        Func<int, TypeNode?> selected, Func<string, string, string?>? forwardedTo = null) => source with {
        ReturnType = CanJoin(source.ReturnType) ? Join(source.ReturnType, selected(0), forwardedTo) : source.ReturnType,
        Parameters = source.Parameters.Select((type, i) => CanJoin(type) ? Join(type, selected(i + 1), forwardedTo) : type).ToArray()
    };

    internal static bool CanJoin(TypeNode? source) =>
        (source is TypeNode.Nullable n ? n.Of : source) is TypeNode.Fqn { KotlinAssembly: not null, Classifier: null, Assembly: null };

    internal static TypeNode[] Bounds(TypeNode[] source, TypeNode[] physical, Func<string, string, string?>? forwardedTo = null) =>
        physical.Length == source.Length ? source.Zip(physical, (s, p) => Join(s, p, forwardedTo)).ToArray() : source;

    internal static TypeNode Join(TypeNode source, TypeNode? physical, Func<string, string, string?>? forwardedTo = null)
    {
        if (source is TypeNode.Nullable nullable)
            return new TypeNode.Nullable(Join(nullable.Of, physical is TypeNode.Nullable wrapper ? wrapper.Of : physical, forwardedTo));
        if (source is not TypeNode.Fqn { KotlinAssembly: { } scope, Classifier: null, Assembly: null } fir ||
            physical is not TypeNode.Fqn { Assembly: { } assembly } cli ||
            fir.Args?.Length != cli.Args?.Length) return source;
        if (cli.Name != MetadataName(fir.Name, fir.Args)) return source;
        // Reflection follows forwarders. Keep the producer's selected scope
        // only if that exact reference resolves to the reflected definition.
        if (scope != assembly && forwardedTo?.Invoke(cli.Name, scope) != assembly) return source;
        if (fir.Args is not { Length: > 0 } args) return new TypeNode.Fqn(cli.Name) { Assembly = scope };
        var split = fir.Name.LastIndexOf('.');
        var path = new TypeNode.SourceClassifier(split < 0 ? "" : fir.Name[..split], [], fir.Name[(split + 1)..]);
        return new TypeNode.Fqn(cli.Name, args.Select((arg, i) => Join(arg, cli.Args![i], forwardedTo)).ToArray())
            { Assembly = scope, Classifier = path };
    }
}
