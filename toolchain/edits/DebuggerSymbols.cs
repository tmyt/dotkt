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
            pdb.GetEditAndContinueMapEntries().Any() || pdb.CustomDebugInformation.Any(handle =>
                !EditImageFile.IsKnown(pdb.GetGuid(pdb.GetCustomDebugInformation(handle).Kind))))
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

// Transport-independent symbol update. Method keys stay in their image until
// the same definition ledger used by the code delta allocates the live row.
internal sealed record DebuggerSymbolPlan(ImmutableArray<byte> PortablePdb,
    ImmutableArray<DebuggerDocumentLines> LineUpdates, ImmutableArray<int> RetiredMethods,
    ImmutableArray<DebuggerMethodPair> Pairs, ImmutableHashSet<string> AffectedDocuments,
    ImmutableArray<RetainedSourceStatement> RetainedStatements, DebuggerSymbolCapabilities RequiredCapabilities);

internal readonly record struct DebuggerMethodPair(MethodDefinitionHandle Previous, MethodDefinitionHandle Candidate,
    bool StableOffsets);

internal static class DebuggerSymbols
{
    static readonly Guid Sha256 = new("8829d00f-11b8-4213-878b-770e8597ac16");

    internal static DebuggerSymbolPlan Prepare(string path, ModuleSnapshot baseline, ModuleSnapshot previous,
        ModuleSnapshot candidate, EditCorrespondence match, ICollection<MethodDefinitionHandle> changed, int attributes,
        IReadOnlyDictionary<string, string> sourceChecksums)
    {
        var before = previous.Symbols!;
        var after = DebugSymbolSnapshot.Read(candidate, path);
        var oldSources = previous.Origins.Documents.ToDictionary(d => d.Path, StringComparer.Ordinal);
        var newSources = candidate.Origins.Documents.ToDictionary(d => d.Path, StringComparer.Ordinal);
        var documents = newSources.Values.Where(d => d.Sha256 != oldSources[d.Path].Sha256)
            .Select(d => d.Path).ToImmutableHashSet(StringComparer.Ordinal);
        var affected = documents.ToBuilder();
        if (attributes != 0 && changed.Count == 0)
            throw new UnsupportedEdit("Debugger edits cannot confirm metadata-only attribute changes.");
        if (before.Documents.Count != after.Documents.Count)
            throw new UnsupportedEdit("The Portable PDB source set changed.");
        var emittedDocuments = documents.ToBuilder();
        var documentInfos = after.Documents.ToBuilder();
        foreach (var (name, document) in after.Documents)
        {
            if (!before.Documents.TryGetValue(name, out var old) || old.Language != document.Language)
                throw new UnsupportedEdit("The Portable PDB source set changed.");
            if (newSources.ContainsKey(name) && sourceChecksums.TryGetValue(Path.GetFullPath(name), out var captured))
            {
                if (document.Algorithm == Sha256 && document.Checksum.Length != 0 &&
                    !string.Equals(document.Checksum, captured, StringComparison.OrdinalIgnoreCase))
                    throw new UnsupportedEdit("Portable PDB checksum does not match the compiled source.");
                var current = document with { Algorithm = Sha256, Checksum = captured.ToUpperInvariant() };
                documentInfos[name] = current;
                // BOM or line-ending changes alter the physical checksum,
                // but do not move the source locations in the edit map.
                if (old != current) emittedDocuments.Add(name);
            }
            else if (!documents.Contains(name) && old != document)
                throw new UnsupportedEdit("The Portable PDB source set changed.");
        }
        after = candidate.Symbols = after with { Documents = documentInfos.ToImmutable() };

        var pairs = ImmutableArray.CreateBuilder<DebuggerMethodPair>();
        var lineRanges = new List<LineRange>();
        var required = DebuggerSymbolCapabilities.None;
        foreach (var (handle, info) in after.Methods)
        {
            bool added = candidate.Definitions.IsNew(handle);
            bool codeUpdated = changed.Contains(handle);
            if (added && !codeUpdated)
                throw new UnsupportedEdit("An added MethodDef has no debugger code update.");
            if (codeUpdated)
            {
                if (info.IsStateMachine || !Body(candidate, handle).ExceptionRegions.IsEmpty)
                    throw new UnsupportedEdit("Debugger edits cannot update state machine or exception region layouts.");
                affected.UnionWith(VisibleDocuments(info));
            }
            if (added) continue;

            var prior = (MethodDefinitionHandle)candidate.Definitions.Previous(handle);
            var old = before.Methods[prior];
            bool stableOffsets = SamePointShape(old.Points, info.Points);
            if (codeUpdated)
            {
                if (old.IsStateMachine || !Body(previous, prior).ExceptionRegions.IsEmpty)
                    throw new UnsupportedEdit("Debugger edits cannot update state machine or exception region layouts.");
                affected.UnionWith(VisibleDocuments(old));
                // Replacement IL can coincidentally land another statement on
                // the same offset. Only the verified source map proves it.
                stableOffsets &= !match.ReplacementMethods.Contains(MetadataTokens.GetToken(handle)) &&
                    Body(previous, prior).GetILReader().Length == Body(candidate, handle).GetILReader().Length;
            }
            else
            {
                if (!SameScopes(old.Scopes, info.Scopes) || old.IsStateMachine != info.IsStateMachine ||
                    !stableOffsets)
                    throw new UnsupportedEdit("An unchanged method needs more than a line update.");
                if (!old.Points.AsSpan().SequenceEqual(info.Points.AsSpan()))
                {
                    // The shared layout and body checks have proved this
                    // exact live slot and its unchanged IL, including
                    // non-editable helpers. This can move symbol lines, but
                    // must never select a replacement or a new code version.
                    string? primaryDocument = old.Points.FirstOrDefault(point => !point.Hidden).Document;
                    bool segmentedConstructor = old.Points.Count(point => !point.Hidden) > 1 &&
                        IsConstructor(candidate.Reader, handle);
                    for (int i = 0; i < old.Points.Length; i++)
                    {
                        var a = old.Points[i];
                        var b = info.Points[i];
                        if (a.Hidden) continue;
                        if (a.Column != b.Column || a.EndColumn != b.EndColumn ||
                            a.EndLine - a.Line != b.EndLine - b.Line)
                            throw new UnsupportedEdit("An unchanged method has a non-line symbol move.");
                        if (a.Line != b.Line)
                        {
                            if (a.Document != primaryDocument) required |= DebuggerSymbolCapabilities.MoveSecondaryDocumentLocations;
                            if (segmentedConstructor) required |= DebuggerSymbolCapabilities.MoveConstructorSegments;
                        }
                        lineRanges.Add(new(a.Document, a.Line, a.EndLine, checked(b.Line - a.Line)));
                    }
                    affected.UnionWith(VisibleDocuments(info));
                }
                else
                    foreach (var point in info.Points.Where(p => !p.Hidden))
                        lineRanges.Add(new(point.Document, point.Line, point.EndLine, 0));
            }
            pairs.Add(new(prior, handle, stableOffsets));
        }

        var retired = match.RemovedDefinitions.Select(MetadataTokens.EntityHandle)
            .Where(handle => handle.Kind == HandleKind.MethodDefinition).Select(handle => (MethodDefinitionHandle)handle).ToArray();
        foreach (var method in retired)
        {
            var retiredDocuments = VisibleDocuments(before.Methods[method]).ToArray();
            if (retiredDocuments.Length != 0) required |= DebuggerSymbolCapabilities.HideRetiredMethodLocations;
            affected.UnionWith(retiredDocuments);
        }
        var lines = PlanLines(lineRanges);
        if (changed.Count == 0)
        {
            if (lines.Length != 0)
                throw new UnsupportedEdit("This debugger transport needs a code change to apply line updates.");
            return new([], [], [], pairs.ToImmutable(), affected.ToImmutable(), match.RetainedStatements, required);
        }

        var symbols = new MetadataBuilder();
        var documentHandles = new Dictionary<string, DocumentHandle>(StringComparer.Ordinal);
        DocumentHandle Document(string name)
        {
            if (documentHandles.TryGetValue(name, out var result)) return result;
            var document = after.Documents[name];
            result = symbols.AddDocument(symbols.GetOrAddDocumentName(name), symbols.GetOrAddGuid(document.Algorithm),
                symbols.GetOrAddBlob(Convert.FromHexString(document.Checksum)), symbols.GetOrAddGuid(document.Language));
            documentHandles.Add(name, result);
            return result;
        }

        foreach (var name in emittedDocuments.Order(StringComparer.Ordinal))
            if (after.Documents.ContainsKey(name)) _ = Document(name);
        foreach (var handle in changed.OrderBy(handle => MetadataTokens.GetRowNumber(candidate.References.Translate(handle))))
        {
            var live = (MethodDefinitionHandle)candidate.References.Translate(handle);
            var method = after.Methods[handle];
            var source = method.Points.FirstOrDefault(point => !point.Hidden).Document;
            MethodDebugInformationHandle relative;
            if (source == null)
                relative = symbols.AddMethodDebugInformation(default, default);
            else
            {
                var first = Document(source);
                bool multiple = method.Points.Any(point => !point.Hidden && point.Document != source);
                var local = (StandaloneSignatureHandle)candidate.References.Translate(Body(candidate, handle).LocalSignature);
                var blob = EncodePoints(method.Points, local, first, multiple, Document);
                relative = symbols.AddMethodDebugInformation(multiple ? default : first, symbols.GetOrAddBlob(blob));
            }
            symbols.AddEncMapEntry(live.ToDebugInformationHandle());
            foreach (var scope in method.Scopes)
            {
                var first = MetadataTokens.LocalVariableHandle(symbols.GetRowCount(TableIndex.LocalVariable) + 1);
                foreach (var local in scope.Locals)
                    symbols.AddLocalVariable(local.Attributes, local.Slot, symbols.GetOrAddString(local.Name));
                symbols.AddLocalScope(relative.ToDefinitionHandle(), default, first, default, scope.Offset, scope.Length);
            }
        }

        var rows = Enumerable.Range(0, MetadataTokens.TableCount).Select(i =>
        {
            var table = (TableIndex)i;
            int count = baseline.Reader.GetTableRowCount(table);
            return candidate.References.LiveRowCount(table, candidate.Definitions.LiveRowCount(table, count));
        }).ToImmutableArray();
        var result = new BlobBuilder();
        new PortablePdbBuilder(symbols, rows, default).Serialize(result);
        return new(ImmutableArray.Create(result.ToArray()), lines,
            [.. retired.Select(handle => MetadataTokens.GetToken(previous.References.Translate(handle))).Order()],
            pairs.ToImmutable(), affected.ToImmutable(), match.RetainedStatements, required);
    }

    static MethodBodyBlock Body(ModuleSnapshot module, MethodDefinitionHandle method) =>
        module.PE.GetMethodBody(module.Reader.GetMethodDefinition(method).RelativeVirtualAddress);

    static bool IsConstructor(MetadataReader reader, MethodDefinitionHandle method)
    {
        var name = reader.GetMethodDefinition(method).Name;
        return reader.StringComparer.Equals(name, ".ctor") || reader.StringComparer.Equals(name, ".cctor");
    }

    static IEnumerable<string> VisibleDocuments(DebugSymbolSnapshot.MethodInfo method) =>
        method.Points.Where(point => !point.Hidden).Select(point => point.Document);

    static bool SamePointShape(ImmutableArray<DebugSymbolSnapshot.Point> before, ImmutableArray<DebugSymbolSnapshot.Point> after) =>
        before.Length == after.Length && before.Zip(after).All(pair => pair.First.Offset == pair.Second.Offset &&
            pair.First.Hidden == pair.Second.Hidden && (pair.First.Hidden || pair.First.Document == pair.Second.Document));

    readonly record struct LineRange(string Document, int Start, int End, int Delta);
    static ImmutableArray<DebuggerDocumentLines> PlanLines(List<LineRange> ranges)
    {
        var result = ImmutableArray.CreateBuilder<DebuggerDocumentLines>();
        foreach (var document in ranges.GroupBy(range => range.Document).OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            var sorted = document.OrderBy(range => range.Start).ThenBy(range => range.End).ToArray();
            var merged = new List<LineRange>();
            foreach (var range in sorted)
            {
                if (merged.Count == 0) { merged.Add(range); continue; }
                var previous = merged[^1];
                if (range.Start <= previous.End && range.Delta != previous.Delta)
                    throw new UnsupportedEdit("Overlapping source ranges cannot be represented by a document line update.");
                if (range.Start <= previous.End + 1 && range.Delta == previous.Delta)
                    merged[^1] = previous with { End = Math.Max(previous.End, range.End) };
                else merged.Add(range);
            }
            var points = new SortedDictionary<int, int>();
            foreach (var range in merged.Where(range => range.Delta != 0))
            {
                points[range.Start] = checked(range.Start + range.Delta);
                // An identity boundary prevents the transport from continuing
                // the final displacement to the rest of the document.
                points[checked(range.End + 1)] = checked(range.End + 1);
            }
            if (points.Count != 0)
                result.Add(new(document.Key, [.. points.Select(point => new DebuggerSourceLine(point.Key, point.Value))]));
        }
        return result.ToImmutable();
    }

    static bool SameScopes(ImmutableArray<DebugSymbolSnapshot.Scope> before, ImmutableArray<DebugSymbolSnapshot.Scope> after) =>
        before.Length == after.Length && before.Zip(after).All(p => p.First.Offset == p.Second.Offset &&
            p.First.Length == p.Second.Length && p.First.Locals.AsSpan().SequenceEqual(p.Second.Locals.AsSpan()));

    static BlobBuilder EncodePoints(ImmutableArray<DebugSymbolSnapshot.Point> points, StandaloneSignatureHandle signature,
        DocumentHandle first, bool multiple, Func<string, DocumentHandle> document)
    {
        var blob = new BlobBuilder();
        blob.WriteCompressedInteger(MetadataTokens.GetRowNumber(signature));
        if (multiple) blob.WriteCompressedInteger(MetadataTokens.GetRowNumber(first));
        var active = first;
        int offset = 0, line = 0, column = 0;
        foreach (var point in points)
        {
            if (!point.Hidden && document(point.Document) is var next && next != active)
            {
                blob.WriteCompressedInteger(0);
                blob.WriteCompressedInteger(MetadataTokens.GetRowNumber(next));
                active = next;
            }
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
