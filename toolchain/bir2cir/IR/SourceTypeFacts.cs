using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DotKt.Bir;
using DotKt.Bir.Lowering;

// Declaration-owned source types, before physical representation changes them.
// Text is emitted only at the frozen metadata leaf's codec boundary.
sealed class SourceTypeFacts
{
    enum Part { Base, Interfaces, Bounds, NullableFrame, Variances }
    readonly Part[] order;
    readonly IReadOnlyList<int> interfaceRows;
    internal static readonly SourceTypeFacts Empty = new(null, null, new Dictionary<int, TypeNode[]>(), Array.Empty<Part>());
    internal TypeNode Base { get; }
    internal IReadOnlyList<TypeNode> Interfaces { get; }
    internal IReadOnlyDictionary<int, TypeNode[]> Bounds { get; }
    internal NullableRepresentationFrame NullableFrame { get; }
    internal IReadOnlyDictionary<int, string> Variances { get; }
    internal bool IsBoundsOnly => order.Length == 1 && order[0] == Part.Bounds;
    internal bool IsEmpty => order.Length == 0;

    internal TypeHierarchyMetadata ToHierarchyMetadata()
    {
        var result = new TypeHierarchyMetadata(Base, Interfaces?.ToImmutableArray() ?? default,
            interfaceRows?.ToImmutableArray() ?? default,
            Bounds.Count == 0 ? null : Bounds.ToImmutableSortedDictionary(pair => pair.Key, pair => pair.Value.ToImmutableArray()),
            Variances.Count == 0 ? null : Variances.ToImmutableSortedDictionary(),
            NullableFrame is { RequiresMetadata: true } ? NullableFrame : null);
        return result.PartCount == 0 ? null : result;
    }

    internal SourceTypeFacts(IReadOnlyDictionary<int, TypeNode[]> bounds)
        : this(null, null, bounds, new[] { Part.Bounds }) { }

    SourceTypeFacts(TypeNode baseType, IReadOnlyList<TypeNode> interfaces,
        IReadOnlyDictionary<int, TypeNode[]> bounds, IReadOnlyList<Part> order,
        NullableRepresentationFrame nullableFrame = null, IReadOnlyDictionary<int, string> variances = null, IReadOnlyList<int> rows = null)
    {
        Base = baseType;
        Interfaces = interfaces?.ToArray();
        Bounds = new ReadOnlyDictionary<int, TypeNode[]>(bounds.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray()));
        this.order = order.ToArray();
        interfaceRows = rows;
        NullableFrame = nullableFrame;
        Variances = new ReadOnlyDictionary<int, string>(variances?.ToDictionary(pair => pair.Key, pair => pair.Value)
            ?? new Dictionary<int, string>());
    }

    internal SourceTypeFacts Merge(IReadOnlyDictionary<int, TypeNode[]> bounds) => Merge(null, null, bounds);

    // The pass changing the vector remaps occurrences. A source function
    // can have no InterfaceImpl at all, independently of the other edges.
    internal SourceTypeFacts RemapInterfaces(int[] rows) => interfaceRows == null ? this :
        new(Base, Interfaces, Bounds, order, NullableFrame, Variances,
            interfaceRows.Select(index => index < 0 ? index : rows[index]).ToArray());

    // Binding a frozen source record changes its classifier tokens, not the
    // authored field order, source frame or the presence of empty vectors.
    internal SourceTypeFacts RewriteTypes(Func<TypeNode, TypeNode> rewrite)
        => new(Base == null ? null : rewrite(Base), Interfaces?.Select(rewrite).ToArray(),
            Bounds.ToDictionary(pair => pair.Key, pair => pair.Value.Select(rewrite).ToArray()), order, NullableFrame, Variances, interfaceRows);

    // A concretized synthetic declaration no longer owns generic bounds or a
    // nullable companion frame. Its source supertypes retain their authored order.
    internal SourceTypeFacts ConcretizeSynthetic(Func<TypeNode, TypeNode> rewrite)
        => new(Base == null ? null : rewrite(Base), Interfaces?.Select(rewrite).ToArray(),
            new Dictionary<int, TypeNode[]>(), order.Where(part => part is Part.Base or Part.Interfaces).ToArray(),
            rows: interfaceRows);

    internal SourceTypeFacts MergeNullableFrame(NullableRepresentationFrame frame)
    {
        if (NullableFrame is { } prior && (prior.SourceArity != frame.SourceArity
            || !prior.NullableIndices.SequenceEqual(frame.NullableIndices)
            || !prior.StorageIndices.SequenceEqual(frame.StorageIndices)
            || !prior.NullableStorageIndices.SequenceEqual(frame.NullableStorageIndices)
            || !prior.ElementIndices.SequenceEqual(frame.ElementIndices)
            || !prior.NullableElementIndices.SequenceEqual(frame.NullableElementIndices)
            || !prior.NonNullElementIndices.SequenceEqual(frame.NonNullElementIndices)
            || !prior.NonNullIndices.SequenceEqual(frame.NonNullIndices)
            || !prior.PhysicalOrder.SequenceEqual(frame.PhysicalOrder)))
            throw new InvalidOperationException("Conflicting declaration-owned nullable representation frames");
        return new SourceTypeFacts(Base, Interfaces, Bounds,
            NullableFrame == null ? order.Append(Part.NullableFrame).ToArray() : order, frame, Variances, interfaceRows);
    }

    internal SourceTypeFacts MergeVariances(IReadOnlyDictionary<int, string> additions)
    {
        if (additions.Count == 0) return this;
        var merged = Variances.ToDictionary(pair => pair.Key, pair => pair.Value);
        foreach (var pair in additions) merged.TryAdd(pair.Key, pair.Value);
        return new SourceTypeFacts(Base, Interfaces, Bounds,
            order.Contains(Part.Variances) ? order : order.Append(Part.Variances).ToArray(), NullableFrame, merged, interfaceRows);
    }

    // Capturing an owner changes the source-index correspondence itself. Unlike
    // Merge, this deliberately rebases existing facts and replaces their frame.
    internal SourceTypeFacts RebaseCapturedFrame(NullableRepresentationFrame frame, int[] sourceMap, SourceTypeFacts owner)
    {
        TypeNode Remap(TypeNode type) => type switch {
            TypeNode.Tv { Scope: "type" } variable => variable with { I = sourceMap[variable.I] },
            TypeNode.Fqn value => value with { Args = value.Args?.Select(Remap).ToArray() },
            TypeNode.Nullable value => value with { Of = Remap(value.Of) },
            TypeNode.Oblivious value => value with { Of = Remap(value.Of) },
            TypeNode.Projection value => value with { Of = Remap(value.Of) },
            TypeNode.Array value => value with { Elem = Remap(value.Elem) },
            TypeNode.ByRef value => value with { Of = Remap(value.Of) },
            TypeNode.Ptr value => value with { Of = Remap(value.Of) },
            TypeNode.Mod value => value with { M = Remap(value.M), Of = Remap(value.Of) },
            TypeNode.Fn value => value with { Ret = Remap(value.Ret), Params = value.Params.Select(Remap).ToArray(),
                Recv = value.Recv == null ? null : Remap(value.Recv), Ctx = value.Ctx?.Select(Remap).ToArray() },
            TypeNode.FnPtr value => value with { Ret = Remap(value.Ret), Params = value.Params.Select(Remap).ToArray() },
            _ => type,
        };
        var bounds = Bounds.ToDictionary(pair => sourceMap[pair.Key], pair => pair.Value.Select(Remap).ToArray());
        var parts = order.ToList();
        if (owner != null && order.Contains(Part.Bounds) == false && owner.order.Contains(Part.Bounds)) parts.Add(Part.Bounds);
        if (owner != null) foreach (var pair in owner.Bounds) bounds[pair.Key] = pair.Value;
        var variances = Variances.ToDictionary(pair => sourceMap[pair.Key], pair => pair.Value);
        if (owner != null && !parts.Contains(Part.Variances) && owner.order.Contains(Part.Variances)) parts.Add(Part.Variances);
        if (owner != null) foreach (var pair in owner.Variances) variances[pair.Key] = pair.Value;
        if (!parts.Contains(Part.NullableFrame)) parts.Add(Part.NullableFrame);
        return new SourceTypeFacts(Base == null ? null : Remap(Base), Interfaces?.Select(Remap).ToArray(), bounds, parts, frame,
            variances, interfaceRows);
    }

    // Pass the complete declaration vector, never an already filtered list.
    // The first rewrite owns each occurrence, even when later rewrites change
    // its classifier, arguments, or both. Different rows need not have different names.
    internal SourceTypeFacts Merge(TypeNode baseType, IReadOnlyList<TypeNode> interfaces,
        IReadOnlyDictionary<int, TypeNode[]> bounds, Func<TypeNode, bool> changed = null)
    {
        List<int> rows = null;
        List<TypeNode> added = null;
        for (var index = 0; index < interfaces?.Count; ++index)
        {
            var edge = interfaces[index];
            if (changed != null && !changed(edge) || interfaceRows?.Contains(index) == true) continue;
            (rows ??= interfaceRows?.ToList() ?? []).Add(index);
            (added ??= Interfaces?.ToList() ?? []).Add(BirGraphValue.CopyType(edge));
        }
        if ((baseType == null || Base != null) && added == null && bounds is not { Count: > 0 }) return this;
        var parts = order.ToList();
        if (Base == null && baseType != null) parts.Add(Part.Base);
        if (Interfaces == null && added != null) parts.Add(Part.Interfaces);
        var mergedBounds = Bounds.ToDictionary(pair => pair.Key, pair => pair.Value);
        if (bounds is { Count: > 0 })
        {
            if (!parts.Contains(Part.Bounds)) parts.Add(Part.Bounds);
            foreach (var pair in bounds) mergedBounds.TryAdd(pair.Key, pair.Value);
        }
        return new SourceTypeFacts(Base ?? baseType, added ?? Interfaces, mergedBounds, parts, NullableFrame, Variances, rows ?? interfaceRows);
    }

    internal static SourceTypeFacts Read(ref Utf8JsonReader reader)
        => ReadFrozenText(reader.GetString());

    internal static SourceTypeFacts ReadFrozenText(string text)
    {
        var content = Encoding.UTF8.GetBytes(text);
        var inner = new Utf8JsonReader(content, new JsonReaderOptions { MaxDepth = BirJson.MaxDepth });
        if (!inner.Read() || inner.TokenType != JsonTokenType.StartObject) throw new FormatException();
        TypeNode baseType = null;
        TypeNode[] interfaces = null;
        List<int> rows = null;
        var bounds = new Dictionary<int, TypeNode[]>();
        NullableRepresentationFrame nullableFrame = null;
        var variances = new Dictionary<int, string>();
        var parts = new List<Part>();
        while (inner.Read() && inner.TokenType != JsonTokenType.EndObject)
        {
            if (inner.TokenType != JsonTokenType.PropertyName) throw new FormatException();
            var part = inner.GetString() switch {
                "base" => Part.Base, "interfaces" => Part.Interfaces, "bounds" => Part.Bounds,
                "nullableFrame" => Part.NullableFrame,
                "variances" => Part.Variances,
                _ => throw new FormatException(),
            };
            if (parts.Contains(part) || !inner.Read()) throw new FormatException();
            parts.Add(part);
            switch (part)
            {
                case Part.Base: baseType = TypeNode.ReadJson(ref inner); break;
                case Part.Interfaces:
                    var edges = new List<TypeNode>();
                    rows = [];
                    while (inner.Read() && inner.TokenType != JsonTokenType.EndArray)
                    {
                        rows.Add(inner.GetInt32());
                        inner.Read();
                        edges.Add(TypeNode.ReadJson(ref inner));
                    }
                    interfaces = edges.ToArray();
                    break;
                case Part.NullableFrame: nullableFrame = NullableRepresentationFrame.ReadJson(ref inner); break;
                case Part.Variances:
                    if (inner.TokenType != JsonTokenType.StartObject) throw new FormatException();
                    while (inner.Read() && inner.TokenType != JsonTokenType.EndObject)
                    {
                        if (inner.TokenType != JsonTokenType.PropertyName) throw new FormatException();
                        var index = int.Parse(inner.GetString(), CultureInfo.InvariantCulture);
                        if (!inner.Read() || inner.TokenType != JsonTokenType.String
                            || !variances.TryAdd(index, inner.GetString())) throw new FormatException();
                    }
                    if (inner.TokenType != JsonTokenType.EndObject) throw new FormatException();
                    break;
                case Part.Bounds:
                    if (inner.TokenType != JsonTokenType.StartObject) throw new FormatException();
                    while (inner.Read() && inner.TokenType != JsonTokenType.EndObject)
                    {
                        if (inner.TokenType != JsonTokenType.PropertyName) throw new FormatException();
                        var index = int.Parse(inner.GetString(), CultureInfo.InvariantCulture);
                        if (!inner.Read() || !bounds.TryAdd(index, Types(ref inner))) throw new FormatException();
                    }
                    if (inner.TokenType != JsonTokenType.EndObject) throw new FormatException();
                    break;
            }
        }
        if (inner.TokenType != JsonTokenType.EndObject || inner.Read()) throw new FormatException();
        return new SourceTypeFacts(baseType, interfaces, bounds, parts, nullableFrame, variances, rows);
    }

    static TypeNode[] Types(ref Utf8JsonReader reader)
    {
        if (reader.TokenType != JsonTokenType.StartArray) throw new FormatException();
        var types = new List<TypeNode>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray) types.Add(TypeNode.ReadJson(ref reader));
        if (reader.TokenType != JsonTokenType.EndArray) throw new FormatException();
        return types.ToArray();
    }

    string ToJson()
    {
        using var output = new MemoryStream();
        using (var writer = new Utf8JsonWriter(output, new JsonWriterOptions { MaxDepth = BirJson.MaxDepth }))
            WritePayload(writer);
        return Encoding.UTF8.GetString(output.ToArray());
    }

    internal void WritePayload(Utf8JsonWriter writer)
    {
        writer.WriteStartObject();
        // Keep insertion order at this frozen-text boundary; it is transport
        // bookkeeping, not dynamic property-based semantic dispatch.
        foreach (var part in order)
            switch (part)
            {
                case Part.Base:
                    writer.WritePropertyName("base"); TypeNode.WriteJson(writer, Base); break;
                case Part.Interfaces:
                    writer.WriteStartArray("interfaces");
                    for (var i = 0; i < Interfaces.Count; i++)
                    {
                        writer.WriteNumberValue(interfaceRows[i]);
                        TypeNode.WriteJson(writer, Interfaces[i]);
                    }
                    writer.WriteEndArray(); break;
                case Part.NullableFrame:
                    writer.WritePropertyName("nullableFrame"); NullableFrame.WriteJson(writer); break;
                case Part.Variances:
                    writer.WriteStartObject("variances");
                    foreach (var (index, variance) in Variances)
                        writer.WriteString(index.ToString(CultureInfo.InvariantCulture), variance);
                    writer.WriteEndObject(); break;
                case Part.Bounds:
                    writer.WriteStartObject("bounds");
                    foreach (var (index, constraints) in Bounds)
                    {
                        writer.WriteStartArray(index.ToString(CultureInfo.InvariantCulture));
                        foreach (var constraint in constraints) TypeNode.WriteJson(writer, constraint);
                        writer.WriteEndArray();
                    }
                    writer.WriteEndObject(); break;
            }
        writer.WriteEndObject();
    }

    internal string FrozenText => ToJson();

    internal static void Write(Utf8JsonWriter writer, SourceTypeFacts value) => writer.WriteStringValue(value.ToJson());
    internal static JsonNode ToDom(SourceTypeFacts value) => JsonValue.Create(value.ToJson());

    internal static void SelfTest()
    {
        var original = new TypeNode[] { new TypeNode.Fqn("Witness.日本", new TypeNode[] { new TypeNode.Tv("method", 1) }) };
        var snapshot = new SourceTypeFacts(new Dictionary<int, TypeNode[]> { [0] = original });
        var merged = snapshot.Merge(new Dictionary<int, TypeNode[]> {
            [0] = new TypeNode[] { new TypeNode.Fqn("Later") },
            [3] = new TypeNode[] { new TypeNode.Nullable(new TypeNode.Tv("type", 2)) },
        });
        original[0] = new TypeNode.Fqn("MutatedInput");
        if (snapshot.Bounds.Count != 1 || merged.Bounds.Count != 2
            || snapshot.Bounds[0][0] is not TypeNode.Fqn { Name: "Witness.日本" }
            || merged.Bounds[0][0] != snapshot.Bounds[0][0])
            throw new InvalidOperationException("Source type facts lost input isolation or earliest source bounds");
        var first = new TypeNode.Fqn("First");
        var firstEdge = new TypeNode.Fqn("Contract", new TypeNode[] { first });
        var edges = new TypeNode[] { firstEdge };
        merged = merged.Merge(first, edges, null).Merge(new TypeNode.Fqn("Later"), new TypeNode[] {
            new TypeNode.Fqn("Contract", [first, new TypeNode.Tv("type", 1)]),
            new TypeNode.Fqn("Contract", [first]) { Assembly = "Other" },
        }, null);
        edges[0] = new TypeNode.Fqn("MutatedInput");
        if (merged.Base != first || merged.Interfaces.Count != 2 || merged.Interfaces[0] != firstEdge
            || merged.Interfaces[1] is not TypeNode.Fqn { Assembly: "Other" }
            || snapshot.Base != null || snapshot.Interfaces != null)
            throw new InvalidOperationException("Source type facts lost earliest edges or caller ownership");
        var bytes = Encoding.UTF8.GetBytes(ToDom(merged).ToJsonString(BirJson.Writer));
        var reader = new Utf8JsonReader(bytes);
        if (!reader.Read()) throw new InvalidOperationException();
        var roundtrip = Read(ref reader);
        if (reader.Read() || ToDom(roundtrip).GetValue<string>() != ToDom(merged).GetValue<string>()
            || roundtrip.Bounds[3].Single() != new TypeNode.Nullable(new TypeNode.Tv("type", 2)))
            throw new InvalidOperationException("Source type facts changed frames, presence or Unicode at the frontier");
        var methodBounds = new SourceBoundsSnapshot(snapshot.Bounds).Merge(merged.Bounds);
        var methodReader = new Utf8JsonReader(Encoding.UTF8.GetBytes(SourceBoundsSnapshot.ToDom(methodBounds).ToJsonString(BirJson.Writer)));
        if (!methodReader.Read()) throw new InvalidOperationException();
        var methodRoundtrip = SourceBoundsSnapshot.Read(ref methodReader);
        if (methodReader.Read() || methodRoundtrip.Bounds[0][0] != snapshot.Bounds[0][0]
            || SourceBoundsSnapshot.ToDom(methodRoundtrip).GetValue<string>() != SourceBoundsSnapshot.ToDom(methodBounds).GetValue<string>())
            throw new InvalidOperationException("Method bounds lost their bounds-only contract or earliest source frame");
        const string framed = """{"bounds":{"0":[]},"nullableFrame":{"sourceArity":2,"nullable":[1],"storage":[0],"nullableStorage":[1],"element":[0],"nullableElement":[1],"order":[3,0,2,1,4,6,5]}}""";
        var saved = ReadFrozenText(framed);
        var extended = saved.Merge(new Dictionary<int, TypeNode[]> { [1] = new[] { new TypeNode.Fqn("System.Object") } });
        if (saved.FrozenText != framed || !ReferenceEquals(saved.NullableFrame, extended.NullableFrame)
            || saved.NullableFrame.SourceArity != 2 || saved.NullableFrame.SourcePosition(0) != 1
            || saved.NullableFrame.SourcePosition(1) != 3
            || !saved.NullableFrame.NullableIndices.SequenceEqual(new[] { 1 })
            || !saved.NullableFrame.StorageIndices.SequenceEqual(new[] { 0 })
            || !saved.NullableFrame.NullableStorageIndices.SequenceEqual(new[] { 1 })
            || !saved.NullableFrame.ElementIndices.SequenceEqual(new[] { 0 })
            || !saved.NullableFrame.NullableElementIndices.SequenceEqual(new[] { 1 })
            || !saved.NullableFrame.PhysicalOrder.SequenceEqual(new[] { 3, 0, 2, 1, 4, 6, 5 }))
            throw new InvalidOperationException("Source type facts lost the saved nullable/storage correspondence");
        const string variantText = """{"variances":{"1":"out","0":"in"},"interfaces":[],"bounds":{}}""";
        var variant = ReadFrozenText(variantText);
        var variantCopy = variant.RewriteTypes(type => type).MergeNullableFrame(new NullableRepresentationFrame(2, Array.Empty<int>()));
        var addedVariance = variantCopy.MergeVariances(new Dictionary<int, string> { [1] = "in", [2] = "out" });
        var rebased = variant.RebaseCapturedFrame(new NullableRepresentationFrame(3, Array.Empty<int>()), new[] { 1, 2 },
            Empty.MergeVariances(new Dictionary<int, string> { [0] = "out" }));
        if (variant.FrozenText != variantText || variantCopy.Variances[1] != "out"
            || addedVariance.Variances[1] != "out" || addedVariance.Variances[2] != "out" || variant.Variances.Count != 2
            || rebased.Variances[2] != "out" || rebased.Variances[1] != "in" || rebased.Variances[0] != "out"
            || variant.ConcretizeSynthetic(type => type).FrozenText != """{"interfaces":[]}""")
            throw new InvalidOperationException("Source type variance facts lost order, first-writer policy, isolation or captured-frame correspondence");
        Console.WriteLine("[source type facts] self-test OK (typed edges/bounds, first-writer wins, input isolation, exact leaf codec, saved nullable/storage frames)");
    }
}
