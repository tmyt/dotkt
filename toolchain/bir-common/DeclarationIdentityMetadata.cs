#nullable enable
using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MessagePack;

namespace DotKt.Bir;

// Keep portable stdlib keys and external MemberRefs until the consumer selects
// its reference graph. Cached module facts do not own those selections.
// A local row can already be identified by the module that owns the blob.
internal readonly record struct DefinitionOperand
{
    internal string? Identity { get; }
    internal StdlibDefinitionKey? StdlibKey { get; }
    internal (Guid Image, int Token)? MemberReference { get; }

    internal DefinitionOperand(string identity) => Identity = identity;
    internal DefinitionOperand(StdlibDefinitionKey key) => StdlibKey = key;
    internal DefinitionOperand(Guid image, int token) => MemberReference = (image, token);
}

// The owner of the serialized blob provides the module. A reference into
// that image needs just the typed token; ilemit fills it after assigning rows.
internal sealed class DefinitionOperands(IReadOnlyDictionary<string, string> keys,
    Func<string, StdlibDefinitionKey?>? selectStdlib = null, Func<string, string?>? selectExternal = null)
{
    internal readonly ArrayBufferWriter<byte> Output = new();
    internal readonly List<(int Offset, string Key)> Fixups = new();
    readonly Func<string, StdlibDefinitionKey?>? _selectStdlib = selectStdlib;
    readonly Func<string, string?>? _selectExternal = selectExternal;

    internal bool TryWrite(ref MessagePackWriter writer, string id)
    {
        if (!keys.TryGetValue(id, out var key)) return false;
        WriteToken(ref writer, key);
        return true;
    }

    void WriteToken(ref MessagePackWriter writer, string key)
    {
        writer.Write(new byte[sizeof(int)]);
        writer.Flush();
        Fixups.Add((Output.WrittenCount - sizeof(int), key));
    }

    internal static void Write(ref MessagePackWriter writer, string id, DefinitionOperands? operands)
    {
        if (operands?.TryWrite(ref writer, id) != true) IrMessagePack.WriteString(ref writer, id);
    }

    internal static string Read(ref MessagePackReader reader, Guid module)
    {
        if (reader.NextMessagePackType != MessagePackType.Binary) return IrMessagePack.ReadString(ref reader);
        var token = BinaryPrimitives.ReadInt32LittleEndian(reader.ReadBytes()!.Value.FirstSpan);
        return $"{module:N}:{token:X8}";
    }

    internal static void WriteSelected(ref MessagePackWriter writer, DefinitionOperand operand, DefinitionOperands? operands)
    {
        var key = operand.StdlibKey;
        if (operand.Identity is { } identity)
        {
            if (operands?.TryWrite(ref writer, identity) == true) return;
            key = operands?._selectStdlib?.Invoke(identity);
            if (key == null)
            {
                if (operands?._selectExternal?.Invoke(identity) is { } reference)
                    operands.WriteToken(ref writer, reference);
                else
                    IrMessagePack.WriteString(ref writer, identity);
                return;
            }
        }
        Span<byte> digest = stackalloc byte[StdlibDefinitionKey.Size];
        key!.Value.WriteBytes(digest);
        writer.Write(digest);
    }

    internal static DefinitionOperand ReadSelected(ref MessagePackReader reader, Guid? module)
    {
        if (reader.NextMessagePackType != MessagePackType.Binary) return new(IrMessagePack.ReadString(ref reader));
        var bytes = reader.ReadBytes()!.Value;
        if (bytes.Length != sizeof(int) && bytes.Length != StdlibDefinitionKey.Size)
            throw new InvalidDataException("Invalid selected definition operand");
        Span<byte> payload = stackalloc byte[StdlibDefinitionKey.Size];
        bytes.CopyTo(payload);
        if (bytes.Length != sizeof(int)) return new(StdlibDefinitionKey.FromBytes(payload));
        var token = BinaryPrimitives.ReadInt32LittleEndian(payload);
        return System.Reflection.Metadata.Ecma335.MetadataTokens.EntityHandle(token).Kind
            == System.Reflection.Metadata.HandleKind.MemberReference
            ? new(module!.Value, token) : new($"{module!.Value:N}:{token:X8}");
    }
}

[Flags]
internal enum FirProjection { None = 0, Signature = 1, DirectSlots = 2 }

internal sealed record DeclarationIdentityMetadata(
    string Id,
    string? DistinctName = null,
    bool SignatureAllocated = false,
    bool? ConstructorPrimary = null,
    DeclarationIdentitySignature? Signature = null,
    int[]? Reified = null,
    int[]? NullableWitness = null,
    int[]? ReflectedWitness = null,
    NullableRepresentationFrame? NullableFrame = null,
    bool PhysicalOnly = false, FirProjection Projection = FirProjection.None,
    IReadOnlyDictionary<int, TypeNode>? SignatureOverrides = null);

internal sealed record FirMethodTypes(DeclarationIdentitySignature? Signature, IReadOnlyDictionary<int, TypeNode[]>? Bounds,
    TypeNode[]? ParameterSlots = null, TypeNode? SuspendResult = null, string? Visibility = null,
    string? Name = null, string? AccessorKind = null, TypeNode.Fqn? CompanionReceiver = null, int Modality = 0,
    IReadOnlyDictionary<int, int>? FunctionContexts = null)
{
    // The explicit Event association, not the accessor name, identifies the
    // property. Add/remove take its handler. Raise is a separate signature.
    internal FirMethodTypes EventAccessor(bool handler) =>
        new(null, null, handler && Signature?.ReturnType is TypeNode.Fqn { Args: [var type] } ? [type] : null,
            Visibility: Visibility);

    // The KLIB type annotation describes the leading operands of a function
    // value. It is independent of the enclosing callable's parameter roles.
    internal int ContextCount(int sequence) => FunctionContexts?.GetValueOrDefault(sequence) ?? 0;

    internal bool HasSameSlots(DeclarationIdentitySignature signature) =>
        Signature != null && TypeNodeDataEquality.Equal(Signature.ReturnType, signature.ReturnType)
        && Signature.Parameters.Length == signature.Parameters.Length
        && Signature.Parameters.Zip(signature.Parameters, TypeNodeDataEquality.Equal).All(equal => equal);

    // Positions are in the selected declaration, not the expanded CLI frame.
    // 0 denotes its result; parameters start at 1.
    internal DeclarationIdentityMetadata Project(DeclarationIdentityMetadata callable)
    {
        if (Signature == null || callable.Signature is not { } actual ||
            actual.Parameters.Length != Signature.Parameters.Length) return callable;
        Dictionary<int, TypeNode>? changes = null;
        if (!TypeNodeDataEquality.Equal(actual.ReturnType, Signature.ReturnType))
            (changes ??= new()).Add(0, actual.ReturnType);
        for (int i = 0; i < actual.Parameters.Length; ++i)
            if (!TypeNodeDataEquality.Equal(actual.Parameters[i], Signature.Parameters[i]))
                (changes ??= new()).Add(i + 1, actual.Parameters[i]);
        if (changes?.Count == actual.Parameters.Length + 1) return callable;
        return callable with {
            Projection = actual.DirectSlots ? FirProjection.Signature | FirProjection.DirectSlots : FirProjection.Signature,
            SignatureOverrides = changes
        };
    }

    internal DeclarationIdentitySignature Resolve(DeclarationIdentityMetadata selected)
    {
        var source = Signature! with { DirectSlots = selected.Projection.HasFlag(FirProjection.DirectSlots) };
        if (selected.SignatureOverrides is not { } changes) return source;
        return source with {
            ReturnType = changes.GetValueOrDefault(0, source.ReturnType),
            Parameters = source.Parameters.Select((p, i) => changes.GetValueOrDefault(i + 1, p)).ToArray()
        };
    }
}

internal sealed record DeclarationIdentitySignature(TypeNode[] Parameters, TypeNode ReturnType, bool DirectSlots = false)
{
    internal TypeNode? DirectSlot(int sequence) => !DirectSlots ? null : sequence == 0 ? ReturnType
        : sequence <= Parameters.Length ? Parameters[sequence - 1] : null;
}

internal static class DeclarationIdentityCodec
{
    internal const string PhysicalOnlySuffix = "|clr-physical-only";
    internal static string PhysicalOnlyId(string declarationId, string role) =>
        declarationId + PhysicalOnlySuffix + "|" + role;

    internal static string EventAccessorId(string declarationId, string role) =>
        PhysicalOnlyId(declarationId, "event-" + role);


    internal static byte[] Encode(DeclarationIdentityMetadata value) => BirCarrier.EncodeMetadata(value, WriteFacts);

    internal static void WriteFacts(ref MessagePackWriter writer, DeclarationIdentityMetadata value)
    {
        // Frame expansion and the relation to the FIR signature are independent.
        writer.WriteMapHeader((value.DistinctName is null ? 0 : 1) + (value.SignatureAllocated ? 1 : 0)
            + (value.ConstructorPrimary.HasValue ? 1 : 0) + (value.Signature != null || value.Projection != FirProjection.None ? 1 : 0)
            + (value.Reified is null ? 0 : 1) + (value.NullableWitness is null ? 0 : 1)
            + (value.ReflectedWitness is null ? 0 : 1) + (value.NullableFrame is null ? 0 : 1));
        if (value.DistinctName is { } name) { writer.Write(1); IrMessagePack.WriteString(ref writer, name); }
        if (value.SignatureAllocated) { writer.Write(2); writer.Write(true); }
        if (value.ConstructorPrimary is bool primary) { writer.Write(3); writer.Write(primary); }
        if (value.Projection != FirProjection.None)
        {
            writer.Write(4);
            if (value.SignatureOverrides != null) writer.WriteArrayHeader(2);
            writer.Write((int)value.Projection);
            if (value.SignatureOverrides is { } changes)
            {
                writer.WriteMapHeader(changes.Count);
                foreach (var (index, type) in changes)
                {
                    writer.Write(index);
                    TypeNodeMessagePack.Write(ref writer, type);
                }
            }
        }
        else if (value.Signature is { } signature)
        {
            writer.Write(4);
            writer.WriteMapHeader(2);
            writer.Write(signature.DirectSlots ? "slots" : "params");
            writer.WriteArrayHeader(signature.Parameters.Length);
            foreach (var parameter in signature.Parameters) TypeNodeMessagePack.Write(ref writer, parameter);
            writer.Write("ret");
            TypeNodeMessagePack.Write(ref writer, signature.ReturnType);
        }
        if (value.Reified is { } reified) { writer.Write(5); WriteIndices(ref writer, reified); }
        if (value.NullableWitness is { } witness) { writer.Write(6); WriteIndices(ref writer, witness); }
        if (value.ReflectedWitness is { } reflected) { writer.Write(7); WriteIndices(ref writer, reflected); }
        if (value.NullableFrame is { } frame) { writer.Write(8); WriteFrame(ref writer, frame); }
    }

    internal static DeclarationIdentityMetadata Decode(string codec, byte[] content, int physicalArity, bool constructor, string selected = "")
    {
        try
        {
            var reader = new MessagePackReader(BirCarrier.LogicalMessagePack(codec, content, BirCarrier.DotKtAbiV1));
            var count = reader.ReadMapHeader();
            if (count > 8) throw new FormatException("invalid field count");
            string? name = null;
            var projection = FirProjection.None;
            Dictionary<int, TypeNode>? changes = null;
            bool allocated = false;
            bool? primary = null;
            DeclarationIdentitySignature? signature = null;
            int[]? reified = null, witness = null, reflected = null;
            NullableRepresentationFrame? frame = null;
            var seen = 0;
            for (var i = 0; i < count; i++)
            {
                var key = reader.ReadInt32();
                if (key is < 1 or > 8 || (seen & (1 << key)) != 0)
                    throw new FormatException("unknown or duplicate field");
                seen |= 1 << key;
                switch (key)
                {
                    case 1: name = NonemptyString(ref reader); break;
                    case 2: if (!(allocated = reader.ReadBoolean())) throw new FormatException("allocation must be true"); break;
                    case 3: primary = reader.ReadBoolean(); break;
                    case 4:
                        if (reader.NextMessagePackType == MessagePackType.Array)
                        {
                            reader.ReadArrayHeader();
                            projection = (FirProjection)reader.ReadInt32();
                            changes = new();
                            for (int n = reader.ReadMapHeader(); n > 0; --n)
                                changes.Add(reader.ReadInt32(), TypeNodeMessagePack.Read(ref reader));
                        }
                        else if (reader.NextMessagePackType == MessagePackType.Integer)
                            projection = (FirProjection)reader.ReadInt32();
                        else signature = ReadSignature(ref reader);
                        break;
                    case 5: reified = ReadIndices(ref reader); break;
                    case 6: witness = ReadIndices(ref reader); break;
                    case 7: reflected = ReadIndices(ref reader); break;
                    case 8: frame = ReadFrame(ref reader, physicalArity); break;
                }
            }
            if (!reader.End) throw new FormatException("trailing data");
            if (primary.HasValue && !constructor || constructor && frame is not null)
                throw new FormatException("constructor facts used on the wrong declaration");
            var sourceArity = frame?.SourceArity ?? physicalArity;
            CheckIndices(reified, sourceArity);
            CheckIndices(witness, sourceArity);
            CheckIndices(reflected, sourceArity);
            if (reflected is { Length: > 0 } && (witness is null || reflected.Except(witness).Any()))
                throw new FormatException("reflected type witness has no method argument");
            if (signature is { } semantic)
            {
                CheckSignatureVariables(semantic.ReturnType, sourceArity);
                foreach (var parameter in semantic.Parameters) CheckSignatureVariables(parameter, sourceArity);
            }
            return new(selected, name, allocated, primary, signature, reified, witness, reflected, frame,
                Projection: projection, SignatureOverrides: changes);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or InvalidOperationException
            or OverflowException or NotSupportedException or EndOfStreamException or MessagePackSerializationException)
        {
            throw new InvalidDataException("malformed callable binding: " + ex.Message, ex);
        }
    }

    private static string NonemptyString(ref MessagePackReader reader) =>
        IrMessagePack.ReadString(ref reader) is { Length: > 0 } value ? value : throw new FormatException("empty text");

    private static DeclarationIdentitySignature ReadSignature(ref MessagePackReader reader)
    {
        if (reader.ReadMapHeader() != 2) throw new FormatException("invalid semantic signature");
        TypeNode[]? parameters = null;
        TypeNode? result = null;
        var direct = false;
        for (var i = 0; i < 2; i++)
        {
            var key = IrMessagePack.ReadString(ref reader);
            switch (key)
            {
                case "slots" or "params" when parameters is null:
                    direct = key == "slots";
                    parameters = new TypeNode[ReadArrayCount(ref reader)];
                    for (var j = 0; j < parameters.Length; j++) parameters[j] = TypeNodeMessagePack.Read(ref reader);
                    break;
                case "ret" when result is null:
                    result = TypeNodeMessagePack.Read(ref reader);
                    break;
                default: throw new FormatException("invalid semantic signature field");
            }
        }
        return new(parameters!, result!, direct);
    }

    private static int ReadArrayCount(ref MessagePackReader reader)
    {
        var count = reader.ReadArrayHeader();
        if (count > reader.Sequence.Length - reader.Consumed) throw new FormatException("invalid array length");
        return count;
    }

    internal static int[] ReadIndices(ref MessagePackReader reader)
    {
        var result = new int[ReadArrayCount(ref reader)];
        for (var i = 0; i < result.Length; i++) result[i] = reader.ReadInt32();
        return result;
    }

    internal static void WriteIndices(ref MessagePackWriter writer, IReadOnlyList<int> values)
    {
        writer.WriteArrayHeader(values.Count);
        foreach (var value in values) writer.Write(value);
    }

    private static void CheckIndices(int[]? values, int arity)
    {
        if (values is not null && (values.Any(i => i < 0 || i >= arity) || values.Distinct().Count() != values.Length))
            throw new FormatException("invalid source parameter index");
    }

    internal static void CheckSignatureVariables(TypeNode? type, int? arity, int? ownerArity = null)
    {
        switch (type)
        {
            case TypeNode.Tv { Scope: "method" } variable when arity is int method && (uint)variable.I >= (uint)method:
                throw new FormatException("semantic signature uses a variable outside the source method frame");
            case TypeNode.Tv { Scope: "type" } variable when ownerArity is int owner && (uint)variable.I >= (uint)owner:
                throw new FormatException("semantic signature uses a variable outside the declaring type frame");
            case TypeNode.Fqn { Args: { } arguments }:
                foreach (var argument in arguments) CheckSignatureVariables(argument, arity, ownerArity);
                break;
            case TypeNode.Fn function:
                CheckSignatureVariables(function.Ret, arity, ownerArity);
                CheckSignatureVariables(function.Recv, arity, ownerArity);
                foreach (var parameter in function.Params) CheckSignatureVariables(parameter, arity, ownerArity);
                if (function.Ctx is { } contexts)
                    foreach (var context in contexts) CheckSignatureVariables(context, arity, ownerArity);
                break;
            case TypeNode.FnPtr pointer:
                // A generic pointer signature has its own method binder.
                var pointerArity = pointer.GenericArity > 0 ? pointer.GenericArity : arity;
                CheckSignatureVariables(pointer.Ret, pointerArity, ownerArity);
                foreach (var parameter in pointer.Params) CheckSignatureVariables(parameter, pointerArity, ownerArity);
                break;
            case TypeNode.Mod modifier:
                CheckSignatureVariables(modifier.M, arity, ownerArity);
                CheckSignatureVariables(modifier.Of, arity, ownerArity);
                break;
            case TypeNode.Array array: CheckSignatureVariables(array.Elem, arity, ownerArity); break;
            case TypeNode.ByRef reference: CheckSignatureVariables(reference.Of, arity, ownerArity); break;
            case TypeNode.Ptr pointer: CheckSignatureVariables(pointer.Of, arity, ownerArity); break;
            case TypeNode.Nullable nullable: CheckSignatureVariables(nullable.Of, arity, ownerArity); break;
            case TypeNode.Oblivious oblivious: CheckSignatureVariables(oblivious.Of, arity, ownerArity); break;
            case TypeNode.Projection projection: CheckSignatureVariables(projection.Of, arity, ownerArity); break;
        }
    }

    // A frame only records companions and a non-canonical permutation. The
    // selected TypeDef/MethodDef already supplies the total number of slots.
    internal static NullableRepresentationFrame ReadFrame(ref MessagePackReader reader, int physicalArity)
    {
        var count = reader.ReadMapHeader();
        var source = physicalArity;
        int[]? order = null;
        int[]?[] companions = new int[8][];
        for (var i = 0; i < count; i++)
        {
            var role = reader.ReadInt32();
            if (role == 0 && order is null) order = ReadIndices(ref reader);
            else if (role > 0 && role < companions.Length && companions[role] is null)
            {
                var indices = companions[role] = ReadIndices(ref reader);
                source -= indices.Length;
            }
            else throw new FormatException("unknown or duplicate representation frame field");
        }
        return new(source, companions[1] ?? [], order, companions[2], companions[3], companions[4], companions[5], companions[6], companions[7]);
    }

    internal static void WriteFrame(ref MessagePackWriter writer, NullableRepresentationFrame frame)
    {
        IReadOnlyList<int>[] fields = [
            frame.HasNonCanonicalOrder ? frame.PhysicalOrder : [],
            frame.NullableIndices, frame.StorageIndices, frame.NullableStorageIndices,
            frame.ElementIndices, frame.NullableElementIndices, frame.NonNullElementIndices, frame.NonNullIndices
        ];
        writer.WriteMapHeader(fields.Count(indices => indices.Count != 0));
        for (var i = 0; i < fields.Length; i++)
        {
            if (fields[i].Count == 0) continue;
            writer.Write(i);
            WriteIndices(ref writer, fields[i]);
        }
    }
}
