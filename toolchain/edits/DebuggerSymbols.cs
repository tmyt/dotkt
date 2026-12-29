using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace DotKt.Build;

internal sealed record DebugSymbolSnapshot(
    ImmutableDictionary<string, DebugSymbolSnapshot.DocumentInfo> Documents,
    ImmutableDictionary<MethodDefinitionHandle, DebugSymbolSnapshot.MethodInfo> Methods)
{
    internal sealed record DocumentInfo(string Path, Guid Algorithm, string Checksum, Guid Language);
    internal readonly record struct Point(string Document, int Offset, int Line, int Column, int EndLine, int EndColumn, bool Hidden);
    internal readonly record struct Local(int Slot, string Name, LocalVariableAttributes Attributes);
    internal sealed record Scope(int Offset, int Length, ImmutableArray<Local> Locals);
    internal sealed record MethodInfo(ImmutableArray<Point> Points, ImmutableArray<Scope> Scopes, bool IsStateMachine);

    internal static DebugSymbolSnapshot Read(ModuleSnapshot module, string path)
    {
        var directory = module.PE.ReadDebugDirectory().Where(e => e.IsPortableCodeView).ToArray();
        if (directory.Length != 1) throw new UnsupportedEdit("Expected one matching external Portable PDB.");
        var codeView = module.PE.ReadCodeViewDebugDirectoryData(directory[0]);
        using var provider = MetadataReaderProvider.FromPortablePdbStream(File.OpenRead(path));
        var pdb = provider.GetMetadataReader();
        var id = new BlobContentId(pdb.DebugMetadataHeader!.Id);
        if (id.Guid != codeView.Guid || id.Stamp != directory[0].Stamp || codeView.Age != 1 ||
            pdb.MethodDebugInformation.Count != module.Reader.MethodDefinitions.Count ||
            pdb.GetEditAndContinueMapEntries().Any() || pdb.CustomDebugInformation.Count != 0)
            throw new UnsupportedEdit("Unexpected Portable PDB identity or debug information.");

        string PathOf(DocumentHandle handle) => pdb.GetString(pdb.GetDocument(handle).Name);
        var documents = ImmutableDictionary.CreateBuilder<string, DocumentInfo>(StringComparer.Ordinal);
        foreach (var handle in pdb.Documents)
        {
            var doc = pdb.GetDocument(handle);
            string name = pdb.GetString(doc.Name);
            if (!documents.TryAdd(name, new(name, pdb.GetGuid(doc.HashAlgorithm), Convert.ToHexString(pdb.GetBlobBytes(doc.Hash)),
                    pdb.GetGuid(doc.Language)))) throw new UnsupportedEdit("Ambiguous source document.");
        }

        var methods = ImmutableDictionary.CreateBuilder<MethodDefinitionHandle, MethodInfo>();
        foreach (var handle in module.Reader.MethodDefinitions)
        {
            var info = pdb.GetMethodDebugInformation(handle);
            var points = info.GetSequencePoints().Select(p => new Point(p.Document.IsNil ? "" : PathOf(p.Document), p.Offset,
                p.StartLine, p.StartColumn, p.EndLine, p.EndColumn, p.IsHidden)).ToImmutableArray();
            var scopes = ImmutableArray.CreateBuilder<Scope>();
            foreach (var localScope in pdb.GetLocalScopes(handle))
            {
                var s = pdb.GetLocalScope(localScope);
                if (!s.ImportScope.IsNil || s.GetLocalConstants().Any())
                    throw new UnsupportedEdit("Portable PDB has unsupported imports or local constants.");
                var locals = s.GetLocalVariables().Select(h => pdb.GetLocalVariable(h)).Select(v =>
                    new Local(v.Index, pdb.GetString(v.Name), v.Attributes)).ToImmutableArray();
                scopes.Add(new(s.StartOffset, s.Length, locals));
            }
            methods.Add(handle, new(points, scopes.ToImmutable(), !info.GetStateMachineKickoffMethod().IsNil));
        }
        return new(documents.ToImmutable(), methods.ToImmutable());
    }
}

// This writer receives the same fixed layout, body proof and live handles as
// the code delta. It only implements the shape the debugger adapter can apply.
internal static class DebuggerSymbols
{
    internal static void RequireBreakpointContinuity(ModuleSnapshot previous, ModuleSnapshot candidate, int liveToken,
        IReadOnlyCollection<DebuggerBreakpoint> breakpoints)
    {
        if (breakpoints.Count == 0) return;
        var current = candidate.Symbols!.Methods.Single(pair => MetadataTokens.GetToken(candidate.References.Translate(pair.Key)) == liveToken);
        var priorHandle = (MethodDefinitionHandle)candidate.Definitions.Previous(current.Key);
        var old = previous.Symbols!.Methods[priorHandle].Points.Where(p => !p.Hidden).ToArray();
        var next = current.Value.Points.Where(p => !p.Hidden).ToArray();
        if (old.AsSpan().SequenceEqual(next)) return;
        string document = old[0].Document;
        int firstLine = Math.Min(old.Min(p => p.Line), next.Min(p => p.Line));
        int lastLine = Math.Max(old.Max(p => p.EndLine), next.Max(p => p.EndLine));
        var otherRanges = previous.Symbols.Methods.Where(pair => pair.Key != priorHandle)
            .Select(pair => pair.Value.Points.Where(p => !p.Hidden && p.Document == document).ToArray())
            .Where(points => points.Length != 0).Select(points => (Start: points.Min(p => p.Line), End: points.Max(p => p.EndLine)))
            .ToArray();
        foreach (var bp in breakpoints)
        {
            if (bp.Document != document) continue;
            if (bp.ResolvedDocument == document && bp.ResolvedLine is int line)
            {
                // Neither the request nor its observed resolution reaches the
                // moved range, and all other methods keep their symbol layout.
                if ((bp.RequestedLine < firstLine && line < firstLine) || (bp.RequestedLine > lastLine && line > lastLine))
                    continue;
                var oldPoint = UniqueFirst(old, bp.RequestedLine);
                var newPoint = UniqueFirst(next, bp.RequestedLine);
                if (oldPoint is { } a && newPoint is { } b && a.Line == line && a.Offset == b.Offset &&
                    old.Count(p => p.Line == a.Line) == 1 &&
                    !otherRanges.Any(range => range.End >= Math.Min(bp.RequestedLine, Math.Min(a.Line, b.Line))
                        && range.Start <= Math.Max(bp.RequestedLine, Math.Max(a.EndLine, b.EndLine))))
                    continue;
            }
            throw new InvalidOperationException($"Cannot preserve breakpoint {bp.Id} at requested line {bp.RequestedLine}; delete it before moving lines.");
        }
    }

    // The pinned MI adapter re-runs its line request, choosing the first
    // eligible end position in a method. Prove the simple one-method case
    // only; ambiguous ties and competing/nested methods are not modeled.
    static DebugSymbolSnapshot.Point? UniqueFirst(DebugSymbolSnapshot.Point[] points, int line)
    {
        var ordered = points.Where(p => p.EndLine >= line).OrderBy(p => p.EndLine).ThenBy(p => p.EndColumn).Take(2).ToArray();
        return ordered.Length == 0 || ordered.Length == 2 && (ordered[0].EndLine, ordered[0].EndColumn) ==
            (ordered[1].EndLine, ordered[1].EndColumn) ? null : ordered[0];
    }

    internal static ImmutableArray<byte> Prepare(string path, ModuleSnapshot baseline, ModuleSnapshot previous,
        ModuleSnapshot candidate, EditCorrespondence match, ICollection<MethodDefinitionHandle> changed, int attributes)
    {
        var before = previous.Symbols!;
        var after = candidate.Symbols = DebugSymbolSnapshot.Read(candidate, path);
        var documents = previous.Origins.Documents.ToDictionary(d => d.Path, StringComparer.Ordinal);
        var sourceChanges = candidate.Origins.Documents.Where(d => d.Sha256 != documents[d.Path].Sha256).ToArray();
        if (attributes != 0 || candidate.References.AppendsRows)
            throw new UnsupportedEdit("Debugger edits require fixed definitions and a direct literal substitution.");
        if (sourceChanges.Length == 0 && changed.Count == 0) return [];
        if (sourceChanges.Length != 1 || changed.Count != 1)
            throw new UnsupportedEdit("Update exactly one ordinary method in one source document.");

        var handle = changed.Single();
        var selected = MetadataTokens.GetToken(handle);
        if (!match.CandidateToPrevious.TryGetValue(selected, out int priorToken))
            throw new UnsupportedEdit("The edited method has no source correspondence.");
        var oldHandle = (MethodDefinitionHandle)MetadataTokens.EntityHandle(priorToken);
        var live = (MethodDefinitionHandle)candidate.References.Translate(handle);
        var source = sourceChanges.Single();
        var owner = candidate.Origins.DirectSynchronousBodies.SingleOrDefault(o => candidate.Origins.Definitions[o] == selected);
        if (owner.Document != source.Path || !previous.Origins.DirectSynchronousBodies.Contains(owner) ||
            previous.Origins.Definitions[owner] != priorToken)
            throw new UnsupportedEdit("The changed body is not a directly authored non-suspending method.");
        // Even a direct method can contain an inlined region. The edited
        // occurrence must belong to the selected declaration itself.
        var oldLiterals = documents[source.Path].Literals.ToDictionary(l => l.Path, StringComparer.Ordinal);
        if (source.Literals.Any(l => oldLiterals[l.Path].Value != l.Value && l.OwnerPath != owner.Path))
            throw new UnsupportedEdit("The changed literal belongs to a different executable region.");

        var oldBody = previous.PE.GetMethodBody(previous.Reader.GetMethodDefinition(oldHandle).RelativeVirtualAddress);
        var newBody = candidate.PE.GetMethodBody(candidate.Reader.GetMethodDefinition(handle).RelativeVirtualAddress);
        var signature = (StandaloneSignatureHandle)candidate.References.Translate(newBody.LocalSignature);
        if (!oldBody.ExceptionRegions.IsEmpty || !newBody.ExceptionRegions.IsEmpty ||
            oldBody.GetILContent().Length != newBody.GetILContent().Length ||
            previous.References.Translate(oldBody.LocalSignature) != signature ||
            oldBody.LocalVariablesInitialized != newBody.LocalVariablesInitialized)
            throw new UnsupportedEdit("The local, IL or exception layout changed.");

        if (before.Documents.Count != after.Documents.Count || !after.Documents.TryGetValue(source.Path, out var document))
            throw new UnsupportedEdit("The Portable PDB source set changed.");
        foreach (var (name, doc) in after.Documents)
            if (!before.Documents.TryGetValue(name, out var prior) ||
                doc with { Checksum = name == source.Path ? prior.Checksum : doc.Checksum } != prior)
                throw new UnsupportedEdit("The Portable PDB source set changed.");

        var edited = after.Methods[handle];
        var old = before.Methods[oldHandle];
        var visible = edited.Points.Where(p => !p.Hidden).ToArray();
        if (visible.Length == 0 || visible.Any(p => p.Document != source.Path) ||
            old.Points.Any(p => !p.Hidden && p.Document != source.Path) ||
            !edited.Points.Select(p => (p.Offset, p.Hidden)).SequenceEqual(old.Points.Select(p => (p.Offset, p.Hidden))))
            throw new UnsupportedEdit("The edited method needs a single-document sequence-point mapping.");

        var oldVisible = old.Points.Where(p => !p.Hidden).ToArray();
        int start = visible.Min(p => p.Line), end = visible.Max(p => p.EndLine);
        int oldStart = oldVisible.Min(p => p.Line), oldEnd = oldVisible.Max(p => p.EndLine);
        foreach (var (method, info) in after.Methods)
        {
            // FixedLayout has already accepted the whole module pairing. For
            // unchanged bodies this is an equality check, not an edit identity.
            var prior = before.Methods[(MethodDefinitionHandle)candidate.Definitions.Previous(method)];
            if (!SameScopes(prior.Scopes, info.Scopes) || prior.IsStateMachine != info.IsStateMachine)
                throw new UnsupportedEdit("The lexical scopes or local slots changed.");
            if (method == handle) continue;
            if (!info.Points.AsSpan().SequenceEqual(prior.Points.AsSpan()) || info.Points.Any(p => !p.Hidden &&
                p.Document == source.Path && (p.Line <= end && p.EndLine >= start || p.Line <= oldEnd && p.EndLine >= oldStart)))
                throw new UnsupportedEdit("An unchanged method needs line updates or overlaps the edited method.");
        }
        if (edited.IsStateMachine) throw new UnsupportedEdit("State machine symbols cannot be updated.");

        var symbols = new MetadataBuilder();
        var docHandle = symbols.AddDocument(symbols.GetOrAddDocumentName(document.Path), symbols.GetOrAddGuid(document.Algorithm),
            symbols.GetOrAddBlob(Convert.FromHexString(document.Checksum)), symbols.GetOrAddGuid(document.Language));
        var relative = symbols.AddMethodDebugInformation(docHandle, symbols.GetOrAddBlob(EncodePoints(edited.Points, signature)));
        symbols.AddEncMapEntry(live.ToDebugInformationHandle());
        foreach (var scope in edited.Scopes)
        {
            var first = MetadataTokens.LocalVariableHandle(symbols.GetRowCount(TableIndex.LocalVariable) + 1);
            foreach (var local in scope.Locals)
                symbols.AddLocalVariable(local.Attributes, local.Slot, symbols.GetOrAddString(local.Name));
            // In a delta the scope is associated with the relative debug row;
            // the EnC map above associates that row with the live MethodDef.
            symbols.AddLocalScope(relative.ToDefinitionHandle(), default, first, default, scope.Offset, scope.Length);
        }
        // The debug profile disallows appended reference and definition rows.
        var rows = Enumerable.Range(0, MetadataTokens.TableCount)
            .Select(i => baseline.Reader.GetTableRowCount((TableIndex)i)).ToImmutableArray();
        var result = new BlobBuilder();
        new PortablePdbBuilder(symbols, rows, default).Serialize(result);
        return ImmutableArray.Create(result.ToArray());
    }

    static bool SameScopes(ImmutableArray<DebugSymbolSnapshot.Scope> before, ImmutableArray<DebugSymbolSnapshot.Scope> after) =>
        before.Length == after.Length && before.Zip(after).All(p => p.First.Offset == p.Second.Offset &&
            p.First.Length == p.Second.Length && p.First.Locals.AsSpan().SequenceEqual(p.Second.Locals.AsSpan()));

    static BlobBuilder EncodePoints(ImmutableArray<DebugSymbolSnapshot.Point> points, StandaloneSignatureHandle signature)
    {
        var blob = new BlobBuilder();
        blob.WriteCompressedInteger(MetadataTokens.GetRowNumber(signature));
        int offset = 0, line = 0, column = 0;
        foreach (var point in points)
        {
            blob.WriteCompressedInteger(point.Offset - offset);
            offset = point.Offset;
            if (point.Hidden) { blob.WriteUInt16(0); continue; }
            int lineSpan = point.EndLine - point.Line, columnSpan = point.EndColumn - point.Column;
            blob.WriteCompressedInteger(lineSpan);
            if (lineSpan == 0) blob.WriteCompressedInteger(columnSpan);
            else blob.WriteCompressedSignedInteger(columnSpan);
            if (line == 0)
            {
                blob.WriteCompressedInteger(point.Line);
                blob.WriteCompressedInteger(point.Column);
            }
            else
            {
                blob.WriteCompressedSignedInteger(point.Line - line);
                blob.WriteCompressedSignedInteger(point.Column - column);
            }
            line = point.Line;
            column = point.Column;
        }
        return blob;
    }
}
