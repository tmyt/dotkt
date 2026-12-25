#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DotKt.Bir;

// A declaration-owned correspondence, independent of parameter names or Kotlin reified markers.
// The canonical frame is source parameters followed by their demanded representation companions.
// Each companion describes a representation of the same SOURCE argument, not a new source type parameter.
// PhysicalOrder maps physical slots
// to that canonical frame, allowing a nested CLR type to retain its complete enclosing-type prefix.
internal sealed class NullableRepresentationFrame
{
    public const string MetadataKey = "nullableFrame";
    public int SourceArity { get; }
    public IReadOnlyList<int> NullableIndices { get; }
    public IReadOnlyList<int> StorageIndices { get; }
    public IReadOnlyList<int> NullableStorageIndices { get; }
    public IReadOnlyList<int> ElementIndices { get; }
    public IReadOnlyList<int> NullableElementIndices { get; }
    public IReadOnlyList<int> NonNullElementIndices { get; }
    public IReadOnlyList<int> NonNullIndices { get; }
    public IReadOnlyList<int> PhysicalOrder { get; }
    readonly int[] _canonicalToPhysical;
    readonly Slot[] _canonical;
    public int PhysicalArity => _canonical.Length;
    public bool HasNonCanonicalOrder => PhysicalOrder.Where((slot, index) => slot != index).Any();
    public bool RequiresMetadata => PhysicalArity != SourceArity || HasNonCanonicalOrder;
    public IEnumerable<Slot> Companions => _canonical.Skip(SourceArity);

    public enum Role { Ordinary, Nullable, Storage, NullableStorage, Element, NullableElement, NonNullElement, NonNull }
    public readonly record struct Slot(int SourceIndex, Role Representation);

    public NullableRepresentationFrame(int sourceArity, IEnumerable<int> nullableIndices,
        IEnumerable<int>? physicalOrder = null, IEnumerable<int>? storageIndices = null,
        IEnumerable<int>? nullableStorageIndices = null, IEnumerable<int>? elementIndices = null,
        IEnumerable<int>? nullableElementIndices = null, IEnumerable<int>? nonNullElementIndices = null,
        IEnumerable<int>? nonNullIndices = null)
    {
        if (sourceArity < 0) throw new ArgumentException("Invalid representation source arity");
        static IReadOnlyList<int> Indices(IEnumerable<int> values, int arity)
        {
            var indices = values.ToArray();
            if (indices.Any(i => i < 0 || i >= arity)
                || !indices.SequenceEqual(indices.Distinct().OrderBy(i => i)))
                throw new ArgumentException("Invalid representation companion indices");
            return Array.AsReadOnly(indices);
        }
        SourceArity = sourceArity;
        NullableIndices = Indices(nullableIndices, sourceArity);
        StorageIndices = Indices(storageIndices ?? Array.Empty<int>(), sourceArity);
        NullableStorageIndices = Indices(nullableStorageIndices ?? Array.Empty<int>(), sourceArity);
        ElementIndices = Indices(elementIndices ?? Array.Empty<int>(), sourceArity);
        NullableElementIndices = Indices(nullableElementIndices ?? Array.Empty<int>(), sourceArity);
        NonNullElementIndices = Indices(nonNullElementIndices ?? Array.Empty<int>(), sourceArity);
        NonNullIndices = Indices(nonNullIndices ?? Array.Empty<int>(), sourceArity);
        _canonical = Enumerable.Range(0, sourceArity).Select(i => new Slot(i, Role.Ordinary))
            .Concat(NullableIndices.Select(i => new Slot(i, Role.Nullable)))
            .Concat(StorageIndices.Select(i => new Slot(i, Role.Storage)))
            .Concat(NullableStorageIndices.Select(i => new Slot(i, Role.NullableStorage)))
            .Concat(ElementIndices.Select(i => new Slot(i, Role.Element)))
            .Concat(NullableElementIndices.Select(i => new Slot(i, Role.NullableElement)))
            .Concat(NonNullElementIndices.Select(i => new Slot(i, Role.NonNullElement)))
            .Concat(NonNullIndices.Select(i => new Slot(i, Role.NonNull))).ToArray();
        var order = physicalOrder?.ToArray() ?? Enumerable.Range(0, PhysicalArity).ToArray();
        if (!order.OrderBy(i => i).SequenceEqual(Enumerable.Range(0, PhysicalArity)))
            throw new ArgumentException("Invalid nullable representation physical order");
        PhysicalOrder = Array.AsReadOnly(order);
        _canonicalToPhysical = new int[PhysicalArity];
        for (var physical = 0; physical < order.Length; physical++)
            _canonicalToPhysical[order[physical]] = physical;
    }

    public int SourcePosition(int sourceIndex) => sourceIndex >= 0 && sourceIndex < SourceArity
        ? _canonicalToPhysical[sourceIndex] : throw new ArgumentException(
            $"Source generic index {sourceIndex} does not belong to frame of arity {SourceArity}");

    public int? SourceIndex(int physicalIndex) => physicalIndex >= 0 && physicalIndex < PhysicalArity
        ? PhysicalOrder[physicalIndex] < SourceArity ? PhysicalOrder[physicalIndex] : null
        : throw new ArgumentException("Invalid physical generic index");

    public Slot PhysicalSlot(int physicalIndex) => physicalIndex >= 0 && physicalIndex < PhysicalArity
        ? _canonical[PhysicalOrder[physicalIndex]] : throw new ArgumentException("Invalid physical generic index");

    public TypeNode.Tv NullableVariable(TypeNode.Tv source) => Variable(source, Role.Nullable);

    public TypeNode.Tv Variable(TypeNode.Tv source, Role representation)
    {
        if (source.Scope is not ("type" or "method"))
            throw new ArgumentException("Invalid generic parameter scope");
        var index = Array.IndexOf(_canonical, new Slot(source.I, representation));
        if (index < 0) throw new InvalidOperationException(
            $"Representation {representation} of {source.Scope}[{source.I}] was not demanded by frame of source arity {SourceArity}");
        // Applying an outer nullable role to a qualified argument is still nullable.
        return source with {
            I = _canonicalToPhysical[index],
            DefinitelyNotNull = IsNullable(representation) ? null : source.DefinitelyNotNull,
        };
    }

    static bool IsNullable(Role role) => role is Role.Nullable or Role.NullableStorage or Role.NullableElement;
    internal static bool IsElement(Role? role) => role is Role.Element or Role.NullableElement or Role.NonNullElement;

    // All mappings receive the SOURCE argument. Applying a companion mapping to an already-erased argument
    // would lose precisely the distinction this frame exists to preserve.
    public TypeNode[] Close(IReadOnlyList<TypeNode> sourceArguments,
        Func<TypeNode, TypeNode> ordinary, Func<TypeNode, TypeNode> nullable,
        Func<TypeNode, TypeNode>? storage = null, Func<TypeNode, TypeNode>? nullableStorage = null,
        Func<TypeNode, TypeNode>? element = null, Func<TypeNode, TypeNode>? nullableElement = null,
        Func<TypeNode, TypeNode>? nonNullElement = null, Func<TypeNode, TypeNode>? nonNull = null)
    {
        if (StorageIndices.Count != 0 && storage == null || NullableStorageIndices.Count != 0 && nullableStorage == null)
            throw new ArgumentException("Missing demanded storage representation mapping");
        return Close(sourceArguments, (slot, argument) => (slot.Representation switch {
            Role.Ordinary => ordinary,
            Role.Nullable => nullable,
            Role.Storage => storage!,
            Role.NullableStorage => nullableStorage!,
            Role.Element => element ?? throw new InvalidOperationException("Missing element representation"),
            Role.NullableElement => nullableElement ?? throw new InvalidOperationException("Missing nullable element representation"),
            Role.NonNullElement => nonNullElement ?? throw new InvalidOperationException("Missing non-null element representation"),
            Role.NonNull => nonNull ?? throw new InvalidOperationException("Missing non-null representation"),
            _ => throw new InvalidOperationException("Invalid representation role"),
        })(argument));
    }

    internal TypeNode[] Close(IReadOnlyList<TypeNode> sourceArguments, Func<Slot, TypeNode, TypeNode> apply)
    {
        if (sourceArguments.Count != SourceArity)
            throw new ArgumentException("Source generic arity does not match nullable representation frame");
        var canonical = _canonical.Select(slot => apply(slot, sourceArguments[slot.SourceIndex])).ToArray();
        return PhysicalOrder.Select(index => canonical[index]).ToArray();
    }

    public NullableRepresentationFrame WithEnclosingPrefix(NullableRepresentationFrame enclosing, int sourceOffset)
    {
        if (sourceOffset < 0 || sourceOffset + enclosing.SourceArity > SourceArity)
            throw new ArgumentException("Enclosing source frame does not fit the captured frame");
        var prefix = enclosing.PhysicalOrder.Select(index => {
            var slot = enclosing._canonical[index];
            var target = Array.IndexOf(_canonical, new Slot(sourceOffset + slot.SourceIndex, slot.Representation));
            return target >= 0 ? target : throw new ArgumentException("Missing enclosing representation companion");
        }).ToArray();
        var captured = prefix.ToHashSet();
        return new NullableRepresentationFrame(SourceArity, NullableIndices,
            prefix.Concat(PhysicalOrder.Where(index => !captured.Contains(index))), StorageIndices, NullableStorageIndices,
            ElementIndices, NullableElementIndices, NonNullElementIndices, NonNullIndices);
    }

    // Compose independent declaration frames without changing either emitted physical parameter vector.
    public NullableRepresentationFrame Concat(NullableRepresentationFrame following)
    {
        int[] Join(IReadOnlyList<int> first, IReadOnlyList<int> second) =>
            first.Concat(second.Select(index => SourceArity + index)).ToArray();
        var combined = new NullableRepresentationFrame(SourceArity + following.SourceArity,
            Join(NullableIndices, following.NullableIndices),
            storageIndices: Join(StorageIndices, following.StorageIndices),
            nullableStorageIndices: Join(NullableStorageIndices, following.NullableStorageIndices),
            elementIndices: Join(ElementIndices, following.ElementIndices), nullableElementIndices: Join(NullableElementIndices, following.NullableElementIndices),
            nonNullElementIndices: Join(NonNullElementIndices, following.NonNullElementIndices), nonNullIndices: Join(NonNullIndices, following.NonNullIndices));
        IEnumerable<int> Rebase(NullableRepresentationFrame frame, int offset) =>
            frame.PhysicalOrder.Select(index => frame._canonical[index])
                .Select(slot => Array.IndexOf(combined._canonical, new Slot(offset + slot.SourceIndex, slot.Representation)));
        return new NullableRepresentationFrame(combined.SourceArity, combined.NullableIndices,
            Rebase(this, 0).Concat(Rebase(following, SourceArity)), combined.StorageIndices, combined.NullableStorageIndices,
            combined.ElementIndices, combined.NullableElementIndices, combined.NonNullElementIndices, combined.NonNullIndices);
    }

    public NullableRepresentationFrame RetainSources(IReadOnlyList<int> retained)
    {
        if (retained.Any(index => index < 0 || index >= SourceArity) || retained.Distinct().Count() != retained.Count)
            throw new ArgumentException("Invalid retained source indices");
        var renumber = retained.Select((source, index) => (source, index)).ToDictionary(pair => pair.source, pair => pair.index);
        int[] Remap(IReadOnlyList<int> indices) => indices.Where(renumber.ContainsKey)
            .Select(index => renumber[index]).OrderBy(index => index).ToArray();
        var result = new NullableRepresentationFrame(retained.Count, Remap(NullableIndices),
            storageIndices: Remap(StorageIndices), nullableStorageIndices: Remap(NullableStorageIndices),
            elementIndices: Remap(ElementIndices), nullableElementIndices: Remap(NullableElementIndices),
            nonNullElementIndices: Remap(NonNullElementIndices), nonNullIndices: Remap(NonNullIndices));
        var order = PhysicalOrder.Select(index => _canonical[index]).Where(slot => renumber.ContainsKey(slot.SourceIndex))
            .Select(slot => Array.IndexOf(result._canonical, new Slot(renumber[slot.SourceIndex], slot.Representation)));
        return new NullableRepresentationFrame(result.SourceArity, result.NullableIndices, order,
            result.StorageIndices, result.NullableStorageIndices, result.ElementIndices, result.NullableElementIndices,
            result.NonNullElementIndices, result.NonNullIndices);
    }

    // An application can enumerate source arguments differently from its declaration's TVs.
    // Preserve each representation's source identity while independently choosing the output slot order.
    public NullableRepresentationFrame ForApplication(IReadOnlyList<int> applicationSources,
        IReadOnlyList<int> applicationPhysicalSlots)
    {
        if (!applicationSources.OrderBy(index => index).SequenceEqual(Enumerable.Range(0, SourceArity))
            || !applicationPhysicalSlots.OrderBy(index => index).SequenceEqual(Enumerable.Range(0, PhysicalArity)))
            throw new ArgumentException("Invalid application frame permutation");
        var declarationToApplication = new int[SourceArity];
        for (var index = 0; index < SourceArity; index++)
            declarationToApplication[applicationSources[index]] = index;
        int[] Remap(IReadOnlyList<int> indices) => indices.Select(index => declarationToApplication[index])
            .OrderBy(index => index).ToArray();
        var canonical = new NullableRepresentationFrame(SourceArity, Remap(NullableIndices),
            storageIndices: Remap(StorageIndices), nullableStorageIndices: Remap(NullableStorageIndices),
            elementIndices: Remap(ElementIndices), nullableElementIndices: Remap(NullableElementIndices),
            nonNullElementIndices: Remap(NonNullElementIndices), nonNullIndices: Remap(NonNullIndices));
        var order = applicationPhysicalSlots.Select(physical => {
            var slot = PhysicalSlot(physical);
            return canonical.Variable(new TypeNode.Tv("type", declarationToApplication[slot.SourceIndex]),
                slot.Representation).I;
        }).ToArray();
        return new NullableRepresentationFrame(SourceArity, canonical.NullableIndices, order,
            canonical.StorageIndices, canonical.NullableStorageIndices, canonical.ElementIndices, canonical.NullableElementIndices,
            canonical.NonNullElementIndices, canonical.NonNullIndices);
    }

    public TypeNode SemanticVariable(TypeNode.Tv physical)
    {
        if (physical.Scope is not ("type" or "method") || physical.I < 0 || physical.I >= PhysicalArity)
            throw new ArgumentException("Physical generic variable does not match nullable representation frame");
        var slot = PhysicalSlot(physical.I);
        var source = physical with { I = slot.SourceIndex };
        if (slot.Representation is Role.NonNullElement or Role.NonNull) return source with { DefinitelyNotNull = true };
        return IsNullable(slot.Representation) && physical.DefinitelyNotNull != true ? new TypeNode.Nullable(source) : source;
    }

    // Drops only the frame's added arguments. The retained physical arguments still require the ordinary
    // Kotlin metadata projection; this operation cannot recover source types erased by another representation.
    public TypeNode[] OrdinaryArguments(IReadOnlyList<TypeNode> physicalArguments)
    {
        if (physicalArguments.Count != PhysicalArity)
            throw new ArgumentException("Physical generic arity does not match nullable representation frame");
        return Enumerable.Range(0, SourceArity).Select(index => physicalArguments[SourcePosition(index)]).ToArray();
    }

    public void WriteJson(Utf8JsonWriter writer)
    {
        writer.WriteStartObject();
        writer.WriteNumber("sourceArity", SourceArity);
        void Indices(string name, IReadOnlyList<int> values)
        {
            writer.WriteStartArray(name);
            foreach (var value in values) writer.WriteNumberValue(value);
            writer.WriteEndArray();
        }
        Indices("nullable", NullableIndices);
        Indices("storage", StorageIndices);
        Indices("nullableStorage", NullableStorageIndices);
        if (ElementIndices.Count != 0) Indices("element", ElementIndices);
        if (NullableElementIndices.Count != 0) Indices("nullableElement", NullableElementIndices);
        if (NonNullElementIndices.Count != 0) Indices("nonNullElement", NonNullElementIndices);
        if (NonNullIndices.Count != 0) Indices("nonNull", NonNullIndices);
        Indices("order", PhysicalOrder);
        writer.WriteEndObject();
    }

    public static NullableRepresentationFrame ReadJson(ref Utf8JsonReader reader)
    {
        if (reader.TokenType != JsonTokenType.StartObject) throw new FormatException();
        int? arity = null;
        int[]? nullable = null, storage = null, nullableStorage = null, order = null, element = null, nullableElement = null, nonNullElement = null, nonNull = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        static int[] Indices(ref Utf8JsonReader input)
        {
            if (input.TokenType != JsonTokenType.StartArray) throw new FormatException();
            var values = new List<int>();
            while (input.Read() && input.TokenType != JsonTokenType.EndArray) values.Add(input.GetInt32());
            if (input.TokenType != JsonTokenType.EndArray) throw new FormatException();
            return values.ToArray();
        }
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            if (reader.TokenType != JsonTokenType.PropertyName) throw new FormatException();
            var name = reader.GetString()!;
            if (!seen.Add(name) || !reader.Read()) throw new FormatException();
            switch (name)
            {
                case "sourceArity": arity = reader.GetInt32(); break;
                case "nullable": nullable = Indices(ref reader); break;
                case "storage": storage = Indices(ref reader); break;
                case "nullableStorage": nullableStorage = Indices(ref reader); break;
                case "element": element = Indices(ref reader); break;
                case "nullableElement": nullableElement = Indices(ref reader); break;
                case "nonNullElement": nonNullElement = Indices(ref reader); break;
                case "nonNull": nonNull = Indices(ref reader); break;
                case "order": order = Indices(ref reader); break;
                default: throw new FormatException();
            }
        }
        if (reader.TokenType != JsonTokenType.EndObject || arity == null || nullable == null
            || storage == null || nullableStorage == null || order == null) throw new FormatException();
        return new NullableRepresentationFrame(arity.Value, nullable, order, storage, nullableStorage, element, nullableElement, nonNullElement, nonNull);
    }

    public JsonObject ToJson()
    {
        var result = new JsonObject {
            ["sourceArity"] = SourceArity,
            ["nullable"] = new JsonArray(NullableIndices.Select(i => (JsonNode)JsonValue.Create(i)!).ToArray()),
            ["storage"] = new JsonArray(StorageIndices.Select(i => (JsonNode)JsonValue.Create(i)!).ToArray()),
            ["nullableStorage"] = new JsonArray(NullableStorageIndices.Select(i => (JsonNode)JsonValue.Create(i)!).ToArray()),
            ["order"] = new JsonArray(PhysicalOrder.Select(i => (JsonNode)JsonValue.Create(i)!).ToArray()),
        };
        if (ElementIndices.Count != 0) result["element"] = new JsonArray(ElementIndices.Select(i => (JsonNode)JsonValue.Create(i)!).ToArray());
        if (NullableElementIndices.Count != 0) result["nullableElement"] = new JsonArray(NullableElementIndices.Select(i => (JsonNode)JsonValue.Create(i)!).ToArray());
        if (NonNullElementIndices.Count != 0) result["nonNullElement"] = new JsonArray(NonNullElementIndices.Select(i => (JsonNode)JsonValue.Create(i)!).ToArray());
        if (NonNullIndices.Count != 0) result["nonNull"] = new JsonArray(NonNullIndices.Select(i => (JsonNode)JsonValue.Create(i)!).ToArray());
        return result;
    }

    public string FrozenText
    {
        get
        {
            using var content = new MemoryStream();
            using (var writer = new Utf8JsonWriter(content)) WriteJson(writer);
            return Encoding.UTF8.GetString(content.ToArray());
        }
    }

    public static NullableRepresentationFrame ReadFrozenText(string text)
    {
        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(text));
        if (!reader.Read()) throw new FormatException();
        var frame = ReadJson(ref reader);
        if (reader.Read()) throw new FormatException();
        return frame;
    }

    public static NullableRepresentationFrame Read(ref Utf8JsonReader reader) => ReadFrozenText(reader.GetString()!);
    public static void Write(Utf8JsonWriter writer, NullableRepresentationFrame value) => writer.WriteStringValue(value.FrozenText);
    public static JsonNode ToDom(NullableRepresentationFrame value) => JsonValue.Create(value.FrozenText)!;

    public static NullableRepresentationFrame Read(JsonNode node)
    {
        if (node is not JsonObject obj || obj.Count != 5 + (obj.ContainsKey("element") ? 1 : 0) + (obj.ContainsKey("nullableElement") ? 1 : 0)
            + (obj.ContainsKey("nonNullElement") ? 1 : 0)
            + (obj.ContainsKey("nonNull") ? 1 : 0)
            || obj["sourceArity"] is not JsonValue arityNode || !arityNode.TryGetValue<int>(out var arity)
            || obj["nullable"] is not JsonArray indices || obj["order"] is not JsonArray order
            || obj["storage"] is not JsonArray storage || obj["nullableStorage"] is not JsonArray nullableStorage)
            throw new ArgumentException("Malformed nullable representation frame");
        static IEnumerable<int> ReadIndices(JsonArray items) => items.Select(item =>
            item is JsonValue value && value.TryGetValue<int>(out var index) ? index
                : throw new ArgumentException("Malformed representation index"));
        return new NullableRepresentationFrame(arity, ReadIndices(indices), ReadIndices(order),
            ReadIndices(storage), ReadIndices(nullableStorage),
            obj.ContainsKey("element") ? ReadIndices(obj["element"]!.AsArray()) : null,
            obj.ContainsKey("nullableElement") ? ReadIndices(obj["nullableElement"]!.AsArray()) : null,
            obj.ContainsKey("nonNullElement") ? ReadIndices(obj["nonNullElement"]!.AsArray()) : null,
            obj.ContainsKey("nonNull") ? ReadIndices(obj["nonNull"]!.AsArray()) : null);
    }
}
