using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace DotKt.Build;

public abstract record EditResult;
public sealed record NoChange : EditResult;
public sealed record RestartRequired(string Reason) : EditResult;

public sealed record PendingUpdate(Guid ModuleId, int Generation, Guid EncId,
    ImmutableArray<int> Methods, ImmutableArray<int> ChangedTypes, ImmutableArray<byte> Metadata,
    ImmutableArray<byte> IL) : EditResult
{
    /// <summary>Callback recreations selected and validated for this exact proposal.</summary>
    public ImmutableArray<RecreatedCallback> RecreatedCallbacks { get; init; } = [];
    public ImmutableArray<StateRecreation> RecreatedState { get; init; } = [];
}

/// <summary>One launched implementation module. Serialized by the owner. Never apply an
/// unacknowledged edit twice; lost receipts must be reconciled with the runtime first.</summary>
public sealed partial class EditSession : IDisposable
{
    readonly ModuleSnapshot initial;
    ModuleSnapshot committed;
    DeltaState state;
    ImmutableDictionary<(string Document, string Region, string Key), (string Document, string Declaration)> orderedKeys =
        ImmutableDictionary<(string, string, string), (string, string)>.Empty;
    ImmutableHashSet<int> protectedCallbacks = [];
    (PendingUpdate Update, ModuleSnapshot Source, DeltaState State,
        ImmutableDictionary<(string, string, string), (string, string)> OrderedKeys,
        DebuggerSymbolPlan? Symbols,
        ImmutableHashSet<int> ProtectedCallbacks)? pending;
    bool disposed;

    public Guid ModuleId => initial.Origins.ModuleVersionId;
    public int Generation => state.Generation;

    public EditSession(string path, EditImage origins)
    {
        committed = initial = new ModuleSnapshot(path, origins);
        state = DeltaState.Initial(initial.Reader);
        // Unproved (including malformed) regions do not grant structural
        // edits. Their ordinary initial execution is still permitted.
        orderedKeys = RememberOrderedKeys(origins) ?? orderedKeys;
    }

    public EditResult Prepare(string path, EditImage origins) => Prepare(path, origins, false);

    // Only the graph host can attest an upstream edit and a rebuild with
    // freshly projected operands. Do not grant this permission to single-app edits.
    internal EditResult Prepare(string path, EditImage origins, bool rebuiltDependency) =>
        PrepareCore(path, origins, null, rebuiltDependency);

    EditResult PrepareCore(string path, EditImage origins, string? pdbPath, bool rebuiltDependency = false,
        IReadOnlyDictionary<string, string>? sourceChecksums = null)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (pending != null) throw new InvalidOperationException("An edit is awaiting acknowledgement.");
        if ((pdbPath != null) != (initial.Symbols != null))
            throw new InvalidOperationException("Select the edit transport when opening the session.");
        var match = committed.Origins.Match(origins, protectedCallbacks, committed.RetiredStateTails, out var reason);
        if (match == null) return new RestartRequired(reason!);
        var nextKeys = RememberOrderedKeys(origins);
        if (nextKeys is null) return new RestartRequired("An adapter region key was assigned to a different declaration.");
        var candidate = new ModuleSnapshot(path, origins);
        try
        {
            // A rebuilt consumer can have new constants at existing inline sites,
            // without any changed source literal in this module. The producer
            // edge authorizes only unchanged-source, retained implementations.
            var sameSource = rebuiltDependency && origins.StructuralEdits == StructuralEditPolicy.NoPlugins &&
                origins.Documents.Select(d => (d.Path, d.Sha256)).SequenceEqual(
                    committed.Origins.Documents.Select(d => (d.Path, d.Sha256)));
            match = BindOwners(committed, candidate, match);
            candidate.Relocate(committed, match);
            var attributes = FixedLayout.RequireSame(committed, candidate);
            candidate.PrepareState(committed, match, checked(state.Generation + 1));
            var methods = BodyEdits.Compare(committed, candidate, match, sameSource);
            var symbols = pdbPath == null ? default : DebuggerSymbols.Prepare(pdbPath, initial, committed, candidate,
                match, methods.Keys, attributes.Count, sourceChecksums!);
            if (methods.Count == 0 && attributes.Count == 0 && candidate.Definitions.Added.Count == 0) return new NoChange();
            var bytes = DeltaWriter.Write(initial.Reader, committed.Definitions, state, methods, attributes, candidate);
            var changed = methods.Keys.Select(h => candidate.Reader.GetMethodDefinition(h).GetDeclaringType())
                .Concat(attributes.Select(a => a.Owner));
            var update = new PendingUpdate(ModuleId, bytes.Next.Generation, bytes.Next.EncId,
                [.. methods.Keys.Select(handle => MetadataTokens.GetToken(candidate.References.Translate(handle))).Order()],
                [.. changed.Select(handle => MetadataTokens.GetToken(candidate.References.Translate(handle))).Distinct().Order()],
                ImmutableArray.Create(bytes.Metadata), ImmutableArray.Create(bytes.IL))
            {
                RecreatedCallbacks = match.RecreatedCallbacks,
                RecreatedState = [.. match.RecreateState.Values]
            };
            pending = (update, candidate, bytes.Next, nextKeys, symbols, match.ProtectedCallbackBodies);
            return symbols == null ? update : new DebuggerUpdate(update, state.EncId, symbols.PortablePdb,
                symbols.LineUpdates, [.. update.Methods.Concat(symbols.RetiredMethods).Distinct().Order()],
                symbols.RequiredCapabilities);
        }
        catch (Exception e) when (e is UnsupportedEdit or ImageFormatLimitationException or OverflowException ||
            pdbPath != null && e is BadImageFormatException or IOException)
        {
            return new RestartRequired(e.Message);
        }
        finally
        {
            if (!pending.HasValue) candidate.Dispose();
        }
    }

    // In particular, a callable reference can materialize a token for a
    // compiler-created file class. A selected method explicitly names its
    // declaring type in both images. No lookup by file name or generated name.
    static EditCorrespondence BindOwners(ModuleSnapshot previous, ModuleSnapshot candidate, EditCorrespondence match)
    {
        var map = match.CandidateToPrevious.ToBuilder();
        var reverse = match.CandidateToPrevious.ToDictionary(pair => pair.Value, pair => pair.Key);
        foreach (var (current, prior) in match.CandidateToPrevious)
        {
            if (MetadataTokens.EntityHandle(current).Kind != HandleKind.MethodDefinition) continue;
            int from = Owner(candidate.Reader, current);
            int to = Owner(previous.Reader, prior);
            if ((map.TryGetValue(from, out int x) && x != to) || (reverse.TryGetValue(to, out int y) && y != from))
                throw new UnsupportedEdit("Corresponding methods changed their declaring type relationship.");
            map[from] = to;
            reverse[to] = from;
        }
        // A singleton is a role of the selected object, not a field name.
        // Only a retained method pair can establish the owner correspondence.
        var oldInstances = Instances(previous);
        foreach (var (owner, instance) in Instances(candidate))
        {
            if (!map.TryGetValue(owner, out int oldOwner) ||
                !oldInstances.TryGetValue(oldOwner, out int original)) continue;
            if (!map.TryAdd(instance, original) && map[instance] != original)
                throw new UnsupportedEdit("A singleton changed owner.");
        }
        return match with { CandidateToPrevious = map.ToImmutable() };

        static Dictionary<int, int> Instances(ModuleSnapshot image) =>
            image.Origins.SingletonFields.ToDictionary(field => MetadataTokens.GetToken(image.Reader
                .GetFieldDefinition((FieldDefinitionHandle)MetadataTokens.EntityHandle(field)).GetDeclaringType()));

        static int Owner(MetadataReader reader, int token) => MetadataTokens.GetToken(
            reader.GetMethodDefinition((MethodDefinitionHandle)MetadataTokens.EntityHandle(token)).GetDeclaringType());
    }

    /// <summary>False is only for an update known not to have been applied.</summary>
    public void Complete(PendingUpdate update, bool applied)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (pending is not { } item || !ReferenceEquals(update, item.Update))
            throw new InvalidOperationException("This is not the pending edit.");
        pending = null;
        if (!applied)
        {
            item.Source.Dispose();
            return;
        }
        if (initial != committed) committed.Dispose();
        committed = item.Source;
        state = item.State;
        orderedKeys = item.OrderedKeys;
        protectedCallbacks = item.ProtectedCallbacks;
    }

    // An acknowledged update may still be queued for recomposition. A removal
    // therefore does not free a key for a different declaration in this session.
    ImmutableDictionary<(string, string, string), (string, string)>? RememberOrderedKeys(EditImage origins)
    {
        var known = orderedKeys.ToBuilder();
        foreach (var document in origins.Documents)
        {
            if (document.OrderedRegions is not { } proof) continue;
            foreach (var region in proof.Regions)
            {
                if (region.Members is not { } members ||
                    members.Select(member => member.Key).Distinct(StringComparer.Ordinal).Count() != members.Length)
                    continue;
                foreach (var member in members)
                {
                    var key = (document.Path, region.Owner, member.Key);
                    var target = (member.Document, member.Declaration);
                    if (known.TryGetValue(key, out var old) && old != target) return null;
                    known[key] = target;
                }
            }
        }
        return known.ToImmutable();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        pending?.Source.Dispose();
        if (initial != committed) committed.Dispose();
        initial.Dispose();
    }
}

internal sealed class UnsupportedEdit(string message) : Exception(message);

internal sealed class ModuleSnapshot : IDisposable
{
    internal readonly PEReader PE;
    internal readonly MetadataReader Reader;
    internal readonly EditImage Origins;
    // These versions belong to the physical method in this candidate.
    // Like definition rows, they advance only when this snapshot commits.
    internal readonly Dictionary<int, (int Offset, int Epoch)> StateVersions = [];
    internal ImmutableHashSet<int> RetiredStateTails { get; private set; } = [];
    internal void PrepareState(ModuleSnapshot previous, EditCorrespondence match, int generation)
    {
        RetiredStateTails = match.RetiredStateTails;
        foreach (var (method, offset) in Origins.StateBoundaries.Values)
        {
            if (match.RecreateState.ContainsKey(method))
            {
                if (!match.ReplacementMethods.Contains(method))
                    throw new UnsupportedEdit("The state boundary was not selected for replacement.");
                StateVersions.Add(method, (offset, checked(int.MinValue + generation)));
            }
            else if (match.CandidateToPrevious.TryGetValue(method, out int prior) &&
                previous.StateVersions.TryGetValue(prior, out var state))
                StateVersions.Add(method, (offset, state.Epoch));
        }
    }

    internal DebugSymbolSnapshot? Symbols { get; set; }
    ReferenceMap? references;
    DefinitionLedger? definitions;
    internal DefinitionLedger Definitions => definitions ??= new(Reader);
    internal ReferenceMap References => references ??= new(Reader, null, Definitions);
    internal void Relocate(ModuleSnapshot previous, EditCorrespondence match)
    {
        definitions = new(previous, Reader, match);
        references = new(Reader, previous.References, definitions);
    }

    internal ModuleSnapshot(string path, EditImage origins)
    {
        PE = new PEReader(ImmutableArray.Create(File.ReadAllBytes(path)));
        try
        {
            Reader = PE.GetMetadataReader();
            if (Reader.GetGuid(Reader.GetModuleDefinition().Mvid) != origins.ModuleVersionId)
                throw new InvalidDataException("Edit origins do not belong to this implementation module.");
            Origins = origins;
        }
        catch { PE.Dispose(); throw; }
    }

    public void Dispose() => PE.Dispose();
}
