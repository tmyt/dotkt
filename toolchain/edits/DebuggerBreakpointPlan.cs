using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;

namespace DotKt.Build;

internal static class DebuggerBreakpointPlan
{
    internal static ImmutableArray<DebuggerBreakpointUpdate> Build(DebugSymbolSnapshot before, DebugSymbolSnapshot after,
        DebuggerSymbolPlan plan, IReadOnlyCollection<DebuggerBreakpoint> breakpoints)
    {
        var result = ImmutableArray.CreateBuilder<DebuggerBreakpointUpdate>();
        foreach (var breakpoint in breakpoints)
        {
            if (!plan.AffectedDocuments.Contains(breakpoint.Document) &&
                (breakpoint.ResolvedDocument == null || !plan.AffectedDocuments.Contains(breakpoint.ResolvedDocument)))
                continue;
            if (breakpoint.ResolvedDocument != breakpoint.Document || breakpoint.ResolvedLine is not int oldLine ||
                UniqueLine(before, breakpoint.Document, oldLine) is not { } old)
                throw Refuse(breakpoint);
            var pairs = plan.Pairs.Where(pair => pair.Previous == old.Method).Take(2).ToArray();
            if (pairs is not [var selected]) throw Refuse(breakpoint);

            var points = after.Methods[selected.Candidate].Points;
            DebugSymbolSnapshot.Point? mapped;
            if (selected.StableOffsets)
                mapped = Single(points.Where(point => !point.Hidden &&
                    point.Document == old.Point.Document && point.Offset == old.Point.Offset));
            else
            {
                // A replacement can move IL offsets. Join the emitted points
                // to the paired source occurrence, not to another point with
                // the same line, lambda name or relative MethodDef row.
                var statements = plan.RetainedStatements.Where(statement =>
                    statement.PreviousMethod == MetadataTokens.GetToken(selected.Previous) &&
                    statement.CandidateMethod == MetadataTokens.GetToken(selected.Candidate) &&
                    statement.Document == old.Point.Document &&
                    statement.Before.Line == old.Point.Line && statement.Before.Column == old.Point.Column &&
                    Single(before.Methods[selected.Previous].Points.Where(point => !point.Hidden &&
                        point.Document == statement.Document && Contains(statement.Before, point))) == old.Point)
                    .Take(2).ToArray();
                mapped = statements is [var statement]
                    ? Single(points.Where(point => !point.Hidden && point.Document == statement.Document &&
                        Contains(statement.After, point)))
                    : null;
            }

            if (mapped is not { } target || UniqueLine(after, target.Document, target.Line) is not { } binding ||
                binding.Method != selected.Candidate || binding.Point != target)
                throw Refuse(breakpoint);
            var required = RequiresPerDocumentRanges(before, old.Method, old.Point) ||
                RequiresPerDocumentRanges(after, selected.Candidate, target)
                ? DebuggerSymbolCapabilities.ResolveDocumentScopedMethodRanges : DebuggerSymbolCapabilities.None;
            result.Add(new(breakpoint.Id, target.Document, target.Line, required));
        }
        return result.ToImmutable();
    }

    static InvalidOperationException Refuse(DebuggerBreakpoint breakpoint) =>
        new($"Cannot preserve breakpoint {breakpoint.Id} at requested line {breakpoint.RequestedLine}.");

    static DebugSymbolSnapshot.Point? Single(IEnumerable<DebugSymbolSnapshot.Point> points) =>
        points.Take(2).ToArray() is [var point] ? point : null;

    static bool RequiresPerDocumentRanges(DebugSymbolSnapshot symbols, MethodDefinitionHandle selected,
        DebugSymbolSnapshot.Point binding)
    {
        foreach (var (method, info) in symbols.Methods)
        {
            if (method == selected || info.Points.IsEmpty) continue;
            var points = info.Points.Where(point => !point.Hidden).ToArray();
            if (points.Length == 0 || points[0].Document != binding.Document ||
                !points.Any(point => point.Document != binding.Document)) continue;
            var primary = points.Where(point => point.Document == binding.Document);
            // An adapter that indexes all of another method's coordinates
            // under the primary document can give this line to that method,
            // despite its own source in this document not reaching here.
            if (points.Min(point => point.Line) <= binding.Line && binding.Line <= points.Max(point => point.EndLine) &&
                (binding.Line < primary.Min(point => point.Line) || binding.Line > primary.Max(point => point.EndLine)))
                return true;
        }
        return false;
    }

    static (MethodDefinitionHandle Method, DebugSymbolSnapshot.Point Point)? UniqueLine(DebugSymbolSnapshot symbols,
        string document, int line)
    {
        // The line-only host cannot distinguish two points on the requested
        // line. A containing outer statement that ends after the selected
        // point does not compete with its first executable end position.
        var candidates = symbols.Methods.SelectMany(pair => pair.Value.Points.Where(point =>
                !point.Hidden && point.Document == document && point.Line <= line && point.EndLine >= line)
            .Select(point => (Method: pair.Key, Point: point))).ToArray();
        var starts = candidates.Where(candidate => candidate.Point.Line == line).Take(2).ToArray();
        if (starts is not [var selected] || candidates.Any(candidate => candidate != selected &&
            (candidate.Point.EndLine, candidate.Point.EndColumn).CompareTo((selected.Point.EndLine, selected.Point.EndColumn)) <= 0))
            return null;
        // At a nested method's first line, NetCoreDbg can prefer a
        // containing call even when the nested point ends first. A
        // line-only binding cannot prove the nested target there.
        if (candidates.Any(candidate => candidate.Method != selected.Method) &&
            !symbols.Methods[selected.Method].Points.Any(point =>
                !point.Hidden && point.Document == document && point.Line < line))
            return null;
        return selected;
    }

    static bool Contains(EditSourceSpan span, DebugSymbolSnapshot.Point point) =>
        (span.Line, span.Column).CompareTo((point.Line, point.Column)) <= 0 &&
        (span.EndLine, span.EndColumn).CompareTo((point.EndLine, point.EndColumn)) >= 0;
}
