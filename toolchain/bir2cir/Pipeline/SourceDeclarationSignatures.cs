using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using MessagePack;

// Selected Kotlin signatures are facts, not executable DOM subtrees. Physical
// ownership binding may rename their classifiers without changing their frame.
sealed record SourceDeclarationSignature(IReadOnlyList<TypeNode> Parameters, TypeNode Return)
{
    internal void WritePayload(Utf8JsonWriter writer)
    {
        writer.WriteStartObject();
        writer.WritePropertyName("params");
        writer.WriteStartArray();
        foreach (var parameter in Parameters) TypeNode.WriteJson(writer, parameter);
        writer.WriteEndArray();
        writer.WritePropertyName("ret");
        TypeNode.WriteJson(writer, Return);
        writer.WriteEndObject();
    }

    internal static void Write(Utf8JsonWriter writer, SourceDeclarationSignature value) => value.WritePayload(writer);
    internal static JsonNode ToDom(SourceDeclarationSignature value) => value.ToDom();
    internal static SourceDeclarationSignature Read(JsonNode node)
        => new(node["params"].AsArray().Select(value => TypeNode.Read(value) ?? throw new FormatException()).ToArray(),
            TypeNode.Read(node["ret"]) ?? throw new FormatException());

    internal static SourceDeclarationSignature Read(ref Utf8JsonReader reader)
    {
        if (reader.TokenType != JsonTokenType.StartObject) throw new FormatException();
        TypeNode[] parameters = null;
        TypeNode result = null;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            if (reader.TokenType != JsonTokenType.PropertyName) throw new FormatException();
            var key = reader.GetString();
            if (!reader.Read()) throw new FormatException();
            if (key == "params")
            {
                if (reader.TokenType != JsonTokenType.StartArray || parameters != null) throw new FormatException();
                var items = new List<TypeNode>();
                while (reader.Read() && reader.TokenType != JsonTokenType.EndArray) items.Add(TypeNode.ReadJson(ref reader));
                if (reader.TokenType != JsonTokenType.EndArray) throw new FormatException();
                parameters = items.ToArray();
            }
            else if (key == "ret" && result == null) result = TypeNode.ReadJson(ref reader);
            else throw new FormatException();
        }
        if (reader.TokenType != JsonTokenType.EndObject || parameters == null || result == null) throw new FormatException();
        return new(parameters, result);
    }

    internal static SourceDeclarationSignature ReadMessagePack(ref MessagePackReader reader)
    {
        var count = reader.ReadMapHeader();
        TypeNode[] parameters = null;
        TypeNode result = null;
        for (var index = 0; index < count; index++)
        {
            var key = IrMessagePack.ReadString(ref reader);
            if (key == "params" && parameters == null)
            {
                parameters = new TypeNode[reader.ReadArrayHeader()];
                for (var slot = 0; slot < parameters.Length; slot++) parameters[slot] = CirMessagePack.ReadType(ref reader);
            }
            else if (key == "ret" && result == null) result = CirMessagePack.ReadType(ref reader);
            else throw new FormatException();
        }
        return new(parameters ?? throw new FormatException(), result ?? throw new FormatException());
    }

    internal static void WriteMessagePack(ref MessagePackWriter writer, SourceDeclarationSignature value, int depth)
    {
        if (depth >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteMapHeader(2);
        IrMessagePack.WriteString(ref writer, "params");
        writer.WriteArrayHeader(value.Parameters.Count);
        foreach (var parameter in value.Parameters) CirMessagePack.WriteType(ref writer, parameter, depth + 1);
        IrMessagePack.WriteString(ref writer, "ret");
        CirMessagePack.WriteType(ref writer, value.Return, depth + 1);
    }

    internal JsonObject ToDom() => new() {
        ["params"] = new JsonArray(Parameters.Select(TypeJson.Write).ToArray()),
        ["ret"] = TypeJson.Write(Return),
    };

    internal SourceDeclarationSignature Rewrite(Func<TypeNode.Fqn, TypeNode.Fqn> classifier) =>
        new(Parameters.Select(type => RewriteType(type, classifier)).ToArray(), RewriteType(Return, classifier));

    internal static TypeNode RewriteType(TypeNode type, Func<TypeNode.Fqn, TypeNode.Fqn> classifier,
        Func<TypeNode.Fqn, TypeNode.Fqn> construction = null, Func<TypeNode.Fn, TypeNode> delegateCarrier = null)
    {
        TypeNode Rewrite(TypeNode current) => current switch {
            TypeNode.Fqn f => construction?.Invoke(f) ?? classifier(f with {
                Args = f.Args?.Select(Rewrite).ToArray(),
                Classifier = f.Classifier is { } source ? source with { OwnerPath = source.OwnerPath.ToArray() } : null,
            }),
            TypeNode.Fn f => Function(f with { Ret = Rewrite(f.Ret),
                Params = f.Params.Select(Rewrite).ToArray(),
                Recv = f.Recv == null ? null : Rewrite(f.Recv),
                Ctx = f.Ctx?.Select(Rewrite).ToArray() }),
            TypeNode.Projection p => p with { Of = Rewrite(p.Of) },
            TypeNode.Nullable n => n with { Of = Rewrite(n.Of) },
            TypeNode.Oblivious o => o with { Of = Rewrite(o.Of) },
            TypeNode.Array a => a with { Elem = Rewrite(a.Elem) },
            TypeNode.ByRef b => b with { Of = Rewrite(b.Of) },
            TypeNode.Ptr p => p with { Of = Rewrite(p.Of) },
            TypeNode.FnPtr f => f with { Ret = Rewrite(f.Ret),
                Params = f.Params.Select(Rewrite).ToArray() },
            TypeNode.Mod m => m with { M = Rewrite(m.M), Of = Rewrite(m.Of) },
            TypeNode.Tv or TypeNode.Star => current,
            _ => throw new InvalidOperationException("Unaccounted source signature type: " + current.GetType().Name),
        };
        TypeNode Function(TypeNode.Fn type) => delegateCarrier?.Invoke(type) ?? type;
        return Rewrite(type);
    }

    internal bool SameContent(SourceDeclarationSignature other) =>
        SameTypes(Parameters, other.Parameters) && SameType(Return, other.Return);

    // Runtime type equality intentionally ignores source classifier metadata.
    // A source signature cannot use that weaker physical equality for conflicts.
    static bool SameTypes(IReadOnlyList<TypeNode> left, IReadOnlyList<TypeNode> right) =>
        left == null || right == null ? left == right
        : left.Count == right.Count && left.Select((type, index) => SameType(type, right[index])).All(equal => equal);

    static bool SameType(TypeNode left, TypeNode right) => (left, right) switch {
        (null, null) => true,
        (TypeNode.Fqn a, TypeNode.Fqn b) => a.Name == b.Name && SameTypes(a.Args, b.Args)
            && (a.Classifier == null || b.Classifier == null ? a.Classifier == b.Classifier
                : a.Classifier.PackageName == b.Classifier.PackageName && a.Classifier.Name == b.Classifier.Name
                    && a.Classifier.OwnerPath.SequenceEqual(b.Classifier.OwnerPath)),
        (TypeNode.Fn a, TypeNode.Fn b) => a.Suspend == b.Suspend && a.Clr == b.Clr
            && SameType(a.Ret, b.Ret) && SameTypes(a.Params, b.Params)
            && SameType(a.Recv, b.Recv) && SameTypes(a.Ctx ?? Array.Empty<TypeNode>(), b.Ctx ?? Array.Empty<TypeNode>()),
        (TypeNode.Tv a, TypeNode.Tv b) => a.Scope == b.Scope && a.I == b.I,
        (TypeNode.Star, TypeNode.Star) => true,
        (TypeNode.Projection a, TypeNode.Projection b) => a.Variance == b.Variance && SameType(a.Of, b.Of),
        (TypeNode.Nullable a, TypeNode.Nullable b) => SameType(a.Of, b.Of),
        (TypeNode.Oblivious a, TypeNode.Oblivious b) => SameType(a.Of, b.Of),
        (TypeNode.Array a, TypeNode.Array b) => a.Rank == b.Rank && a.SzArray == b.SzArray && SameType(a.Elem, b.Elem),
        (TypeNode.ByRef a, TypeNode.ByRef b) => SameType(a.Of, b.Of),
        (TypeNode.Ptr a, TypeNode.Ptr b) => SameType(a.Of, b.Of),
        (TypeNode.FnPtr a, TypeNode.FnPtr b) => a.CallingConvention == b.CallingConvention
            && a.GenericArity == b.GenericArity && a.RequiredParams == b.RequiredParams
            && SameType(a.Ret, b.Ret) && SameTypes(a.Params, b.Params),
        (TypeNode.Mod a, TypeNode.Mod b) => a.Req == b.Req && SameType(a.M, b.M) && SameType(a.Of, b.Of),
        _ => false,
    };
}

sealed class SourceDeclarationSignatures
{
    readonly Dictionary<string, SourceDeclarationSignature> signatures = new(StringComparer.Ordinal);
    // Snapshot source overloads before representation passes rewrite their bounds
    // or slots. The build-local ID connects the selected row; it is never hashed.
    readonly Dictionary<string, PublishedCallableShape> overloads = new(StringComparer.Ordinal);
    internal IReadOnlyDictionary<string, PublishedCallableShape> Overloads => overloads;

    internal bool TryGetValue(string identity, out SourceDeclarationSignature signature) =>
        signatures.TryGetValue(identity, out signature);

    internal void RewriteClassifiers(Func<TypeNode.Fqn, TypeNode.Fqn> rewrite)
    {
        foreach (var identity in signatures.Keys.ToArray())
            signatures[identity] = signatures[identity].Rewrite(rewrite);
    }

    internal BirFileDeclaration[] Capture(IReadOnlyList<BirFileDeclaration> roots)
    {
        static OptionalField<BirTypeParameter[]> MarkFrame(OptionalField<BirTypeParameter[]> frame) =>
            frame.HasValue ? frame.Value.Select(parameter => parameter with {
                SlotBinderOrigin = new() {
                    Unconstrained = parameter.Constraints.OrEmpty().Length == 0 && parameter.SpecialConstraints.OrEmpty().Length == 0,
                },
            }).ToArray() : frame;
        static SlotBinderOrigin[] Origins(OptionalField<BirTypeParameter[]> frame) =>
            frame.OrEmpty().Select(parameter => parameter.SlotBinderOrigin).ToArray();

        OptionalField<BirFunctionDeclaration[]> Methods(OptionalField<BirFunctionDeclaration[]> methods,
            SlotBinderOrigin[] ownerFrame = null) =>
            !methods.HasValue ? methods : methods.Value.Select(method => {
                if (method.DeclarationId.OrDefault() is not string id) return method;
                if (!method.Params.HasValue || !method.Ret.HasValue)
                    throw new InvalidOperationException($"declaration identity '{id}' has no complete semantic signature");
                var signature = new SourceDeclarationSignature(method.Params.Value.Select(parameter =>
                    parameter.Type.OrDefault()
                        ?? throw new InvalidOperationException($"declaration identity '{id}' has an untyped parameter"))
                    .ToArray(), method.Ret.Value).Rewrite(type => type);
                if (signatures.TryGetValue(id, out var prior) && !prior.SameContent(signature))
                    throw new InvalidOperationException($"declaration identity '{id}' has conflicting semantic signatures");
                signatures[id] = signature;
                if (ownerFrame != null && !method.Static.OrDefault())
                    overloads[id] = PublishedCallableShape.Method(method, signature);
                // The selected declaration owns its occurrences, irrespective
                // of who authored it. Independent clones lose these proofs.
                var methodFrame = MarkFrame(method.TypeParams);
                var origin = new SlotDeclarationOrigin(id, ownerFrame ?? [], Origins(methodFrame));
                return method with {
                    DeclarationSourceName = method.Name,
                    TypeParams = methodFrame,
                    Params = method.Params.Value.Select((parameter, index) =>
                        parameter with { SlotSourceOrigin = new(origin, new(index)) }).ToArray(),
                    SlotSourceOrigin = new(origin, SlotSourceOccurrence.Return),
                };
            }).ToArray();

        // Source type declarations are flat; nested ownership is a later phase
        // fact. Do not capture functions inside bodies or inherited descriptors.
        IBirTypeDeclaration Owner(IBirTypeDeclaration type)
        {
            var frame = MarkFrame(type.TypeParams);
            var origins = Origins(frame);
            OptionalField<BirConstructor[]> Constructors(OptionalField<BirConstructor[]> ctors) =>
                !ctors.HasValue ? ctors : ctors.Value.Select(ctor => {
                    if (ctor.DeclarationId.OrDefault() is not string id || !ctor.Params.HasValue) return ctor;
                    if (type.Mods.OrDefault()?.Inner.OrDefault() == true)
                        overloads[id] = PublishedCallableShape.Constructor(ctor.Params.Value.Where(p => !p.Outer.OrDefault()));
                    var origin = new SlotDeclarationOrigin(id, origins, []);
                    // An enclosing instance is an operand, not a FIR value parameter.
                    var index = 0;
                    return ctor with { Params = ctor.Params.Value.Select(p =>
                        p with { SlotSourceOrigin = p.Outer.OrDefault() ? null : new(origin, new(index++)) }).ToArray() };
                }).ToArray();
            return type switch {
                BirClassDefinition owner => owner with { TypeParams = frame, Methods = Methods(owner.Methods, origins), Ctors = Constructors(owner.Ctors) },
                BirInterfaceDefinition owner => owner with { TypeParams = frame, Methods = Methods(owner.Methods, origins) },
                BirEnumDefinition owner => owner with { TypeParams = frame, Methods = Methods(owner.Methods, origins), Ctors = Constructors(owner.Ctors) },
                _ => throw new InvalidOperationException("Unaccounted source owner: " + type.GetType().Name),
            };
        }
        return roots.Select(root => root with {
            Methods = Methods(root.Methods),
            Types = root.Types.HasValue ? root.Types.Value.Select(Owner).ToArray() : root.Types,
        }).ToArray();
    }

    internal static void SelfTest()
    {
        var variable = new TypeNode.Tv("method", 1);
        var arguments = new TypeNode[] { variable };
        var classifier = new TypeNode.SourceClassifier("sample", new[] { "Owner" }, "Nested");
        var named = new TypeNode.Fqn("sample.Owner.Nested", arguments) { Classifier = classifier };
        TypeNode[] shapes = {
            named, variable, new TypeNode.Star(), new TypeNode.Projection("out", named),
            new TypeNode.Fn(false, named, new TypeNode[] { variable }, named, Ctx: new TypeNode[] { named }),
            new TypeNode.Nullable(named), new TypeNode.Oblivious(named), TypeNode.Array.General(named, 2),
            new TypeNode.ByRef(named), new TypeNode.Ptr(named),
            new TypeNode.FnPtr(0, 1, 1, named, new TypeNode[] { variable }),
            new TypeNode.Mod(true, named, variable),
        };
        var families = typeof(TypeNode).GetNestedTypes(System.Reflection.BindingFlags.Public)
            .Where(type => type.IsSubclassOf(typeof(TypeNode))).Select(type => type.Name).ToHashSet(StringComparer.Ordinal);
        if (!families.SetEquals(shapes.Select(type => type.GetType().Name)))
            throw new InvalidOperationException("Audit source signature traversal for the current type families");
        foreach (var shape in shapes)
        {
            var signature = new SourceDeclarationSignature(new[] { shape }, shape);
            var copy = signature.Rewrite(type => type);
            if (!signature.SameContent(copy) || !JsonNode.DeepEquals(signature.ToDom(), copy.ToDom()))
                throw new InvalidOperationException("Source signature copy changed " + shape.GetType().Name);
            var changed = signature.Rewrite(type => type with { Name = "physical+" + type.Name });
            if (shape is not (TypeNode.Tv or TypeNode.Star) && signature.SameContent(changed))
                throw new InvalidOperationException("Source signature did not bind nested classifiers");
        }

        var facts = new SourceDeclarationSignatures();
        BirFunctionDeclaration Method(string id) => new() {
            Name = "selected", DeclarationId = id,
            Params = new[] { new BirParameter { Type = named } }, Ret = variable,
        };
        var local = Method("body-local");
        var top = Method("top") with { Body = new IBirStatement[] { new BirLocalFunction { Decl = local } } };
        var original = new BirFileDeclaration {
            FileClass = "sample.File", Methods = new[] { top, new BirFunctionDeclaration { Name = "no-id" } },
            Types = new IBirTypeDeclaration[] {
                new BirClassDefinition { Methods = new[] { Method("class") } },
                new BirInterfaceDefinition { Methods = new[] { Method("interface") } },
                new BirEnumDefinition { Methods = new[] { Method("enum") } },
            },
        };
        var before = original.ToDom();
        var captured = facts.Capture(new[] { original })[0];
        if (!JsonNode.DeepEquals(before, original.ToDom()) || captured.Methods.Value[0].DeclarationSourceName.Value != "selected"
            || captured.Methods.Value[1].DeclarationSourceName.IsPresent
            || ((BirInterfaceDefinition)captured.Types.Value[1]).Methods.Value[0].DeclarationSourceName.Value != "selected"
            || facts.TryGetValue("body-local", out _))
            throw new InvalidOperationException("Source signature owner/name capture changed scope or input ownership");
        foreach (var id in new[] { "top", "class", "interface", "enum" })
            if (!facts.TryGetValue(id, out var signature) || signature.Parameters[0] != named || signature.Return != variable)
                throw new InvalidOperationException("Source signature lost a selected owner or Kotlin parameter slot");

        // Duplicate identities compare full source facts, including metadata that
        // physical TypeNode equality intentionally ignores.
        facts.Capture(new[] { original });
        var conflict = Method("top") with { Params = new[] { new BirParameter {
            Type = named with { Classifier = classifier with { PackageName = "different" } },
        } } };
        try
        {
            facts.Capture(new[] { new BirFileDeclaration { Methods = new[] { conflict } } });
            throw new Exception("Conflicting source classifier metadata was ignored");
        }
        catch (InvalidOperationException error) when (error.Message.Contains("conflicting semantic signatures", StringComparison.Ordinal)) { }

        arguments[0] = new TypeNode.Fqn("changed");
        classifier.OwnerPath[0] = "changed";
        if (!facts.TryGetValue("top", out var snapshot) || snapshot.Parameters[0] is not TypeNode.Fqn saved
            || saved.Args[0] != variable || saved.Classifier.OwnerPath[0] != "Owner")
            throw new InvalidOperationException("Source signature snapshot aliases caller-owned arrays");
        facts.RewriteClassifiers(type => type with { Name = "bound+" + type.Name });
        if (!facts.TryGetValue("top", out var bound) || bound.Parameters[0] is not TypeNode.Fqn { Name: "bound+sample.Owner.Nested" }
            || snapshot.Parameters[0] is not TypeNode.Fqn { Name: "sample.Owner.Nested" }
            || bound.Return != variable)
            throw new InvalidOperationException("Source signature binding changed its source snapshot or generic frame");
        Console.WriteLine("[source declaration signatures] self-test OK (typed owners, source slots, classifier facts, independent binding)");
    }
}
