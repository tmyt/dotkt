using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using static PhysicalValueCoercion;

// Final physical value edges over owning occurrences. Earlier DOM owners still
// share the scalar conversion policy; this path never materializes a DOM graph.
static partial class TypedPhysicalValueCoercion
{
    static readonly TypeNode Void = new TypeNode.Fqn("void");
    static readonly TypeNode Object = new TypeNode.Fqn("System.Object");
    static bool IsVoid(TypeNode type) => SignatureValueTypes.IsVoid(type);
    static BirGraphValue Graph(IBirExpression expression) => expression as BirGraphValue;
    static IBirExpression Expression(BirGraphValue value) => (IBirExpression)value;
    static OptionalField<IBirExpression> Field(IBirExpression expression) => OptionalField<IBirExpression>.Of(expression);
    static TypeNode[] OwnerArgs(BirMemberReference member) => (member?.DeclaringType.OrDefault() as TypeNode.Fqn)?.Args ?? [];

    internal static void ApplyAll(IReadOnlySet<string> localTypes, PhysicalDelegateDeclarations declarations, IReadOnlyDictionary<string, string> localCarriers,
        IReadOnlyList<BirFileDeclaration> roots, Func<IBirExpression> unitValue,
        ValueTypeOracle isValue, bool referenceBuild = false, Func<TypeNode.Fqn, bool> isReferenceOwner = null,
        Func<TypeNode.Fqn, bool> isExistentialOwner = null, Func<TypeNode.Fqn, bool> isNativeReference = null,
        Func<TypeNode.Fqn, TypeNode.Fqn, bool> referencedCarrier = null, ReferenceMetadataIndex references = null)
    {
        var index = new Index(roots, unitValue) {
            Boxes = references != null && localTypes != null ? new EnumEntryBoxes(roots, localTypes, references, referenceBuild) : null,
            LocalTypes = localTypes,
            IsValue = isValue, ReferenceBuild = referenceBuild, Declarations = declarations,
            IsReferenceOwner = isReferenceOwner ?? (_ => false),
            IsExistentialOwner = isExistentialOwner ?? (_ => false),
            IsNativeReference = isNativeReference ?? (_ => false),
            ReferencedCarrier = referencedCarrier, References = references, LocalCarriers = localCarriers,
            DelegateAdapters = new TypedPhysicalDelegateAdapter(localTypes, references, unitValue, declarations, valueFlow: true),
            LocalFunctionRuntime = references?.OwnsStdlibRuntimeDeclaration(FunctionValueRepresentation.FunctionRuntime) == true,
        };
        if (localCarriers != null)
            foreach (var (owner, carrier) in localCarriers) index.CarrierClasses[carrier] = owner;
        foreach (var root in roots)
        {
            index.Document = root;
            RewriteMembers(root.Fields.OrEmpty(), [], root.Methods.OrEmpty(),
                root.FileClass.HasValue ? new TypeNode.Fqn(root.FileClass.Value) : null, index);
            // Adapters appended by a constructor also have a native result
            // boundary. Visit each appended declaration once, in creation order.
            for (var i = 0; i < root.Types.OrEmpty().Length; i++) RewriteType(root.Types.Value[i], index);
        }
        index.Boxes?.Publish();
    }

    internal static Func<BirGraphValue, IReadOnlyDictionary<BirLocalBinding, TypeNode>, TypeNode> ResultTypeOracle(
        IReadOnlyList<BirFileDeclaration> roots, ReferenceMetadataIndex platformTypes = null)
    {
        var index = new Index(roots, () => throw new InvalidOperationException("Type lookup cannot materialize Unit"))
            { PlatformTypes = platformTypes };
        var fields = new Dictionary<string, TypeNode>(StringComparer.Ordinal);
        return (node, locals) => {
            if (node is BirNewSam { SamType.HasValue: true } construction
                && construction.SamType.Value is TypeNode.Fqn implementation)
                return construction.TypeArgs.OrEmpty() is { Length: > 0 } args
                    ? new TypeNode.Fqn(implementation.Name, args) : implementation;
            return ConstructedReferenceType(node, fields, locals)
                ?? ExprType(node, new Scope(locals: locals as Dictionary<BirLocalBinding, TypeNode>
                    ?? new(locals)), index);
        };
    }

    readonly record struct TypeShape(string Name,
        BirFieldDeclaration[] Fields, BirConstructor[] Constructors, BirFunctionDeclaration[] Methods);

    static TypeShape Shape(IBirTypeDeclaration declaration) => declaration switch {
        BirClassDefinition type => new(type.Name.OrDefault(), type.Fields.OrEmpty(), type.Ctors.OrEmpty(), type.Methods.OrEmpty()),
        BirInterfaceDefinition type => new(type.Name.OrDefault(), type.Fields.OrEmpty(), type.Ctors.OrEmpty(), type.Methods.OrEmpty()),
        BirEnumDefinition type => new(type.Name.OrDefault(), type.Fields.OrEmpty(), type.Ctors.OrEmpty(), type.Methods.OrEmpty()),
        _ => throw new InvalidOperationException("Unaccounted physical declaration " + declaration.GetType().Name),
    };

    sealed partial class Index
    {
        readonly Dictionary<MethodDefinitionIdentity, TypeNode> methodReturns = new();
        readonly Dictionary<FieldDefinitionIdentity, TypeNode> fields = new();
        readonly Dictionary<string, TypeNode[]> closureConstructors = new(StringComparer.Ordinal);
        readonly HashSet<string> nonGenericClasses = new(StringComparer.Ordinal);
        readonly HashSet<(string Class, string Carrier)> declaredCarriers = new();
        readonly Dictionary<(TypeNode Source, TypeNode Target), bool> referenceNarrowing = new();
        readonly Dictionary<string, SupertypeGraph.Def> types;
        internal readonly Func<IBirExpression> UnitValue;
        internal ValueTypeOracle IsValue = _ => false;
        internal Func<TypeNode.Fqn, bool> IsReferenceOwner = _ => false;
        internal Func<TypeNode.Fqn, bool> IsExistentialOwner = _ => false;
        internal Func<TypeNode.Fqn, bool> IsNativeReference = _ => false;
        internal Func<TypeNode.Fqn, TypeNode.Fqn, bool> ReferencedCarrier;
        internal EnumEntryBoxes Boxes;
        internal bool ReferenceBuild;
        internal bool LocalFunctionRuntime;
        internal ReferenceMetadataIndex References;
        // Set when inferred types declare CIR locals, which name a platform type in its assembly.
        internal ReferenceMetadataIndex PlatformTypes;
        TypeNode.Fqn reflectionType;
        internal TypeNode.Fqn NativeVector => References.ArrayStorageType;
        internal TypeNode.Fqn ReflectionType => reflectionType ??= References.PlatformTypeNode("System.Type");
        BirMemberReference isValueType;
        internal BirNativeInstance IsValueType(TypeNode variable) =>
            PhysicalTypeKindTest.Read(variable, isValueType ??= PhysicalTypeKindTest.Bind(References));
        BirMemberReference asReference;
        internal BirGenericStatic ReferenceView(TypeNode from, TypeNode to, IBirExpression address)
        {
            if (asReference == null)
            {
                var owner = References.CoreType("System.Runtime.CompilerServices.Unsafe")
                    ?? throw new InvalidOperationException("The selected CLR core library has no Unsafe type");
                asReference = ClrMemberResolution.BindGeneratedStatic(References, ReferenceMetadataIndex.ClrDefinitionType(owner),
                    "As", 2, [new TypeNode.ByRef(new TypeNode.Tv("method", 0))]);
            }
            return new() { Type = ClrMemberResolution.ExactDeclaringOwner(asReference), Method = asReference.Name, TypeArgs = new[] { from, to },
                MemberRef = asReference, Args = new[] { address }, Ret = new TypeNode.ByRef(to) };
        }
        internal IReadOnlyDictionary<string, string> LocalCarriers;
        internal IReadOnlySet<string> LocalTypes;
        internal BirFileDeclaration Document;
        internal TypedPhysicalDelegateAdapter DelegateAdapters;

        internal Index(IReadOnlyList<BirFileDeclaration> roots, Func<IBirExpression> unitValue)
        {
            UnitValue = unitValue;
            types = SupertypeGraph.CollectSource(roots);
            foreach (var root in roots)
            {
                if (root.FileClass.HasValue) AddMembers(root.Fields.OrEmpty(), root.Methods.OrEmpty());
                foreach (var declaration in root.Types.OrEmpty())
                {
                    var type = Shape(declaration);
                    if (type.Name == null) continue;
                    var hierarchy = types[type.Name];
                    if (type.Constructors.Length == 1 && type.Constructors[0].Params.HasValue)
                        closureConstructors[type.Name] = type.Constructors[0].Params.Value.Select(p => p.Type.OrDefault()).ToArray();
                    if (hierarchy.Kind == "class" && hierarchy.Arity == 0) nonGenericClasses.Add(type.Name);
                    if (hierarchy.Kind is "class" or "interface")
                        foreach (var implemented in hierarchy.Interfaces.Where(t => t.Args == null))
                            declaredCarriers.Add((type.Name, implemented.Name));
                    AddMembers(type.Fields, type.Methods);
                }
            }
        }

        void AddMembers(BirFieldDeclaration[] declarations, BirFunctionDeclaration[] functions)
        {
            foreach (var field in declarations)
                if (field.LocalFieldDefinition is { } selected && field.Type.HasValue) fields[selected] = field.Type.Value;
            foreach (var method in functions)
            {
                if (method.LocalMethodDefinition is { } selected && method.Ret.HasValue)
                    methodReturns.Add(selected, method.Ret.Value);
            }
        }

        internal TypeNode Field(BirGraphValue use) => use.LocalFieldDefinition is { } selected
            ? fields.GetValueOrDefault(selected) : null;
        internal bool ExactReferenceOwner(TypeNode.Fqn owner) => IsReferenceOwner(owner)
            || owner.DeclarationAssembly == null && nonGenericClasses.Contains(owner.Name) && !IsValue(owner);
        internal bool PlainLocalClass(TypeNode component) => component is TypeNode.Fqn { Args: null } owner
            && nonGenericClasses.Contains(owner.Name) && !IsValue(owner);
        internal bool ScalarIdentity(TypeNode.Fqn element)
        {
            if (element.DeclarationAssembly != null)
            {
                var selected = References.ResolveSelectedType(element);
                return selected.IsEnum || selected.IsValueType && References.IsCoreSignaturePrimitive(selected);
            }
            if (types.TryGetValue(element.Name, out var local) && local.Arity == (element.Args?.Length ?? 0))
                return local.Kind == "enum";
            return ReferenceMetadataIndex.IsFoundationalValuePrimitive(element.Name)
                || NumericRank(element) >= 0 || element.Name is "System.Boolean" or "System.IntPtr" or "System.UIntPtr";
        }
        internal readonly Dictionary<string, string> CarrierClasses = new(StringComparer.Ordinal);
        internal PhysicalDelegateDeclarations Declarations;
        readonly Dictionary<(TypeNode, TypeNode), bool> classBases = new();
        internal bool CarrierTarget(TypeNode.Fqn target, TypeNode.Fqn carrier) =>
            HasDeclaredCarrier(target, carrier) || CarrierClassBase(target, carrier);

        bool CarrierClassBase(TypeNode.Fqn target, TypeNode.Fqn carrier)
        {
            if (classBases.TryGetValue((target, carrier), out var cached)) return cached;
            // The interface itself does not establish this class on the CLR stack.
            // Prove the base from the carrier's recorded class, leaving every
            // unknown argument open rather than inventing a closed application.
            static TypeNode.Fqn Open(string name, int arity) =>
                new(name, arity == 0 ? null : Enumerable.Repeat<TypeNode>(new TypeNode.Star(), arity).ToArray());
            TypeNode.Fqn owner = null;
            if (carrier.DeclarationAssembly == null && CarrierClasses.TryGetValue(carrier.Name, out var name) && types.TryGetValue(name, out var def))
                owner = Open(name, def.Arity);
            else if (References?.ExistentialSourceType(carrier) is { } source)
                owner = source with { Args = Open(source.Name, source.Args?.Length ?? 0).Args };
            return classBases[(target, carrier)] = owner != null && !IsValue(target) &&
                (target.DeclarationAssembly == null && types.TryGetValue(target.Name, out var dest)
                    ? dest.Kind == "class" : References?.IsClassType(target) == true)
                && SupertypeGraph.Reaches(owner, target, types, References);
        }
        internal bool IsStackOnly(TypeNode type) => type is TypeNode.Fqn named
            && !(types.TryGetLocalOwner(named, out var local) && local.Arity == (named.Args?.Length ?? 0))
            && References?.IsByRefLikeFqn(named) == true;
        internal bool CanCarryArray(TypeNode type) => Underlying(type) switch {
            null => true,
            TypeNode.Fqn named when types.TryGetLocalOwner(named, out var owner)
                && owner.Arity == (named.Args?.Length ?? 0) => owner.Kind == "interface",
            var actual => MayHoldArray(actual, this),
        };
        internal bool HasDeclaredCarrier(TypeNode.Fqn target, TypeNode.Fqn source) =>
            (target.DeclarationAssembly == null && source.DeclarationAssembly == null && declaredCarriers.Contains((target.Name, source.Name)))
            || ReferencedCarrier?.Invoke(target, source) == true
            || target.DeclarationAssembly == null && declaredCarriers.Any(edge => edge.Class == target.Name
                && SupertypeGraph.Reaches(source, new TypeNode.Fqn(edge.Carrier), types, References))
            || References?.TryReferenceExistentialCarrier(target, out var carrier) == true
                && SupertypeGraph.Reaches(source, carrier, types, References);
        internal bool NarrowsReference(TypeNode source, TypeNode target)
        {
            source = SignatureValueTypes.Of(source);
            target = SignatureValueTypes.Of(target);
            // CLR reference-array covariance is directional. A Kotlin carrier[]
            // reaching an exact native G<T>[] slot needs the same checked
            // narrowing as its component, never an unchecked pass or a copy.
            if (source is TypeNode.Array fromArray && target is TypeNode.Array toArray
                && fromArray.SzArray == toArray.SzArray && fromArray.Rank == toArray.Rank)
                return NarrowsReference(fromArray.Elem, toArray.Elem);
            if (source == target || source is not TypeNode.Fqn from || target is not TypeNode.Fqn to
                || !IsReferenceSlot(from, IsValue) || !IsReferenceSlot(to, IsValue)) return false;
            if (IsExistentialOwner(from) && CarrierTarget(to, from)) return true;
            if (!referenceNarrowing.TryGetValue((source, target), out var result))
                referenceNarrowing[(source, target)] = result = SupertypeGraph.Reaches(to, from, types, References);
            return result;
        }
        internal TypeNode[] ClosureParameters(TypeNode type, TypeNode[] typeArguments)
        {
            if (type is not TypeNode.Fqn owner
                || !closureConstructors.TryGetValue(owner.Name, out var parameters)) return null;
            var arguments = typeArguments ?? owner.Args;
            return parameters.Select(p => Close(p, arguments, null)).ToArray();
        }
        internal TypeNode MethodReturn(BirGraphValue use) => use.LocalMethodDefinition is { } selected
            ? methodReturns.GetValueOrDefault(selected) : null;
    }

    sealed class Scope
    {
        internal readonly Dictionary<BirLocalBinding, TypeNode> Locals;
        internal readonly TypeNode Return, Owner;
        internal bool NativeArrayReturn, ProjectedCallable;
        internal TypeNode.Fn NativeCallbackReturn;
        internal BirTypeParameter[] OwnerFrame, MethodFrame;
        internal ExecutableLabelBindings.Frame Labels;
        internal HashSet<BirLocalBinding> ManagedAddresses = new();
        internal readonly Dictionary<string, TypeNode> TemporaryFields;
        internal readonly Dictionary<BirLocalBinding, TypeNode> TemporaryLocals;
        internal Scope(TypeNode owner = null, TypeNode ret = null, Dictionary<BirLocalBinding, TypeNode> locals = null,
            Dictionary<string, TypeNode> temporaryFields = null, Dictionary<BirLocalBinding, TypeNode> temporaryLocals = null)
        {
            Owner = owner; Return = ret;
            Locals = locals ?? new();
            TemporaryFields = temporaryFields ?? new(StringComparer.Ordinal);
            TemporaryLocals = temporaryLocals ?? new();
        }
        internal Scope Copy() => new(Owner, Return, new(Locals), TemporaryFields, TemporaryLocals)
            { NativeArrayReturn = NativeArrayReturn, NativeCallbackReturn = NativeCallbackReturn, ProjectedCallable = ProjectedCallable, OwnerFrame = OwnerFrame, MethodFrame = MethodFrame, Labels = Labels, ManagedAddresses = new(ManagedAddresses) };
        internal static Scope Frame(BirGraphValue executable, BirParameter[] parameters, IEnumerable<BirGraphValue> parts, TypeNode owner, TypeNode ret,
            BirTypeParameter[] owners = null, BirTypeParameter[] methods = null)
        {
            var scope = new Scope(owner, ret) { OwnerFrame = owners, MethodFrame = methods, Labels = new(executable) };
            foreach (var parameter in parameters)
                if (parameter.Binding.HasValue && parameter.Type.HasValue)
                {
                    scope.Locals[parameter.Binding.Value] = SignatureValueTypes.Of(parameter.Type.Value);
                    if (scope.Locals[parameter.Binding.Value] is TypeNode.ByRef) scope.ManagedAddresses.Add(parameter.Binding.Value);
                }
            var all = parts.ToArray();
            bool changed;
            do { changed = false; foreach (var part in all) changed |= CollectTemporaryValues(part, scope.TemporaryFields, scope.TemporaryLocals); }
            while (changed);
            return scope;
        }
    }

    static void RewriteType(IBirTypeDeclaration declaration, Index index)
    {
        var type = Shape(declaration);
        RewriteMembers(type.Fields, type.Constructors, type.Methods,
            type.Name == null ? null : new TypeNode.Fqn(type.Name), index, TypeParameterFrame.Declarations(declaration).ToArray());
    }

    static void RewriteMembers(BirFieldDeclaration[] fields, BirConstructor[] constructors,
        BirFunctionDeclaration[] methods, TypeNode owner, Index index, BirTypeParameter[] ownerFrame = null)
    {
        foreach (var field in fields)
            if (field.Init.HasValue && field.Type.HasValue)
            {
                var scope = new Scope(owner) { OwnerFrame = ownerFrame, Labels = new(field) };
                var value = Rewrite(Graph(field.Init.Value), scope, index);
                field.Init = Field(Expression(index.ReferenceBuild ? value : Coerce(value, field.Type.Value, scope, index)));
            }
        foreach (var constructor in constructors)
        {
            if (!index.ReferenceBuild)
            {
                var prefix = constructor.PreStmts.OrEmpty().ToList();
                AllocateNativeLocals(constructor.PreStmts.OrEmpty().Cast<BirGraphValue>()
                    .Concat((constructor.ThisArgs.OrDefault() ?? constructor.BaseArgs.OrEmpty()).Cast<BirGraphValue>())
                    .Concat(constructor.Body.OrEmpty().Cast<BirGraphValue>()), constructor.Params.OrEmpty(), prefix);
                if (constructor.PreStmts.IsPresent || prefix.Count != 0) constructor.PreStmts = prefix.ToArray();
            }
            var scope = Scope.Frame(constructor, constructor.Params.OrEmpty(),
                constructor.PreStmts.OrEmpty().Cast<BirGraphValue>().Concat(constructor.Body.OrEmpty().Cast<BirGraphValue>()), owner, Void, ownerFrame);
            RewriteStatements(constructor.PreStmts.OrEmpty(), scope, index);
            var arguments = constructor.ThisArgs.OrDefault() ?? constructor.BaseArgs.OrDefault();
            RewriteExpressions(arguments, scope, index);
            if (!index.ReferenceBuild)
            {
                var signature = ConstructorParameterTypes(constructor);
                var selected = constructor.BaseCtorRef.OrDefault();
                bool foreign = IsForeignMember(selected, index);
                CoerceVector(arguments, signature, scope, index, constructor.DelegationSig.OrDefault(), nativeExport: foreign);
                if (foreign &&
                    StageNativeArrayOperands(constructor, selected, arguments, signature, scope, index, foreign: true) is { } preamble)
                    constructor.PreStmts = constructor.PreStmts.OrEmpty().Concat(preamble).ToArray();
            }
            RewriteStatements(constructor.Body.OrEmpty(), scope, index);
        }
        foreach (var method in methods)
        {
            var scope = Scope.Frame(method, method.Params.OrEmpty(), method.Body.OrEmpty().Cast<BirGraphValue>(), owner, method.Ret.OrDefault(),
                ownerFrame, method.TypeParams.OrEmpty());
            scope.ProjectedCallable = method.HasProjectedAddressFrame ||
                method.RoundtripInvocationPlan is { Coerce: true, Plan: MemberInvocationPlan.Method };
            var arrayResult = MayHoldArray(scope.Return, index);
            var callbackResult = Underlying(scope.Return) as TypeNode.Fn;
            if ((arrayResult || callbackResult is { Suspend: false } && MayHoldArray(callbackResult.Ret, index)) &&
                (method.SourceClrBoundary || method.LocalMethodDefinition?.NativeResultEntry == true))
            {
                scope.NativeArrayReturn = arrayResult;
                scope.NativeCallbackReturn = callbackResult;
            }
            if (method.Body.HasValue)
            {
                if (!index.ReferenceBuild)
                {
                    var body = method.Body.Value.ToList();
                    AllocateNativeLocals(method.Body.Value.Cast<BirGraphValue>(), method.Params.OrEmpty(), body);
                    method.Body = body.ToArray();
                }
                RewriteStatements(method.Body.Value, scope, index);
            }
        }
    }

    static void RewriteStatements(IBirStatement[] statements, Scope scope, Index index)
    {
        foreach (ref var statement in statements.AsSpan())
        {
            statement = (IBirStatement)Rewrite((BirGraphValue)statement, scope, index);
            if (statement is BirVariable { Binding.HasValue: true, Type.HasValue: true } variable)
                scope.Locals[variable.Binding.Value] = variable.Type.Value;
        }
    }
    static void RewriteExpressions(IBirExpression[] expressions, Scope scope, Index index)
    {
        if (expressions == null) return;
        for (var i = 0; i < expressions.Length; i++) expressions[i] = Expression(Rewrite(Graph(expressions[i]), scope, index));
    }

    static BirCast Cast(BirGraphValue expression, TypeNode type) => new() { Type = type, E = Field(Expression(expression)),
        WideFunctionValueArity = Underlying(type) is TypeNode.Fqn { Name: BirTypeLowering.WideFunction }
            ? expression.WideFunctionValueArity : null };
    static IBirExpression CoerceExpression(IBirExpression value, TypeNode target, Scope scope, Index index, TypeNode selected = null,
        bool nativeExport = false, bool preserveFunctionCarrier = false)
    {
        if (value == null) return null;
        if (target is TypeNode.ByRef or TypeNode.Mod && SignatureValueTypes.Of(target) is TypeNode.ByRef to)
        {
            var location = value is BirByRefOf address ? address.Inner.OrDefault() : value;
            var physical = ExprType(Graph(location), scope, index);
            if (location is BirLocal or BirFieldGet or BirStaticFieldGet or BirByRefLoad
                && physical != null)
                CheckNullableLocation(physical is TypeNode.ByRef pointer ? pointer.Of : physical, to.Of);
            var managed = ManagedAddress(location, scope, index);
            if (scope.ProjectedCallable && managed is { Of: TypeNode.Tv } from && from.Of != to.Of)
                return CheckedAddressView(value, from, to, index);
            if (managed == null && physical != null && physical is not TypeNode.ByRef
                && !CallEvalLowering.IsLvalueFormer(Graph(location)) && !TransfersControl(Graph(location)))
            {
                // A computation has no location to preserve. Convert its
                // value before taking the address of the exact physical slot.
                var pointee = SignatureValueTypes.Of(to.Of);
                var temporary = new BirVariable { Type = pointee, Init = Field(CoerceExpression(location,
                    pointee, scope, index, nativeExport: nativeExport, preserveFunctionCarrier: preserveFunctionCarrier)) };
                // The block yields an already computed managed address, not
                // an address-of instruction for the consuming location.
                var addressSlot = new BirVariable { Type = to,
                    Init = new BirByRefOf { Inner = new BirLocal { Binding = temporary.Binding, Sty = pointee } } };
                return new BirValueBlock { Type = to, Stmts = new IBirStatement[] { temporary, addressSlot },
                    Result = new BirLocal { Binding = addressSlot.Binding, Sty = to } };
            }
        }
        // A nominal function's ordinary callable view and the selected CLR
        // parameter can be different constructed delegates, not merely different names.
        if (FunctionSlot(target, selected, index) != target && Underlying(selected) is TypeNode.Fn selectedFunction
            && Underlying(target) is TypeNode.Fqn slot && !index.ReferenceBuild)
        {
            var operand = Graph(value);
            var physical = PhysicalResult(operand, scope, index) ?? ExprType(operand, scope, index);
            if (!nativeExport && physical is TypeNode.Fqn exact && ClrMemberResolution.SameDelegate(exact, slot, index.References)) return value;
            if (index.DelegateAdapters?.ImportNestedFunction(index.Document, value, SelectedFunctionResult(operand), physical, slot) is {} imported)
                return imported;
            var source = physical is TypeNode.Fqn && ClrMemberResolution.PhysicalFunctionShape(index.References, physical) is { } native
                ? native : ExprType(operand, scope, index);
            if (Underlying(source) is TypeNode.Fn { Suspend: false } function
                && function.DelegateParams.Length == selectedFunction.DelegateParams.Length)
                return index.DelegateAdapters.AdaptFunctionView(index.Document, value, selectedFunction, slot, function, nativeExport: nativeExport);
            if (RepresentationOperand(Graph(value), source, selected, index) is IBirExpression view)
                return index.DelegateAdapters.AdaptFunctionView(index.Document, view, selectedFunction, slot, nativeExport: nativeExport);
        }
        return Expression(Coerce(Graph(value), target, scope, index, nativeExport, preserveFunctionCarrier));
    }

    // A fixed ref slot cannot accept a covariant reference or a converted
    // temporary. Reuse the pointer only when its actual CLR element is identical.
    static IBirExpression CheckedAddressView(IBirExpression value, TypeNode.ByRef from, TypeNode.ByRef to, Index index)
    {
        var refs = index.References;
        var mismatch = new BirBinaryOperation { Op = "!=", Lhs = new BirClassReference { Type = from.Of },
            Rhs = new BirClassReference { Type = to.Of } };
        var fail = new BirThrow { Value = ClrMemberResolution.AuthoredLinked(refs, new BirNewClr {
            Type = ClrMemberResolution.CoreOwner(refs, "System.InvalidCastException"),
            ArgTypes = Array.Empty<TypeNode>(), Args = Array.Empty<IBirExpression>() }, declaredReturn: false) };
        var statements = new List<IBirStatement>();
        if (value is BirByRefOf { Inner.Value: BirLocal local }) value = local;
        if (value is not BirLocal)
        {
            var held = new BirVariable { Type = from, Init = Field(value) };
            statements.Add(held);
            value = new BirLocal { Binding = held.Binding };
        }
        statements.Add(new BirIf { Branches = new[] { new BirBranch { Cond = mismatch, Body = new IBirStatement[] { fail } } } });
        var view = index.ReferenceView(from.Of, to.Of, value);
        return new BirValueBlock { Type = to, Stmts = statements.ToArray(),
            Result = view };
    }
    static void CoerceVector(IBirExpression[] values, TypeNode[] targets, Scope scope, Index index,
        TypeNode[] selected = null, BirGraphValue nativeCall = null, bool nativeExport = false)
    {
        if (values == null || targets == null || values.Length != targets.Length) return;
        var member = nativeCall == null ? null : Member(nativeCall);
        nativeExport |= nativeCall != null && (nativeCall.SourceClrBoundary || IsForeignMember(member, index));
        for (var i = 0; i < values.Length; i++)
        {
            // Use the exact closed operand type, not a property lookup. A
            // selected setter is an ordinary CLR call at this boundary.
            if (nativeExport && member?.DeclaringType.OrDefault() is TypeNode.Fqn owner
                && KotlinEqualityLowering.IsNull(values[i])
                && SignatureValueTypes.Of(targets[i]) is TypeNode.Fqn slot
                && slot.Name is not ("System.Nullable" or "System.Nullable`1")
                && index.IsValue(slot))
                throw new InvalidOperationException(
                    $"bir2cir: cannot pass `null` to the value-type platform slot `{owner.Name}.{member.Name.Value}` "
                    + $"(argument {i + 1}) — a CLR value type has no null representation.");
            values[i] = CoerceExpression(values[i], targets[i], scope, index,
                nativeCall?.SelectedFunctionParameters?[i] is {} function
                    ? Close(function, OwnerArgs(member), MethodArgs(nativeCall))
                    : selected?.Length == values.Length ? selected[i] : null,
                nativeExport);
        }
    }
    static void CoerceArray(IBirExpression[] values, TypeNode target, Scope scope, Index index)
    {
        if (values == null || target == null) return;
        for (var i = 0; i < values.Length; i++) values[i] = CoerceExpression(values[i], target, scope, index);
    }
    static bool NeedsConversion(TypeNode source, TypeNode target, Index index) =>
        PhysicalValueCoercion.NeedsConversion(source, target, index.IsValue,
            index.IsExistentialOwner, index.IsNativeReference, index.CarrierTarget, index.References)
        || index.NarrowsReference(source, target);

    // A transfer of control supplies no evaluation-stack value to convert. Source
    // points may wrap that transfer in value blocks; their effects must stay intact.
    static bool TransfersControl(BirGraphValue expression)
    {
        while (expression is BirValueBlock block) expression = Graph(block.Result.OrDefault());
        return expression is BirThrowExpression or BirReturnExpression;
    }

    static BirGraphValue Coerce(BirGraphValue value, TypeNode target, Scope scope, Index index, bool nativeExport = false,
        bool preserveFunctionCarrier = false)
    {
        if (TransfersControl(value)) return value;
        target = SignatureValueTypes.Of(target);
        bool ArmNeedsConversion(IBirExpression arm) => arm != null && !TransfersControl(Graph(arm))
            && (Graph(arm).DirectUnsignedArrayView != null || NeedsConversion(ExprType(Graph(arm), scope, index), target, index));
        if (target != null && value is BirConditional { Type.HasValue: false } conditional
            && (Underlying(target) is TypeNode.Fn { Suspend: false }
                || ArmNeedsConversion(conditional.Then.OrDefault()) || ArmNeedsConversion(conditional.Else.OrDefault())))
        {
            if (conditional.Then.HasValue) conditional.Then = Field(CoerceExpression(conditional.Then.Value, target, scope, index,
                nativeExport: nativeExport, preserveFunctionCarrier: preserveFunctionCarrier));
            if (conditional.Else.HasValue) conditional.Else = Field(CoerceExpression(conditional.Else.Value, target, scope, index,
                nativeExport: nativeExport, preserveFunctionCarrier: preserveFunctionCarrier));
            conditional.Type = target;
            return conditional;
        }
        var got = ExprType(value, scope, index);
        if (ConvertUnsignedValue(value, got, target, index, nativeExport) is { } unsigned) return unsigned;
        if (value is IBirExpression operand
            && NullableTvErasureCallRealign.CoerceForPhysicalNullableSlot(operand, got, target,
                index.IsValue, index.References) is BirGraphValue nullable)
        {
            ClrMemberResolution.BindNullableValueConversion(index.LocalTypes, index.References, nullable);
            return nullable;
        }
        if (got != target && NativeCollectionView(value as IBirExpression, target, scope, index) is {} collectionView)
            return collectionView;
        if (value is IBirExpression native && index.DelegateAdapters?.AdaptNominalValue(index.Document, native, got, target,
                index.IsValue, scope.OwnerFrame, scope.MethodFrame) is {} nominalAdapter)
            return Graph(nominalAdapter);
        if (value is IBirExpression expression
            && index.DelegateAdapters?.AdaptUnitDelegateValue(index.LocalCarriers, index.Document, expression, got, target) is { } adapter)
            return Graph(adapter);
        if (RepresentationOperand(value, got, target, index, preserveFunctionCarrier) is { } view) return Cast(view, target);
        return NeedsConversion(got, target, index) ? Cast(value, target) : value;
    }

    static BirGenericStatic NativeCollectionView(IBirExpression value, TypeNode target, Scope scope, Index index, bool safe = false, bool sourceStorage = false)
    {
        if (index.ReferenceBuild || BottomCollectionNativeViews.SelectView(index.References, value, target) is not {} view)
            return null;
        ValidateNativePointerConversion(ExprType(Graph(value), scope, index), Object);
        return BottomCollectionNativeViews.ViewCall(index.References, value, view, safe, sourceStorage: sourceStorage);
    }

    static TypeNode Underlying(TypeNode type) => type switch {
        TypeNode.Nullable n => Underlying(n.Of), TypeNode.Oblivious o => Underlying(o.Of),
        TypeNode.Mod m => Underlying(m.Of), _ => type,
    };

    // A nullable value is a different addressable slot, not a conversion of
    // the value read from that slot. Obliviousness itself has no CLR identity.
    static bool DifferentNullableStorage(TypeNode left, TypeNode right)
    {
        TypeNode Slot(TypeNode type) => type is TypeNode.Oblivious oblivious ? Slot(oblivious.Of)
            : BirTypeLowering.CanonicalPhysicalSlotType(SignatureValueTypes.Of(type));
        var a = Slot(left);
        var b = Slot(right);
        return a is TypeNode.Nullable an && Slot(an.Of) == b || b is TypeNode.Nullable bn && a == Slot(bn.Of);
    }

    static void CheckNullableLocation(TypeNode storage, TypeNode requested)
    {
        if (DifferentNullableStorage(storage, requested))
            throw new InvalidOperationException($"Cannot pass this location by reference: its CLR storage type '{FieldLegality.Render(storage)}' differs from the required pointee '{FieldLegality.Render(requested)}'");
    }

    static BirGraphValue RepresentationOperand(BirGraphValue value, TypeNode source, TypeNode target, Index index,
        bool preserveFunctionCarrier = false)
    {
        var view = preserveFunctionCarrier ? null : FunctionViewOperand(value, source, target, index);
        if (index.Boxes == null || index.ReferenceBuild || value == null || source == null
            || !NeedsBox(source, index.IsValue) || !IsReferenceSlot(target, index.IsValue)) return view;
        var slot = Underlying(ClrDeclarationMatching.StructuralNullable(source, index.References));
        if (slot is TypeNode.Fqn item && index.Boxes.Owns(item, index.References))
        {
            if (item.DeclarationAssembly == null && value is BirEnumValue literal)
                return index.Boxes.Literal(literal, item);
        }
        else if (slot is not TypeNode.Tv) return view;
        return LocalRuntimeStaticCalls.Call("DotKt.Runtime.CompilerServices.EnumRuntimeKt", "kotlinEnumBox",
            Object, [Object, index.ReflectionType], null, Cast(view ?? value, Object), new BirClassReference { Type = slot });
    }

    // Explicit casts, assignments, calls and returns must agree on what a Kotlin
    // function value is. In particular a nominal object is never itself a delegate.
    static BirGraphValue FunctionViewOperand(BirGraphValue value, TypeNode source, TypeNode target, Index index)
    {
        if (index.References == null || index.ReferenceBuild || value == null || source == null) return null;
        var from = Underlying(source); var to = Underlying(target);
        bool WideCarrier(TypeNode type) => type is TypeNode.Fqn { Name: BirTypeLowering.WideFunction } f
            && index.References.SameNominalTypeDefinition(f,
                index.References.CompilerRuntimePhysicalDeclaration(BirTypeLowering.WideFunction));
        var fromWide = value.WideFunctionValueArity.HasValue && WideCarrier(from);
        if ((to is TypeNode.Fqn { Name: "object" or "System.Object" or "kotlin.Any" } or TypeNode.Tv)
            && value is IBirExpression produced && index.DelegateAdapters?.ImportNestedFunction(index.Document,
                produced, SelectedFunctionResult(value), from) is {} imported)
            return to is TypeNode.Tv ? RepresentationOperand(Graph(imported), Object, target, index) : Graph(imported);
        // A native member projected as a Kotlin function still returns its exact
        // CLR delegate. Use the same callable view for storage and for type tests;
        // a nominal CLR delegate is not implicitly a Kotlin function of like arity.
        if (to is TypeNode.Fn { Suspend: false, Clr: not null } destination && from is TypeNode.Fqn physical
            && value is IBirExpression operand && SelectedFunctionResult(value) is { } selected
            && selected.DelegateParams.Length == destination.DelegateParams.Length
            && BirTypeLowering.SelectedDelegateCarrier(destination, index.References) is { } delegateSlot
            && !ClrMemberResolution.SameDelegate(physical, delegateSlot, index.References)
            && ClrMemberResolution.PhysicalFunctionShape(index.References, physical) is { } native)
            return Graph(index.DelegateAdapters.AdaptFunctionView(index.Document, operand, selected, delegateSlot, native, nativeSource: true));
        if (to is TypeNode.Tv slot && from != to && (fromWide || from is TypeNode.Tv or TypeNode.Fn { Suspend: false }
            || from is TypeNode.Fqn { Name: "object" or "System.Object" or "kotlin.Any" }))
        {
            if (value is BirCallStatic { RuntimeStaticSlot: {
                    Owner.Name: FunctionValueRepresentation.FunctionRuntime, Name: "kotlinGenericSlot" } } callSite
                && callSite.Args.OrDefault() is [_, BirClassReference witness]
                && witness.Type.OrDefault() == slot) return null;
            var original = from is TypeNode.Fn ? RuntimeFunctionCall(value, null, index) : value;
            TypeNode[] signature = [Object, index.ReflectionType];
            return LocalRuntimeStaticCalls.Call(FunctionValueRepresentation.FunctionRuntime, "kotlinGenericSlot",
                Object, signature, !index.LocalFunctionRuntime, Cast(original, Object), new BirClassReference { Type = slot });
        }
        if (to is TypeNode.Fn { Suspend: false } function && from is TypeNode.Fqn or TypeNode.Tv)
            return RuntimeFunctionCall(value, function.DelegateParams.Count(), index);
        if (to is TypeNode.Fn { Suspend: false } next && from is TypeNode.Fn { Suspend: false } previous
            && next.DelegateParams.Count() != previous.DelegateParams.Count())
            return RuntimeFunctionCall(RuntimeFunctionCall(value, null, index), next.DelegateParams.Count(), index);
        if (from is TypeNode.Tv && to is TypeNode.Fqn { Name: "object" or "System.Object" or "kotlin.Any" })
            return RuntimeFunctionCall(value, null, index);
        if ((fromWide || from is TypeNode.Fn { Suspend: false }) && to is TypeNode.Fqn nominal && !WideCarrier(nominal)
            && !index.References.IsClrDelegate(nominal, includeDelegateBase: true))
            return RuntimeFunctionCall(value, null, index);
        return null;
    }

    static BirCallStatic RuntimeFunctionCall(BirGraphValue operand, int? arity, Index index)
        => FunctionValueRepresentation.RuntimeViewCall(Cast(operand, Object), arity, bindExternal: !index.LocalFunctionRuntime);

    internal static void AllocateNativeLocals(IEnumerable<BirGraphValue> body, BirParameter[] parameters,
        List<IBirStatement> prologue, bool genericParametersOnly = false)
        => AllocateNativeLocals(body, parameters.Cast<BirGraphValue>().ToArray(), prologue, genericParametersOnly);

    // Named functions and suspend lambdas supply their actual declarations to
    // the same storage decision; a lambda parameter is not a fabricated method parameter.
    internal static void AllocateNativeLocals(IEnumerable<BirGraphValue> body, IReadOnlyList<BirGraphValue> parameters,
        List<IBirStatement> prologue, bool genericParametersOnly = false)
    {
        var required = new Dictionary<BirGraphValue, TypeNode>(ReferenceEqualityComparer.Instance);
        var uses = new Dictionary<BirLocalBinding, List<BirGraphValue>>();
        var declarations = new Dictionary<BirLocalBinding, BirGraphValue>();
        var statements = body.ToArray();
        foreach (var parameter in parameters) declarations.Add(NativeParameterBinding(parameter), parameter);
        void Walk(BirGraphValue node, Action<BirGraphValue> visit)
        {
            if (node is null or IBirExecutablePayload or BirDefaultCarrier or BirDefaultBody
                or BirFunctionDeclaration or BirConstructor or BirClosureDefinition) return;
            visit(node);
            node.VisitCurrentFrameSlots(child => Walk(child.Value, visit));
        }
        foreach (var statement in statements)
            Walk(statement, node => {
                if (node is BirVariable { Binding.HasValue: true } variable) declarations.Add(variable.Binding.Value, variable);
            });
        foreach (var statement in statements)
            Walk(statement, node => {
                node.VisitLocalBindings((role, binding) => {
                    if (role != BirLocalBindingRole.Use || !declarations.ContainsKey(binding)) return;
                    if (!uses.TryGetValue(binding, out var references)) uses[binding] = references = new();
                    references.Add(node);
                });
                var physicalCall = node is BirCallStatic or BirCallInstance or BirConstrainedCall or BirNativeStatic or BirNativeInstance
                    or BirGenericStatic or BirGenericInstance or BirNew or BirNewClr;
                var arguments = physicalCall ? Arguments(node) : null;
                var callParameters = arguments != null ? ParameterTypes(node) : null;
                if (arguments == null || callParameters == null || callParameters.Length != arguments.Length) return;
                for (var i = 0; i < callParameters.Length; i++)
                {
                    if (node.LocationOperandFacts.OrDefault()?.Contains(i) == true) continue;
                    if (SignatureValueTypes.Of(callParameters[i]) is not TypeNode.ByRef reference) continue;
                    var location = arguments[i] is BirByRefOf address ? address.Inner.OrDefault() : arguments[i];
                    // A pointee annotation can wrap the same location in *(&location).
                    // Allocate that declaration, not a temporary copy of its loaded value.
                    while (location is BirByRefLoad { Ptr.Value: BirByRefOf annotated })
                        location = annotated.Inner.OrDefault();
                    if (location is not BirLocal { Binding.HasValue: true } local
                        || !declarations.TryGetValue(local.Binding.Value, out var declaration)
                        || !PhysicalValueCoercion.NativeLocalEligible(genericParametersOnly,
                            declaration is not BirVariable, reference.Of)
                        || SignatureValueTypes.Of(StorageType(declaration)) is TypeNode.ByRef) continue;
                    var element = SignatureValueTypes.Of(reference.Of);
                    if (DifferentNullableStorage(StorageType(declaration), element)) continue;
                    if (required.TryGetValue(declaration, out var previous) && previous != element)
                        throw new InvalidOperationException("bir2cir: one local is required by distinct CLR managed-reference element types");
                    required[declaration] = element;
                }
            });
        var prefix = new List<IBirStatement>();
        foreach (var (declaration, type) in required)
        {
            if (declaration is BirVariable variable) { variable.Type = type; continue; }
            if (SignatureValueTypes.Of(StorageType(declaration)) == type) continue;
            var incoming = NativeParameterBinding(declaration);
            var temporary = new BirVariable { Type = type, Init = new BirLocal { Binding = incoming } };
            foreach (var use in uses.GetValueOrDefault(incoming) ?? [])
            {
                use.RewriteLocalBindingsInPlace((role, binding) => role == BirLocalBindingRole.Use && binding == incoming
                    ? temporary.Binding.Value : binding);
                if (use is BirLocal local) local.Sty = type;
            }
            prefix.Add(temporary);
        }
        prologue.InsertRange(0, prefix);
    }

    static readonly TypeNode NativeIndex = new TypeNode.Fqn("System.Int32");

    static BirCallStatic ArrayRuntimeCall(string method, TypeNode result, TypeNode[] signature,
        params IBirExpression[] operands)
    {
        return TypedGenericArrayStorageLowering.Runtime(method, result, signature, operands);
    }

    static BirCast AllocateWithWitness(IBirExpression witness, TypeNode.Array target, IBirExpression size, Index index)
    {
        var token = index.ReflectionType;
        return Cast(ArrayRuntimeCall("allocateProjectedArray", index.NativeVector, [token, token, NativeIndex],
            witness, new BirClassReference { Type = target.Elem }, size), target);
    }

    static BirGraphValue SelectNativeArray(BirGraphValue allocation, TypeNode.Array target, Scope scope, Index index,
        IBirExpression witness = null)
    {
        BirConstant Int(int value) => new() { Type = NativeIndex, Value = new BirLiteral.IntegerLiteral(value) };
        BirVariable Var(TypeNode type, IBirExpression value) => new() { Type = type, Init = Field(value) };
        BirLocal Read(BirVariable slot) => new() { Binding = slot.Binding, Sty = slot.Type };
        BirCast Register(IBirExpression size) => witness != null ? AllocateWithWitness(witness, target, size, index) :
            Cast(ArrayRuntimeCall("registerProjectedArray", index.NativeVector,
            [index.NativeVector], new BirNewArraySized { Elem = target.Elem, Size = Field(size) }), target);
        BirExpressionStatement Store(BirVariable slot, IBirExpression pos, IBirExpression value) => new() {
            Expr = ArrayRuntimeCall("writeProjectedArray", Void, [index.NativeVector, NativeIndex, Object],
                Read(slot), pos, CoerceExpression(value, Object, scope, index)) };

        if (allocation is BirNewArraySized sized) return Register(sized.Size.Value);
        if (allocation is BirNewArray literal)
        {
            var elements = literal.Elems.OrEmpty();
            var array = Var(target, Register(Int(elements.Length)));
            var statements = new List<IBirStatement> { array };
            for (var i = 0; i < elements.Length; i++) statements.Add(Store(array, Int(i), elements[i]));
            return new BirValueBlock { Type = target, Stmts = statements.ToArray(), Result = Read(array) };
        }

        var init = (BirNewArrayInit)allocation;
        var invoke = init.InvokeRef.Value;
        var fnType = init.FuncType.OrDefault() ?? ExprType(Graph(init.Init.Value), scope, index);
        var parameter = Close(invoke.ParameterTypes.Value.Single(), OwnerArgs(invoke), []);
        var size = Var(NativeIndex, init.Size.Value);
        var fn = Var(fnType, init.Init.Value);
        var storage = Var(target, Register(Read(size)));
        var loop = new BirFor { From = Int(0), To = Read(size), Cmp = "<", Step = 1 };
        BirLocal Position() => new() { Binding = loop.Binding, Sty = NativeIndex };
        var element = new BirDelegateInvoke { FuncType = fnType, InvokeRef = invoke, Recv = Read(fn),
            Args = new IBirExpression[] { Cast(Position(), parameter) } };
        loop.Body = new IBirStatement[] { Store(storage, Position(), element) };
        return new BirValueBlock { Type = target, Stmts = new IBirStatement[] { size, fn, storage, loop }, Result = Read(storage) };
    }

    static BirGraphValue PackLogicalSpread(BirSpreadConcat spread, Scope scope, Index index, IBirExpression witness = null)
    {
        var flag = new TypeNode.Fqn("System.Boolean");
        var vector = new TypeNode.Array(spread.Elem.Value);
        var builder = new BirVariable { Type = Object,
            Init = Field(ArrayRuntimeCall("newProjectedSpread", Object, [])) };
        BirLocal Local() => new() { Binding = builder.Binding, Sty = Object };
        var statements = new List<IBirStatement> { builder };
        foreach (var part in spread.Parts.OrEmpty())
            statements.Add(new BirExpressionStatement { Expr = ArrayRuntimeCall("appendProjectedSpread", Void,
                [Object, Object, flag], Local(), CoerceExpression(part.E.Value, Object, scope, index,
                    nativeExport: part.Spread.OrDefault(),
                    preserveFunctionCarrier: Graph(part.E.Value).WideFunctionValueArity.HasValue),
                new BirConstant { Type = flag, Value = new BirLiteral.BooleanLiteral(part.Spread.OrDefault()) }) });
        var length = ArrayRuntimeCall("projectedSpreadSize", NativeIndex, [Object], Local());
        IBirExpression allocation = witness != null ? AllocateWithWitness(witness, vector, length, index)
            : new BirNewArraySized { Elem = vector.Elem, Size = Field(length) };
        var packed = ArrayRuntimeCall("finishProjectedSpread", index.NativeVector, [Object, index.NativeVector], Local(), allocation);
        return new BirValueBlock { Type = vector, Stmts = statements.ToArray(), Result = Field(Cast(packed, vector)),
            DirectUnsignedArrayView = spread.DirectUnsignedArrayView };
    }

    static BirLocalBinding NativeParameterBinding(BirGraphValue declaration) => declaration switch {
        BirParameter parameter => parameter.Binding.Value,
        BirLambdaParameter parameter => parameter.Binding.Value,
        _ => throw new InvalidOperationException("Native parameter storage requires an actual parameter declaration"),
    };

    static TypeNode StorageType(BirGraphValue declaration) => declaration switch {
        BirVariable variable => variable.Type.OrDefault(), BirParameter parameter => parameter.Type.OrDefault(),
        BirLambdaParameter parameter => parameter.Type.OrDefault(), _ => null,
    };

    static BirGraphValue Rewrite(BirGraphValue node, Scope scope, Index index, bool resultUsed = true, bool location = false)
    {
        if (node == null) return null;
        scope.Labels?.Observe(node);
        // Store and subscription expressions consume their operands but leave no CLR
        // stack value. In value position perform the effect once, then yield Kotlin Unit.
        if (resultUsed && !index.ReferenceBuild && node is BirArraySet or BirStackSet or BirByRefStore
            or BirFieldSetExpression or BirStaticFieldSet or BirPropertySet or BirEventAdd or BirEventRemove)
            return UnitAfter(Rewrite(node, scope, index, resultUsed: false), scope, index);
        // Deferred declarations never inherit the caller's locals or return slot.
        if (node is BirFunctionDeclaration method)
        {
            RewriteStatements(method.Body.OrEmpty(), Scope.Frame(method, method.Params.OrEmpty(),
                method.Body.OrEmpty().Cast<BirGraphValue>(), scope.Owner, method.Ret.OrDefault(), scope.OwnerFrame, method.TypeParams.OrEmpty()), index);
            return method;
        }
        if (node is BirClosureDefinition closure)
        {
            var frame = Scope.Frame(closure, [], closure.Body.OrEmpty().Cast<BirGraphValue>(), scope.Owner, closure.Ret.OrDefault(), scope.OwnerFrame, scope.MethodFrame);
            foreach (var parameter in closure.Params.OrEmpty())
                if (parameter.Binding.HasValue && parameter.Type.HasValue)
                    frame.Locals[parameter.Binding.Value] = SignatureValueTypes.Of(parameter.Type.Value);
            RewriteStatements(closure.Body.OrEmpty(), frame, index);
            return closure;
        }
        if (!index.ReferenceBuild && node is BirValueBlock { FreshArrayWitness: true } request)
        {
            var allocation = Graph(request.Result.Value);
            var witness = ((BirExpressionStatement)request.Stmts.Value.Single()).Expr.Value;
            RewriteChildren(allocation, scope, index, resultUsed);
            if (allocation is BirSpreadConcat pack) return PackLogicalSpread(pack, scope, index, witness);
            var componentType = allocation switch { BirNewArray a => a.Elem.Value, BirNewArraySized a => a.Elem.Value,
                BirNewArrayInit a => a.Elem.Value, _ => throw new InvalidOperationException("Missing fresh array allocation") };
            return SelectNativeArray(allocation, new TypeNode.Array(componentType), scope, index, witness);
        }
        RewriteChildren(node, scope, index, resultUsed, location);
        if (node is BirCast { CallbackConversion: { } conversion } callbackCast)
        {
            callbackCast.CallbackConversion = null;
            return Graph(index.DelegateAdapters.AdaptCallback(index.Document, callbackCast.E.Value, conversion));
        }
        // A native pointer has a signature, not a class on which to perform a checked cast.
        if (node is BirCast { Type.Value: var targetPointer, E.Value: BirGraphValue pointerValue }
            && targetPointer is TypeNode.FnPtr or TypeNode.Ptr
            && ExprType(pointerValue, scope, index) is { } sourcePointer && sourcePointer is TypeNode.FnPtr or TypeNode.Ptr)
        {
            ValidateNativePointerConversion(sourcePointer, targetPointer, index.References);
            return pointerValue;
        }
        if (node is BirBinaryOperation { Op.Value: "===" } identity) return LowerIdentity(identity, scope, index);
        if (node is BirSpreadConcat { LogicalSpreadOperands: true } spread)
            return PackLogicalSpread(spread, scope, index);
        if (location && node is BirArrayGet) return node;
        // A ref-returning invocation already provides the address, including
        // when evaluation or array publication staged it behind a preamble.
        if (node is BirByRefOf address && ManagedAddress(address.Inner.Value, scope, index) != null)
            return Graph(address.Inner.Value);
        if (node is BirVariable alias && alias.Type.OrDefault() is TypeNode.ByRef &&
            ManagedAddress(alias.Init.OrDefault(), scope, index) is { } exact)
        {
            alias.Type = exact;
            scope.ManagedAddresses.Add(alias.Binding.Value);
        }

        var allocated = node switch { BirNewArray literal => literal.Elem.OrDefault(), BirNewArrayInit init => init.Elem.OrDefault(),
            BirNewArraySized sized => sized.Elem.OrDefault(), _ => null };
        static TypeNode ComponentLeaf(TypeNode type)
        {
            while (type is TypeNode.Array a) type = a.Elem;
            return type;
        }
        if (!index.ReferenceBuild && (allocated is TypeNode.Array || index.References?.IsArrayStorageType(allocated) == true ||
            ComponentLeaf(allocated) is TypeNode.Fqn { Args.Length: > 0 } component &&
            (index.LocalCarriers?.ContainsKey(component.Name) == true ||
             index.References?.TryReferenceExistentialCarrier(component, out _) == true)))
            return SelectNativeArray(node, new TypeNode.Array(allocated), scope, index);
        var array = node switch { BirArrayGet value => value.Array.OrDefault(), BirArraySet value => value.Array.OrDefault(),
            BirArrayLength value => value.Array.OrDefault(), BirForArray value => value.Array.OrDefault(), _ => null };
        if (index.References != null && array != null)
        {
            var element = node switch { BirArrayGet read => read.Elem.OrDefault(), BirArraySet write => write.Elem.OrDefault(),
                BirForArray loop => loop.Elem.OrDefault(), _ => null };
            // An unchecked widening to a reference array preserves the vector,
            // not its statically declared component. An unsealed base/interface
            // slot may therefore read or write a projected vector as well.
            var leaf = ComponentLeaf(element);
            if (leaf is TypeNode.Tv || leaf is TypeNode.Fqn application &&
                (index.IsExistentialOwner(application) || !index.IsValue(application) &&
                    index.References.PhysicalTypeForProof(application)?.IsSealed != true))
            {
                var plain = index.PlainLocalClass(element);
                IBirExpression ReadAt(IBirExpression vector, IBirExpression position) => plain
                    ? TypedGenericArrayStorageLowering.PlainClassAccess(vector, position, null, element, index.References)
                    : TypedGenericArrayStorageLowering.Read(vector, position, element, index.References, node.ArrayReadWitness);
                switch (node)
                {
                    case BirArrayGet read:
                        var loaded = Graph(ReadAt(array, read.Index.Value));
                        loaded.WideFunctionValueArity = read.WideFunctionValueArity;
                        return loaded;
                    case BirArraySet write: return plain
                        ? TypedGenericArrayStorageLowering.PlainClassAccess(array, write.Index.Value, write.Value.Value,
                            element, index.References)
                        // The runtime selects the physical component. Give it the
                        // selected view so a shared FunctionN slot retains its arity.
                        : TypedGenericArrayStorageLowering.Store(write, CoerceExpression(write.Value.Value, Object, scope, index,
                            preserveFunctionCarrier: Graph(write.Value.Value).WideFunctionValueArity.HasValue), index.References);
                    case BirForArray loop: return TypedGenericArrayStorageLowering.Loop(loop, array, index.References, ReadAt);
                }
            }
            var rewritten = TypedGenericArrayStorageLowering.LowerOperation(node, index.References,
                ExprType(Graph(array), scope, index));
            if (!ReferenceEquals(rewritten, node)) return Rewrite(rewritten, scope, index, resultUsed);
        }
        if (node.LocationOperandFacts.OrDefault() is { } positions)
        {
            var operands = Arguments(node);
            var actual = node.ApplicationTypeArguments.Value;
            var signature = Signature(node);
            foreach (var position in positions)
            {
                var operand = operands[position];
                var value = operand is BirByRefOf pointer ? pointer.Inner.Value : operand;
                var type = (value as BirArrayGet)?.Elem.OrDefault() ?? ManagedAddress(operand, scope, index)?.Of ?? ExprType(Graph(value), scope, index);
                if (SignatureValueTypes.Of(signature[position]) is not TypeNode.ByRef { Of: TypeNode.Tv { Scope: "method" } formal })
                    throw new InvalidOperationException("Projected address operand lacks its selected location formal");
                actual[formal.I] = type is TypeNode.ByRef p ? p.Of :
                    type ?? throw new InvalidOperationException("Projected argument has no physical location type");
            }
            node.LocationOperandFacts = default;
        }
        if (node is BirByRefLoad load)
        {
            // Suspension has already pinned the receiver. Only the physical
            // reference and its element type belong to the final location.
            load.ReplayableFieldAddress = default;
            if (ExprType(Graph(load.Ptr.Value), scope, index) is TypeNode.ByRef reference)
            {
                if (load.Elem.HasValue) CheckNullableLocation(reference.Of, load.Elem.Value);
                load.Elem = reference.Of;
            }
            if (!index.ReferenceBuild && !location && resultUsed && load.ManagedArrayReadWitness is { } witness)
            {
                load.ManagedArrayReadWitness = null;
                if (witness.ArrayBound || KotlinTypeWitness.Variable(load.Elem.OrDefault()) is { } locationType
                    && (locationType.Scope, locationType.I) != (witness.Ordinary.Scope, witness.Ordinary.I))
                {
                    var value = ArrayRuntimeCall("projectArrayValue", Object, [Object, index.ReflectionType],
                        CoerceExpression(load, Object, scope, index), new BirClassReference { Type = witness.Value });
                    value.NativeArrayBoundValue = witness.ArrayBound;
                    return value;
                }
            }
        }
        if (node is BirByRefStore store)
        {
            if (ExprType(Graph(store.Ptr.Value), scope, index) is TypeNode.ByRef reference) store.Elem = reference.Of;
        }
        if (node is BirConstrainedCall constrained && constrained.RecvType.OrDefault() is TypeNode.Tv)
        {
            if (ExprType(Graph(constrained.Recv.OrDefault()), scope, index) is TypeNode.Tv receiverVariable)
                constrained.RecvType = receiverVariable;
            if ((Member(node).SelectedOwner() ?? constrained.Iface.OrDefault()) is TypeNode.Fqn referenceOwner
                && index.ExactReferenceOwner(referenceOwner))
            {
                constrained.RecvType = referenceOwner;
                if (constrained.Recv.HasValue) constrained.Recv = Field(CoerceExpression(constrained.Recv.Value, referenceOwner, scope, index));
            }
        }
        if (!index.ReferenceBuild && node is BirVariable variable && variable.BoundValue.IsPresent)
        {
            variable.BoundValue = default;
            if (!index.ReferenceBuild && variable.Type.OrDefault() is TypeNode.Fqn { Args: null, Name: "object" or "System.Object" })
            {
                var constructed = variable.Binding.HasValue && scope.TemporaryLocals.TryGetValue(variable.Binding.Value, out var known)
                    ? known : ConstructedReferenceType(Graph(variable.Init.OrDefault()), scope.TemporaryFields, scope.TemporaryLocals);
                if (constructed is TypeNode.Fqn) variable.Type = constructed;
            }
        }
        if (index.ReferenceBuild)
        {
            if (node is BirCast cast) cast.ExactNativeCollectionTarget = default;
            else if (node is BirInstanceOrNull safe) safe.ExactNativeCollectionTarget = default;
        }
        if (!index.ReferenceBuild && node is BirCast { UnsignedArrayExtraction: { } extraction } native)
            return index.UnsignedOperands(extraction).Unwrap(native.E.Value);
        if (node is BirCast castToVector && RecoverDirectUnsignedValue(castToVector, scope, index) is { } recovered)
            return recovered;
        CoerceInputs(node, scope, index);
        // isinst consumes an object. A concrete value target must also turn its
        // boxed match (or null) into the physical Nullable<T> result.
        if (node is BirInstanceOrNull test && Underlying(test.Type.Value) is TypeNode.Fqn castTarget && index.IsValue(castTarget))
        {
            var cast = new BirSafeValueCast { Elem = castTarget, E = Field(CoerceExpression(test.E.Value, Object, scope, index)) };
            ClrMemberResolution.BindNullableValueConversion(index.LocalTypes, index.References, cast);
            return cast;
        }
        if (index.ReferenceBuild) return node;
        if (IsVoid(scope.Return))
        {
            if (node is BirReturn { Value.HasValue: true } exit)
            {
                var effect = new BirExpressionStatement { Expr = exit.Value };
                exit.Value = default;
                return new BirBlock { Body = new IBirStatement[] { effect, exit } };
            }
            if (node is BirReturnExpression { Value.HasValue: true } expression)
            {
                var effect = new BirExpressionStatement { Expr = expression.Value };
                expression.Value = default;
                return new BirValueBlock { Type = Void, Stmts = new IBirStatement[] { effect }, Result = expression };
            }
        }
        var result = CoerceDeclaredResult(node, scope, index, resultUsed, location);
        if (resultUsed && index.References != null && node.FunctionTypeStamp is {} callable &&
            (callable is TypeNode.Fn { Suspend: false } || callable is TypeNode.Fqn f && index.References.IsClrDelegate(f)) &&
            (node is BirNewClosure { DelegateCtorRef.HasValue: true } ||
             node is BirNewDelegate direct && !IsForeignOwner(direct.MemberRef.OrDefault().SelectedOwner() ?? direct.CalleeOwner.OrDefault(), index) ||
             node is BirNewBoundDelegate bound && !IsForeignOwner(bound.MemberRef.OrDefault().SelectedOwner() ?? bound.CalleeOwner.OrDefault(), index)))
        {
            if (index.DelegateAdapters.PublishesResult(node)) return result;
            var raw = Cast(ArrayRuntimeCall(node is BirNewClosure ? "recordKotlinClosure" : "recordKotlinCallable",
                Object, [Object], Expression(result)), callable);
            if (!node.SourceClrBoundary && !(node.ClosedCallbackResult is {} scalar && index.References.IsValueType(scalar)) &&
                ClrMemberResolution.PhysicalFunctionShape(index.References, callable) is {} fn &&
                MayHoldArray(fn.Ret, index))
                return Cast(index.DelegateAdapters.WithNativeResult(index.Document, fn, raw), callable);
            return raw;
        }
        if (node is BirFieldGet field && TemporaryFieldKey(field) is { } fieldKey
            && scope.TemporaryFields.TryGetValue(fieldKey, out var retained)
            && ExprType(field, scope, index) is TypeNode.Fqn { Args: null, Name: "object" or "System.Object" })
            return Cast(field, retained);
        if (resultUsed && node is BirConstant && IsVoid(ExprType(result, scope, index))) return Graph(index.UnitValue());
        if (resultUsed && node is BirCallStatic or BirCallInstance or BirConstrainedCall or BirNativeStatic or BirNativeInstance
                or BirGenericStatic or BirGenericInstance or BirDelegateInvoke or BirConditional or BirValueBlock
            && IsVoid(ExprType(result, scope, index)))
            return UnitAfter(ExposeNativeArrayArguments(node, result, scope, index), scope, index);
        return ExposeNativeArrayArguments(node, result, scope, index);
    }

    static BirValueBlock UnitAfter(BirGraphValue effect, Scope scope, Index index)
    {
        var value = index.UnitValue();
        return new BirValueBlock {
            Type = ExprType(Graph(value), scope, index),
            Stmts = new IBirStatement[] { new BirExpressionStatement { Expr = Field(Expression(effect)) } },
            Result = Field(value),
        };
    }

    // Preserve the invocation's operand order: an exception from a later
    // argument must not publish an earlier array. Retain the converted values
    // first, then expose the same vectors immediately before the native call.
    static BirGraphValue ExposeNativeArrayArguments(BirGraphValue call, BirGraphValue result, Scope scope, Index index)
    {
        if (call is BirDelegateInvoke invoke)
        {
            var target = invoke.InvokeRef.Value;
            if (!invoke.SourceClrBoundary && index.References != null && invoke.FuncType.OrDefault() is {} view &&
                MayHoldArray(Close(target.ReturnType.Value, OwnerArgs(target), []), index) &&
                target.SelectedOwner() is TypeNode.Fqn slot)
                invoke.Recv = Field(Cast(ArrayRuntimeCall("kotlinCallbackEntry", Object, [Object, index.ReflectionType],
                    invoke.Recv.Value, new BirClassReference { Type = slot }), view));
            var signature = target.ParameterTypes.Value.Select(t => Close(t, OwnerArgs(target), [])).ToArray();
            var preamble = StageNativeArrayOperands(invoke, target, invoke.Args.Value, signature, scope, index, foreign: true,
                conditionalDelegate: !invoke.SourceClrBoundary);
            return preamble == null ? result : new BirValueBlock { Type = ExprType(result, scope, index) ?? Void,
                Stmts = preamble, Result = Field(Expression(result)), DirectUnsignedArrayView = result.DirectUnsignedArrayView };
        }
        if (call is not (BirCallStatic or BirCallInstance or BirConstrainedCall or BirNativeStatic or BirNativeInstance or
            BirGenericStatic or BirGenericInstance or BirNew or BirNewClr)) return result;
        var member = Member(call);
        var foreign = call.SourceClrBoundary || call is BirNew && IsForeignMember(member, index);
        var kotlin = !foreign && call is BirCallStatic or BirCallInstance or BirConstrainedCall;
        if (!kotlin && !foreign && call is not (BirNativeStatic or BirNativeInstance or BirGenericStatic or BirGenericInstance or BirNewClr)) return result;
        var operands = Arguments(call);
        var virtualBoundary = kotlin || call.VirtualArrayPublication ? VirtualArrayTarget(call, scope, index) : null;
        if (kotlin && virtualBoundary == null && operands?.Any(a => a is BirArrayGet || a is BirByRefOf ptr && ptr.Inner.OrDefault() is BirArrayGet) != true) return result;
        var statements = StageNativeArrayOperands(call, member, operands, ParameterTypes(call), scope, index, foreign,
            kotlin && virtualBoundary == null, virtualBoundary: virtualBoundary);
        return statements == null ? result : new BirValueBlock { Type = ExprType(result, scope, index) ?? Void,
            Stmts = statements, Result = Field(Expression(result)), DirectUnsignedArrayView = result.DirectUnsignedArrayView };
    }

    static bool IsForeignOwner(TypeNode type, Index index) => type is TypeNode.Fqn owner &&
        index.References?.ResolveForeignProjectionType(owner) != null;

    static bool IsForeignMember(BirMemberReference member, Index index)
    {
        if (member?.DeclaringType.OrDefault() is not TypeNode.Fqn owner || index.References is not { } refs) return false;
        var type = refs.ResolveRefTypeIn(owner.Name, member.Assembly.OrDefault());
        return type != null && !ReferenceMetadataReader.IsDotKtEmittedAssembly(type.Assembly);
    }

    static bool ProjectedArrayOperand(TypeNode type) =>
        type != null && SignatureValueTypes.Of(type) is TypeNode.Array { Elem: TypeNode.Fqn { Args.Length: > 0 } };

    static bool MayHoldArray(TypeNode type, Index index) => MayHoldArray(type, index.References);
    internal static bool MayHoldArray(TypeNode type, ReferenceMetadataIndex refs) => type is TypeNode.Mod modifier
        ? MayHoldArray(modifier.Of, refs) : type is TypeNode.Array or TypeNode.Tv ||
        type is TypeNode.Fqn f && (f.Name is "object" or "System.Object" ||
            refs?.IsArrayStorageType(f) == true || refs?.IsInterfaceType(f) == true);

    static IBirStatement[] StageNativeArrayOperands(BirGraphValue call, BirMemberReference member,
        IBirExpression[] args, TypeNode[] signature, Scope scope, Index index, bool foreign, bool locationsOnly = false,
        bool conditionalDelegate = false, Func<IBirExpression, IBirExpression> virtualBoundary = null)
    {
        bool Publishes(TypeNode type) => !locationsOnly && (ProjectedArrayOperand(type) || (foreign || virtualBoundary != null) && MayHoldArray(type, index));
        var receiver = call is BirDelegateInvoke invocation ? invocation.Recv.Value : Receiver(call);
        var receiverType = receiver == null ? null : ExprType(Graph(receiver), scope, index);
        var publishesReceiver = call is not BirDelegateInvoke && foreign && MayHoldArray(receiverType, index);
        args ??= [];
        if (args.Length == 0) signature ??= [];
        BirArrayGet Indexed(int i) => (args[i] is BirByRefOf a ? a.Inner.OrDefault() : args[i]) as BirArrayGet;
        bool ReferenceElement(TypeNode type) => type is not TypeNode.Fqn f || !index.IsValue(f);
        if (signature == null || args.Length != signature.Length) return null;
        // The signature selects the boundary, not the value crossing it. A broad
        // slot (notably object) does not turn a concrete class into an array.
        // Coercion may already have widened a reference or boxed a value for
        // the slot. Keep that conversion on the call, not in the type test.
        bool CanPublish(IBirExpression value)
        {
            while (value is BirCast cast && Underlying(cast.Type.OrDefault()) is TypeNode.Fqn {
                Name: "object" or "System.Object", Args: null, DeclarationAssembly: null })
                value = cast.E.Value;
            return index.CanCarryArray(ExprType(Graph(value), scope, index));
        }
        var publishArgument = new bool[args.Length];
        var stage = publishesReceiver;
        var lastEffect = -1;
        for (var i = 0; i < args.Length; i++)
        {
            var type = SignatureValueTypes.Of(signature[i]);
            if (type is TypeNode.ByRef pointer)
            {
                publishArgument[i] = Publishes(pointer.Of);
                stage |= Indexed(i) != null && ReferenceElement(pointer.Of);
            }
            else publishArgument[i] = Publishes(type) && CanPublish(args[i]);
            stage |= publishArgument[i];
            if (!ValueStability.IsDroppable((args[i] as BirGraphNode)?.Tag)) lastEffect = i;
        }
        if (!stage) return null;

        // A later argument can overwrite a local. Snapshot it in source order
        // only when moving its load past that evaluation could change the value.
        bool DirectLoad(IBirExpression value, int position) =>
            TypedPhysicalOperandNormalization.CanStayInSlot(value, laterMayWrite: lastEffect > position);
        var statements = new List<IBirStatement>();
        var exports = new List<IBirExpression>();
        var vectors = new List<IBirExpression>();
        var indices = new List<IBirExpression>();
        var dynamicValue = false;
        BirLocal Retain(IBirExpression value, TypeNode type)
        {
            var slot = new BirVariable { Type = type, Init = Field(value) };
            statements.Add(slot);
            return new BirLocal { Binding = slot.Binding, Sty = type };
        }
        BirLocal Address(IBirExpression value, TypeNode.ByRef pointer) =>
            Retain(value is BirByRefOf || ExprType(Graph(value), scope, index) is TypeNode.ByRef
                ? value : new BirByRefOf { Inner = Field(value) }, pointer);
        // Only reference instantiations can hold an array. Read their reference
        // slot without a box instruction: even unreachable box !T is invalid
        // for a ref-like T under the unoptimized CLR JIT.
        IBirExpression ExposureCandidate(BirGraphValue value, TypeNode type) => type is not TypeNode.Tv ? Expression(value)
            : new BirConditional { Type = Object, Cond = index.IsValueType(type),
                Then = new BirConstant { Type = Object, Value = new BirLiteral.NullLiteral() },
                Else = new BirByRefLoad { Elem = Object, Ptr = index.ReferenceView(type, Object,
                    value is BirByRefLoad load ? load.Ptr.Value :
                        Expression(value)) } };
        if (receiver != null)
        {
            if (receiverType == null) return null;
            // Lexical this is already stable, including the managed this of
            // a struct. Keep its exact owner frame on the original call.
            // A method result is a Kotlin value receiver, even if the selected
            // CLR member returns by ref. Snapshot it before evaluating later
            // operands; only a receiver designating storage keeps its address.
            bool location = receiver is BirLocal or BirByRefLoad or BirArrayGet or BirStackGet or BirStaticFieldGet ||
                receiver is BirFieldGet field && field.Member.OrDefault() != "accessor" ||
                receiver is BirPropertyGet property && property.Member.OrDefault() == "field";
            IBirExpression saved;
            if (receiver is not BirThis && location && receiverType is TypeNode.Tv && call is BirConstrainedCall)
            {
                var snapshot = new BirVariable { Type = receiverType };
                statements.Add(snapshot);
                var address = PhysicalTypeKindTest.ReceiverAddress(receiverType, index.IsValueType(receiverType),
                    receiver, snapshot.Binding.Value, scope.Labels);
                saved = new BirByRefLoad { Ptr = Retain(address, new TypeNode.ByRef(receiverType)), Elem = receiverType };
            }
            else saved = receiver is BirThis || !publishesReceiver && DirectLoad(receiver, -1) ? receiver
                : location && receiverType is TypeNode.Fqn named && index.IsValue(named)
                ? new BirByRefLoad { Ptr = Address(receiver, new TypeNode.ByRef(receiverType)), Elem = receiverType }
                : Retain(receiver, receiverType);
            if (call is BirDelegateInvoke callback) callback.Recv = Field(saved);
            else SetReceiver(call, saved);
            if (publishesReceiver)
            {
                dynamicValue |= receiverType is not TypeNode.Array;
                exports.Add(ExposureCandidate(Graph(saved).DeepClone(), receiverType));
            }
        }
        for (var i = 0; i < args.Length; i++)
        {
            var valueType = SignatureValueTypes.Of(signature[i]);
            if (valueType is TypeNode.ByRef pointer)
            {
                if (Indexed(i) is { } location && ReferenceElement(pointer.Of))
                {
                    var vector = Retain(location.Array.Value, new TypeNode.Array(pointer.Of));
                    var offset = Retain(location.Index.Value, NativeIndex);
                    location.Array = vector;
                    location.Index = offset;
                    vectors.Add((BirLocal)vector.DeepClone());
                    indices.Add((BirLocal)offset.DeepClone());
                }
                var address = Address(args[i], pointer);
                args[i] = address;
                if (publishArgument[i] && index.References?.IsOutputOnlyArgument(member, i) != true)
                {
                    dynamicValue |= pointer.Of is not TypeNode.Array;
                    var load = new BirByRefLoad { Ptr = (BirLocal)address.DeepClone(), Elem = pointer.Of };
                    exports.Add(ExposureCandidate(load, pointer.Of));
                }
            }
            else
            {
                if (!publishArgument[i] && DirectLoad(args[i], i)) continue;
                var saved = Retain(args[i], valueType);
                args[i] = saved;
                if (publishArgument[i])
                {
                    dynamicValue |= valueType is not TypeNode.Array;
                    exports.Add(ExposureCandidate(saved.DeepClone(), valueType));
                }
            }
        }
        if (exports.Count != 0 || vectors.Count != 0)
        {
            if (virtualBoundary != null)
                for (int i = 0; i < exports.Count; i++)
                    if (exports[i] is not BirLocal) exports[i] = Retain(exports[i], Object);
            var batch = new TypeNode.Array(Object);
            var publish = vectors.Count != 0 ? ArrayRuntimeCall("exposeProjectedArguments", Void, [batch, batch, new TypeNode.Array(NativeIndex)],
                    new BirNewArray { Elem = Object, Elems = exports.ToArray() },
                    new BirNewArray { Elem = Object, Elems = vectors.ToArray() },
                    new BirNewArray { Elem = NativeIndex, Elems = indices.ToArray() })
                : exports.Count == 1 && !dynamicValue ? ArrayRuntimeCall("exposeProjectedArray", index.NativeVector, [index.NativeVector], exports[0])
                : exports.Count == 1 ? ArrayRuntimeCall("exposeProjectedValue", Void, [Object], exports[0])
                : ArrayRuntimeCall("exposeProjectedArrays", Void, [batch], new BirNewArray { Elem = Object, Elems = exports.ToArray() });
            IBirStatement publication = new BirExpressionStatement { Expr = publish };
            if (conditionalDelegate) publication = new BirIf { Branches = new[] {new BirBranch {
                Cond = ArrayRuntimeCall("callablePublishesArrays", new TypeNode.Fqn("System.Boolean"), [Object],
                    Expression(Graph(((BirDelegateInvoke)call).Recv.Value).DeepClone())),
                Body = new[] { publication } }} };
            if (virtualBoundary != null && exports.Count != 0)
            {
                var boolean = new TypeNode.Fqn("System.Boolean");
                IBirExpression check = null;
                foreach (var value in exports.AsEnumerable().Reverse())
                {
                    var mayPublish = ArrayRuntimeCall("mayNeedArrayPublication", boolean, [Object], Expression(Graph(value).DeepClone()));
                    check = check == null ? mayPublish : new BirConditional { Type = boolean, Cond = mayPublish,
                        Then = new BirConstant { Type = boolean, Value = new BirLiteral.BooleanLiteral(true) }, Else = Field(check) };
                }
                var native = new BirBranch { Cond = new BirConditional { Type = boolean, Cond = Field(check),
                    Then = Field(virtualBoundary(Expression(Graph(Receiver(call)).DeepClone()))),
                    Else = new BirConstant { Type = boolean, Value = new BirLiteral.BooleanLiteral(false) } },
                    Body = new[] { publication } };
                // The managed address escapes even into a Kotlin body. Only
                // whole-value publication depends on the selected implementation.
                publication = new BirIf { Branches = vectors.Count == 0 ? [native] : new[] { native,
                    new BirBranch { Else = true, Body = new IBirStatement[] { new BirExpressionStatement {
                        Expr = ArrayRuntimeCall("exposeProjectedArguments", Void, [batch, batch, new TypeNode.Array(NativeIndex)],
                            new BirNewArray { Elem = Object, Elems = Array.Empty<IBirExpression>() },
                            new BirNewArray { Elem = Object, Elems = vectors.Select(v => Expression(Graph(v).DeepClone())).ToArray() },
                            new BirNewArray { Elem = NativeIndex, Elems = indices.Select(v => Expression(Graph(v).DeepClone())).ToArray() }) } } } } };
            }
            // For already staged by-value callback operands, avoid allocating a
            // publication batch or entering the global array lock for scalar calls.
            if ((virtualBoundary != null && exports.Count != 0 || call is BirDelegateInvoke && exports.Count > 1) &&
                dynamicValue && vectors.Count == 0 && exports.All(e => e is BirLocal))
            {
                var boolean = new TypeNode.Fqn("System.Boolean");
                IBirExpression test = null;
                foreach (var operand in exports.AsEnumerable().Reverse())
                {
                    var array = new BirIsInstance { Type = index.NativeVector, E = Field(Expression(Graph(operand).DeepClone())) };
                    test = test == null ? array : new BirConditional { Type = boolean, Cond = array,
                        Then = new BirConstant { Type = boolean, Value = new BirLiteral.BooleanLiteral(true) }, Else = Field(test) };
                }
                publication = new BirIf { Branches = new[] { new BirBranch { Cond = Field(test), Body = new[] { publication } } } };
            }
            statements.Add(publication);
        }
        return statements.ToArray();
    }

    static void RewriteChildren(BirGraphValue node, Scope scope, Index index, bool resultUsed, bool location = false)
    {
        OptionalField<IBirExpression> Expr(IBirExpression value, bool used = true) => Field(value == null ? null : Expression(Rewrite(Graph(value), scope, index, used)));
        switch (node)
        {
            case BirExpressionStatement statement:
                if (statement.Expr.HasValue) statement.Expr = Expr(statement.Expr.Value, false); return;
            case BirByRefOf address:
                address.Inner = Field(Expression(Rewrite(Graph(address.Inner.Value), scope, index, location: true)));
                return;
            case BirByRefLoad load:
                load.Ptr = Field(Expression(Rewrite(Graph(load.Ptr.Value), scope, index, location: true)));
                return;
            case BirByRefStore store:
                store.Ptr = Field(Expression(Rewrite(Graph(store.Ptr.Value), scope, index, location: true)));
                store.Value = Expr(store.Value.Value);
                return;
            case BirReturn exit:
                if (exit.Value.HasValue) exit.Value = Expr(exit.Value.Value, !IsVoid(scope.Return)); return;
            case BirReturnExpression exit:
                if (exit.Value.HasValue) exit.Value = Expr(exit.Value.Value, !IsVoid(scope.Return)); return;
            case BirConditional conditional:
                if (conditional.Cond.HasValue) conditional.Cond = Expr(conditional.Cond.Value);
                // A typed join consumes each arm before its parent can discard the result.
                var needsValue = conditional.Type.HasValue ? !IsVoid(conditional.Type.Value) : resultUsed;
                if (conditional.Then.HasValue) conditional.Then = Expr(conditional.Then.Value, needsValue);
                if (conditional.Else.HasValue) conditional.Else = Expr(conditional.Else.Value, needsValue);
                return;
            case BirValueBlock block:
                RewriteStatements(block.Stmts.OrEmpty(), scope, index);
                if (block.Result.HasValue)
                {
                    var result = Rewrite(Graph(block.Result.Value), scope, index, resultUsed && !IsVoid(block.Type.OrDefault()), location);
                    block.Result = Field(Expression(result));
                    if (location && ManagedAddress(block.Result.Value, scope, index) is { } resultAddress) block.Type = resultAddress;
                }
                return;
            case BirBlock block: RewriteStatements(block.Body.OrEmpty(), scope, index); return;
            case BirBranch branch:
                if (branch.Cond.HasValue) branch.Cond = Expr(branch.Cond.Value);
                RewriteStatements(branch.Body.OrEmpty(), scope, index); return;
            case BirTry statement:
                RewriteStatements(statement.Body.OrEmpty(), scope, index);
                foreach (var clause in statement.Catches.OrEmpty())
                {
                    var inner = scope.Copy();
                    if (clause.Binding.HasValue && clause.ExcType.HasValue) inner.Locals[clause.Binding.Value] = clause.ExcType.Value;
                    RewriteStatements(clause.Body.OrEmpty(), inner, index);
                }
                RewriteStatements(statement.Finally.OrEmpty(), scope, index); return;
            case BirWhile loop:
                if (loop.Cond.HasValue) loop.Cond = Expr(loop.Cond.Value);
                RewriteStatements(loop.Body.OrEmpty(), scope, index); return;
            case BirFor loop:
                if (loop.From.HasValue) loop.From = Expr(loop.From.Value);
                if (loop.To.HasValue) loop.To = Expr(loop.To.Value);
                RewriteStatements(loop.Body.OrEmpty(), LoopScope(loop.Binding.OrDefault(), new TypeNode.Fqn("System.Int32"), scope), index); return;
            case BirForRange loop:
                if (loop.Range.HasValue) loop.Range = Expr(loop.Range.Value);
                RewriteStatements(loop.Body.OrEmpty(), LoopScope(loop.Binding.OrDefault(), new TypeNode.Fqn("System.Int32"), scope), index); return;
            case BirForArray loop:
                if (loop.Array.HasValue) loop.Array = Expr(loop.Array.Value);
                RewriteStatements(loop.Body.OrEmpty(), LoopScope(loop.Binding.OrDefault(), loop.Elem.OrDefault(), scope), index); return;
            default:
                // A CLR ref operand names a location, not the Kotlin value
                // read from it. Consult the selected signature before walking
                // an indexed argument (its receiver and index still evaluate).
                var supplied = Arguments(node);
                static bool LocationCandidate(BirGraphValue value) => value is BirArrayGet or BirByRefLoad { ManagedArrayReadWitness: not null };
                var signature = supplied?.Any(a => LocationCandidate(Graph(a))) == true ? ParameterTypes(node) : null;
                node.VisitChildSlots(slot => {
                    var child = slot.Value;
                    var pos = signature != null && LocationCandidate(child) ? Array.FindIndex(supplied, a => ReferenceEquals(a, child)) : -1;
                    var pointer = pos >= 0 && pos < signature.Length ? SignatureValueTypes.Of(signature[pos]) as TypeNode.ByRef : null;
                    var rewritten = Rewrite(child, scope, index, location: pointer != null);
                    if (pointer != null && rewritten is BirArrayGet indexed)
                    {
                        // ldelema also requires a vector-typed receiver. An open
                        // Kotlin Array<T> is System.Array even when the element
                        // already names exactly the selected ref T.
                        var component = node.LocationOperandFacts.OrDefault()?.Contains(pos) == true
                            ? indexed.Elem.Value : pointer.Of;
                        var vector = new TypeNode.Array(component);
                        var receiver = Graph(indexed.Array.Value);
                        if (ExprType(receiver, scope, index) != vector)
                            indexed.Array = Field(Cast(receiver, vector));
                        indexed.Elem = component;
                    }
                    slot.Replace(rewritten);
                });
                return;
        }
    }

    static Scope LoopScope(BirLocalBinding variable, TypeNode type, Scope scope)
    {
        if (variable == null || type == null) return scope;
        var child = scope.Copy(); child.Locals[variable] = type; return child;
    }

    static TypeNode ConstructedReferenceType(BirGraphValue node, IReadOnlyDictionary<string, TypeNode> fields,
        IReadOnlyDictionary<BirLocalBinding, TypeNode> locals) => node switch {
        BirValueBlock block => ConstructedReferenceType(Graph(block.Result.OrDefault()), fields, locals),
        BirLocal { Binding.HasValue: true } local when locals.TryGetValue(local.Binding.Value, out var type) => type,
        BirFieldGet field when TemporaryFieldKey(field) is { } key && fields.TryGetValue(key, out var retained) => retained,
        _ => null,
    };

    static string TemporaryFieldKey(BirGraphValue node) => node switch {
        BirFieldGet { Recv.HasValue: true, OwnerType.HasValue: true, Name.HasValue: true } field when field.Recv.Value is BirThis => field.OwnerType.Value + "\0" + field.Name.Value,
        BirSetField { Recv.HasValue: true, OwnerType.HasValue: true, Name.HasValue: true } field when field.Recv.Value is BirThis => field.OwnerType.Value + "\0" + field.Name.Value,
        _ => null,
    };

    static bool CollectTemporaryValues(BirGraphValue node, Dictionary<string, TypeNode> fields, Dictionary<BirLocalBinding, TypeNode> locals)
    {
        if (node == null || node is BirFunctionDeclaration or BirConstructor or BirClosureDefinition) return false;
        var changed = false;
        if (node is BirSetField { BoundValue.HasValue: true } field && field.BoundValue.Value
            && TemporaryFieldKey(field) is { } key && !fields.ContainsKey(key)
            && ConstructedReferenceType(Graph(field.Value.OrDefault()), fields, locals) is { } type)
        { fields[key] = type; changed = true; }
        if (node is BirVariable { BoundValue.HasValue: true, Binding.HasValue: true } variable && variable.BoundValue.Value
            && !locals.ContainsKey(variable.Binding.Value)
            && ConstructedReferenceType(Graph(variable.Init.OrDefault()), fields, locals) is { } localType)
        { locals[variable.Binding.Value] = localType; changed = true; }
        node.VisitChildren(child => changed |= CollectTemporaryValues(child, fields, locals));
        return changed;
    }

    static void CoerceInputs(BirGraphValue node, Scope scope, Index index)
    {
        if (node is BirBinaryOperation binary) WidenNumericOperands(binary, scope, index);
        if (index.ReferenceBuild)
        {
            // Runtime inline/default snapshots were already captured opaquely.
            // Consume the fact on the actual retained reference expression only;
            // that expression still targets the source alias, not a native copy.
            if (node is BirNew reference) reference.KotlinCollectionCopy = default;
            else if (node is BirNewClr physicalReference) physicalReference.KotlinCollectionCopy = default;
            if (node is not BirBinaryOperation { Op.HasValue: true, Op.Value: "===" }) return;
        }
        OptionalField<IBirExpression> C(OptionalField<IBirExpression> value, TypeNode target, TypeNode selected = null) => value.HasValue && target != null
            ? OptionalField<IBirExpression>.Of(CoerceExpression(value.Value, target, scope, index, selected)) : value;
        OptionalField<IBirExpression> Cross(OptionalField<IBirExpression> value, TypeNode target, bool native, TypeNode selected = null)
        {
            var converted = native && value.HasValue && target != null
                ? Field(CoerceExpression(value.Value, target, scope, index, selected, nativeExport: true))
                : C(value, target, selected);
            if (!native || !converted.HasValue) return converted;
            if (target is TypeNode.Array)
                return Field(Cast(ArrayRuntimeCall("exposeProjectedArray", index.NativeVector, [index.NativeVector], converted.Value), target));
            // An object- or interface-typed slot can hold the same vector.
            // Inspect it dynamically but retain the value and its declared type.
            var slot = new BirVariable { Type = target, Init = converted };
            var local = new BirLocal { Binding = slot.Binding, Sty = target };
            return Field(new BirValueBlock { Type = target, Stmts = new IBirStatement[] { slot, new BirExpressionStatement {
                Expr = ArrayRuntimeCall("exposeProjectedValue", Void, [Object],
                    target is TypeNode.Tv ? Cast(local.DeepClone(), Object) : (BirLocal)local.DeepClone()) } }, Result = local });
        }
        OptionalField<IBirExpression> FieldWrite(OptionalField<IBirExpression> value)
        {
            var target = FieldTarget(node, scope, index);
            var selected = Signature(node)?.LastOrDefault();
            var foreign = IsForeignMember(Member(node), index);
            if (foreign && value.HasValue && Underlying(target) is TypeNode.Fqn physical &&
                ClrMemberResolution.PhysicalFunctionShape(index.References, physical) is { } function)
            {
                // Two nominal delegate instantiations use CLR variance, including
                // nested boxing conversions. Do not invent a Kotlin function slot.
                if (Underlying(selected) is not TypeNode.Fn &&
                    Underlying(ExprType(Graph(value.Value), scope, index)) is TypeNode.Fqn from &&
                    index.References.IsClrDelegate(from))
                    return C(value, target);
                return Field(CoerceExpression(value.Value, target, scope, index,
                    Underlying(selected) is TypeNode.Fn ? selected : function, nativeExport: true));
            }
            return Cross(value, target, foreign && MayHoldArray(target, index), selected);
        }
        OptionalField<IBirExpression> AsKotlinObject(OptionalField<IBirExpression> value) =>
            value.HasValue && (ConvertUnsignedValue(Graph(value.Value), ExprType(Graph(value.Value), scope, index), Object, index)
                ?? RepresentationOperand(Graph(value.Value), ExprType(Graph(value.Value), scope, index), Object, index))
                is { } original ? Field(Expression(original)) : value;
        OptionalField<IBirExpression> ReturnValue(OptionalField<IBirExpression> value) =>
            scope.NativeCallbackReturn is { } fn && value.HasValue
                ? Field(CoerceExpression(value.Value, BirTypeLowering.SelectedDelegateCarrier(fn, index.References), scope, index, fn, nativeExport: true))
                : Cross(value, scope.Return, scope.NativeArrayReturn);
        switch (node)
        {
            case BirObjectMethod value:
                value.Recv = AsKotlinObject(value.Recv); value.Arg = AsKotlinObject(value.Arg);
                ValidateNativePointerConversion(ExprType(Graph(value.Recv.OrDefault()), scope, index), Object);
                ValidateNativePointerConversion(ExprType(Graph(value.Arg.OrDefault()), scope, index), Object); break;
            case BirObjectEquals value:
                value.Lhs = AsKotlinObject(value.Lhs); value.Rhs = AsKotlinObject(value.Rhs);
                ValidateNativePointerConversion(ExprType(Graph(value.Lhs.OrDefault()), scope, index), Object);
                ValidateNativePointerConversion(ExprType(Graph(value.Rhs.OrDefault()), scope, index), Object); break;
            case BirIsInstance value:
                if (value.Type.OrDefault() is not TypeNode.Array && index.References?.IsArrayStorageType(value.Type.OrDefault()) != true)
                    value.E = AsKotlinObject(value.E);
                if (RepresentationOperand(Graph(value.E.OrDefault()), ExprType(Graph(value.E.OrDefault()), scope, index), value.Type.OrDefault(), index) is { } tested)
                    value.E = Field(Expression(tested));
                ValidateNativePointerConversion(ExprType(Graph(value.E.OrDefault()), scope, index), Object);
                ValidateNativePointerConversion(ExprType(Graph(value.E.OrDefault()), scope, index), value.Type.OrDefault(), index.References); break;
            case BirRuntimeClass value:
                value.E = AsKotlinObject(value.E);
                ValidateNativePointerConversion(ExprType(Graph(value.E.OrDefault()), scope, index), Object); break;
            case BirInstanceOrNull value:
                if (value.Type.OrDefault() is not TypeNode.Array && index.References?.IsArrayStorageType(value.Type.OrDefault()) != true)
                    value.E = AsKotlinObject(value.E);
                var exactSafe = value.ExactNativeCollectionTarget.OrDefault();
                value.ExactNativeCollectionTarget = default;
                if (RepresentationOperand(Graph(value.E.OrDefault()), ExprType(Graph(value.E.OrDefault()), scope, index), value.Type.OrDefault(), index) is { } safe)
                    value.E = Field(Expression(safe));
                if (exactSafe != null
                    && NativeCollectionView(value.E.OrDefault(), exactSafe, scope, index, safe: true, sourceStorage: true) is {} storedSafe)
                {
                    value.E = Field(storedSafe);
                }
                else if (NativeCollectionView(value.E.OrDefault(), value.Type.OrDefault(), scope, index, safe: true) is {} collectionSafe)
                    value.E = Field(collectionSafe);
                ValidateNativePointerConversion(ExprType(Graph(value.E.OrDefault()), scope, index), Object);
                ValidateNativePointerConversion(ExprType(Graph(value.E.OrDefault()), scope, index), value.Type.OrDefault(), index.References); break;
            case BirConcat value:
                foreach (var part in value.Parts.OrEmpty()) ValidateNativePointerConversion(ExprType(Graph(part), scope, index), Object); break;
            case BirCast { BoxPhysical: true }: break;
            case BirCast value:
                if (ConvertUnsignedValue(Graph(value.E.OrDefault()), ExprType(Graph(value.E.OrDefault()), scope, index),
                        value.Type.OrDefault(), index) is IBirExpression unsigned)
                    value.E = Field(unsigned);
                var exactView = value.ExactNativeCollectionTarget.OrDefault();
                value.ExactNativeCollectionTarget = default;
                if (RepresentationOperand(Graph(value.E.OrDefault()), ExprType(Graph(value.E.OrDefault()), scope, index), value.Type.OrDefault(), index) is { } converted)
                    value.E = Field(Expression(converted));
                if (exactView != null
                    && NativeCollectionView(value.E.OrDefault(), exactView, scope, index, sourceStorage: true) is {} storedView)
                {
                    value.E = Field(storedView);
                }
                else if (NativeCollectionView(value.E.OrDefault(), value.Type.OrDefault(), scope, index) is {} collectionView)
                    value.E = Field(collectionView);
                ValidateNativePointerConversion(ExprType(Graph(value.E.OrDefault()), scope, index), value.Type.OrDefault(), index.References); break;
            case BirVariable value when value.BoxPhysical && value.Init.HasValue && value.Type.HasValue:
                value.BoxPhysical = false;
                value.Init = Field(CoerceExpression(value.Init.Value, value.Type.Value, scope, index, preserveFunctionCarrier: true)); break;
            case BirVariable value: value.Init = C(value.Init, value.Type.OrDefault()); break;
            case BirSetLocal value:
                if (value.Binding.HasValue && scope.Locals.TryGetValue(value.Binding.Value, out var type)) value.Value = C(value.Value, type); break;
            case BirSetField value: value.Value = FieldWrite(value.Value); break;
            case BirFieldSetExpression value: value.Value = FieldWrite(value.Value); break;
            case BirStaticFieldSet value: value.Value = FieldWrite(value.Value); break;
            case BirReturn value: value.Value = ReturnValue(value.Value); break;
            case BirReturnExpression value: value.Value = ReturnValue(value.Value); break;
            case BirValueBlock value: value.Result = C(value.Result, value.Type.OrDefault()); break;
            case BirCallStatic or BirCallInstance or BirConstrainedCall or BirNativeStatic or BirNativeInstance or BirGenericStatic or BirGenericInstance:
                CoerceVector(Arguments(node), ParameterTypes(node), scope, index, Signature(node), node); break;
            case BirNew or BirNewClr: CoerceConstructorArguments(node, scope, index); break;
            case BirNewClosure value:
                CoerceVector(value.Captures.OrDefault(), index.ClosureParameters(value.ClosureType.OrDefault(), value.TypeArgs.OrDefault()), scope, index); break;
            case BirNewSam value:
                CoerceVector(value.Captures.OrDefault(), index.ClosureParameters(value.SamType.OrDefault(), value.TypeArgs.OrDefault()), scope, index); break;
            case BirDelegateInvoke value: CoerceDelegateArguments(value, scope, index); break;
            case BirPropertySet value: value.Value = FieldWrite(value.Value); break;
            case BirArraySet value:
                // A native location can hold an exact vector although Kotlin reads
                // its elements through the declaration carrier. A store must supply
                // the CLR component of that location, not just its readable view.
                if (value.Elem.OrDefault() is TypeNode.Fqn carrier &&
                    ExprType(Graph(value.Array.OrDefault()), scope, index) is TypeNode.Array { Elem: TypeNode.Fqn exact } &&
                    exact.Args is { Length: > 0 } && index.HasDeclaredCarrier(exact, carrier))
                    value.Elem = exact;
                value.Value = C(value.Value, value.Elem.OrDefault()); break;
            case BirStackSet value: value.Value = C(value.Value, value.Elem.OrDefault()); break;
            case BirByRefStore value:
                var pointee = value.Elem.OrDefault();
                value.Value = Cross(value.Value, pointee, MayHoldArray(pointee, index) && ManagedAddress(value.Ptr.Value, scope, index) != null);
                break;
            case BirNewArray value: CoerceArray(value.Elems.OrDefault(), value.Elem.OrDefault(), scope, index); break;
            case BirConditional value:
                value.Cond = C(value.Cond, new TypeNode.Fqn("System.Boolean"));
                value.Then = C(value.Then, value.Type.OrDefault()); value.Else = C(value.Else, value.Type.OrDefault()); break;
            case BirBranch value: value.Cond = C(value.Cond, new TypeNode.Fqn("System.Boolean")); break;
            case BirWhile value: value.Cond = C(value.Cond, new TypeNode.Fqn("System.Boolean")); break;
        }
        if (Receiver(node) is { } receiver && Member(node) is { } member)
        {
            var target = node switch {
                BirConstrainedCall value => value.RecvType.OrDefault(),
                BirNativeInstance value => value.Type.OrDefault(),
                BirPropertyGet value => value.Type.OrDefault(),
                BirPropertySet value => value.Type.OrDefault(),
                _ => member.SelectedOwner(),
            };
            if (target != null) SetReceiver(node, CoerceExpression(receiver, target, scope, index));
        }
        else if (node is BirCallInstance { Recv.HasValue: true } localCall &&
            index.References?.UnsignedView(localCall.OwnerType.OrDefault()) is { } view)
            localCall.Recv = Field(CoerceExpression(localCall.Recv.Value,
                index.References.UnsignedCarrier(view, false), scope, index));
        else if (node is BirFieldGet { Recv.HasValue: true } field &&
            index.References?.UnsignedView(field.OwnerType.OrDefault()) is { } fieldView)
            field.Recv = Field(CoerceExpression(field.Recv.Value,
                index.References.UnsignedCarrier(fieldView, false), scope, index));
    }

    static void CoerceDelegateArguments(BirDelegateInvoke node, Scope scope, Index index)
    {
        if (!node.InvokeRef.HasValue || !node.Args.HasValue)
            throw new InvalidOperationException("bir2cir: delegate invocation has no resolved argument contract");
        var invoke = node.InvokeRef.Value;
        if (node.Recv.HasValue) node.Recv = Field(CoerceExpression(node.Recv.Value, invoke.SelectedOwner(), scope, index, node.FuncType.OrDefault()));
        var targets = invoke.ParameterTypes.OrDefault()
            ?? throw new InvalidOperationException("bir2cir: delegate invocation has no parameter types");
        var args = node.Args.Value;
        if (targets.Length != args.Length)
            throw new InvalidOperationException("bir2cir: delegate invocation argument count differs from its resolved contract");
        targets = targets.Select(type => Close(type, OwnerArgs(invoke), [])).ToArray();
        CoerceVector(args, targets, scope, index);
        for (var i = 0; i < args.Length; i++)
            if (args[i] is { } argument && targets[i] is not TypeNode.ByRef
                && targets[i] != ExprType(Graph(argument), scope, index)) args[i] = Cast(Graph(argument), targets[i]);
    }

    static void CoerceConstructorArguments(BirGraphValue node, Scope scope, Index index)
    {
        var member = Member(node);
        var targets = member != null ? ParameterTypes(node) : ArgumentTypes(node);
        var args = Arguments(node);
        var collectionCopy = node switch {
            BirNew copy => copy.KotlinCollectionCopy.OrDefault(), BirNewClr copy => copy.KotlinCollectionCopy.OrDefault(), _ => false,
        };
        if (collectionCopy)
        {
            if (member?.Kind.OrDefault() != "ctor" || args is not { Length: > 0 } || targets?.Length != args.Length
                || targets[0] is not TypeNode.Fqn { Args: [var element] } enumerable
                || ReferenceMetadataIndex.BareOwnerFqn(enumerable.Name) != "System.Collections.Generic.IEnumerable")
                throw new InvalidOperationException("Selected Kotlin collection copy has no physical enumerable element contract");
            args[0] = index.CollectionElementView(enumerable, args[0]);
            if (node is BirNew copy) copy.KotlinCollectionCopy = default;
            else ((BirNewClr)node).KotlinCollectionCopy = default;
        }
        CoerceVector(args, targets, scope, index, ArgumentTypes(node), node);
        if (member?.Kind.OrDefault() != "ctor" || args == null || targets?.Length != args.Length) return;
        for (var i = 0; i < args.Length; i++)
            if (args[i] is { } argument
                && ExprType(Graph(argument), scope, index) is TypeNode.Fqn { Args: null, Name: "object" or "System.Object" }
                && targets[i] is TypeNode.Fqn or TypeNode.Array or TypeNode.Fn or TypeNode.Tv
                && targets[i] is not TypeNode.Fqn { Args: null, Name: "object" or "System.Object" })
                args[i] = Cast(Graph(argument), targets[i]);
    }

    static BirGraphValue CoerceDeclaredResult(BirGraphValue node, Scope scope, Index index, bool resultUsed, bool location)
    {
        var wideArity = node.WideFunctionValueArity;
        var declared = DeclaredResult(node);
        var plainCall = node is BirCallStatic or BirCallInstance or BirConstrainedCall;
        var invocation = plainCall || node is BirNativeStatic or BirNativeInstance or BirGenericStatic or BirGenericInstance;
        if (declared == null && !invocation && node is not BirPropertyGet) return node;
        var actual = PhysicalResult(node, scope, index);
        // A selected ref return produces an address. A Kotlin read copies the
        // closed element at this point, before any later argument can mutate it.
        // A bare byrefLoad is an lvalue; the block makes this copy an rvalue
        // even when a struct receiver subsequently needs an address.
        if ((invocation || node is BirPropertyGet) && actual is TypeNode.ByRef or TypeNode.Mod
            && SignatureValueTypes.Of(actual) is TypeNode.ByRef pointer)
        {
            var function = SelectedFunctionResult(node);
            ReplaceResultStamps(node, pointer);
            if (location || SignatureValueTypes.Of(declared) is TypeNode.ByRef) return node;
            // A copied value still needs the same representation conversions
            // as a by-value return (e.g. a native unsigned array vs its box).
            actual = pointer.Of;
            node = new BirValueBlock { Type = actual, Stmts = Array.Empty<IBirStatement>(),
                DirectUnsignedArrayView = node.DirectUnsignedArrayView,
                Result = new BirByRefLoad { Ptr = Field(Expression(node)), Elem = actual, ProjectedFunctionResult = function } };
        }
        if (declared == null) return node;
        var objectGeneric = invocation && actual is TypeNode.Tv && declared is TypeNode.Fqn { Args: null, Name: "object" or "System.Object" };
        if (!resultUsed && actual != null && (plainCall || objectGeneric))
        { ReplaceResultStamps(node, actual); return node; }
        if (resultUsed && node.DirectUnsignedArrayView is { } view && declared is TypeNode.Array && actual != declared &&
            (index.References.UnsignedView(actual) == view || invocation && actual is TypeNode.Tv
                or TypeNode.Fqn { Args: null, Name: "System.Object" or "object" }))
        {
            ReplaceResultStamps(node, actual);
            var operands = index.UnsignedOperands(view);
            return actual is TypeNode.Fqn && index.References.UnsignedView(actual) == view
                ? operands.Unwrap(Expression(node)) : operands.UnwrapOpaque(Expression(node));
        }
        if (node is BirFieldGet or BirStaticFieldGet or BirLateinitGet
            && declared is TypeNode.Tv && actual is TypeNode.Tv && declared != actual)
        { ReplaceResultStamps(node, actual); return node; }
        if (IsVoid(declared) && actual != null && !IsVoid(actual))
        { ReplaceResultStamps(node, actual, includeSty: false); return node; }
        if (resultUsed && invocation && wideArity is int arity
            && Underlying(actual) is TypeNode.Tv or TypeNode.Fqn { Name: "object" or "System.Object", Args: null })
        {
            ReplaceResultStamps(node, actual);
            return FunctionValueRepresentation.PhysicalWideFunctionView(Expression(node), arity, index.References);
        }
        // An erased result can be the original Kotlin function object, not a CLR delegate.
        // Leave the call at its physical return type until its function view is obtained.
        if (resultUsed && invocation && Underlying(declared) is TypeNode.Fn { Suspend: false }
            && RepresentationOperand(node, FunctionSlot(actual, declared, index), declared, index) is { } functionView)
        {
            ReplaceResultStamps(node, actual);
            return Cast(functionView, declared);
        }
        var genericObject = declared is TypeNode.Tv && actual is TypeNode.Fqn { Args: null, Name: "object" or "System.Object" } && plainCall;
        var genericSlots = declared is TypeNode.Tv && actual is TypeNode.Tv && declared != actual && invocation;
        var arrayStorage = index.References?.IsArrayStorageType(SignatureValueTypes.Of(actual)) == true
            && SignatureValueTypes.Of(declared) is TypeNode.Array;
        var opaqueReference = actual != null && actual != declared
            && (SignatureValueTypes.Of(actual) is TypeNode.Fqn { Args: null, Name: "object" or "System.Object" }
                || SignatureValueTypes.Of(declared) is TypeNode.Fqn { Args: null, Name: "object" or "System.Object" })
            && IsReferenceSlot(actual, index.IsValue) && IsReferenceSlot(declared, index.IsValue);
        var opaqueValue = resultUsed && NeedsBox(declared, index.IsValue) && declared is not TypeNode.Tv
            && SignatureValueTypes.Of(actual) is TypeNode.Fqn { Args: null, Name: "object" or "System.Object" }
            && (invocation || node is BirDelegateInvoke);
        if (!genericObject && !objectGeneric && !genericSlots && !arrayStorage && !opaqueReference && !opaqueValue
            && !CollectionViewFaces.IsViewSeam(actual, declared)) return node;
        ReplaceResultStamps(node, actual);
        return Cast(RepresentationOperand(node, actual, declared, index) ?? node, declared);
    }

    static BirGraphValue LowerIdentity(BirBinaryOperation value, Scope scope, Index index)
    {
        var lhs = value.Lhs.Value; var rhs = value.Rhs.Value;
        var left = ExprType(Graph(lhs), scope, index); var right = ExprType(Graph(rhs), scope, index);
        if (left == null || right == null) throw new InvalidOperationException("bir2cir: identity comparison lacks a physical operand type");
        bool nullLeft = KotlinEqualityLowering.IsNull(lhs), nullRight = KotlinEqualityLowering.IsNull(rhs);
        if ((nullLeft || nullRight) && index.IsStackOnly(nullLeft ? right : left))
        {
            // A stack-only value cannot be null or boxed, but its evaluation can throw or have side effects.
            var operand = nullLeft ? rhs : lhs;
            var flag = new TypeNode.Fqn("System.Boolean");
            var result = new BirConstant { Type = flag, Value = new BirLiteral.BooleanLiteral(false) };
            return operand is BirLocal ? result : new BirValueBlock { Type = flag,
                Stmts = new IBirStatement[] { new BirExpressionStatement { Expr = Field(operand) } }, Result = result };
        }
        if (!nullLeft && !nullRight
            && ClrDeclarationMatching.StructuralNullable(left, index.References) is TypeNode.Nullable { Of: TypeNode.Fqn element } nullable
            && nullable == ClrDeclarationMatching.StructuralNullable(right, index.References)
            && index.ScalarIdentity(element))
            return PrimitiveOperatorLowering.LiftNullableEquality(lhs, true, rhs, true, element,
                new TypeNode.Fqn("System.Boolean"), totalOrder: false,
                node => ClrMemberResolution.BindNullableValueConversion(index.LocalTypes, index.References, node));
        if (nullLeft || nullRight || left != right)
        {
            ValidateNativePointerConversion(left, Object); ValidateNativePointerConversion(right, Object);
            if (left != Object) value.Lhs = Cast((nullRight ? null : RepresentationOperand(Graph(lhs), left, Object, index)) ?? Graph(lhs), Object);
            if (right != Object) value.Rhs = Cast((nullLeft ? null : RepresentationOperand(Graph(rhs), right, Object, index)) ?? Graph(rhs), Object);
        }
        value.Op = "==";
        return value;
    }

    static void WidenNumericOperands(BirBinaryOperation node, Scope scope, Index index)
    {
        if (node.Op.OrDefault() is "<<" or ">>" or ">>>" or "===") return;
        var left = BirTypeLowering.CanonicalExpressionResult(ExprType(Graph(node.Lhs.OrDefault()), scope, index));
        var right = BirTypeLowering.CanonicalExpressionResult(ExprType(Graph(node.Rhs.OrDefault()), scope, index));
        var leftRank = NumericRank(left); var rightRank = NumericRank(right);
        if (leftRank < 0 || rightRank < 0 || left == right) return;
        var target = Math.Max(leftRank, rightRank) < 2 ? new TypeNode.Fqn("System.Int32") : leftRank >= rightRank ? left : right;
        if (left != target && node.Lhs.HasValue) node.Lhs = new BirConvert { To = target, E = node.Lhs };
        if (right != target && node.Rhs.HasValue) node.Rhs = new BirConvert { To = target, E = node.Rhs };
    }

    static TypeNode ExprType(BirGraphValue node, Scope scope, Index index)
    {
        if (node == null) return null;
        if (node is BirLocal { Binding.HasValue: true } local && scope.Locals.TryGetValue(local.Binding.Value, out var type)) return type;
        if (node is BirThis) return scope.Owner;
        var calleeRet = node switch { BirCallStatic call => call.CalleeRet.OrDefault(),
            BirCallInstance call => call.CalleeRet.OrDefault(), BirConstrainedCall call => call.CalleeRet.OrDefault(), _ => null };
        if (calleeRet != null) return SignatureValueTypes.Of(Close(calleeRet, CallOwner(node)?.Args, MethodArgs(node)));
        if (PhysicalResult(node, scope, index) is { } physical)
        {
            // A staged call stores the value actually returned by the member, not
            // its source-language callable view. Keep a distinct delegate's identity
            // until its consuming slot chooses the conversion.
            var slot = FunctionSlot(physical, DeclaredResult(node), index);
            if (Underlying(slot) is TypeNode.Fn { Clr: not null } fn && Underlying(physical) is TypeNode.Fqn named
                && !ClrMemberResolution.SameDelegate(named, BirTypeLowering.SelectedDelegateCarrier(fn, index.References), index.References)) slot = physical;
            return SignatureValueTypes.Of(slot);
        }
        var inferred = BirNodeType.Of(node as BirGraphNode, child => ExprType(child, scope, index),
            BirTypeLowering.PrimitiveArrayElement, index.PlatformTypes);
        return SignatureValueTypes.Of(index.ReferenceBuild ? inferred : BirTypeLowering.CanonicalExpressionResult(inferred));
    }

    static TypeNode.ByRef ManagedAddress(IBirExpression value, Scope scope, Index index) => value switch {
        BirNativeStatic or BirNativeInstance or BirGenericStatic or BirGenericInstance or BirCallStatic or BirCallInstance
            or BirConstrainedCall or BirPropertyGet => ExprType(Graph(value), scope, index) as TypeNode.ByRef,
        BirValueBlock block => ManagedAddress(block.Result.OrDefault(), scope, index),
        BirLocal l when l.Binding.HasValue && scope.ManagedAddresses.Contains(l.Binding.Value) => ExprType(l, scope, index) as TypeNode.ByRef,
        _ => null,
    };

    static TypeNode PhysicalResult(BirGraphValue node, Scope scope, Index index)
    {
        if (node is BirCast cast) return cast.Type.OrDefault();
        // A rewritten lateinit read checks the captured value; it does not
        // load another field or change that value's physical stack type.
        if (node is BirLateinitGet { Value.HasValue: true } checkedValue)
            return ExprType(Graph(checkedValue.Value.Value), scope, index);
        if (Member(node) is { } member
            && node is BirCallStatic or BirCallInstance or BirConstrainedCall or BirNativeStatic or BirNativeInstance
                or BirGenericStatic or BirGenericInstance or BirPropertyGet or BirFieldGet or BirStaticFieldGet or BirClrStaticField or BirLateinitGet)
            return Close(member.ReturnType.OrDefault(), OwnerArgs(member), MethodArgs(node));
        if (node is BirCallStatic or BirCallInstance or BirConstrainedCall && index.MethodReturn(node) is { } result)
            return Close(result, CallOwner(node)?.Args, MethodArgs(node));
        if (node is BirFieldGet or BirStaticFieldGet or BirLateinitGet)
        {
            var owner = FieldOwner(node, scope, index);
            return Close(index.Field(node), owner?.Args, MethodArgs(node));
        }
        return null;
    }

    static TypeNode FieldTarget(BirGraphValue node, Scope scope, Index index)
    {
        if (Member(node) is { } member)
            return Close(member.Kind.OrDefault() == "field" ? member.ReturnType.OrDefault()
                : member.ParameterTypes.OrDefault()?.LastOrDefault(), OwnerArgs(member), MethodArgs(node));
        var owner = FieldOwner(node, scope, index);
        var declared = node switch { BirSetField field => field.MemberType.OrDefault(),
            BirFieldSetExpression field => field.MemberType.OrDefault(), BirStaticFieldSet field => field.MemberType.OrDefault(), _ => null };
        return Close(index.Field(node) ?? declared, owner?.Args, MethodArgs(node));
    }

    static TypeNode.Fqn FieldOwner(BirGraphValue node, Scope scope, Index index) => CallOwner(node)
        ?? ExprType(Graph(Receiver(node)), scope, index) as TypeNode.Fqn;
    static TypeNode[] ConstructorParameterTypes(BirConstructor constructor) => constructor.BaseCtorRef.HasValue
        ? constructor.BaseCtorRef.Value.ParameterTypes.OrDefault()?.Select(type => Close(type, OwnerArgs(constructor.BaseCtorRef.Value), [])).ToArray()
        : constructor.DelegationSig.OrDefault();

    static BirMemberReference Member(BirGraphValue node) => node switch {
        BirCallStatic value => value.MemberRef.OrDefault(), BirCallInstance value => value.MemberRef.OrDefault(),
        BirConstrainedCall value => value.MemberRef.OrDefault(), BirNativeStatic value => value.MemberRef.OrDefault(),
        BirNativeInstance value => value.MemberRef.OrDefault(), BirGenericStatic value => value.MemberRef.OrDefault(),
        BirGenericInstance value => value.MemberRef.OrDefault(), BirNew value => value.MemberRef.OrDefault(),
        BirNewClr value => value.MemberRef.OrDefault(), BirFieldGet value => value.MemberRef.OrDefault(),
        BirSetField value => value.MemberRef.OrDefault(), BirFieldSetExpression value => value.MemberRef.OrDefault(),
        BirStaticFieldGet value => value.FieldRef.OrDefault(), BirStaticFieldSet value => value.FieldRef.OrDefault(),
        BirLateinitGet value => value.FieldRef.OrDefault(), BirClrStaticField value => value.FieldRef.OrDefault(),
        BirPropertyGet value => value.MemberRef.OrDefault(), BirPropertySet value => value.MemberRef.OrDefault(),
        BirEventAdd value => value.MemberRef.OrDefault(), BirEventRemove value => value.MemberRef.OrDefault(),
        BirNewBoundDelegate value => value.MemberRef.OrDefault(), BirBoundClrDelegate value => value.MemberRef.OrDefault(),
        _ => null,
    };
    internal static IBirExpression[] Arguments(BirGraphValue node) => node switch {
        BirCallStatic value => value.Args.OrDefault(), BirCallInstance value => value.Args.OrDefault(),
        BirConstrainedCall value => value.Args.OrDefault(), BirNativeStatic value => value.Args.OrDefault(),
        BirNativeInstance value => value.Args.OrDefault(), BirGenericStatic value => value.Args.OrDefault(),
        BirGenericInstance value => value.Args.OrDefault(), BirNew value => value.Args.OrDefault(),
        BirNewClr value => value.Args.OrDefault(), _ => null,
    };
    static TypeNode[] MethodArgs(BirGraphValue node) => (node switch {
        BirCallStatic value => value.TypeArgs.OrDefault(), BirCallInstance value => value.TypeArgs.OrDefault(),
        BirConstrainedCall value => value.TypeArgs.OrDefault(), BirNativeStatic value => value.TypeArgs.OrDefault(),
        BirNativeInstance value => value.TypeArgs.OrDefault(), BirGenericStatic value => value.TypeArgs.OrDefault(),
        BirGenericInstance value => value.TypeArgs.OrDefault(), BirNewClosure value => value.TypeArgs.OrDefault(), _ => null,
    }) ?? [];
    static TypeNode[] Signature(BirGraphValue node) => node switch {
        BirCallStatic value => value.Sig.OrDefault(), BirCallInstance value => value.Sig.OrDefault(),
        BirConstrainedCall value => value.Sig.OrDefault(), BirNativeStatic value => value.Sig.OrDefault(),
        BirNativeInstance value => value.Sig.OrDefault(), BirFieldGet value => value.Sig.OrDefault(),
        BirSetField value => value.Sig.OrDefault(), BirFieldSetExpression value => value.Sig.OrDefault(),
        BirPropertyGet value => value.Sig.OrDefault(), BirPropertySet value => value.Sig.OrDefault(), _ => null,
    };
    static TypeNode[] ArgumentTypes(BirGraphValue node) => node switch {
        BirCallStatic value => value.ArgTypes.OrDefault(), BirCallInstance value => value.ArgTypes.OrDefault(),
        BirConstrainedCall value => value.ArgTypes.OrDefault(), BirNativeStatic value => value.ArgTypes.OrDefault(),
        BirNativeInstance value => value.ArgTypes.OrDefault(), BirNew value => value.ArgTypes.OrDefault(),
        BirNewClr value => value.ArgTypes.OrDefault(), _ => null,
    };
    // Reflection spells the same delegate as a constructed named type. Keep
    // the selected Kotlin function slot for value conversion without changing
    // the exact referenced method signature used for CLR linkage.
    static TypeNode FunctionSlot(TypeNode physical, TypeNode selected, Index index) =>
        Underlying(selected) is TypeNode.Fn { Suspend: false } && Underlying(physical) is TypeNode.Fqn named
            && index?.References?.IsClrDelegate(named) == true ? selected : physical;

    static TypeNode[] ParameterTypes(BirGraphValue node)
    {
        var member = Member(node);
        var parameters = member?.ParameterTypes.OrDefault();
        parameters ??= node switch {
            BirConstrainedCall value => value.ResolvedMemberParams.OrDefault(),
            BirNativeStatic value => value.ResolvedMemberParams.OrDefault(), BirNativeInstance value => value.ResolvedMemberParams.OrDefault(),
            BirGenericStatic value => value.ResolvedMemberParams.OrDefault(), BirGenericInstance value => value.ResolvedMemberParams.OrDefault(), _ => null,
        };
        parameters ??= Signature(node) ?? (node switch {
            BirCallStatic value => value.ShapeTypes.OrDefault(), BirCallInstance value => value.ShapeTypes.OrDefault(), _ => null,
        }) ?? ArgumentTypes(node);
        if (parameters == null) return null;
        var ownerArgs = member != null ? OwnerArgs(member) : CallOwner(node)?.Args;
        return parameters.Select(type => Close(type, ownerArgs, MethodArgs(node))).ToArray();
    }
    static TypeNode.Fqn CallOwner(BirGraphValue node) => (node switch {
        BirCallStatic value => value.OwnerType.OrDefault() ?? value.Owner.OrDefault() ?? value.CalleeOwner.OrDefault(),
        BirCallInstance value => value.OwnerType.OrDefault(), BirConstrainedCall value => value.Iface.OrDefault(),
        BirNativeStatic value => value.Type.OrDefault(), BirNativeInstance value => value.Type.OrDefault(),
        BirGenericStatic value => value.Type.OrDefault(), BirGenericInstance value => value.Type.OrDefault(),
        BirFieldGet value => value.OwnerType.OrDefault() ?? value.Type.OrDefault(), BirStaticFieldGet value => value.OwnerType.OrDefault(),
        BirSetField value => value.OwnerType.OrDefault() ?? value.Type.OrDefault(), BirStaticFieldSet value => value.OwnerType.OrDefault(),
        BirFieldSetExpression value => value.OwnerType.OrDefault() ?? value.Type.OrDefault(), BirLateinitGet value => value.OwnerType.OrDefault(),
        BirNew value => value.Type.OrDefault(), BirNewClr value => value.Type.OrDefault(),
        BirPropertyGet value => value.Type.OrDefault(), BirPropertySet value => value.Type.OrDefault(), _ => null,
    }) as TypeNode.Fqn;
    static IBirExpression Receiver(BirGraphValue node) => node switch {
        BirCallInstance value => value.Recv.OrDefault(), BirConstrainedCall value => value.Recv.OrDefault(),
        BirNativeStatic value => value.Recv.OrDefault(), BirNativeInstance value => value.Recv.OrDefault(),
        BirGenericInstance value => value.Recv.OrDefault(), BirFieldGet value => value.Recv.OrDefault(),
        BirSetField value => value.Recv.OrDefault(), BirFieldSetExpression value => value.Recv.OrDefault(),
        BirLateinitGet value => value.Recv.OrDefault(), BirPropertyGet value => value.Recv.OrDefault(),
        BirPropertySet value => value.Recv.OrDefault(), BirEventAdd value => value.Recv.OrDefault(),
        BirEventRemove value => value.Recv.OrDefault(), BirNewBoundDelegate value => value.Recv.OrDefault(),
        BirBoundClrDelegate value => value.Recv.OrDefault(), _ => null,
    };
    static void SetReceiver(BirGraphValue node, IBirExpression receiver)
    {
        var field = Field(receiver);
        switch (node)
        {
            case BirCallInstance value: value.Recv = field; break;
            case BirConstrainedCall value: value.Recv = field; break;
            case BirNativeStatic value: value.Recv = field; break;
            case BirNativeInstance value: value.Recv = field; break;
            case BirGenericInstance value: value.Recv = field; break;
            case BirFieldGet value: value.Recv = field; break;
            case BirSetField value: value.Recv = field; break;
            case BirFieldSetExpression value: value.Recv = field; break;
            case BirLateinitGet value: value.Recv = field; break;
            case BirPropertyGet value: value.Recv = field; break;
            case BirPropertySet value: value.Recv = field; break;
            case BirEventAdd value: value.Recv = field; break;
            case BirEventRemove value: value.Recv = field; break;
            case BirNewBoundDelegate value: value.Recv = field; break;
            case BirBoundClrDelegate value: value.Recv = field; break;
            default: throw new InvalidOperationException("Unaccounted resolved receiver " + node.GetType().Name);
        }
    }
    static TypeNode.Fn SelectedFunctionResult(BirGraphValue value) =>
        value is BirValueBlock { Result.HasValue: true } block ? SelectedFunctionResult(Graph(block.Result.Value))
        : value.ProjectedFunctionResult ?? Underlying(DeclaredResult(value)) as TypeNode.Fn;

    static TypeNode DeclaredResult(BirGraphValue node) => node switch {
        BirCallStatic value => value.Ret.OrDefault() ?? value.DynRet.OrDefault(),
        BirCallInstance value => value.Ret.OrDefault() ?? value.DynRet.OrDefault(),
        BirConstrainedCall value => value.Ret.OrDefault(), BirNativeStatic value => value.Ret.OrDefault(),
        BirNativeInstance value => value.Ret.OrDefault(), BirGenericStatic value => value.Ret.OrDefault(),
        BirGenericInstance value => value.Ret.OrDefault(), BirFieldGet value => value.Ret.OrDefault(),
        BirStaticFieldGet value => value.Ret.OrDefault(), BirPropertyGet value => value.Ret.OrDefault(),
        BirFieldSetExpression value => value.Ret.OrDefault(), BirCallLocal value => value.Ret.OrDefault(), _ => null,
    };
    static void ReplaceResultStamps(BirGraphValue node, TypeNode type, bool includeSty = true)
    {
        OptionalField<TypeNode> R(OptionalField<TypeNode> old) => old.HasValue ? OptionalField<TypeNode>.Of(type) : old;
        OptionalField<TypeNode> S(OptionalField<TypeNode> old) => includeSty ? R(old) : old;
        switch (node)
        {
            case BirCallStatic value: value.Ret = R(value.Ret); value.DynRet = R(value.DynRet); value.Sty = S(value.Sty); break;
            case BirCallInstance value: value.Ret = R(value.Ret); value.DynRet = R(value.DynRet); value.Sty = S(value.Sty); break;
            case BirConstrainedCall value: value.Ret = R(value.Ret); value.Sty = S(value.Sty); break;
            case BirNativeStatic value: value.Ret = R(value.Ret); value.Sty = S(value.Sty); break;
            case BirNativeInstance value: value.Ret = R(value.Ret); value.Sty = S(value.Sty); break;
            case BirGenericStatic value: value.Ret = R(value.Ret); value.Sty = S(value.Sty); break;
            case BirGenericInstance value: value.Ret = R(value.Ret); value.Sty = S(value.Sty); break;
            case BirFieldGet value: value.Ret = R(value.Ret); value.Sty = S(value.Sty); break;
            case BirStaticFieldGet value: value.Ret = R(value.Ret); value.Sty = S(value.Sty); break;
            case BirPropertyGet value: value.Ret = R(value.Ret); value.Sty = S(value.Sty); break;
            case BirFieldSetExpression value: value.Ret = R(value.Ret); break;
            case BirCallLocal value: value.Ret = R(value.Ret); value.Sty = S(value.Sty); break;
            case BirValueBlock value: value.Type = type; break;
            default: throw new InvalidOperationException("Unaccounted physical result " + node.GetType().Name);
        }
    }

    internal static void SelfTest()
    {
        SelfTestCollectionCopy();
        var pointerMetadata = new ReferenceDotKtMetadata();
        pointerMetadata.KotlinAbiTypeDefs.Add("kotlin.collections.Collection`1");
        pointerMetadata.AddTypeSpelling("kotlin.collections.Collection", "kotlin.collections.Collection`1", semantic: true);
        using var pointerRefs = ReferenceMetadataIndex.Build([typeof(object).Assembly.Location])
            .WithFixtureReference("default-demand", pointerMetadata).AsFixtureCompileStdlib("default-demand");
        var pointerIndex = new Index(Array.Empty<BirFileDeclaration>(), () => null) {
            References = pointerRefs,
        };
        var pointer = new BirLocalBinding();
        var pointerScope = new Scope(locals: new Dictionary<BirLocalBinding, TypeNode> {
            [pointer] = new TypeNode.FnPtr(0, 0, 0, new TypeNode.Fqn("System.Int32"), Array.Empty<TypeNode>()),
        });
        foreach (var safe in new[] { false, true })
        {
            try {
                NativeCollectionView(new BirLocal { Binding = pointer }, new TypeNode.Fqn("System.Collections.Generic.IReadOnlyList",
                    new TypeNode[] { new TypeNode.Fqn("System.Int32") }), pointerScope, pointerIndex, safe);
            }
            catch (InvalidOperationException error) when (error.Message.Contains("native function-pointer value requires its exact signature", StringComparison.Ordinal)) { continue; }
            throw new InvalidOperationException("A native collection helper hid an inadmissible function-pointer operand");
        }
        var integer = new TypeNode.Fqn("System.Int32");
        // Local values do not carry the declaration's pointee modifier on the evaluation stack.
        var stackPointer = new TypeNode.Ptr(integer);
        var declaredPointer = new TypeNode.Ptr(new TypeNode.Mod(true,
            new TypeNode.Fqn("System.Runtime.CompilerServices.IsVolatile"), integer));
        ValidateNativePointerConversion(stackPointer, declaredPointer);
        var text = new TypeNode.Fqn("System.String");
        var target = new TypeNode.Fqn("System.Collections.Generic.IReadOnlyList", new TypeNode[] { text });
        var source = new TypeNode.Fqn("System.Collections.Generic.IList", new TypeNode[] { text });
        var items = new BirParameter { Name = "items", Type = source };
        var value = new BirLocal { Binding = items.Binding };
        var branch = new BirConditional { Cond = new BirConstant { Type = new TypeNode.Fqn("System.Boolean"),
            Value = new BirLiteral.BooleanLiteral(true) }, Then = value,
            Else = new BirLocal { Binding = items.Binding } };
        var view = new BirFunctionDeclaration { Name = "view", Params = new[] { items },
            Ret = target, Body = new IBirStatement[] { new BirReturn { Value = branch } } };
        var physical = new BirNativeStatic { Type = new TypeNode.Fqn("Probe.Native"), Method = "Read", Args = Array.Empty<IBirExpression>(),
            Ret = integer, MemberRef = new BirMemberReference { Kind = "method", DeclaringType = new TypeNode.Fqn("Probe.Native"),
                ReturnType = Object, ParameterTypes = Array.Empty<TypeNode>() } };
        var read = new BirFunctionDeclaration { Name = "read", Params = Array.Empty<BirParameter>(), Ret = integer,
            Body = new IBirStatement[] { new BirReturn { Value = physical } } };
        var mutableSlot = new BirParameter { Name = "slot", Type = Object };
        var mutation = new BirNativeStatic { Type = new TypeNode.Fqn("Probe.Native"), Method = "Mutate",
            MemberRef = new BirMemberReference { Kind = "method", DeclaringType = new TypeNode.Fqn("Probe.Native"),
                ReturnType = Void, ParameterTypes = new TypeNode[] { new TypeNode.ByRef(text) } },
            Args = new IBirExpression[] { new BirByRefOf { Inner = new BirLocal { Binding = mutableSlot.Binding } } }, Ret = Void };
        var native = new BirFunctionDeclaration { Name = "native", Params = new[] { mutableSlot },
            Ret = Void, Body = new IBirStatement[] { new BirExpressionStatement { Expr = mutation } } };
        var delegateReceivers = new List<(BirGraphValue Delegate, BirLocal Original, TypeNode Target)>();
        var methods = new List<BirFunctionDeclaration> { view, read, native };
        var storedPointer = new BirParameter { Name = "storage", Type = new TypeNode.ByRef(Object) };
        var lateinit = new BirLateinitGet { Name = "late", Sty = text,
            Value = new BirByRefLoad { Ptr = new BirLocal { Binding = storedPointer.Binding }, Elem = Object } };
        var returnLateinit = new BirReturn { Value = lateinit };
        methods.Add(new BirFunctionDeclaration { Name = "readLateinit", Ret = text,
            Params = new[] { storedPointer },
            Body = new IBirStatement[] { returnLateinit } });
        foreach (var nativeDelegate in new[] { false, true })
        foreach (var (receiverType, declaringType) in new[] {
            (Object, (TypeNode)new TypeNode.Fqn("Probe.Receiver")), (source, (TypeNode)target),
        })
        {
            var receiverParameter = new BirParameter { Name = "receiver", Type = receiverType };
            var receiver = new BirLocal { Binding = receiverParameter.Binding };
            var member = new BirMemberReference { Kind = "method", Assembly = "Probe",
                DeclaringType = declaringType, Name = "Target", GenericArity = 0,
                CallingConvention = "instance", ParameterTypes = Array.Empty<TypeNode>(), ReturnType = Void };
            var functionType = new TypeNode.Fn(false, Void, Array.Empty<TypeNode>());
            IBirExpression bound = nativeDelegate
                ? new BirBoundClrDelegate { Type = declaringType, ClrType = new TypeNode.Fqn("System.Action"),
                    FuncType = functionType, Recv = receiver, MemberRef = member, Method = "Target" }
                : new BirNewBoundDelegate { OwnerType = declaringType, FuncType = functionType,
                    Recv = receiver, MemberRef = member, Method = "Target" };
            methods.Add(new BirFunctionDeclaration { Name = "boundReceiver" + methods.Count,
                Params = new[] { receiverParameter }, Ret = Void,
                Body = new IBirStatement[] { new BirExpressionStatement { Expr = Field(bound) } } });
            delegateReceivers.Add((Graph(bound), receiver, ((TypeNode.Fqn)declaringType) with { Assembly = "Probe" }));
        }
        var root = new BirFileDeclaration { FileClass = "PhysicalValues", Methods = methods.ToArray() };
        ApplyAll(null, new PhysicalDelegateDeclarations(), null, new[] { root }, () => new BirConstant { Type = new TypeNode.Fqn("kotlin.Unit"), Value = new BirLiteral.NullLiteral() }, _ => false);
        if (branch.Type.OrDefault() != target || branch.Then.OrDefault() is not BirCast { Type.HasValue: true } first
            || first.Type.Value != target || !ReferenceEquals(first.E.OrDefault(), value)
            || branch.Else.OrDefault() is not BirCast)
            throw new InvalidOperationException("Owning collection view coercion lost a branch edge or its occurrence");
        if (read.Body.Value[0] is not BirReturn { Value.HasValue: true } returned
            || returned.Value.Value is not BirCast { Type.HasValue: true, E.HasValue: true } extraction
            || extraction.Type.Value != integer || !ReferenceEquals(extraction.E.Value, physical) || physical.Ret.OrDefault() != Object)
            throw new InvalidOperationException("Owning exact result projection lost the physical inner call");
        if (returnLateinit.Value.OrDefault() is not BirCast { Type.HasValue: true } lateinitCast
            || lateinitCast.Type.Value != text || !ReferenceEquals(lateinitCast.E.OrDefault(), lateinit))
            throw new InvalidOperationException("Lateinit value check did not preserve its physical operand's result type");
        if (native.Body.Value[0] is not BirVariable { Type.HasValue: true } slot || slot.Type.Value != text
            || native.Params.Value[0].Type.Value != Object
            || mutation.Args.Value[0] is not BirByRefOf { Inner.HasValue: true } address
            || address.Inner.Value is not BirLocal local || local.Binding.Value != slot.Binding.Value)
            throw new InvalidOperationException("Owning managed-reference argument lost its exact shared storage");
        var open = new TypeNode.Tv("type", 0);
        var call = new BirNativeStatic { Type = new TypeNode.Fqn("Probe.Owner", new TypeNode[] { text }),
            MemberRef = new BirMemberReference { DeclaringType = new TypeNode.Fqn("Probe.Owner", new TypeNode[] { text }),
                ReturnType = new TypeNode.ByRef(open), ParameterTypes = Array.Empty<TypeNode>() } };
        var oracle = ResultTypeOracle(new[] { root });
        var erasedSlot = new BirLocalBinding();
        var erasedAddress = new BirByRefOf { Inner = new BirLocal { Binding = erasedSlot, Sty = new TypeNode.Nullable(integer) } };
        if (oracle(erasedAddress, new Dictionary<BirLocalBinding, TypeNode> { [erasedSlot] = Object }) != new TypeNode.ByRef(Object))
            throw new InvalidOperationException("Pointer type ignored its location's actual physical storage frame");
        if (oracle(call, new Dictionary<BirLocalBinding, TypeNode>()) != new TypeNode.ByRef(text))
            throw new InvalidOperationException("Owning physical result oracle did not close the exact ref return");
        var namesake = new BirClassDefinition { Name = "System.Object", Kind = "class",
            TypeParams = new[] { new BirTypeParameter { Name = "T" } } };
        var arrayIndex = new Index([new BirFileDeclaration { Types = new IBirTypeDeclaration[] { namesake } }], () => null);
        if (!arrayIndex.CanCarryArray(Object) || arrayIndex.CanCarryArray(new TypeNode.Fqn("System.Object", [integer])))
            throw new InvalidOperationException("A generic namesake obscured the object array publication boundary");
        var storageOwner = new TypeNode.Fqn("SelectedStorage");
        var selectedStorage = new BirFieldDeclaration { Name = "value", Static = true, Type = text };
        var otherStorage = new BirFieldDeclaration { Name = "value", Static = true, Type = integer };
        var storageRead = LocalFieldDefinitions.Select(new BirStaticFieldGet { OwnerType = storageOwner, Name = "value" }, selectedStorage);
        var storageWrite = LocalFieldDefinitions.Select(new BirStaticFieldSet { OwnerType = storageOwner, Name = "value" }, selectedStorage);
        var storageIndex = new Index(new[] { new BirFileDeclaration { FileClass = storageOwner.Name,
            Fields = new[] { selectedStorage, otherStorage } } }, () => throw new InvalidOperationException("Unexpected Unit conversion"));
        if (PhysicalResult(storageRead, new Scope(), storageIndex) != text || FieldTarget(storageWrite, new Scope(), storageIndex) != text)
            throw new InvalidOperationException("Physical value coercion selected a same-named field instead of reading the selected FieldDef");
        foreach (var (bound, receiver, declaringType) in delegateReceivers)
            if (Receiver(bound) is not BirCast { Type.HasValue: true, E.HasValue: true } conversion
                || conversion.Type.Value != declaringType || !ReferenceEquals(conversion.E.Value, receiver))
                throw new InvalidOperationException("Owning bound delegate lost its exact declaring receiver conversion: "
                    + bound.GetType().Name + " -> " + declaringType);
        var genericSlot = new TypeNode.Tv("method", 0);
        foreach (var erased in new TypeNode[] { Object, source, text, new TypeNode.Array(text) })
        {
            var parameter = new BirParameter { Name = "input", Type = erased };
            var input = new BirLocal { Binding = parameter.Binding };
            var storage = new BirVariable { Name = "stored", Type = genericSlot, Init = input };
            var returnedBound = new BirReturn { Value = new BirLocal { Binding = parameter.Binding } };
            var method = new BirFunctionDeclaration { Name = "storeBound", Ret = genericSlot,
                Params = new[] { parameter },
                Body = new IBirStatement[] { storage, returnedBound } };
            ApplyAll(null, new PhysicalDelegateDeclarations(), null, new[] { new BirFileDeclaration { Methods = new[] { method } } },
                () => throw new InvalidOperationException("Unexpected Unit conversion"), _ => false);
            if (storage.Init.Value is not BirCast { Type.HasValue: true, E.HasValue: true } stored
                || stored.Type.Value != genericSlot || !ReferenceEquals(stored.E.Value, input)
                || returnedBound.Value.Value is not BirCast { Type.HasValue: true } result
                || result.Type.Value != genericSlot)
                throw new InvalidOperationException("An erased bound was not narrowed at its actual generic storage/return edge");
        }
        var baseType = new TypeNode.Fqn("PhysicalBound");
        var derivedType = new TypeNode.Fqn("PhysicalDerived");
        var baseInput = new BirParameter { Name = "input", Type = baseType };
        var derivedInput = new BirParameter { Name = "input", Type = derivedType };
        var narrowed = new BirVariable { Name = "narrowed", Type = derivedType, Init = new BirLocal { Binding = baseInput.Binding } };
        var consumeDerived = new BirNativeStatic { Args = new IBirExpression[] { new BirLocal { Binding = baseInput.Binding } },
            MemberRef = new BirMemberReference { ParameterTypes = new TypeNode[] { derivedType }, ReturnType = Void } };
        var returnDerived = new BirReturn { Value = new BirLocal { Binding = baseInput.Binding } };
        var returnBase = new BirReturn { Value = new BirLocal { Binding = derivedInput.Binding } };
        var references = new BirFileDeclaration { Types = new IBirTypeDeclaration[] {
                new BirClassDefinition { Name = "PhysicalBound", Kind = "class" },
                new BirClassDefinition { Name = "PhysicalDerived", Kind = "class", Base = baseType } },
            Methods = new[] {
                new BirFunctionDeclaration { Name = "narrow", Ret = derivedType,
                    Params = new[] { baseInput },
                    Body = new IBirStatement[] { narrowed, new BirExpressionStatement { Expr = consumeDerived }, returnDerived } },
                new BirFunctionDeclaration { Name = "widen", Ret = baseType,
                    Params = new[] { derivedInput },
                    Body = new IBirStatement[] { returnBase } } } };
        ApplyAll(null, new PhysicalDelegateDeclarations(), null, new[] { references }, () => throw new InvalidOperationException("Unexpected Unit conversion"), _ => false);
        if (narrowed.Init.Value is not BirCast { Type.HasValue: true } narrowedValue || narrowedValue.Type.Value != derivedType
            || consumeDerived.Args.Value[0] is not BirCast { Type.HasValue: true } argument || argument.Type.Value != derivedType
            || returnDerived.Value.Value is not BirCast { Type.HasValue: true } returnedDerived || returnedDerived.Type.Value != derivedType
            || returnBase.Value.Value is not BirLocal)
            throw new InvalidOperationException("Physical base-to-derived consumers lost narrowing or acquired an upcast check");
        Console.WriteLine("[typed physical values] self-test OK (conditional views, exact results, native storage, closed ref results, bound receivers)");
    }
}
