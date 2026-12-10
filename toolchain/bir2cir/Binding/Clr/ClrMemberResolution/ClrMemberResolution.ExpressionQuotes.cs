using System.Reflection;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ClrMemberResolution
{
    internal static void ResolveExpressionQuotes(IReadOnlyList<BirFileDeclaration> roots,
        IReadOnlySet<string> localTypes, ReferenceMetadataIndex refs)
    {
        var sites = new List<(BirGraphSlot Slot, BirExpressionQuote Quote)>();
        void Discover(BirGraphValue node)
        {
            if (node is IBirExecutablePayload or BirQuotedOperation) return;
            node.VisitOwnChildSlots((_, role, slot) => {
                if (role == BirGenericFrameRole.FrozenSourceFact) return;
                Discover(slot.Value);
                if (slot.Value is BirExpressionQuote quote) sites.Add((slot, quote));
            });
        }
        foreach (var root in roots) Discover(root);
        if (sites.Count == 0) return;
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var root in roots)
            root.Visit(node => {
                switch (node)
                {
                    case BirVariable local: names.Add(local.Name.OrDefault()); break;
                    case BirParameter parameter: names.Add(parameter.Name.OrDefault()); break;
                    case BirLocal local: names.Add(local.Name.OrDefault()); break;
                }
            });
        var binder = new ExpressionQuoteBinder(refs, localTypes, roots, names);
        foreach (var (slot, quote) in sites) slot.Replace(binder.Lower(quote));
    }

    sealed class ExpressionQuoteBinder
    {
        static readonly TypeNode.Fqn Expression = new("System.Linq.Expressions.Expression");
        static readonly TypeNode.Fqn ParameterExpression = new("System.Linq.Expressions.ParameterExpression");
        static readonly TypeNode.Fqn MemberExpression = new("System.Linq.Expressions.MemberExpression");
        static readonly TypeNode.Fqn RuntimeType = new("System.Type");
        static readonly TypeNode.Fqn Object = new("System.Object");
        static readonly TypeNode.Fqn Text = new("System.String");
        static readonly TypeNode.Fqn Boolean = new("System.Boolean");
        static readonly TypeNode[] Numeric = [
            new TypeNode.Fqn("System.Int32"), new TypeNode.Fqn("System.Int64"),
            new TypeNode.Fqn("System.Single"), new TypeNode.Fqn("System.Double"),
        ];
        static readonly IReadOnlyDictionary<string, string> BinaryFactories = new Dictionary<string, string> {
            ["+"] = "Add", ["-"] = "Subtract", ["*"] = "Multiply",
            ["<"] = "LessThan", ["<="] = "LessThanOrEqual",
            [">"] = "GreaterThan", [">="] = "GreaterThanOrEqual",
            ["&&"] = "AndAlso", ["||"] = "OrElse",
        };

        readonly ReferenceMetadataIndex refs;
        readonly IReadOnlySet<string> localTypes;
        readonly IReadOnlyDictionary<string, IBirTypeDeclaration> declarations;
        readonly IReadOnlyDictionary<FieldDefinitionIdentity, BirFieldDeclaration> fieldDefinitions;
        readonly HashSet<string> localNames;
        readonly Dictionary<(string Owner, string Name, int Arity, string Signature), MemberRefNode> fixedMembers = new();

        internal ExpressionQuoteBinder(ReferenceMetadataIndex refs, IReadOnlySet<string> localTypes,
            IReadOnlyList<BirFileDeclaration> roots, HashSet<string> localNames)
        {
            this.refs = refs;
            this.localTypes = localTypes;
            this.localNames = localNames;
            // A local TypeDef name is unique in its module; a duplicate is an ambiguity, never a first-wins choice.
            var byName = new Dictionary<string, IBirTypeDeclaration>(StringComparer.Ordinal);
            foreach (var type in roots.SelectMany(root => root.Types.OrEmpty()))
                if (!byName.TryAdd(type.Name.OrDefault()
                        ?? throw new InvalidOperationException("bir2cir: expression quote found a local type without a name"), type))
                    throw new InvalidOperationException($"bir2cir: expression quote found two local declarations of '{type.Name.Value}'");
            declarations = byName;
            fieldDefinitions = roots.SelectMany(root =>
                    root.Fields.OrEmpty().Concat(root.Types.OrEmpty().SelectMany(type => type.Fields.OrEmpty())))
                .Where(field => field.LocalFieldDefinition != null)
                .ToDictionary(field => field.LocalFieldDefinition);
        }

        internal BirValueBlock Lower(BirExpressionQuote quote)
        {
            var span = quote.Span.OrDefault();
            var input = RequireType(quote.Input.OrDefault(), span);
            var result = RequireType(quote.Result.OrDefault(), span);
            var delegateType = BirTypeLowering.SelectedDelegateCarrier(result, [input], refs);
            var lambdaRef = Fixed(Expression, "Lambda",
                new TypeNode.Fqn("System.Linq.Expressions.Expression", [new TypeNode.Tv("method", 0)]),
                [Expression, new TypeNode.Array(ParameterExpression)], arity: 1);
            var lambdaType = TypedExecutableFrames.SubstituteType(lambdaRef.ReturnType, [delegateType], 1, null, false);
            if (!SameType(Physical(quote.Type.OrDefault()), lambdaType))
                throw Error(span, "the CLR expression-tree signature does not match the quoted input and result");

            var statements = new List<IBirStatement>();
            BirLocal Store(TypeNode type, IBirExpression value)
            {
                string name;
                do name = CallEvalLowering.FreshBindingId(); while (!localNames.Add(name));
                statements.Add(new BirVariable { Name = name, Type = type, Init = OptionalField<IBirExpression>.Of(value) });
                return new BirLocal { Name = name, Sty = type };
            }

            var captures = quote.Captures.OrEmpty().Select(capture => {
                var type = RequireType(capture.Type.OrDefault(), span);
                if (!capture.Cell.OrDefault())
                    return (Type: type, Read: (BirFieldGet)null, Owner: (TypeNode.Fqn)null,
                        Value: Store(type, capture.Value.Value));
                if (capture.Value.Value is not BirFieldGet { Recv.HasValue: true } read
                    || RequireType(read.OwnerType.OrDefault(), span) is not TypeNode.Fqn owner)
                    throw Error(span, "mutable capture has no selected cell storage");
                // Only the cell receiver is evaluated. The selected field read
                // contributes linkage, whether locally owned or imported.
                return (Type: type, Read: read, Owner: owner, Value: Store(owner, read.Recv.Value));
            }).ToArray();
            var parameter = Store(ParameterExpression,
                Factory("Parameter", ParameterExpression, [RuntimeType, Text], Class(input),
                    new BirConstant { Type = Text, Value = new BirLiteral.TextLiteral(quote.ParameterName.Value) }));

            (TypeNode Type, IBirExpression Value) Node(BirQuotedOperation operation)
            {
                var site = operation.Span.OrDefault() ?? span;
                var type = RequireType(operation.Type.OrDefault(), site);
                if (new[] { operation.Parameter.HasValue, operation.Constant.HasValue, operation.Capture.HasValue,
                        operation.Call.HasValue, operation.Binary.HasValue, operation.Upcast.HasValue }.Count(present => present) != 1)
                    throw Error(site, "malformed quoted operation");
                IBirExpression value;
                if (operation.Parameter.HasValue)
                {
                    if (!operation.Parameter.Value || !SameType(type, input))
                        throw Error(site, "quoted parameter does not have the lambda's CLR input type");
                    value = parameter with { };
                }
                else if (operation.Constant.HasValue)
                {
                    if (operation.Constant.Value is BirLiteral.NullLiteral && !IsReference(type))
                        throw Error(site, "a quoted null requires a reference type");
                    value = Constant(type, new BirConstant { Type = type, Value = operation.Constant });
                }
                else if (operation.Capture.HasValue)
                {
                    var index = operation.Capture.Value;
                    if (index < 0 || index >= captures.Length || !SameType(type, captures[index].Type))
                        throw Error(site, "quoted capture has an inconsistent CLR slot");
                    var capture = captures[index];
                    if (capture.Read is not { } read) value = Constant(type, capture.Value with { });
                    else
                    {
                        var owner = capture.Owner;
                        TypeNode storage;
                        var token = new BirFieldInfo {
                            FromHandleRef = ClrMemberReferences.FromFieldHandle(refs),
                        };
                        if (read.MemberRef.OrDefault() is { } reference)
                        {
                            token.MemberRef = TypedCirProjection.ProjectMemberReference(reference);
                            storage = RequireType(SupertypeGraph.SubstOwnerTvs(
                                reference.ReturnType.Value, ((TypeNode.Fqn)reference.DeclaringType.Value).Args ?? []), site);
                        }
                        else
                        {
                            if (read.LocalFieldDefinition is not { } selected
                                || !fieldDefinitions.TryGetValue(selected, out var field)
                                || field.Static.OrDefault())
                                throw Error(site, "mutable capture has no selected instance field");
                            token.Owner = owner;
                            token.Name = field.Name;
                            LocalFieldDefinitions.Select(token, selected);
                            storage = RequireType(SupertypeGraph.SubstOwnerTvs(field.Type.Value, owner.Args ?? []), site);
                        }
                        token.FieldType = storage;
                        var access = Factory("Field", MemberExpression, [Expression, BirNodeType.Of(token)],
                            Constant(owner, capture.Value with { }), token);
                        value = Convert(access, storage, type, site);
                    }
                }
                else if (operation.Upcast.HasValue)
                {
                    var child = Node(operation.Upcast.Value);
                    value = Convert(child.Value, child.Type, type, site);
                }
                else if (operation.Binary.HasValue)
                {
                    var binary = operation.Binary.Value;
                    var left = Node(binary.Left.Value);
                    var right = Node(binary.Right.Value);
                    var op = binary.Operator.Value;
                    var logical = op is "&&" or "||";
                    var arithmetic = op is "+" or "-" or "*";
                    if (!BinaryFactories.TryGetValue(op, out var factory) || !SameType(left.Type, right.Type)
                        || !(logical ? SameType(left.Type, Boolean) : Numeric.Contains(left.Type))
                        || !SameType(type, arithmetic ? left.Type : Boolean))
                        throw Error(site, "operator operands do not have a supported exact CLR type");
                    value = Factory(factory, new TypeNode.Fqn("System.Linq.Expressions.BinaryExpression"),
                        [Expression, Expression], left.Value, right.Value);
                }
                else
                {
                    var call = operation.Call.Value;
                    var instance = call.Receiver.HasValue;
                    var sourceOwner = call.Owner.OrDefault();
                    var application = call.ExternalMember.HasValue
                        ? NetInteropBinding.SelectedProjectedInstanceOwner(sourceOwner, call.ExternalMember.Value)
                        : sourceOwner;
                    var owner = RequireType(application, site) as TypeNode.Fqn;
                    if (owner == null || (refs.SelectedCallOwner(call.DeclarationId.OrDefault(), owner)
                            ?? ResolveOwnerType(owner, refs)) is not { } open)
                        throw Error(site, "the quoted call does not name a CLR reference declaration");
                    var methodArguments = call.MethodTypeArgs.OrEmpty().Select(argument => RequireType(argument, site)).ToArray();
                    var property = call.Property.OrDefault();
                    var name = call.Name.Value;
                    if (call.MethodKey.HasValue == call.DeclarationId.HasValue)
                        throw Error(site, "a quoted call must carry exactly one selected method declaration");
                    MethodInfo selected;
                    try
                    {
                        selected = call.MethodKey.HasValue
                            ? ClrDeclarationMatching.MethodForNativeKey(refs, open, methodArguments.Length, instance, call.MethodKey.Value)
                            : refs.SelectedReferenceMethod(call.DeclarationId.Value);
                    }
                    catch (InvalidOperationException ex) { throw Error(site, ex.Message); }
                    if (selected is not { IsPublic: true } || selected.DeclaringType != open
                        || selected.IsStatic == instance || selected.GetGenericArguments().Length != methodArguments.Length
                        || (property && selected.GetParameters().Length != 0)
                        || (selected.CallingConvention & CallingConventions.VarArgs) != 0)
                        throw Error(site, $"'{name}' does not resolve to a uniquely selected public CLR declaration");
                    var reference = ClrMemberReferences.MethodOnPhysicalOwner(refs, localTypes, selected, open, owner.Args ?? []);
                    var declaring = (TypeNode.Fqn)reference.DeclaringType;
                    TypeNode Close(TypeNode slot) => RequireType(
                        FBoundStarProjectionErasure.SubstituteDeclarationTypeArguments(
                            slot, declaring.Args ?? [], methodArguments), site);
                    var actualType = Close(reference.ReturnType);
                    var expectedArgs = reference.ParameterTypes.Select(Close).ToArray();
                    if (expectedArgs.Length != call.Arguments.OrEmpty().Length)
                        throw Error(site, "the quoted call's argument vector does not match the CLR declaration");
                    IBirExpression receiver = Null(Expression);
                    if (instance)
                    {
                        var operand = Node(call.Receiver.Value);
                        if (!IsReference(operand.Type) || !CanUpcast(operand.Type, declaring))
                            throw Error(site, "the quoted receiver is not a reference to its selected declaration");
                        receiver = operand.Value;
                    }
                    var args = call.Arguments.OrEmpty().Select((argument, index) => {
                        var operand = Node(argument);
                        return Convert(operand.Value, operand.Type, expectedArgs[index], site);
                    }).ToArray();
                    var token = RuntimeMethodDefinitions.SelectConstructedExternal(reference, methodArguments, selected, refs);
                    var access = property
                        ? Factory("Property", MemberExpression, [Expression, token.Ret.Value], receiver, token)
                        : Factory("Call", new TypeNode.Fqn("System.Linq.Expressions.MethodCallExpression"),
                            [Expression, token.Ret.Value, new TypeNode.Array(Expression)], receiver, token, Array(Expression, args));
                    value = Convert(access, actualType, type, site);
                }
                return (type, value);
            }

            var body = Node(quote.Tree.Value);
            var lambda = new BirGenericStatic {
                Type = lambdaRef.DeclaringType, Method = "Lambda", MemberRef = BirMemberReference.FromPhysical(lambdaRef),
                TypeArgs = new[] { delegateType }, Ret = lambdaType, ResolvedMemberReturn = lambdaRef.ReturnType,
                Args = new[] { Convert(body.Value, body.Type, result, span), Array(ParameterExpression, [parameter with { }]) },
            };
            return new BirValueBlock {
                Type = lambdaType, Stmts = statements.ToArray(), Result = OptionalField<IBirExpression>.Of(lambda),
            };
        }

        TypeNode Physical(TypeNode type)
        {
            if (type == null) return null;
            var physical = ClrDeclarationMatching.CanonicalNativeFormalType(refs, type);
            while (physical is TypeNode.Oblivious oblivious) physical = oblivious.Of;
            return physical;
        }

        TypeNode RequireType(TypeNode source, BirSourceSpan span)
        {
            if (source is TypeNode.Fqn { Name: "kotlin.Unit" or "kotlin.Nothing" })
                throw Error(span, "Unit and Nothing are not CLR expression slots");
            if (source is TypeNode.Fqn named && BirTypeLowering.ErasesGenericApplicationToNonGenericClassifier(named.Name))
                throw Error(span, "a quoted slot cannot use erased Kotlin generic storage");
            var type = Physical(source);
            switch (type)
            {
                case TypeNode.Array array:
                    return array with { Elem = RequireType(array.Elem, span) };
                case TypeNode.Fqn owner:
                {
                    var args = (owner.Args ?? []).Select(arg => RequireType(arg, span)).ToArray();
                    var formed = owner with { Args = args.Length == 0 ? null : args };
                    if (declarations.TryGetValue(owner.Name, out var declaration)
                        && declaration.TypeParams.OrEmpty().Length == args.Length
                        && declaration.Kind.OrDefault() is "class" or "interface" or "delegate")
                        return formed;
                    if (ClrDeclarationMatching.MapMlc(refs, formed) is { ContainsGenericParameters: false, IsByRefLike: false } metadata
                        && (metadata.IsPrimitive || !metadata.IsValueType)
                        && metadata.FullName != "System.Void" && !metadata.IsByRef && !metadata.IsPointer)
                        return formed;
                    // A metadata-only load context cannot instantiate a
                    // TypeSpec containing one of our not-yet-emitted types.
                    // Its exact open definition, checked construction, and
                    // recursively validated physical arguments still suffice.
                    if (args.Length != 0 && args.Any(UsesLocalDeclaration)
                        && ReferencedGenericDefinition(formed) != null)
                        return formed;
                    break;
                }
            }
            throw Error(span, $"quoted slot has no supported concrete CLR type: {source}");
        }

        bool UsesLocalDeclaration(TypeNode type) => type switch {
            TypeNode.Array array => UsesLocalDeclaration(array.Elem),
            TypeNode.Fqn owner => declarations.ContainsKey(owner.Name)
                || (owner.Args ?? []).Any(UsesLocalDeclaration),
            _ => false,
        };

        Type ReferencedGenericDefinition(TypeNode.Fqn owner) =>
            ResolveOwnerType(owner, refs) is { IsGenericTypeDefinition: true, IsValueType: false, IsByRefLike: false } definition
                && definition.GetGenericArguments().Length == (owner.Args?.Length ?? 0) ? definition : null;

        bool SameType(TypeNode left, TypeNode right)
        {
            if (left == right) return true;
            if (left == null || right == null) return false;
            if (ClrDeclarationMatching.MapMlc(refs, left) is { } from
                && from == ClrDeclarationMatching.MapMlc(refs, right)) return true;
            return left is TypeNode.Fqn a && right is TypeNode.Fqn b
                && ReferencedGenericDefinition(a) is { } open && open == ReferencedGenericDefinition(b)
                && (a.Args ?? []).Zip(b.Args ?? [], SameType).All(equal => equal);
        }

        bool IsReference(TypeNode type) => type is TypeNode.Array
            || type is TypeNode.Fqn named && ((declarations.TryGetValue(named.Name, out var declaration)
                && declaration.Kind.OrDefault() is "class" or "interface" or "delegate")
                || ClrDeclarationMatching.MapMlc(refs, type) is { IsValueType: false }
                || (named.Args ?? []).Any(UsesLocalDeclaration) && ReferencedGenericDefinition(named) != null);

        bool CanUpcast(TypeNode from, TypeNode to)
        {
            if (SameType(from, to)) return true;
            if (!IsReference(from) || !IsReference(to)) return false;
            if (SameType(to, Object)) return true;
            if (ClrDeclarationMatching.MapMlc(refs, from) is { } source
                && ClrDeclarationMatching.MapMlc(refs, to) is { } destination)
                return destination.IsAssignableFrom(source);
            if (from is TypeNode.Fqn named && declarations.TryGetValue(named.Name, out var local))
                return new[] { local.Base.OrDefault() }.Concat(local.Interfaces.OrEmpty()).Any(edge =>
                    edge != null && CanUpcast(Physical(SupertypeGraph.SubstOwnerTvs(edge, named.Args ?? [])), to));
            return false;
        }

        IBirExpression Convert(IBirExpression expression, TypeNode from, TypeNode to, BirSourceSpan span)
        {
            if (SameType(from, to)) return expression;
            if (!CanUpcast(from, to))
                throw Error(span, "quoted conversions require an ordinary CLR reference upcast");
            return Factory("Convert", new TypeNode.Fqn("System.Linq.Expressions.UnaryExpression"),
                [Expression, RuntimeType], expression, Class(to));
        }

        BirNativeStatic Constant(TypeNode type, IBirExpression value) => Factory("Constant",
            new TypeNode.Fqn("System.Linq.Expressions.ConstantExpression"), [Object, RuntimeType],
            IsReference(type) ? value : new BirCast { Type = Object, E = OptionalField<IBirExpression>.Of(value) }, Class(type));

        BirNativeStatic Factory(string name, TypeNode result, TypeNode[] signature, params IBirExpression[] operands)
        {
            var reference = Fixed(Expression, name, result, signature);
            return new BirNativeStatic {
                Type = Expression, Method = name, Args = operands, Ret = result,
                MemberRef = BirMemberReference.FromPhysical(reference), ResolvedMemberReturn = reference.ReturnType,
            };
        }

        MemberRefNode Fixed(TypeNode.Fqn owner, string name, TypeNode result, TypeNode[] parameters, int arity = 0)
        {
            var key = (owner.Name, name, arity, string.Join("|", parameters.Prepend(result).Select(SupertypeGraph.TypeKey)));
            if (fixedMembers.TryGetValue(key, out var reference)) return reference;
            var open = ResolveOwnerType(owner, refs) ?? throw new InvalidOperationException($"missing CLR quotation factory owner {owner.Name}");
            var selected = open.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .Where(candidate => candidate.Name == name && candidate.GetGenericArguments().Length == arity
                    && ClrDeclarationMatching.DeclaredSlotMatches(refs, result, candidate.ReturnType))
                .Where(candidate => {
                    var slots = candidate.GetParameters();
                    return slots.Length == parameters.Length && slots.Select((slot, index) =>
                        ClrDeclarationMatching.DeclaredSlotMatches(refs, parameters[index], slot.ParameterType)).All(match => match);
                }).SingleOrDefault()
                ?? throw new InvalidOperationException($"missing exact CLR quotation factory {owner.Name}.{name}");
            reference = ClrMemberReferences.MemberRefOf(refs, localTypes, selected, MemberRefNode.Kinds.Method, open, []);
            fixedMembers.Add(key, reference);
            return reference;
        }

        static BirClassReference Class(TypeNode type) => new() { Type = type };
        static BirConstant Null(TypeNode type) => new() { Type = type, Value = new BirLiteral.NullLiteral() };
        static BirNewArray Array(TypeNode element, IBirExpression[] values) => new() { Elem = element, Elems = values };
        static InvalidOperationException Error(BirSourceSpan span, string message) => new(
            $"{(span?.F.OrDefault() is string path ? $"{path}:{span.L.OrDefault()}:{span.C.OrDefault()}: " : "")}expr: {message}");
    }
}
