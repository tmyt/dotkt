using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Source declaration variables and Kotlin inner applications use distinct orders. The intermediate
// application retains own-first groups, including their companions, until TypeOwnershipLowering.
sealed class InnerApplicationFrames
{
    readonly record struct LocalShape(int Arity, bool Inner, string Parent, int Offset);
    readonly Dictionary<string, LocalShape> _locals = new(StringComparer.Ordinal);
    readonly ReferenceMetadataIndex _references;

    public InnerApplicationFrames(IEnumerable<JsonNode> roots, ReferenceMetadataIndex references)
    {
        _references = references;
        void Discover(JsonObject owner)
        {
            if (Text(owner["name"]) is string name) _locals[name] = new(
                (owner["typeParams"] as JsonArray)?.Count ?? 0,
                owner["mods"]?["inner"]?.GetValue<bool>() == true,
                Text(owner["semanticOwner"]), owner["outerTypeParamOffset"]?.GetValue<int>() ?? 0);
            foreach (var child in (owner["types"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()) Discover(child);
        }
        foreach (var root in roots.OfType<JsonObject>()) Discover(root);
    }

    internal InnerApplicationFrames(IReadOnlyList<BirFileDeclaration> roots, ReferenceMetadataIndex references)
    {
        _references = references;
        foreach (var declaration in roots.SelectMany(root => root.Types.OrEmpty()))
        {
            var (name, parameters, modifiers, parent, offset) = declaration switch {
                BirClassDefinition type => (type.Name.OrDefault(), type.TypeParams.OrEmpty().Length,
                    type.Mods.OrDefault(), type.SemanticOwner.OrDefault(), type.OuterTypeParamOffset.OrDefault()),
                BirInterfaceDefinition type => (type.Name.OrDefault(), type.TypeParams.OrEmpty().Length,
                    type.Mods.OrDefault(), type.SemanticOwner.OrDefault(), 0),
                BirEnumDefinition type => (type.Name.OrDefault(), type.TypeParams.OrEmpty().Length,
                    type.Mods.OrDefault(), type.SemanticOwner.OrDefault(), 0),
                _ => throw new InvalidOperationException("Unaccounted inner application owner: " + declaration.GetType().Name),
            };
            if (name != null) _locals[name] = new(parameters, modifiers?.Inner.OrDefault() == true, parent, offset);
        }
    }

    public IReadOnlyDictionary<string, NullableRepresentationFrame> Project(
        IReadOnlyDictionary<string, NullableRepresentationFrame> declarations, bool retainPhysicalOrder = false,
        string selectedOwner = null, ReferenceDotKtMetadata selectedReference = null)
    {
        var orders = new Dictionary<string, (int[] Sources, int[] Physical)>(StringComparer.Ordinal);
        var visiting = new HashSet<string>(StringComparer.Ordinal);
        NullableRepresentationFrame Frame(string name)
        {
            if (selectedReference != null)
                name = selectedReference.PhysicalTypeShapes.ContainsKey(name) ? name
                    : selectedReference.ResolveTypeDef(name, null, semanticOnly: true) ?? name;
            else if (!_locals.ContainsKey(name)) name = _references?.RecordedPhysicalTypeName(name) ?? name;
            if (declarations.TryGetValue(name, out var frame)) return frame;
            if (selectedReference != null)
            {
                if (selectedReference.PhysicalTypeShapes.TryGetValue(name, out var selectedShape))
                    return new NullableRepresentationFrame(selectedShape.TypeParamCount, Array.Empty<int>());
                throw new InvalidOperationException($"Referenced inner semantic owner '{name}' has no declaration frame in its assembly");
            }
            if (_locals.TryGetValue(name, out var local))
                return new NullableRepresentationFrame(local.Arity, Array.Empty<int>());
            if (_references?.TryReferenceTypeShape(new TypeNode.Fqn(name), out var count, out _, out _, out _) == true)
                return new NullableRepresentationFrame(count, Array.Empty<int>());
            throw new InvalidOperationException($"Inner semantic owner '{name}' has no declaration frame");
        }
        (int[] Sources, int[] Physical) Order(string name, NullableRepresentationFrame frame)
        {
            if (orders.TryGetValue(name, out var known)) return known;
            if (!visiting.Add(name)) throw new InvalidOperationException("Cyclic inner application ownership");
            try
            {
                string parent = null;
                var offset = 0;
                if (selectedReference != null)
                    selectedReference.InnerSemanticOwner.TryGetValue(name, out parent);
                else if (_locals.TryGetValue(name, out var local))
                {
                    if (local.Inner)
                    {
                        parent = local.Parent ?? throw new InvalidOperationException("Inner declaration has no semantic owner");
                        offset = local.Offset;
                    }
                }
                else if (_references?.TryInnerSemanticOwner(name, out var referencedParent) == true)
                    parent = referencedParent;
                var source = Enumerable.Range(0, frame.SourceArity).ToArray();
                var physical = Enumerable.Range(0, frame.PhysicalArity).ToArray();
                if (parent != null)
                {
                    var enclosing = Frame(parent);
                    var parentOrder = Order(parent, enclosing);
                    if (offset < 0 || offset + enclosing.SourceArity > frame.SourceArity)
                        throw new InvalidOperationException("Inner source capture exceeds declaration frame");
                    source = source.Where(index => index < offset || index >= offset + enclosing.SourceArity)
                        .Concat(parentOrder.Sources.Select(index => offset + index)).ToArray();
                    var captured = parentOrder.Physical.Select(index => {
                        var slot = enclosing.PhysicalSlot(index);
                        return frame.Variable(new TypeNode.Tv("type", offset + slot.SourceIndex), slot.Representation).I;
                    }).ToArray();
                    var capturedSet = captured.ToHashSet();
                    physical = physical.Where(index => !capturedSet.Contains(index)).Concat(captured).ToArray();
                }
                return orders[name] = (source, physical);
            }
            finally { visiting.Remove(name); }
        }
        NullableRepresentationFrame Projected(string name, NullableRepresentationFrame frame)
        {
            // An unambiguous imported inner frame still has its own producer. Its outer need not be
            // unambiguous in the aggregate view; project through the catalog that declared the inner.
            if (selectedReference == null && !_locals.ContainsKey(name)
                && _references?.UnscopedInnerFrameCatalog(name, frame) is { } producer)
                return Project(producer.Catalog.NullableFrames, retainPhysicalOrder, producer.Exact, producer.Catalog)[producer.Exact];
            var order = Order(name, frame);
            return frame.ForApplication(order.Sources, retainPhysicalOrder
                ? Enumerable.Range(0, frame.PhysicalArity).ToArray() : order.Physical);
        }
        if (selectedOwner != null)
            return new Dictionary<string, NullableRepresentationFrame>(StringComparer.Ordinal) {
                [selectedOwner] = Projected(selectedOwner, declarations[selectedOwner]),
            };
        // Projected per key on demand: the declaration table may be a reference spelling view whose unrelated
        // ambiguous spellings must fail only when they are read.
        return new ProjectedFrames(declarations, Projected);
    }

    sealed class ProjectedFrames(IReadOnlyDictionary<string, NullableRepresentationFrame> declarations,
        Func<string, NullableRepresentationFrame, NullableRepresentationFrame> project)
        : IReadOnlyDictionary<string, NullableRepresentationFrame>
    {
        readonly Dictionary<string, NullableRepresentationFrame> projected = new(StringComparer.Ordinal);

        public bool TryGetValue(string key, out NullableRepresentationFrame value)
        {
            if (projected.TryGetValue(key, out value)) return true;
            if (!declarations.TryGetValue(key, out var declaration)) return false;
            projected[key] = value = project(key, declaration);
            return true;
        }

        public NullableRepresentationFrame this[string key] =>
            TryGetValue(key, out var value) ? value : throw new KeyNotFoundException(key);

        public bool ContainsKey(string key) => declarations.ContainsKey(key);

        public IEnumerable<string> Keys => declarations.Keys;

        public IEnumerable<NullableRepresentationFrame> Values => Keys.Select(key => this[key]);

        public int Count => declarations.Count;

        public IEnumerator<KeyValuePair<string, NullableRepresentationFrame>> GetEnumerator() =>
            Keys.Select(key => new KeyValuePair<string, NullableRepresentationFrame>(key, this[key])).GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    static string Text(JsonNode node) => node?.GetValue<string>();
}
