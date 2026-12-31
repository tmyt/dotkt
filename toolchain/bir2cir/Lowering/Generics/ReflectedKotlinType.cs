using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Build the reflection value before Kotlin classifier/projection information is
// erased. A variable leaf belongs to the caller's Kotlin type witness, never
// to the CLR storage type of the generic parameter.
static class ReflectedKotlinType
{
    // Nominal declaration tokens in the CLR stdlib. Multiple Kotlin declarations can have
    // the same @ClrTypeAlias; this association must be selected before physical erasure.
    static readonly Dictionary<string, TypeNode.Fqn> CollectionLiterals = new[] {
        "Iterable", "MutableIterable", "Collection", "MutableCollection", "List", "MutableList",
        "Set", "MutableSet", "Map", "MutableMap", "ArrayList", "HashSet",
    }.ToDictionary(name => "kotlin.collections." + name,
        name => new TypeNode.Fqn("DotKt.Runtime.CompilerServices." + name + "Literal"), StringComparer.Ordinal);
    internal static TypeNode CollectionLiteral(TypeNode type, ReferenceMetadataIndex refs) => type switch {
        TypeNode.Nullable n => CollectionLiteral(n.Of, refs),
        TypeNode.Oblivious o => CollectionLiteral(o.Of, refs),
        TypeNode.Fqn f when CollectionLiterals.GetValueOrDefault(SourceName(f)) is { } token =>
            refs == null ? token : refs.CompilerRuntimeDeclaration(token.Name),
        _ => null,
    };
    static readonly Dictionary<string, string> LiteralNames = CollectionLiterals.ToDictionary(
        binding => binding.Value.Name, binding => binding.Key, StringComparer.Ordinal);
    internal static string CollectionLiteralName(string token) => LiteralNames.GetValueOrDefault(token);
    internal static string SourceName(TypeNode.Fqn f) => f.Classifier is { } logical
        ? string.Join(".", new[] { logical.PackageName }.Concat(logical.OwnerPath).Append(logical.Name).Where(part => part.Length != 0))
        : f.Name;

    static TypeNode RepresentationLiteral(TypeNode type, ReferenceMetadataIndex references)
    {
        if (type is not TypeNode.Fqn source || references?.SelectedRepresentationReflectionToken(source) is not { } token)
            return null;
        var name = ReferenceMetadataReader.StripGenericArity(source.Name);
        var separator = name.LastIndexOf('.');
        // Carry the source display identity through early literal binding;
        // the selected CLR token's own name is only a storage detail.
        return token with { Classifier = source.Classifier ?? new TypeNode.SourceClassifier(
            separator < 0 ? "" : name[..separator], [], name[(separator + 1)..]) };
    }

    static readonly TypeNode String = new TypeNode.Fqn("kotlin.String"), Boolean = new TypeNode.Fqn("kotlin.Boolean");
    const string KTypeName = "kotlin.reflect.KType", ProjectionName = "kotlin.reflect.KTypeProjection";
    internal static BirFileDeclaration Apply(BirFileDeclaration root, SourceHelperBinder helpers, ReferenceMetadataIndex references)
    {
        BirGraphValue Lower(BirGraphValue node)
        {
            node.VisitChildSlots(slot => {
                var child = slot.Value;
                var lowered = Lower(child);
                if (!ReferenceEquals(child, lowered)) slot.Replace(lowered);
            });
            if (node is BirClassReference reference)
            {
                if (reference.Type.OrDefault() is TypeNode.Fn fn)
                {
                    if (fn.Reflective == true && !fn.Suspend) reference.Type = ReflectiveCallableClassifier(references);
                    else if (reference.ReifiedLiteral.HasValue && references != null && BirTypeLowering.IsWideFunction(fn))
                        return FunctionValueRepresentation.WideFunctionClassCall(KotlinTypeWitness.ConstantValue(fn.DelegateParams.Length), references);
                }
                BindKnownLiteral(reference, references);
            }
            return node switch {
                BirReflectedParameter parameter => (BirGraphValue)Declared(parameter, helpers, value => value),
                BirReflectedType reflected => (BirGraphValue)Value(reflected.Operand.Value, helpers,
                    projections: Projections(reflected, helpers, value => value)),
                _ => node,
            };
        }
        return (BirFileDeclaration)Lower(root);
    }

    // Defaults and inline bodies may acquire their source type in the consumer.
    // Physical typeof operands never carry this source-literal fact.
    internal static void BindKnownLiteral(BirClassReference reference, ReferenceMetadataIndex references)
    {
        if (!reference.ReifiedLiteral.HasValue || KotlinTypeWitness.Variable(reference.Type.Value) != null) return;
        if (references?.UnsignedView(reference.Type.Value) != null) {
            // Keep the selected Kotlin head in any executable payload. The
            // classifier projection later names the nominal carrier, not its storage.
            reference.KotlinClassifierRef = true;
            reference.ReifiedLiteral = default;
        }
        else if ((RepresentationLiteral(reference.Type.Value, references)
            ?? CollectionLiteral(reference.Type.Value, references)) is { } token) {
            reference.Type = token;
            reference.ReifiedLiteral = default;
        }
        else if (!reference.ReifiedLiteral.Value)
        {
            // An authored CLR generic class literal denotes the open declaration,
            // not the physical storage for a value with star-projected arguments.
            if (reference.Type.Value is TypeNode.Fqn { Assembly: not null } classifier)
                reference.Type = references.OpenNativeClassLiteral(classifier);
            reference.ReifiedLiteral = default;
        }
    }

    internal static IBirExpression[] Projections(BirReflectedType reflected, SourceHelperBinder helpers,
        Func<IBirExpression, IBirExpression> lower) => reflected.ArgumentShapes.OrDefault()?.Select(p =>
            MakeProjection(p.Variance.Value, p.Shape.HasValue ? lower(p.Shape.Value) : null, helpers)).ToArray();

    internal static IBirExpression Declared(BirReflectedParameter p, SourceHelperBinder helpers,
        Func<IBirExpression, IBirExpression> lower) => Parameter((TypeNode.Fqn)p.Owner.Value, p.DeclarationId.Value,
            p.Index.Value, new BirTypeParameter { Name = p.Name.Value, Variance = p.Variance.Value, Reified = p.Reified.Value },
            p.Nullable.Value, new BirNewArray { Elem = helpers.StdlibClassifier(KTypeName), Elems = p.Bounds.Value.Select(lower).ToArray() }, helpers);

    const string RuntimeOwner = "DotKt.Runtime.CompilerServices.ReflectedTypeRuntimeKt";

    static IBirExpression MakeProjection(string variance, IBirExpression shape, SourceHelperBinder helpers)
    {
        var method = variance switch {
            "star" => "reflectedStar", "in" => "reflectedIn", "out" => "reflectedOut", "invariant" => "reflectedInvariant",
            _ => throw new InvalidOperationException("Invalid reflected projection " + variance),
        };
        var result = helpers.StdlibClassifier(ProjectionName);
        return helpers.Create(new(RuntimeOwner, method, shape == null ? [] : [helpers.StdlibClassifier(KTypeName)],
            shape == null ? [] : [shape], result)) with { Sty = result };
    }

    internal static IBirExpression Value(TypeNode source, SourceHelperBinder helpers,
        Func<TypeNode.Tv, bool, IBirExpression> variable = null, Func<TypeNode, TypeNode> selectClassifier = null,
        IBirExpression[] projections = null)
    {
        var nullable = source is TypeNode.Nullable;
        var core = source is TypeNode.Nullable n ? n.Of : source;
        if (core is TypeNode.Oblivious oblivious) return Value(oblivious.Of, helpers, variable, selectClassifier, projections);
        if (core is TypeNode.Tv tv)
        {
            if (variable != null) return variable(tv, nullable);
            var leaf = new BirReflectedType { Operand = tv };
            // T? is a Kotlin reflection modifier, not the nullable CLR storage slot.
            return nullable ? Call("reflectedWitnessType", [new TypeNode.Fqn("kotlin.Any"), Boolean],
                [leaf, new BirConstant { Type = Boolean, Value = new BirLiteral.BooleanLiteral(true) }],
                helpers.StdlibClassifier(KTypeName)) : leaf;
        }
        var (name, classifier, arguments) = core switch {
            TypeNode.Fqn f => (SourceName(f), (TypeNode)(f with { Args = f.Args?.Select(_ => (TypeNode)new TypeNode.Star()).ToArray() }), f.Args ?? []),
            TypeNode.Array array => ("kotlin.Array", (TypeNode)(array with { Elem = new TypeNode.Star() }), new[] { array.Elem }),
            TypeNode.Fn fn => Function(fn, helpers.References),
            _ => throw new InvalidOperationException($"No Kotlin reflected classifier for {core}"),
        };
        var projection = helpers.StdlibClassifier(ProjectionName);
        var classifierHead = helpers.StdlibClassifier("kotlin.reflect.KClassifier");
        var classifierType = new TypeNode.Nullable(classifierHead);
        IBirExpression token = core is TypeNode.Fn wide && wide.Reflective != true && BirTypeLowering.IsWideFunction(wide)
            && helpers.References is { } refs
            ? FunctionValueRepresentation.WideFunctionClassCall(KotlinTypeWitness.ConstantValue(wide.DelegateParams.Length), refs)
            : classifier == null ? new BirConstant { Type = classifierType, Value = new BirLiteral.NullLiteral() }
            : new BirClassReference { Type = RepresentationLiteral(core, helpers.References)
                ?? CollectionLiteral(core, helpers.References) ?? selectClassifier?.Invoke(classifier) ?? classifier,
                KotlinClassifierRef = true };
        var markedNullable = new BirConstant { Type = Boolean, Value = new BirLiteral.BooleanLiteral(nullable) };
        var argumentTypes = new TypeNode.Array(projection);
        var argumentValues = new BirNewArray { Elem = projection, Elems = projections ?? arguments.Select(Project).ToArray() };
        // A selected CLR declaration has a token-based display name. A Kotlin
        // declaration may merely share its storage; keep its own source name.
        if (core is TypeNode.Fqn { Assembly: not null, KotlinAssembly: null } scoped
            && helpers.References?.FindSelectedType(scoped) is { } definition
            && !ReferenceMetadataReader.IsDotKtEmittedAssembly(definition.Assembly))
            return Call("reflectedNativeType", [classifierHead, Boolean, argumentTypes],
                [token, markedNullable, argumentValues], helpers.StdlibClassifier(KTypeName));
        return Call("reflectedType", [String, classifierType, Boolean, argumentTypes],
            [new BirConstant { Type = String, Value = new BirLiteral.TextLiteral(name) }, token, markedNullable, argumentValues],
            helpers.StdlibClassifier(KTypeName));

        IBirExpression Project(TypeNode argument) => argument switch {
            TypeNode.Star => MakeProjection("star", null, helpers),
            TypeNode.Projection p => MakeProjection(p.Variance, Value(p.Of, helpers, variable, selectClassifier), helpers),
            _ => MakeProjection("invariant", Value(argument, helpers, variable, selectClassifier), helpers),
        };
        BirCallStatic Call(string method, TypeNode[] signature, IBirExpression[] values, TypeNode result) =>
            helpers.Create(new(RuntimeOwner, method, signature, values, result)) with { Sty = result };
    }

    // Capture the Kotlin shape before representation passes rewrite the caller's type arguments.
    // Class literals and variable leaves then flow through the same passes as a direct typeOf.
    internal static void CaptureCalls(BirFileDeclaration root, NullableWitnessDemand reflected, SourceHelperBinder helpers,
        ReflectedDeclarationParameters declarations)
    {
        Walk(root, new(null, null, null, null, declarations));
        void Walk(BirGraphValue node, ReflectedDeclarationParameters.Scope scope)
        {
            if (node is IBirExecutablePayload) return;
            if (node is BirLocalFunction local)
            {
                var source = local.Decl.Value;
                var declaration = local.Binders.HasValue ? new ReflectedDeclarationParameters.Declaration(
                    null, null, source.TypeParams.Value, Binders: local.Binders.Value) : null;
                local.Binders = default;
                source.VisitChildren(child => Walk(child, scope with { Method = declaration }));
                return;
            }
            if (node is IBirTypeDeclaration type)
            {
                scope = new(null, null, declarations.Type(type.Name.OrDefault()), null, declarations);
                if (type is BirClassDefinition cls) cls.DeclaredTypeParameterCount = default;
            }
            if (node is BirFunctionDeclaration method)
                scope = scope with { Method = declarations.Method(method.DeclarationId.OrDefault()) };
            if (node is BirClosureDefinition or BirNewSuspendLambda) scope = new(null, null, null, null, declarations);
            node.VisitChildren(child => Walk(child, scope));
            if (node is not (BirCallStatic or BirCallInstance or BirConstrainedCall)
                || node.DeclarationIdentityFact.OrDefault() is not string id
                || reflected.Indices(id) is not { Length: > 0 } indices) return;
            var arguments = node.ApplicationTypeArguments.Value;
            // Resolve declared variables before lifting or inline substitution
            // changes the lexical frame. Reified leaves still bind at the use.
            IBirExpression Leaf(TypeNode.Tv tv, bool nullable) => scope.IsDeclared(tv)
                ? scope.Value(tv, nullable, helpers)
                : Value(nullable ? new TypeNode.Nullable(tv) : tv, helpers);
            var shapes = indices.Select(i => Value(arguments[i], helpers, Leaf)).ToArray();
            switch (node) {
                case BirCallStatic call: call.ReflectedArguments = shapes; break;
                case BirCallInstance call: call.ReflectedArguments = shapes; break;
                case BirConstrainedCall call: call.ReflectedArguments = shapes; break;
            }
        }
    }

    internal static IBirExpression[] TakeCallShapes(BirGraphValue node)
    {
        switch (node) {
            case BirCallStatic call: var s = call.ReflectedArguments; call.ReflectedArguments = default; return s.OrDefault();
            case BirCallInstance call: var i = call.ReflectedArguments; call.ReflectedArguments = default; return i.OrDefault();
            case BirConstrainedCall call: var c = call.ReflectedArguments; call.ReflectedArguments = default; return c.OrDefault();
            default: return null;
        }
    }

    internal static IBirExpression MarkNullable(IBirExpression reflected, bool nullable, SourceHelperBinder helpers)
    {
        var result = helpers.StdlibClassifier(KTypeName);
        return helpers.Create(new(RuntimeOwner, "reflectedWitnessType", [new TypeNode.Fqn("kotlin.Any"), Boolean],
            [reflected, new BirConstant { Type = Boolean, Value = new BirLiteral.BooleanLiteral(nullable) }], result))
            with { Sty = result };
    }

    internal static IBirExpression MarkDefinitelyNotNull(IBirExpression reflected, SourceHelperBinder helpers)
    {
        var result = helpers.StdlibClassifier(KTypeName);
        return helpers.Create(new(RuntimeOwner, "reflectedNonNullWitnessType", [new TypeNode.Fqn("kotlin.Any")],
            [reflected], result)) with { Sty = result };
    }

    // The owner is the declaring classifier as its operand names it: an imported inline body's owner keeps the
    // producer scope it was bound to, so the class literal selects that declaration rather than a namesake.
    internal static IBirExpression Parameter(TypeNode.Fqn owner, string id, int index, BirTypeParameter parameter,
        bool nullable, IBirExpression bounds, SourceHelperBinder helpers)
    {
        BirConstant Text(string value) => new() { Type = String, Value = new BirLiteral.TextLiteral(value) };
        var kType = helpers.StdlibClassifier(KTypeName);
        return helpers.Create(new(RuntimeOwner, "reflectedParameter",
            [new TypeNode.Fqn("kotlin.Any"), String, new TypeNode.Fqn("kotlin.Int"), String, String, Boolean, Boolean, new TypeNode.Array(kType)],
            [new BirClassReference { Type = owner }, Text(id),
                KotlinTypeWitness.ConstantValue(index), Text(parameter.Name.Value), Text(parameter.Variance.OrDefault() ?? ""),
                new BirConstant { Type = Boolean, Value = new BirLiteral.BooleanLiteral(parameter.Reified.OrDefault()) },
                new BirConstant { Type = Boolean, Value = new BirLiteral.BooleanLiteral(nullable) },
                bounds], kType)) with { Sty = kType };
    }

    static (string, TypeNode, TypeNode[]) Function(TypeNode.Fn fn, ReferenceMetadataIndex references)
    {
        var arguments = (fn.Ctx ?? []).Concat(fn.DelegateParams).Append(fn.Ret).ToArray();
        // No nominal classifier exists for suspend function storage. Preserve
        // the source kind and arity without advertising the erased object.
        if (fn.Suspend)
        {
            var kind = fn.Reflective == true ? "kotlin.reflect.KSuspendFunction" : "kotlin.coroutines.SuspendFunction";
            return (kind + (arguments.Length - 1), null, arguments);
        }
        if (fn.Reflective == true)
            return ("kotlin.reflect.KFunction", ReflectiveCallableClassifier(references), arguments);
        var name = "kotlin.Function" + (arguments.Length - 1);
        return (name, new TypeNode.Fn(false, new TypeNode.Star(),
            arguments.SkipLast(1).Select(_ => (TypeNode)new TypeNode.Star()).ToArray()), arguments);
    }

    static TypeNode ReflectiveCallableClassifier(ReferenceMetadataIndex references)
    {
        const string sourceName = "kotlin.reflect.KFunction";
        TypeNode[] arguments = [new TypeNode.Star()];
        return references == null || references.OwnsStdlibRuntimeDeclaration(sourceName)
            ? new TypeNode.Fqn(sourceName, arguments)
            : references.SelectedStdlibKotlinType(sourceName, arguments);
    }
}
