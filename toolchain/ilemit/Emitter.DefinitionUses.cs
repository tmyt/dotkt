using System.Reflection;
using System.Reflection.Emit;

sealed partial class Emitter
{
    Action<IReadOnlyList<IlEmitDefinitionUse>> _implementationUses;
    readonly List<(MethodBase Body, MemberInfo Definition, short OpCode, int Offset)> _definitionUses = [];

    // Observe the definition already linked for a real instruction. Closed
    // generic views keep their exact declaration; never look up members here.
    void TrackDefinitionUse(MemberInfo member, ILGenerator il, OpCode opcode, int start)
    {
        if (_implementationUses == null || il.ILOffset == start) return;
        var definition = member switch
        {
            SignatureMethod method => method.Declaration,
            SignatureConstructor constructor => constructor.Declaration,
            SignatureField field => field.Declaration,
            _ => member,
        };
        if (definition is MethodBuilder or ConstructorBuilder or FieldBuilder)
            _definitionUses.Add((il == _il ? _sourceMethod : null, definition, opcode.Value, start));
    }

    // Persisted builders receive their final tokens during GenerateMetadata.
    void ReportDefinitionUses() => _implementationUses?.Invoke(_definitionUses.Select(use =>
        new IlEmitDefinitionUse(use.Body?.MetadataToken ?? 0, use.Definition.MetadataToken,
            use.OpCode, use.Offset)).ToArray());
}
