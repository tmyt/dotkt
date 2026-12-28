using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;

namespace DotKt.Build;

// A changed capture layout can only replace a whole generated type. The
// explicit creator edge never authorizes looking for another implementation.
internal static class ClosureEdits
{
    internal sealed record Recreated(int[] Before, int[] After, int Constructor, int Creator);

    internal static Recreated? Recreate(EditImage previous, EditImage candidate, EditOccurrence invoke,
        ImmutableArray<string> before, ImmutableArray<string> after)
    {
        var source = (invoke.Document, invoke.Path);
        if (!previous.Creators.TryGetValue(source, out var path) ||
            !candidate.Creators.TryGetValue(source, out var nextPath) || path != nextPath) return null;
        var creatorSource = (invoke.Document, path);
        if (!previous.BodyOwners.TryGetValue(creatorSource, out var oldCreator) ||
            !candidate.BodyOwners.TryGetValue(creatorSource, out var creator) ||
            oldCreator != creator || creator == invoke ||
            !previous.Definitions.TryGetValue(oldCreator, out int oldMethod) || !Is(oldMethod, HandleKind.MethodDefinition) ||
            !candidate.Definitions.TryGetValue(creator, out int method) || !Is(method, HandleKind.MethodDefinition)) return null;

        // A creator may itself be a closure, but never one that must be
        // recreated: this edit authorizes only one direct regeneration step.
        if (creator.Kind == BirDefinitionOriginKind.ClosureInvoke)
        {
            var implementation = (creator.Document, creator.Path);
            if (!previous.Environments.TryGetValue(implementation, out var prior) ||
                !candidate.Environments.TryGetValue(implementation, out var next) || !prior.SequenceEqual(next)) return null;
        }
        else if (creator.Kind is not (BirDefinitionOriginKind.Declaration or BirDefinitionOriginKind.LocalFunction)) return null;

        if (Family(previous, invoke, before, out _) is not { } oldFamily ||
            Family(candidate, invoke, after, out int constructor) is not { } newFamily) return null;
        return new(oldFamily, newFamily, constructor, method);
    }

    static int[]? Family(EditImage image, EditOccurrence invoke, ImmutableArray<string> captures, out int constructor)
    {
        constructor = 0;
        if (captures.IsDefaultOrEmpty || captures.Distinct(StringComparer.Ordinal).Count() != captures.Length ||
            !Find(BirDefinitionOriginKind.ClosureType, HandleKind.TypeDefinition, null, out int type) ||
            !Find(BirDefinitionOriginKind.ClosureConstructor, HandleKind.MethodDefinition, null, out constructor) ||
            !image.Definitions.TryGetValue(invoke, out int method) || !Is(method, HandleKind.MethodDefinition) || constructor == method)
            return null;

        var family = new List<int>(3 + captures.Length) { type, constructor, method };
        foreach (string capture in captures)
        {
            if (!Find(BirDefinitionOriginKind.ClosureField, HandleKind.FieldDefinition, capture, out int field)) return null;
            family.Add(field);
        }
        return family.Distinct().Count() == family.Count ? family.ToArray() : null;

        bool Find(BirDefinitionOriginKind kind, HandleKind table, string? role, out int token) =>
            image.Definitions.TryGetValue(invoke with { Kind = kind, GeneratedRole = role }, out token) && Is(token, table);
    }

    static bool Is(int token, HandleKind kind)
    {
        var handle = MetadataTokens.EntityHandle(token);
        return !handle.IsNil && handle.Kind == kind;
    }
}
