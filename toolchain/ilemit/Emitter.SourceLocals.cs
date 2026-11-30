using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using DotKt.Cir;

sealed partial class Emitter
{
    sealed class SourceScopeRange(string id)
    {
        internal readonly string Id = id;
        internal int? End;
    }

    sealed record SourceLocalRange(string Name, int Slot, int Start, SourceScopeRange Scope);
    sealed class SourceLocalState
    {
        internal readonly Stack<SourceScopeRange> Scopes = new();
        internal readonly List<SourceLocalRange> Locals = new();
    }
    readonly Dictionary<MethodBase, SourceLocalState> _sourceLocals = new(ReferenceEqualityComparer.Instance);

    SourceLocalState SourceLocals()
    {
        if (!_sourceLocals.TryGetValue(_sourceMethod, out var state))
            _sourceLocals.Add(_sourceMethod, state = new());
        return state;
    }

    void RecordSourceScope(CirSourceScope boundary)
    {
        if (_portablePdbPath == null) return;
        var state = SourceLocals();
        if (boundary.Enter) state.Scopes.Push(new(boundary.Id));
        else
        {
            if (!state.Scopes.TryPop(out var scope) || scope.Id != boundary.Id)
                throw new InvalidOperationException("CIR source scope has no matching entry: " + boundary.Id);
            scope.End = _il.ILOffset;
        }
    }

    void RecordSourceLocal(CirSourceLocal source, LocalBuilder slot)
    {
        if (_portablePdbPath == null || !_il.CanEmit) return;
        var state = SourceLocals();
        SourceScopeRange scope = null;
        if (source.ScopeId.HasValue)
            scope = state.Scopes.FirstOrDefault(candidate => candidate.Id == source.ScopeId.Value)
                ?? throw new InvalidOperationException("CIR source local has no lexical range: " + source.Id);
        state.Locals.Add(new(source.SourceName, slot.LocalIndex, _il.ILOffset, scope));
    }

    void WriteSourceLocals(MetadataBuilder symbols, MetadataReader assembly, PEReader image)
    {
        foreach (var pair in _sourceLocals.OrderBy(pair => pair.Key.MetadataToken))
        {
            if (pair.Value.Scopes.Count != 0)
                throw new InvalidOperationException("CIR source scope has no matching exit");
            var method = MetadataTokens.MethodDefinitionHandle(pair.Key.MetadataToken);
            var definition = assembly.GetMethodDefinition(method);
            if (definition.RelativeVirtualAddress == 0) continue;
            var codeSize = image.GetMethodBody(definition.RelativeVirtualAddress).GetILReader().Length;
            // Portable PDB requires the first scope to span the whole method.
            // Its empty variable run ends at the first child scope's same list index.
            symbols.AddLocalScope(method, default,
                MetadataTokens.LocalVariableHandle(symbols.GetRowCount(TableIndex.LocalVariable) + 1),
                default, 0, codeSize);
            foreach (var local in pair.Value.Locals.OrderBy(local => local.Start)
                .ThenByDescending(local => local.Scope?.End ?? codeSize))
            {
                var end = local.Scope?.End ?? codeSize;
                if (end <= local.Start) continue;
                if (end > codeSize) throw new InvalidOperationException("CIR source local range exceeds its method body");
                var variable = symbols.AddLocalVariable(LocalVariableAttributes.None, local.Slot, symbols.GetOrAddString(local.Name));
                symbols.AddLocalScope(method, default, variable, default, local.Start, end - local.Start);
            }
        }
    }

    void WriteSourceLocalIdentity(BlobBuilder identity)
    {
        foreach (var pair in _sourceLocals.OrderBy(pair => pair.Key.MetadataToken))
        {
            identity.WriteInt32(pair.Key.MetadataToken);
            identity.WriteInt32(pair.Value.Locals.Count);
            foreach (var local in pair.Value.Locals)
            {
                identity.WriteSerializedString(local.Name);
                identity.WriteInt32(local.Slot);
                identity.WriteInt32(local.Start);
                identity.WriteInt32(local.Scope?.End ?? -1);
            }
        }
    }
}
