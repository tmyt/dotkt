// Shared through DotKt.Ir by bir2cir, ilemit and dll2klib.
//
// NORMATIVE: docs/bir-cir-spec.md §1 (the Type schema) + §4 (the shared helper API).
// A Type is ALWAYS a JSON object with a `t` discriminator — there is NO bare-string type. Readers
// dispatch(t); they NEVER split/scan a string. Structural data and streaming codecs are schema-generated;
// semantic helpers and the temporary DOM adapters live here.
//
// It agrees with kotc.bir.TypeNode for BIR. The phase extensions are all bir2cir-authored CIR facts kotc
// omits: Fn.Clr (the physical delegate family) and the three ECMA signature carriers Ptr, Array.Rank and
// Mod, which exist so a #370 memberRef can spell any signature the target metadata can declare.

#nullable enable
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DotKt.Bir;

/// <summary>
/// The structured type representation shared by the compiler tools. The <see cref="Star"/> variant is a
/// Kotlin projection carrier in BIR/metadata; bir2cir must lower it before CIR emission.
/// `T` in the spec denotes a nested <see cref="TypeNode"/>.
/// </summary>
public abstract partial record TypeNode
{
    // Structural declarations are schema-generated in TypeNode.Model.Generated.cs. Equality and the delegate
    // argument view remain semantic operations here; source classifier metadata is not part of a physical key.

    /// <summary>`fqn`: a named type — a PURE Kotlin/CLR FQN identity; <c>Args</c> = generic application.</summary>
    public sealed partial record Fqn
    {
        public string? DeclarationAssembly => Assembly ?? KotlinAssembly;
        public bool Equals(Fqn? o) => o is not null && Name == o.Name
            && DeclarationAssembly == o.DeclarationAssembly && ProducerRelative == o.ProducerRelative
            && LocalDefinition == o.LocalDefinition && SeqEq(Args, o.Args);
        public override int GetHashCode() => System.HashCode.Combine(Name, DeclarationAssembly, ProducerRelative, LocalDefinition, Args?.Length ?? -1);
    }

    /// <summary>
    /// `fn`: a function type; <c>Suspend</c> is a flag, <c>Recv</c> is the extension receiver
    /// (subsumes func:/sfunc:). <c>Clr</c> is a CIR-only physical delegate-family decision authored by bir2cir;
    /// kotc's BIR projection always omits it.
    /// <c>Ctx</c> is reference-metadata-only: dll2klib consumes it while serializing the
    /// corresponding context-function shape into KLIB metadata. It states the function's leading Kotlin
    /// context-parameter types: `context(A) B.(D) -&gt; E`
    /// restores as <c>Ctx=[A]</c>, <c>Recv=B</c>, <c>Params=[D]</c>. kotc's BIR carries the same fact as the
    /// declaration-slot key `ctxFnType` instead, because a type node is rebuilt by many lowering passes.
    /// </summary>
    public sealed partial record Fn
    {
        public bool Equals(Fn? o) =>
            o is not null && Suspend == o.Suspend && Ret == o.Ret && SeqEq(Params, o.Params)
            && Recv == o.Recv && Clr == o.Clr && SeqEq(Ctx ?? System.Array.Empty<TypeNode>(), o.Ctx ?? System.Array.Empty<TypeNode>());
        public override int GetHashCode() => System.HashCode.Combine(Suspend, Ret, Params.Length, Recv, Clr, Ctx?.Length ?? 0);

        /// <summary>
        /// The delegate ARG list: an extension receiver (`P.() -> R`) is the delegate's FIRST argument on the CLR
        /// (`P.() -> R` = `KAction`1[P]` / `Func&lt;P,R&gt;`), so <c>Recv</c> — when present — is prepended to
        /// <c>Params</c>. Every delegate-shape reader (ilemit FuncType/SigTokenOf/FuncArity, mentions-tv) uses this
        /// so the emitted delegate + overload token match whether kotc kept the receiver in <c>Recv</c> (a restored
        /// `P.() -> R` param type) or flat in <c>Params</c> (a lambda-value closure). Non-receiver fn -> just Params.
        /// </summary>
        public TypeNode[] DelegateParams
        {
            get
            {
                if (Recv is null) return Params;
                var all = new TypeNode[Params.Length + 1];
                all[0] = Recv;
                System.Array.Copy(Params, 0, all, 1, Params.Length);
                return all;
            }
        }
    }

    /// <summary>
    /// `array`: <c>Array&lt;T&gt;</c>. An ABSENT <c>Rank</c> is the ECMA SZARRAY <c>T[]</c> — the vector, and
    /// the only array shape Kotlin source can spell. A PRESENT rank is the CIR-only general ARRAY: rank 2 or
    /// more is <c>T[,…]</c>, and rank 1 is the rare single-dimensional non-vector <c>T[*]</c>, which ECMA
    /// treats as a different type from <c>T[]</c> — reflection tells them apart with <c>IsSZArray</c>, and an
    /// external member may declare both. Every one of these distinctions exists for the same reason: without
    /// it two overloads produce one signature, and a reference that cannot tell them apart selects by luck.
    /// </summary>
    public sealed partial record Array
    {
        /// <summary>The general (non-vector) array of the given rank — <c>T[*]</c> at rank 1.</summary>
        public static Array General(TypeNode elem, int rank) => new(elem, rank, SzArray: false);

        public bool Equals(Array? other) => other is not null && Elem == other.Elem
            && Rank == other.Rank && SzArray == other.SzArray
            && SameVector(Sizes, other.Sizes) && SameVector(LowerBounds, other.LowerBounds);

        static bool SameVector(int[]? left, int[]? right) => ReferenceEquals(left, right)
            || left is not null && right is not null && left.AsSpan().SequenceEqual(right);

        public override int GetHashCode() =>
            System.HashCode.Combine(Elem, Rank, SzArray, Sizes?.Length, LowerBounds?.Length);
    }

    /// <summary>The CLR's own limit on array rank; a document beyond it describes no representable type.</summary>
    public const int MaxArrayRank = 32;

    /// <summary>
    /// `fnPtr`: an exact ECMA function-pointer signature, not a Kotlin function or CLR delegate.
    /// The raw signature header, generic arity and required parameter count retain calling-convention
    /// and sentinel facts independently of the recursively modifier-bearing return and parameter types.
    /// CIR-only: bir2cir resolves the corresponding Kotlin interop vocabulary into this physical type.
    /// </summary>
    public sealed partial record FnPtr
    {
        public bool Equals(FnPtr? other) => other is not null
            && CallingConvention == other.CallingConvention && GenericArity == other.GenericArity
            && RequiredParams == other.RequiredParams && Ret == other.Ret && SeqEq(Params, other.Params);
        public override int GetHashCode() => System.HashCode.Combine(
            CallingConvention, GenericArity, RequiredParams, Ret, Params.Length);
    }

    private static bool SeqEq(TypeNode[]? a, TypeNode[]? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null || a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++)
            if (a[i] != b[i]) return false;   // recurses through each variant's structural ==
        return true;
    }

    // --- Read: JsonElement -> TypeNode (dispatch on `t`, recursive, NO string-splitting) -------
    public static TypeNode Read(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object)
            throw new FormatException($"Type must be a JSON object, got {e.ValueKind}");
        string t = e.GetProperty("t").GetString()
                   ?? throw new FormatException("Type node missing `t` discriminator");
        switch (t)
        {
            case "fqn":
                return new Fqn(
                    e.GetProperty("name").GetString() ?? throw new FormatException("fqn missing name"),
                    e.TryGetProperty("args", out var args) ? ReadArray(args) : null)
                {
                    Assembly = e.TryGetProperty("assembly", out var asm) ? asm.GetString() : null,
                    KotlinAssembly = e.TryGetProperty("kotlinAssembly", out var origin) ? origin.GetString() : null,
                    ProducerRelative = e.TryGetProperty("producerRelative", out var relative) ? relative.GetBoolean() : null,
                    LocalDefinition = e.TryGetProperty("localDefinition", out var local) ? local.GetBoolean() : null,
                    Classifier = e.TryGetProperty("classifier", out var source)
                        ? new SourceClassifier(source.GetProperty("packageName").GetString()!,
                            source.GetProperty("ownerPath").EnumerateArray().Select(p => p.GetString()!).ToArray(),
                            source.GetProperty("name").GetString()!)
                        : null,
                };
            case "tv":
                return new Tv(
                    e.GetProperty("scope").GetString() ?? throw new FormatException("tv missing scope"),
                    e.GetProperty("i").GetInt32())
                {
                    DefinitelyNotNull = e.TryGetProperty("definitelyNotNull", out var dnn) ? dnn.GetBoolean() : null,
                };
            case "star":
                return new Star();
            case "projection":
            {
                var variance = e.GetProperty("variance").GetString();
                if (variance is not ("in" or "out"))
                    throw new FormatException($"projection.variance must be `in` or `out`, got `{variance}`");
                return new Projection(variance, Read(e.GetProperty("of")));
            }
            case "fn":
                return new Fn(
                    e.GetProperty("suspend").GetBoolean(),
                    Read(e.GetProperty("ret")),
                    ReadArray(e.GetProperty("params")),
                    e.TryGetProperty("recv", out var recv) ? Read(recv) : null,
                    e.TryGetProperty("clr", out var clr) ? clr.GetString() : null,
                    e.TryGetProperty("ctx", out var ctxA) ? ReadArray(ctxA) : null)
                    { Reflective = e.TryGetProperty("reflective", out var reflective) ? reflective.GetBoolean() : null };
            case "nullable":
                return new Nullable(Read(e.GetProperty("of")));
            case "oblivious":
                return new Oblivious(Read(e.GetProperty("of")));
            case "array":
            {
                // An absent `rank` is the vector. A PRESENT one names the general array — including rank 1,
                // the non-vector `T[*]` that ECMA keeps distinct from `T[]`. The CLR caps rank at 32, so a
                // value outside that describes nothing a metadata writer could emit.
                if (!e.TryGetProperty("rank", out var rk))
                    return new Array(Read(e.GetProperty("elem")));
                int rank = rk.GetInt32();
                if (rank < 1 || rank > MaxArrayRank)
                    throw new FormatException($"array.rank must be between 1 and {MaxArrayRank}, got {rank}");
                return Array.General(Read(e.GetProperty("elem")), rank);
            }
            case "byRef":
                return new ByRef(Read(e.GetProperty("of")));
            case "ptr":
                return new Ptr(Read(e.GetProperty("of")));
            case "fnPtr":
                return ReadFunctionPointer(e.GetProperty("cc").GetInt32(), e.GetProperty("genericArity").GetInt32(),
                    e.GetProperty("requiredParams").GetInt32(), Read(e.GetProperty("ret")), ReadArray(e.GetProperty("params")));
            case "mod":
                return new Mod(e.GetProperty("req").GetBoolean(), Read(e.GetProperty("m")), Read(e.GetProperty("of")));
            default:
                throw new FormatException($"unknown Type discriminator `t`=\"{t}\"");
        }
    }

    private static TypeNode[] ReadArray(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Array)
            throw new FormatException($"expected a JSON array of Types, got {e.ValueKind}");
        var list = new List<TypeNode>(e.GetArrayLength());
        foreach (var item in e.EnumerateArray()) list.Add(Read(item));
        return list.ToArray();
    }

    /// <summary>Read an already-materialized, mutable JSON tree without serializing the type.</summary>
    public static TypeNode Read(JsonNode? node)
    {
        // Customized JsonValues can serialize as objects (or arrays), not just CLR scalars.
        if (node is not JsonObject) node = node?.DeepClone();
        if (node is not JsonObject e)
            throw new FormatException($"Type must be a JSON object, got {node?.GetValueKind() ?? JsonValueKind.Null}");
        string t = ReadString(Required(e, "t"))
            ?? throw new FormatException("Type node missing `t` discriminator");
        switch (t)
        {
            case "fqn":
                return new Fqn(
                    ReadString(Required(e, "name")) ?? throw new FormatException("fqn missing name"),
                    TryProperty(e, "args", out var args) ? ReadArray(args) : null)
                {
                    Assembly = TryProperty(e, "assembly", out var asm) ? ReadString(asm) : null,
                    KotlinAssembly = TryProperty(e, "kotlinAssembly", out var origin) ? ReadString(origin) : null,
                    ProducerRelative = TryProperty(e, "producerRelative", out var relative) ? ReadBoolean(relative) : null,
                    LocalDefinition = TryProperty(e, "localDefinition", out var local) ? ReadBoolean(local) : null,
                    Classifier = TryProperty(e, "classifier", out var source)
                        ? ReadClassifier(source) : null,
                };
            case "tv":
                return new Tv(ReadString(Required(e, "scope")) ?? throw new FormatException("tv missing scope"),
                    ReadInt32(Required(e, "i")))
                {
                    DefinitelyNotNull = TryProperty(e, "definitelyNotNull", out var dnn) ? ReadBoolean(dnn) : null,
                };
            case "star":
                return new Star();
            case "projection":
            {
                var variance = ReadString(Required(e, "variance"));
                if (variance is not ("in" or "out"))
                    throw new FormatException($"projection.variance must be `in` or `out`, got `{variance}`");
                return new Projection(variance, Read(Required(e, "of")));
            }
            case "fn":
                return new Fn(ReadBoolean(Required(e, "suspend")), Read(Required(e, "ret")),
                    ReadArray(Required(e, "params")),
                    TryProperty(e, "recv", out var recv) ? Read(recv) : null,
                    TryProperty(e, "clr", out var clr) ? ReadString(clr) : null,
                    TryProperty(e, "ctx", out var ctx) ? ReadArray(ctx) : null)
                    { Reflective = TryProperty(e, "reflective", out var reflective) ? ReadBoolean(reflective) : null };
            case "nullable":
                return new Nullable(Read(Required(e, "of")));
            case "oblivious":
                return new Oblivious(Read(Required(e, "of")));
            case "array":
                return ArrayFromWire(Read(Required(e, "elem")), TryProperty(e, "rank", out var rk) ? ReadInt32(rk) : null,
                    TryProperty(e, "sizes", out var sizes) ? ReadIntegerVector(sizes) : null,
                    TryProperty(e, "lowerBounds", out var bounds) ? ReadIntegerVector(bounds) : null);
            case "byRef":
                return new ByRef(Read(Required(e, "of")));
            case "ptr":
                return new Ptr(Read(Required(e, "of")));
            case "fnPtr":
                return ReadFunctionPointer(ReadInt32(Required(e, "cc")), ReadInt32(Required(e, "genericArity")),
                    ReadInt32(Required(e, "requiredParams")), Read(Required(e, "ret")), ReadArray(Required(e, "params")));
            case "mod":
                return new Mod(ReadBoolean(Required(e, "req")), Read(Required(e, "m")), Read(Required(e, "of")));
            default:
                throw new FormatException($"unknown Type discriminator `t`=\"{t}\"");
        }
    }

    internal static FnPtr ReadFunctionPointer(int convention, int arity, int required, TypeNode result, TypeNode[] parameters)
    {
        if (convention is < 0 or > 255 || arity < 0 || required < 0 || required > parameters.Length)
            throw new FormatException("Function-pointer header, arity or required parameter count is malformed");
        return new FnPtr(convention, arity, required, result, parameters);
    }

    // These are model/wire projections and cross-field invariants, not type lowering.
    static int[] ReadIntegerVector(JsonNode? node)
        => (node as JsonArray ?? node?.DeepClone() as JsonArray
            ?? throw new FormatException("ArrayShape vectors must be arrays")).Select(ReadInt32).ToArray();

    internal static Array ArrayFromWire(TypeNode elem, int? rank, int[]? sizes = null, int[]? lowerBounds = null)
    {
        var array = new Array(elem, rank ?? 1, rank is null) { Sizes = sizes, LowerBounds = lowerBounds };
        if (!ValidArrayWire(array)) throw new FormatException("Malformed array shape");
        return array;
    }

    static bool ValidArrayWire(Array node) => node.Rank is >= 1 and <= MaxArrayRank
        && (!node.SzArray || node.Rank == 1)
        && (node.Sizes is null && node.LowerBounds is null
            || !node.SzArray && node.Sizes is { } sizes && node.LowerBounds is { } lowerBounds
                && sizes.Length <= node.Rank && lowerBounds.Length <= node.Rank
                && sizes.All(size => size is >= 0 and <= 0x1fffffff)
                && lowerBounds.All(bound => bound is >= -0x10000000 and <= 0x0fffffff));

    internal static void ValidateArrayWire(Array node)
    {
        if (!ValidArrayWire(node)) throw new ArgumentException("Malformed array shape");
    }

    internal static void ValidateFunctionPointerWire(FnPtr node)
    {
        if (node.CallingConvention is < 0 or > 255 || node.GenericArity < 0
            || node.RequiredParams < 0 || node.RequiredParams > node.Params.Length)
            throw new ArgumentException("Malformed function-pointer shape");
    }

    private static JsonNode? Required(JsonObject e, string name) =>
        TryProperty(e, name, out var value) ? value : throw new KeyNotFoundException(name);

    private static bool TryProperty(JsonObject e, string name, out JsonNode? value)
    {
        // JsonElement property names are ordinal, regardless of JsonNodeOptions on a generated tree.
        if (e.Options?.PropertyNameCaseInsensitive != true) return e.TryGetPropertyValue(name, out value);
        foreach (var property in e)
            if (property.Key == name) { value = property.Value; return true; }
        value = null;
        return false;
    }

    // DeepClone normalizes customized JsonValues using their own serialization contract, while
    // ordinary scalar clones retain their value. Reading the original CLR value directly can bypass
    // custom converters or number handling. Only scalar values, never whole types, take this path.
    private static string? ReadString(JsonNode? node)
    {
        node = node?.DeepClone();
        if (node is null) return null;
        if (node is JsonValue value && value.TryGetValue<string>(out var s)
            && s.AsSpan().IndexOfAnyInRange('\uD800', '\uDFFF') < 0) return s;
        // JSON writing replaces unpaired UTF-16 surrogates; do not preserve an invalid CLR string.
        return JsonSerializer.SerializeToElement(node).GetString();
    }

    private static bool ReadBoolean(JsonNode? node)
    {
        node = node?.DeepClone();
        return node is JsonValue value && value.TryGetValue<bool>(out var b) ? b
            : JsonSerializer.SerializeToElement(node).GetBoolean();
    }

    private static int ReadInt32(JsonNode? node)
    {
        node = node?.DeepClone();
        return node is JsonValue value && value.TryGetValue<int>(out var i) ? i
            : JsonSerializer.SerializeToElement(node).GetInt32();
    }

    private static SourceClassifier ReadClassifier(JsonNode? node)
    {
        if (node is not JsonObject) node = node?.DeepClone();
        if (node is not JsonObject source)
            throw new InvalidOperationException("classifier must be an object with an ownerPath array");
        var ownerPath = Required(source, "ownerPath");
        var owners = ownerPath as JsonArray ?? ownerPath?.DeepClone() as JsonArray
            ?? throw new InvalidOperationException("classifier.ownerPath must be an array");
        // Match the existing JsonElement classifier contract, including its nullable string values.
        return new SourceClassifier(ReadString(Required(source, "packageName"))!,
            owners.Select(p => ReadString(p)!).ToArray(), ReadString(Required(source, "name"))!);
    }

    private static TypeNode[] ReadArray(JsonNode? node)
    {
        if (node is not JsonArray) node = node?.DeepClone();
        if (node is not JsonArray array)
            throw new FormatException($"expected a JSON array of Types, got {node?.GetValueKind() ?? JsonValueKind.Null}");
        var result = new TypeNode[array.Count];
        for (int i = 0; i < result.Length; i++) result[i] = Read(array[i]);
        return result;
    }

    // --- Write: TypeNode -> JsonNode (insertion order = field order; required first, optional last) ---
    public static JsonNode Write(TypeNode t)
    {
        switch (t)
        {
            case Fqn f:
            {
                var o = new JsonObject { ["t"] = "fqn", ["name"] = f.Name };
                if (f.Args is not null) o["args"] = WriteArray(f.Args);
                if (f.Classifier is { } source)
                    o["classifier"] = new JsonObject {
                        ["packageName"] = source.PackageName,
                        ["ownerPath"] = new JsonArray(source.OwnerPath.Select(p => (JsonNode?)JsonValue.Create(p)).ToArray()),
                        ["name"] = source.Name,
                    };
                if (f.Assembly != null) o["assembly"] = f.Assembly;
                if (f.KotlinAssembly != null) o["kotlinAssembly"] = f.KotlinAssembly;
                if (f.ProducerRelative is bool relative) o["producerRelative"] = relative;
                if (f.LocalDefinition is bool local) o["localDefinition"] = local;
                return o;
            }
            case Tv v:
            {
                var o = new JsonObject { ["t"] = "tv", ["scope"] = v.Scope, ["i"] = v.I };
                if (v.DefinitelyNotNull is bool dnn) o["definitelyNotNull"] = dnn;
                return o;
            }
            case Star:
                return new JsonObject { ["t"] = "star" };
            case Projection p:
                if (p.Variance is not ("in" or "out"))
                    throw new ArgumentException($"projection variance must be `in` or `out`, got `{p.Variance}`");
                return new JsonObject { ["t"] = "projection", ["variance"] = p.Variance, ["of"] = Write(p.Of) };
            case Fn fn:
            {
                var o = new JsonObject
                {
                    ["t"] = "fn",
                    ["suspend"] = fn.Suspend,
                    ["ret"] = Write(fn.Ret),
                    ["params"] = WriteArray(fn.Params),
                };
                if (fn.Recv is not null) o["recv"] = Write(fn.Recv);
                if (fn.Reflective is bool reflective) o["reflective"] = reflective;
                if (fn.Clr is not null) o["clr"] = fn.Clr;
                if (fn.Ctx is { Length: > 0 }) o["ctx"] = WriteArray(fn.Ctx);
                return o;
            }
            case Nullable n:
                return new JsonObject { ["t"] = "nullable", ["of"] = Write(n.Of) };
            case Oblivious ob:
                return new JsonObject { ["t"] = "oblivious", ["of"] = Write(ob.Of) };
            case Array a:
            {
                ValidateArrayWire(a);
                var o = new JsonObject { ["t"] = "array", ["elem"] = Write(a.Elem) };
                // The vector omits its rank; every general array states one, rank 1 included — that is the
                // only thing separating `T[*]` from `T[]` in this document.
                if (!a.SzArray) o["rank"] = a.Rank;
                if (a.Sizes is { } sizes && a.LowerBounds is { } bounds)
                {
                    o["sizes"] = new JsonArray(sizes.Select(size => (JsonNode?)JsonValue.Create(size)).ToArray());
                    o["lowerBounds"] = new JsonArray(bounds.Select(bound => (JsonNode?)JsonValue.Create(bound)).ToArray());
                }
                return o;
            }
            case ByRef b:
                return new JsonObject { ["t"] = "byRef", ["of"] = Write(b.Of) };
            case Ptr p:
                return new JsonObject { ["t"] = "ptr", ["of"] = Write(p.Of) };
            case FnPtr pointer:
                if (pointer.CallingConvention is < 0 or > 255 || pointer.GenericArity < 0
                    || pointer.RequiredParams < 0 || pointer.RequiredParams > pointer.Params.Length)
                    throw new ArgumentException("Function-pointer header, arity or required parameter count is malformed");
                return new JsonObject {
                    ["t"] = "fnPtr", ["cc"] = pointer.CallingConvention,
                    ["genericArity"] = pointer.GenericArity, ["requiredParams"] = pointer.RequiredParams,
                    ["ret"] = Write(pointer.Ret), ["params"] = WriteArray(pointer.Params),
                };
            case Mod m:
                return new JsonObject { ["t"] = "mod", ["req"] = m.Req, ["m"] = Write(m.M), ["of"] = Write(m.Of) };
            default:
                throw new ArgumentException($"unknown TypeNode variant {t.GetType().Name}");
        }
    }

    private static JsonArray WriteArray(TypeNode[] ts)
    {
        var arr = new JsonArray();
        foreach (var t in ts) arr.Add(Write(t));
        return arr;
    }

    /// <summary>Compact canonical JSON string of a type, sharing kotc's logical type contract.</summary>
    public static string ToJson(TypeNode t) =>
        TypeToJson(t);

    /// <summary>Parse a canonical type JSON string back into a <see cref="TypeNode"/>.</summary>
    public static TypeNode Parse(string json)
    {
        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(json), new JsonReaderOptions { MaxDepth = BirJson.MaxDepth });
        if (!reader.Read()) throw new FormatException();
        var result = ReadJson(ref reader);
        if (reader.Read()) throw new FormatException();
        return result;
    }

    private static string TypeToJson(TypeNode type)
    {
        var output = new System.Buffers.ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(output, new JsonWriterOptions { MaxDepth = BirJson.MaxDepth }))
            WriteJson(writer, type);
        return Encoding.UTF8.GetString(output.WrittenSpan);
    }
}
