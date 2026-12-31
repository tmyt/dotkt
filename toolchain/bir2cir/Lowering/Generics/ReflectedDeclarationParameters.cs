using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Bounds are source types: taking these from a late CLR generic frame loses e.g. Any?.
sealed class ReflectedDeclarationParameters
{
    internal sealed record Declaration(string Owner, string Identity, BirTypeParameter[] Parameters,
        string Enclosing = null, int OuterStart = 0, int OuterCount = 0);
    readonly Dictionary<string, Declaration> methods = new(StringComparer.Ordinal), types = new(StringComparer.Ordinal);
    readonly ReferenceMetadataIndex references;
    internal Declaration Method(string id) => id == null ? null : methods.GetValueOrDefault(id);
    internal Declaration Type(string name) => name == null ? null : types.GetValueOrDefault(name);

    internal ReflectedDeclarationParameters(IEnumerable<BirFileDeclaration> roots, ReferenceMetadataIndex references)
    {
        this.references = references;
        foreach (var file in roots)
        {
            foreach (var method in file.Methods.OrEmpty()) Add(file.FileClass.OrDefault(), method);
            foreach (var owner in file.Types.OrEmpty())
            {
                if (owner.Generated.OrDefault()) continue; // a captured frame, not a fresh source declaration
                var name = owner.Name.Value;
                if (owner.TypeParams.OrEmpty().Length != 0)
                {
                    var nested = owner as BirClassDefinition;
                    types.Add(name, new(name, name, Copy(owner.TypeParams.Value), owner.SemanticOwner.OrDefault(),
                        nested?.OuterTypeParamOffset.OrDefault() ?? 0, nested?.OuterTypeParamCount.OrDefault() ?? 0));
                }
                foreach (var method in owner.Methods.OrEmpty()) Add(name, method);
            }
        }
    }
    void Add(string owner, BirFunctionDeclaration method)
    {
        if (method.Generated.OrDefault() || !method.DeclarationId.HasValue ||
            !method.TypeParams.OrEmpty().Any(parameter => !parameter.Reified.OrDefault())) return;
        var id = method.DeclarationId.Value;
        methods.Add(id, new(owner, id, Copy(method.TypeParams.Value)));
    }
    static BirTypeParameter[] Copy(BirTypeParameter[] parameters) =>
        parameters.Select(p => (BirTypeParameter)p.DeepClone()).ToArray();

    internal sealed record Scope(Declaration Method, NullableRepresentationFrame MethodFrame,
        Declaration Type, NullableRepresentationFrame TypeFrame, ReflectedDeclarationParameters Declarations)
    {
        internal bool IsDeclared(TypeNode.Tv variable)
        {
            var (decl, frame) = variable.Scope == "method" ? (Method, MethodFrame) : (Type, TypeFrame);
            var i = frame?.PhysicalSlot(variable.I).SourceIndex ?? variable.I;
            return decl != null && i >= 0 && i < decl.Parameters.Length && !decl.Parameters[i].Reified.OrDefault();
        }

        internal IBirExpression Value(TypeNode.Tv physical, bool nullable, SourceHelperBinder helpers)
        {
            var frame = physical.Scope == "method" ? MethodFrame : TypeFrame;
            var slot = frame?.PhysicalSlot(physical.I);
            var active = new Dictionary<(string Declaration, int Index), BirVariable>();
            var kType = helpers.StdlibClassifier("kotlin.reflect.KType");
            static BirLocal Read(BirVariable value) => new() { Binding = value.Binding, Sty = value.Type };
            return Build(new TypeNode.Tv(physical.Scope, slot?.SourceIndex ?? physical.I),
                nullable || slot?.Representation is NullableRepresentationFrame.Role.Nullable or NullableRepresentationFrame.Role.NullableStorage or NullableRepresentationFrame.Role.NullableElement, Type);

            IBirExpression Build(TypeNode.Tv tv, bool marked, Declaration typeFrame)
            {
                var decl = tv.Scope == "method" ? Method : typeFrame;
                var index = tv.I;
                while (index >= decl.OuterStart && index - decl.OuterStart < decl.OuterCount)
                {
                    index -= decl.OuterStart;
                    decl = Declarations.Type(decl.Enclosing) ?? throw new InvalidOperationException("Missing enclosing type-parameter declaration");
                }
                var p = decl.Parameters[index];
                // Inside a declared bound even a reified R denotes the declaration R,
                // not the argument supplied at this invocation.
                var key = (decl.Identity, index);
                if (active.TryGetValue(key, out var backEdge))
                {
                    backEdge ??= active[key] = new BirVariable { Type = kType };
                    return marked ? ReflectedKotlinType.MarkNullable(Read(backEdge), true, helpers) : Read(backEdge);
                }
                active.Add(key, null);
                TypeNode[] constraints = p.Constraints.OrEmpty();
                if (constraints.Length == 0) constraints = [new TypeNode.Nullable(new TypeNode.Fqn("kotlin.Any"))];
                var bounds = constraints.Select(bound => ReflectedKotlinType.Value(bound, helpers,
                    (v, n) => Build(v, n, tv.Scope == "type" ? decl : typeFrame),
                    type => TypedCharSequenceIdentity.RewriteType(type, Declarations.references))).ToArray();
                active.Remove(key, out var parameter);
                var owner = new TypeNode.Fqn(decl.Owner);
                if (parameter == null)
                    return ReflectedKotlinType.Parameter(owner, decl.Identity, index, p, marked,
                        new BirNewArray { Elem = kType, Elems = bounds }, helpers);

                // A recursive bound is a graph. Allocate the parameter first, then
                // fill its backing bounds array with references to that same node.
                var storage = new BirVariable { Type = new TypeNode.Array(kType),
                    Init = new BirNewArraySized { Elem = kType, Size = KotlinTypeWitness.ConstantValue(bounds.Length) } };
                parameter.Init = OptionalField<IBirExpression>.Of(
                    ReflectedKotlinType.Parameter(owner, decl.Identity, index, p, false, Read(storage), helpers));
                var statements = new List<IBirStatement> { storage, parameter };
                for (int i = 0; i < bounds.Length; i++)
                    statements.Add(new BirExpressionStatement { Expr = new BirArraySet { Array = Read(storage),
                        Index = KotlinTypeWitness.ConstantValue(i), Elem = kType, Value = OptionalField<IBirExpression>.Of(bounds[i]) } });
                return new BirValueBlock { Type = kType, Stmts = statements.ToArray(),
                    Result = OptionalField<IBirExpression>.Of(marked
                        ? ReflectedKotlinType.MarkNullable(Read(parameter), true, helpers) : Read(parameter)) };
            }
        }
    }
}
