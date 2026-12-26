using System.Collections.Generic;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Fold names while their Kotlin identities are still available; never drop evaluation of a receiver.
// Dynamic and reified literals instead resolve against the runtime declaration's classifier metadata.
// CLR storage tokens (including the element type used for array allocation) are not Kotlin literals.
static class KClassMemberBinding
{
    // Kotlin builtin types that are FINAL (no subtypes), so a bound `value::class` on one is statically resolvable
    // (runtime class == static type) and const-folding to the Kotlin name is sound. Most are also CLR-RENAMED (the
    // primitive tower -> System.Int32/…, String -> System.String, the specialized arrays -> int[]/…), so the fold is
    // what restores the Kotlin name; Unit/Nothing keep their Kotlin name but are included so a `Unit` local's `::class`
    // folds uniformly. (`kotlin.Array<T>` is a distinct `{t:array}` token, not an Fqn — its bound case is a follow-up.)
    static readonly HashSet<string> KnownFinal = new()
    {
        "kotlin.Int", "kotlin.Long", "kotlin.Short", "kotlin.Byte",
        "kotlin.UInt", "kotlin.ULong", "kotlin.UShort", "kotlin.UByte",
        "kotlin.Double", "kotlin.Float", "kotlin.Boolean", "kotlin.Char",
        "kotlin.String", "kotlin.Unit", "kotlin.Nothing",
        "kotlin.IntArray", "kotlin.LongArray", "kotlin.ShortArray", "kotlin.ByteArray",
        "kotlin.DoubleArray", "kotlin.FloatArray", "kotlin.BooleanArray", "kotlin.CharArray",
        "kotlin.UIntArray", "kotlin.ULongArray", "kotlin.UShortArray", "kotlin.UByteArray",
    };

    internal static BirAttribute Identity(ReferenceMetadataIndex refs, string token, string declaration, string name, bool local) => new() {
        Attr = new TypeNode.Fqn(RoundtripMetadata.RuntimeClassifierAttribute),
        LocalCtorIndex = RoundtripMetadata.CompilerCarrierConstructorIndex,
        ArgTypes = new TypeNode[] { refs.PlatformTypeNode("System.Type"), refs.PlatformTypeNode("System.Type"),
            new TypeNode.Fqn("System.String"), new TypeNode.Fqn("System.Boolean") },
        Args = new IBirAttributeValue[] {
            new BirClassReference { Type = new TypeNode.Fqn(token), DefinitionToken = true },
            new BirClassReference { Type = new TypeNode.Fqn(declaration), DefinitionToken = true },
            new BirConstant { Type = new TypeNode.Fqn("System.String"), Value = new BirLiteral.TextLiteral(name) },
            new BirConstant { Type = new TypeNode.Fqn("System.Boolean"), Value = new BirLiteral.BooleanLiteral(local) },
        },
    };

    internal static void BindDeclarations(IReadOnlyList<BirFileDeclaration> roots,
        IReadOnlyDictionary<string, string> carriers, ReferenceMetadataIndex refs)
    {
        var types = roots.SelectMany(root => root.Types.OrEmpty()).ToArray();
        // A static carrier relocates the whole subtree. Runtime KClass cannot
        // read FIR, and the physical enclosing type is not the Kotlin parent.
        var children = types.Where(t => t.NestedIn.HasValue).ToLookup(t => t.NestedIn.Value, StringComparer.Ordinal);
        foreach (var host in types.Where(t => t.StaticCarrier.HasValue)) BindMovedChildren(host.Name.Value);

        void BindMovedChildren(string host)
        {
            foreach (var type in children[host])
            {
                if (type.Generated.OrDefault() || type.StaticCarrier.HasValue ||
                    type is BirClassDefinition { LocalClassifierName.HasValue: true }) continue;
                var name = type.Name.Value;
                // Existential synthesis already attached the classifier/declaration pair.
                if (!carriers.ContainsKey(name))
                    type.Attrs = type.Attrs.OrEmpty().Append(Identity(refs, name, name, name, false)).ToArray();
                BindMovedChildren(name);
            }
        }

        foreach (var type in types.OfType<BirClassDefinition>()) {
            if (type.LocalClassifierName.OrDefault() is not string sourceName) continue;
            var owner = type.Name.Value;
            type.Attrs = type.Attrs.OrEmpty().Append(Identity(refs, carriers.GetValueOrDefault(owner, owner), owner, sourceName, true)).ToArray();
            type.LocalClassifierName = default;
        }
    }

    public static void Apply(BirFileDeclaration root, Func<string, string, string, int, bool, bool> selectsStdlib,
        ReferenceMetadataIndex refs, LocalClassifierNames classifiers = null)
    {
        var locals = root.Types.OrEmpty().OfType<BirClassDefinition>().Where(type => type.LocalClassifierName.HasValue)
            .Select(type => type.Name.Value).ToHashSet(StringComparer.Ordinal);
        BirGraphValue Walk(BirGraphValue node)
        {
            if (node is IBirExecutablePayload or BirAttribute) return node;
            // The selected KClass getter decides the fold; a property merely spelled like it is not that getter.
            if (node is BirCallInstance call && call.Prop.OrDefault() == "get" && call.DeclarationId.OrDefault() is { } id
                && (selectsStdlib(id, "kotlin.reflect.KClass", "simpleName", 0, false) ? "simpleName"
                    : selectsStdlib(id, "kotlin.reflect.KClass", "qualifiedName", 0, false) ? "qualifiedName" : null) is { } member
                && call.Recv.OrDefault() is IBirExpression receiver && StaticKotlinFqn(receiver, refs, classifiers) is string name
                && !locals.Contains(name))
                return new BirConstant { Type = new TypeNode.Fqn("kotlin.String"),
                    Value = new BirLiteral.TextLiteral(member == "simpleName" ? SimpleOf(name) : name) };
            node.VisitChildSlots(slot => slot.Replace(Walk(slot.Value)));
            if (node is BirClassReference source) {
                ReflectedKotlinType.BindKnownLiteral(source, refs);
                if (source.ReifiedLiteral.OrDefault() && KotlinTypeWitness.Variable(source.Type.Value) != null)
                    return source; // The witness pass owns a still-open reified argument.
            }
            IBirExpression operand;
            if (node is BirRuntimeClass runtime) operand = runtime;
            else if (node is BirClassReference literal && (literal.ReifiedLiteral.OrDefault()
                || literal.Type.OrDefault() is TypeNode.Fqn f && locals.Contains(f.Name))) {
                literal.ReifiedLiteral = default;
                operand = literal;
            } else return node;
            var type = ClrMemberResolution.CoreOwner(refs, "System.Type");
            return LocalRuntimeStaticCalls.Call("DotKt.Runtime.CompilerServices.ReflectionRuntimeKt",
                "runtimeKClass", type, [type], null, operand);
        }
        Walk(root);
    }

    // The statically-known Kotlin FQN a `::class` receiver names, or null when the class is only known at run time.
    static string StaticKotlinFqn(IBirExpression recv, ReferenceMetadataIndex refs, LocalClassifierNames classifiers) => recv switch
    {
        // Unbound class literal — the token IS the literal type; always resolvable (finality is irrelevant, it is a type,
        // not a reflected instance).
        BirClassReference value => FqnOf(value.Type.OrDefault(), refs, classifiers),
        // Bound `value::class` — resolvable iff the value's static type is a known-final builtin (runtime class == static
        // type) AND folding the receiver away drops no evaluation. That last test is Q2 of the value questions
        // (bir-common/ValueStability.cs), asked here for the same reason CallEvalLowering asks it of a binding nothing
        // reads: this fold makes the receiver unread, so it may only be removed where evaluating it is unobservable.
        // A classRef names its referent, not its System.Type value: folding
        // (Int::class)::class as though that token were an Int would be wrong.
        BirRuntimeClass value when value.E.OrDefault() is BirGraphNode e && ValueStability.IsDroppable(e.Tag)
            && e is not BirClassReference
            && FqnOf(e.ResultTypeStamp ?? e.ExplicitSourceType, refs) is string st && KnownFinal.Contains(st) => st,
        _ => null,
    };

    // The Kotlin FQN a type slot names — the bare Fqn, or a nullable-of-Fqn unwrapped to its core (an inline-spliced
    // `T::class` with a nullable T arg, or a `String?` receiver; the Kotlin answer is the non-null identity's name).
    // Null for any other token shape (tv/array/fn), which the caller routes to the run-time read instead of folding.
    static string FqnOf(TypeNode typeNode, ReferenceMetadataIndex refs, LocalClassifierNames classifiers = null) => typeNode switch
    {
        TypeNode.Fqn { DeclarationAssembly: null } f when classifiers?.Source(f.Name) is string name && name != f.Name => name,
        TypeNode.Fqn f => ReflectedKotlinType.CollectionLiteralName(f.Name) ?? ReflectedKotlinType.SourceName(f),
        TypeNode.Nullable nullable => FqnOf(nullable.Of, refs, classifiers),
        _ => null,
    };

    // simpleName = the segment after the last `.` (a nested class's `Outer.Inner` -> `Inner`); the whole name otherwise.
    static string SimpleOf(string fqn)
    {
        int dot = fqn.LastIndexOf('.');
        return dot >= 0 ? fqn.Substring(dot + 1) : fqn;
    }

    internal static void SelfTest()
    {
        BirCallInstance Name(IBirExpression receiver) => new() { Target = BirInstanceTarget.Kotlin(new TypeNode.Fqn("kotlin.reflect.KClass"), "stdlib-kclass-simpleName"),
            Method = "simpleName", Prop = "get", Recv = OptionalField<IBirExpression>.Of(receiver) };
        bool Selects(string id, string owner, string name, int parameters, bool isStatic) =>
            id == "stdlib-kclass-" + name && owner == "kotlin.reflect.KClass" && parameters == 0 && !isStatic;
        // A same-spelled getter that is not the selected KClass declaration is never folded.
        var homonym = Name(new BirClassReference { Type = new TypeNode.Fqn("Probe.Outer.Inner") });
        homonym.Target = homonym.Target.WithDeclarationId("user-simpleName");
        var effect = Name(new BirRuntimeClass { E = new BirCallStatic { Method = "effect", Sty = new TypeNode.Fqn("kotlin.String") } });
        var token = Name(new BirRuntimeClass { E = new BirClassReference { Type = new TypeNode.Fqn("kotlin.Int") } });
        var n = new BirParameter { Name = "n", Type = new TypeNode.Fqn("kotlin.Int") };
        var statements = new[] {
            new BirExpressionStatement { Expr = Name(new BirClassReference { Type = new TypeNode.Nullable(new TypeNode.Fqn("Probe.Outer.Inner")) }) },
            new BirExpressionStatement { Expr = Name(new BirRuntimeClass { E = new BirLocal { Binding = n.Binding, Sty = n.Type } }) },
            new BirExpressionStatement { Expr = effect }, new BirExpressionStatement { Expr = token },
            new BirExpressionStatement { Expr = homonym },
        };
        var method = new BirFunctionDeclaration { Name = "use", Params = new[] { n }, Body = statements.Cast<IBirStatement>().ToArray() };
        var root = new BirFileDeclaration { Methods = new[] { method } };
        Apply(root, Selects, ReferenceMetadataIndex.Build(new[] { typeof(object).Assembly.Location }));
        if (!ReferenceEquals(root.Methods.Value[0], method) || !ReferenceEquals(statements[4].Expr.Value, homonym)
            || statements[0].Expr.Value is not BirConstant { Value.Value: BirLiteral.TextLiteral { Value: "Inner" } }
            || statements[1].Expr.Value is not BirConstant { Value.Value: BirLiteral.TextLiteral { Value: "Int" } }
            || !ReferenceEquals(statements[2].Expr.Value, effect) || !ReferenceEquals(statements[3].Expr.Value, token))
            throw new InvalidOperationException("Typed KClass fold lost identity, Kotlin names, receiver evaluation or token type semantics");
    }
}
