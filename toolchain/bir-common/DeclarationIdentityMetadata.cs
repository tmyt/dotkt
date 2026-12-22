#nullable enable
using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MessagePack;

namespace DotKt.Bir;

// The owner of the serialized blob provides the module. A reference into
// that image needs just the typed token; ilemit fills it after assigning rows.
internal sealed class DefinitionOperands(IReadOnlyDictionary<string, string> keys)
{
    internal readonly ArrayBufferWriter<byte> Output = new();
    internal readonly List<(int Offset, string Key)> Fixups = new();

    internal bool TryWrite(ref MessagePackWriter writer, string id)
    {
        if (!keys.TryGetValue(id, out var key)) return false;
        writer.Write(new byte[sizeof(int)]);
        writer.Flush();
        Fixups.Add((Output.WrittenCount - sizeof(int), key));
        return true;
    }

    internal static void Write(ref MessagePackWriter writer, string id, DefinitionOperands? operands)
    {
        if (operands?.TryWrite(ref writer, id) != true) IrMessagePack.WriteString(ref writer, id);
    }

    internal static string Read(ref MessagePackReader reader, Guid module)
    {
        if (reader.NextMessagePackType != MessagePackType.Binary) return IrMessagePack.ReadString(ref reader);
        var token = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(reader.ReadBytes()!.Value.FirstSpan);
        return $"{module:N}:{token:X8}";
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
    TypeNode[]? ConstructorParameters = null)
{
    // A nested Kotlin classifier may have been moved to a different CLR
    // container. The source classifier and its authority identify the logical
    // type; the physical spelling is already on the selected CLI signature.
    internal DeclarationIdentitySignature LogicalSignature(DeclarationIdentitySignature signature)
    {
        if (Signature == null || signature.Parameters.Length != Signature.Parameters.Length) return signature;
        static TypeNode Logical(TypeNode actual, TypeNode source) =>
            actual is TypeNode.Fqn { Classifier: not null } physical &&
            source is TypeNode.Fqn { Classifier: not null } logical &&
            physical.Name != logical.Name && TypeNodeDataEquality.Equal(physical with { Name = logical.Name }, logical)
                ? source : actual;
        return signature with {
            ReturnType = Logical(signature.ReturnType, Signature.ReturnType),
            Parameters = signature.Parameters.Zip(Signature.Parameters, Logical).ToArray()
        };
    }

    internal bool Matches(DeclarationIdentitySignature signature) =>
        Signature != null && TypeNodeDataEquality.Equal(Signature.ReturnType, signature.ReturnType)
        && Same(Signature.Parameters, signature.Parameters);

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

    internal bool Matches(IReadOnlyDictionary<int, TypeNode[]> bounds) =>
        Bounds != null && Bounds.All(pair => pair.Value.Length == 0 || bounds.ContainsKey(pair.Key)) && bounds.All(pair =>
            Bounds.TryGetValue(pair.Key, out var row) && Same(row, pair.Value));

    private static bool Same(TypeNode[] a, TypeNode[] b) =>
        a.Length == b.Length && a.Zip(b, TypeNodeDataEquality.Equal).All(equal => equal);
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
        // A frame or witness already requires a signature. Only an exception
        // to the positional FIR mapping needs an additional field there.
        bool implicitSignature = value.SignatureOverrides == null && value.Projection == (FirProjection.Signature | FirProjection.DirectSlots) &&
            (value.NullableFrame != null || value.NullableWitness is { Length: > 0 });
        writer.WriteMapHeader((value.DistinctName is null ? 0 : 1) + (value.SignatureAllocated ? 1 : 0)
            + (value.ConstructorPrimary.HasValue ? 1 : 0) + (value.Signature is null || implicitSignature ? 0 : 1)
            + (value.Reified is null ? 0 : 1) + (value.NullableWitness is null ? 0 : 1)
            + (value.ReflectedWitness is null ? 0 : 1) + (value.NullableFrame is null ? 0 : 1));
        if (value.DistinctName is { } name) { writer.Write(1); IrMessagePack.WriteString(ref writer, name); }
        if (value.SignatureAllocated) { writer.Write(2); writer.Write(true); }
        if (value.ConstructorPrimary is bool primary) { writer.Write(3); writer.Write(primary); }
        if (!implicitSignature && value.Projection != FirProjection.None)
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
        else if (!implicitSignature && value.Signature is { } signature)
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
            var reader = new MessagePackReader(BirCarrier.LogicalMessagePack(codec, content, BirCarrier.BindingV1));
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
            if (signature is null && projection == FirProjection.None && (frame is not null || witness is { Length: > 0 }))
                projection = FirProjection.Signature | FirProjection.DirectSlots;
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

    internal static NullableRepresentationFrame ReadFrame(ref MessagePackReader reader, int physicalArity)
    {
        var count = reader.ReadMapHeader();
        if (count is < 5 or > 7) throw new FormatException("invalid representation frame");
        int? source = null;
        int[]? nullable = null, storage = null, nullableStorage = null, element = null, nullableElement = null, order = null;
        for (var i = 0; i < count; i++)
        {
            switch (IrMessagePack.ReadString(ref reader))
            {
                case "sourceArity" when !source.HasValue: source = reader.ReadInt32(); break;
                case "nullable" when nullable is null: nullable = ReadIndices(ref reader); break;
                case "storage" when storage is null: storage = ReadIndices(ref reader); break;
                case "nullableStorage" when nullableStorage is null: nullableStorage = ReadIndices(ref reader); break;
                case "element" when element is null: element = ReadIndices(ref reader); break;
                case "nullableElement" when nullableElement is null: nullableElement = ReadIndices(ref reader); break;
                case "order" when order is null: order = ReadIndices(ref reader); break;
                default: throw new FormatException("unknown or duplicate representation frame field");
            }
        }
        if (source is null || nullable is null || storage is null || nullableStorage is null || order is null
            || source < 0 || order.Length != physicalArity
            || source + (long)nullable.Length + storage.Length + nullableStorage.Length
                + (element?.Length ?? 0) + (nullableElement?.Length ?? 0) != physicalArity)
            throw new FormatException("Nullable representation frame disagrees with declared CLR generic arity");
        return new(source.Value, nullable, order, storage, nullableStorage, element, nullableElement);
    }

    internal static void WriteFrame(ref MessagePackWriter writer, NullableRepresentationFrame frame)
    {
        writer.WriteMapHeader(5 + (frame.ElementIndices.Count > 0 ? 1 : 0) + (frame.NullableElementIndices.Count > 0 ? 1 : 0));
        writer.Write("sourceArity"); writer.Write(frame.SourceArity);
        writer.Write("nullable"); WriteIndices(ref writer, frame.NullableIndices);
        writer.Write("storage"); WriteIndices(ref writer, frame.StorageIndices);
        writer.Write("nullableStorage"); WriteIndices(ref writer, frame.NullableStorageIndices);
        if (frame.ElementIndices.Count > 0) { writer.Write("element"); WriteIndices(ref writer, frame.ElementIndices); }
        if (frame.NullableElementIndices.Count > 0) { writer.Write("nullableElement"); WriteIndices(ref writer, frame.NullableElementIndices); }
        writer.Write("order"); WriteIndices(ref writer, frame.PhysicalOrder);
    }
}
