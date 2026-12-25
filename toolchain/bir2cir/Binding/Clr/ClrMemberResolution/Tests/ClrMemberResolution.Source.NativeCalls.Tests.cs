using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using DotKt.Toolchain;

static partial class ClrMemberResolution
{
    internal static void NativeCallsSourceSelfTest()
    {
        QuotedGetterRetainsSelectedDeclaration();
        AuthoredNullableSignatureSelectsValueOverload();
        AliasFactoryUsesCurrentArgumentFrame();
        ImportedFunctionParametersAreMarked();
        static void Need(bool condition, string reason)
        { if (!condition) throw new InvalidOperationException("Typed native calls: " + reason); }
        static BirExpressionStatement Evaluate(IBirExpression expression)
            => new() { Expr = OptionalField<IBirExpression>.Of(expression) };
        static void Refused(Action action, string fragment)
        {
            try { action(); }
            catch (InvalidOperationException error) when (error.Message.Contains(fragment, StringComparison.Ordinal)) { return; }
            throw new InvalidOperationException("Typed native calls: missing refusal for " + fragment);
        }
        {
            var references = ReferenceMetadataIndex.Build(new[] { typeof(object).Assembly.Location });
            var localTypes = new HashSet<string> { "LocalConstruction" };
            var text = new TypeNode.Fqn("System.String"); var obj = new TypeNode.Fqn("System.Object");
            var integer = new TypeNode.Fqn("System.Int32"); var methodTv = new TypeNode.Tv("method", 0);
            var typeTv = new TypeNode.Tv("type", 0); var unit = new TypeNode.Fqn("void");
            // Every operand carries the native declaration its producer selected.
            const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance
                | BindingFlags.Static | BindingFlags.DeclaredOnly;
            string Method(Type owner, string name, params Type[] parameters) => references.NativeMethodKeyOf(
                owner.GetMethods(Declared).Single(method => method.Name == name
                    && method.GetParameters().Select(parameter => parameter.ParameterType.IsGenericType
                        ? parameter.ParameterType.GetGenericTypeDefinition() : parameter.ParameterType).SequenceEqual(parameters)));
            string Constructor(Type owner, params Type[] parameters) => references.NativeConstructorKeyOf(
                owner.GetConstructors(Declared).Single(constructor => constructor.GetParameters().Select(parameter =>
                    parameter.ParameterType.IsGenericType ? parameter.ParameterType.GetGenericTypeDefinition() : parameter.ParameterType)
                    .SequenceEqual(parameters)));
            var left = new BirLocal { Binding = new BirLocalBinding(), Sty = obj }; var right = new BirLocal { Binding = new BirLocalBinding(), Sty = obj };
            var concatArguments = new IBirExpression[] { left, right };
            var concat = new BirNativeStatic { Type = text, Method = "Concat", Args = concatArguments,
                ArgTypes = new TypeNode[] { obj, obj }, ResolvedMemberParams = new TypeNode[] { obj, obj },
                Ret = text, Sty = text, _resolvedMethodTypeParams = OptionalField<BirTypeParameter[]>.Null,
                NativeMethodKey = Method(typeof(string), "Concat", typeof(object), typeof(object)) };
            var self = new BirThis();
            var clone = new BirNativeInstance { Type = obj, Method = "MemberwiseClone", Recv = self,
                Args = Array.Empty<IBirExpression>(), ArgTypes = Array.Empty<TypeNode>(), Ret = obj,
                NativeMethodKey = Method(typeof(object), "MemberwiseClone") };
            var valueReceiver = new BirLocal { Binding = new BirLocalBinding(), Sty = new TypeNode.Fqn("System.TimeSpan") };
            var valueCall = new BirNativeInstance { Type = new TypeNode.Fqn("System.TimeSpan"), Method = "ToString",
                Recv = valueReceiver, Args = Array.Empty<IBirExpression>(), ArgTypes = Array.Empty<TypeNode>(), Ret = text,
                NativeMethodKey = Method(typeof(TimeSpan), "ToString") };
            var arrayReceiver = new BirLocal { Binding = new BirLocalBinding(), Sty = new TypeNode.Array(integer) };
            var arrayCall = new BirNativeInstance { Type = new TypeNode.Array(integer), Method = "Clone", Recv = arrayReceiver,
                Args = Array.Empty<IBirExpression>(), ArgTypes = Array.Empty<TypeNode>(), Ret = obj,
                NativeMethodKey = Method(typeof(Array), "Clone") };

            var empty = new BirGenericStatic { Type = new TypeNode.Fqn("System.Array"), Method = "Empty",
                TypeArgs = new TypeNode[] { methodTv }, Args = Array.Empty<IBirExpression>(),
                ResolvedMemberParams = Array.Empty<TypeNode>(), Ret = new TypeNode.Array(methodTv),
                NativeMethodKey = Method(typeof(Array), "Empty") };
            var listOwner = new TypeNode.Fqn("System.Collections.Generic.List", new TypeNode[] { text });
            var convertDeclaration = ResolveOwnerType(listOwner, references).GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .Single(method => method.Name == "ConvertAll" && method.IsGenericMethodDefinition);
            var converter = new BirLocal { Binding = new BirLocalBinding(), Sty = new TypeNode.Fqn("System.Converter", new TypeNode[] { text, integer }) };
            var convertReceiver = new BirLocal { Binding = new BirLocalBinding(), Sty = listOwner };
            var convertArguments = new IBirExpression[] { converter };
            var convert = new BirGenericInstance { Type = listOwner, Method = "ConvertAll", Recv = convertReceiver,
                TypeArgs = new TypeNode[] { integer }, Args = convertArguments,
                ResolvedMemberParams = new TypeNode[] { new TypeNode.Fqn("System.Converter", new TypeNode[] { typeTv, methodTv }) },
                Ret = new TypeNode.Fqn("System.Collections.Generic.List", new TypeNode[] { integer }),
                NativeMethodKey = Method(typeof(List<>), "ConvertAll", typeof(Converter<,>)) };
            var index = new BirLocal { Binding = new BirLocalBinding(), Sty = integer };
            var itemReceiver = new BirLocal { Binding = new BirLocalBinding(), Sty = listOwner };
            var item = new BirConstrainedCall { Target = BirConstrainedTarget.Native(new TypeNode.Fqn("System.Collections.Generic.IList", new TypeNode[] { text }), Method(typeof(IList<>), "get_Item", typeof(int))),
                Method = "get_Item", Recv = itemReceiver, Args = new IBirExpression[] { index },
                ResolvedMemberParams = new TypeNode[] { integer }, Sig = new TypeNode[] { integer }, Ret = text, Super = true};
            var capacity = new BirLocal { Binding = new BirLocalBinding(), Sty = integer };
            var builderArguments = new IBirExpression[] { capacity };
            var builder = new BirNew { Type = new TypeNode.Fqn("System.Text.StringBuilder"), Args = builderArguments,
                ArgTypes = new TypeNode[] { obj }, MemberSignature = new TypeNode[] { integer },
                ConstructorDeclarationId = OptionalField<string>.Null,
                ConstructorNativeKey = Constructor(typeof(System.Text.StringBuilder), typeof(int)) };
            var localArguments = new IBirExpression[] { new BirLocal { Binding = new BirLocalBinding() } };
            var local = new BirNew { Type = new TypeNode.Fqn("LocalConstruction"), Args = localArguments,
                ArgTypes = new TypeNode[] { text } };

            var upperReceiver = new BirLocal { Binding = new BirLocalBinding(), Sty = text };
            var upper = new BirBoundClrDelegate { ClrType = text, Method = "ToUpperInvariant", Recv = upperReceiver,
                Type = new TypeNode.Fn(false, text, Array.Empty<TypeNode>()), FuncType = new TypeNode.Fn(false, text, Array.Empty<TypeNode>()),
                NativeMethodKey = Method(typeof(string), "ToUpperInvariant") };
            var joined = new BirClrStaticDelegate { ClrType = text, Method = "Concat",
                ArgTypes = new TypeNode[] { text, text }, Type = new TypeNode.Fn(false, text, new TypeNode[] { text, text }),
                FuncType = new TypeNode.Fn(false, text, new TypeNode[] { text, text }),
                NativeMethodKey = Method(typeof(string), "Concat", typeof(string), typeof(string)) };
            var bytes = new byte[] { 9, 8, 7 };
            var body = new IBirStatement[] { Evaluate(concat), Evaluate(clone), Evaluate(valueCall), Evaluate(arrayCall),
                Evaluate(empty), Evaluate(convert), Evaluate(item), Evaluate(builder), Evaluate(local), Evaluate(upper), Evaluate(joined) };
            var caller = new BirFunctionDeclaration { Name = "actual", Params = Array.Empty<BirParameter>(), Ret = unit, Body = body, InlineBir = bytes };
            var file = new BirFileDeclaration { FileClass = "NativeCalls", Methods = new[] { caller } };
            Apply(file, references, localTypes);

            Need(concat.MemberRef.Value.Name.Value == "Concat" && concat.MemberRef.Value.ParameterTypes.Value.SequenceEqual(new TypeNode[] { obj, obj })
                && concat.ResolvedMemberReturn.Value == text && concat.Ret.Value == text && concat.Sty.Value == text
                && !concat.ArgTypes.IsPresent && !concat.ResolvedMemberParams.IsPresent && !concat._resolvedMethodTypeParams.IsPresent
                && ReferenceEquals(concat.Args.Value, concatArguments) && ReferenceEquals(concat.Args.Value[0], left) && ReferenceEquals(concat.Args.Value[1], right),
                "plain selected signature, declared-return/optional presence or actual argument ownership changed");
            Need(clone.MemberRef.Value.Name.Value == "MemberwiseClone" && clone.MemberRef.Value.DeclaringType.Value is TypeNode.Fqn { Name: "System.Object" }
                && clone.Dispatch.Value == "call" && ReferenceEquals(clone.Recv.Value, self), "protected instance slot or lexical receiver was lost");
            Need(valueCall.Dispatch.Value == "call" && valueCall.MemberRef.Value.DeclaringType.Value is TypeNode.Fqn { Name: "System.TimeSpan" }
                && valueCall.ResolvedMemberReturn.Value == text && ReferenceEquals(valueCall.Recv.Value, valueReceiver),
                "concrete value dispatch lost the selected override or its receiver");
            Need(Dispatch(typeof(object).GetMethod("GetType"), typeof(TimeSpan), false) == "constrained"
                && Dispatch(typeof(Enum).GetMethod("HasFlag"), typeof(DayOfWeek), false) == "constrained"
                && Dispatch(typeof(IComparable).GetMethod("CompareTo"), typeof(TimeSpan), false) == "constrained",
                "a selected base or interface member needs the concrete receiver constraint");
            Need(arrayCall.Type.Value == references.ArrayStorageType && arrayCall.MemberRef.Value.Name.Value == "Clone"
                && arrayCall.MemberRef.Value.Assembly.Value == references.ArrayStorageType.Assembly
                && ReferenceEquals(arrayCall.Recv.Value, arrayReceiver), "array instance call lost the selected declaring scope or receiver");
            Need(empty.MemberRef.Value.GenericArity.Value == 1 && empty.MemberRef.Value.ReturnType.Value is TypeNode.Array { Elem: TypeNode.Tv { Scope: "method", I: 0 } }
                && empty._resolvedMethodTypeParams.Value.Length == 1 && !empty.ResolvedMemberParams.IsPresent,
                "generic static selection closed the open MethodDef or lost its actual generic facts");
            Need(convert.MemberRef.Value.ParameterTypes.Value[0] is TypeNode.Fqn { Name: "System.Converter`2", Args: [TypeNode.Tv { Scope: "type", I: 0 }, TypeNode.Tv { Scope: "method", I: 0 }] }
                && convert.ResolvedMemberReturn.Value is TypeNode.Fqn { Name: "System.Collections.Generic.List`1", Args: [TypeNode.Tv { Scope: "method", I: 0 }] } returnedList
                && returnedList.Assembly == typeof(List<>).Assembly.GetName().Name
                && convert.ReceiverMode.Value == "value" && convert.Dispatch.Value == Dispatch(convertDeclaration, ResolveOwnerType(listOwner, refs: references), false)
                && ReferenceEquals(convert.Recv.Value, convertReceiver) && ReferenceEquals(convert.Args.Value, convertArguments)
                && !convert.ResolvedMemberParams.IsPresent && convert._resolvedMethodTypeParams.Value.Length == 1,
                "generic instance descriptor was closed before selection, stamped from the caller return, or copied its operands");
            Need(item.MemberRef.Value.ReturnType.Value == typeTv && item.ResolvedMemberReturn.Value == typeTv
                && !item.Super.IsPresent && !item.ResolvedMemberParams.IsPresent && ReferenceEquals(item.Args.Value[0], index),
                "constrained selected signature or super/descriptor consumption changed");
            Need(builder.MemberRef.Value.Kind.Value == MemberRefNode.Kinds.Ctor && builder.MemberRef.Value.ParameterTypes.Value.SequenceEqual(new TypeNode[] { integer })
                && builder.ResolvedMemberReturn.Value == unit && !builder.ArgTypes.IsPresent && !builder.MemberSignature.IsPresent && !builder.ConstructorDeclarationId.IsPresent
                && ReferenceEquals(builder.Args.Value, builderArguments) && ReferenceEquals(builder.Args.Value[0], capacity),
                "selected constructor declaration lost priority over applicability or consumed the wrong facts");
            Need(!local.MemberRef.IsPresent && ReferenceEquals(local.Args.Value, localArguments) && local.ArgTypes.HasValue,
                "a current local constructor was rebound through reflection");

            // Metadata references retain the selected declaration's open slots
            // and instantiate only its owner in the current caller's frame.
            var callerVariable = new TypeNode.Tv("type", 1);
            var metadataOperand = new BirLocal { Binding = new BirLocalBinding(), Sty = obj };
            var metadataArguments = new IBirExpression[] { metadataOperand };
            var metadataConstruction = new BirNew {
                Type = new TypeNode.Fqn("System.Collections.Generic.List", new TypeNode[] { callerVariable }),
                Args = metadataArguments, ArgTypes = new TypeNode[] { obj },
                MemberSignature = new TypeNode[] { new TypeNode.Fqn("System.Collections.Generic.IEnumerable`1", new TypeNode[] { typeTv }) },
                ConstructorNativeKey = Constructor(typeof(List<>), typeof(IEnumerable<>)),
            };
            Apply(metadataConstruction, references, localTypes, metadataBuild: true);
            Need(metadataConstruction.MemberRef.Value.DeclaringType.Value is TypeNode.Fqn {
                    Name: "System.Collections.Generic.List`1", Args: [TypeNode.Tv { Scope: "type", I: 1 }] }
                && metadataConstruction.MemberRef.Value.ParameterTypes.Value is [TypeNode.Fqn {
                    Name: "System.Collections.Generic.IEnumerable`1", Args: [TypeNode.Tv { Scope: "type", I: 0 }] }]
                && metadataConstruction.ResolvedMemberReturn.Value == unit
                && !metadataConstruction.MemberSignature.IsPresent && !metadataConstruction.ArgTypes.IsPresent
                && ReferenceEquals(metadataConstruction.Args.Value, metadataArguments)
                && ReferenceEquals(metadataConstruction.Args.Value[0], metadataOperand),
                "metadata constructor binding remapped the declaring frame, closed its open slots or replaced its operand");

            foreach (var sourceInteger in new TypeNode[] { new TypeNode.Fqn("kotlin.Int"), new TypeNode.Array(new TypeNode.Fqn("kotlin.Int")) })
            foreach (var metadata in sourceInteger is TypeNode.Array ? new[] { true } : new[] { false, true, false })
            {
                // This core-only universe has no stdlib aliases. Preserve its
                // explicit frame in both modes; real alias substitution is
                // covered by the stdlib-backed emitted metadata regression.
                var expectedInteger = sourceInteger;
                var expectedCallback = new TypeNode.Fqn("System.Func`1", new TypeNode[] { expectedInteger });
                var selectedCallback = expectedCallback with { Assembly = typeof(Func<>).Assembly.GetName().Name };
                var callback = new BirNewClosure { ClosureType = new TypeNode.Fqn("MetadataCallback"), Method = "invoke",
                    Captures = Array.Empty<IBirExpression>(), FuncType = new TypeNode.Fn(false, sourceInteger, Array.Empty<TypeNode>()) };
                var callbackArguments = new IBirExpression[] { callback };
                var lazy = new BirNew { Type = new TypeNode.Fqn("System.Lazy`1", new TypeNode[] { sourceInteger }),
                    Args = callbackArguments, ArgTypes = new TypeNode[] { new TypeNode.Fqn("System.Func`1", new TypeNode[] { sourceInteger }) },
                    MemberSignature = new TypeNode[] { new TypeNode.Fqn("System.Func`1", new TypeNode[] { typeTv }) },
                    ConstructorNativeKey = Constructor(typeof(Lazy<>), typeof(Func<>)) };
                var callbackFile = new BirFileDeclaration { FileClass = "NativeMetadataCallback", Types = Array.Empty<IBirTypeDeclaration>(),
                    Methods = new[] { new BirFunctionDeclaration { Name = "use", Params = Array.Empty<BirParameter>(), Ret = unit,
                        Body = new IBirStatement[] { Evaluate(lazy) } } } };
                Apply(callbackFile, references, localTypes, metadata);
                Need(callback.DotktDelegateSlot.Value == selectedCallback,
                    $"selected constructor slot crossed the wrong metadata/runtime frame (metadata={metadata}, actual={TypeNode.ToJson(callback.DotktDelegateSlot.Value)}, expected={TypeNode.ToJson(selectedCallback)})");
                MaterializeDelegateSlots(new PhysicalDelegateDeclarations(), callbackFile, references, localTypes,
                    () => throw new InvalidOperationException("Unexpected Unit adaptation"), metadataBuild: metadata);
                var function = BirTypeLowering.LowerPhysicalType(callback.FuncType.Value,
                    new BirTypeLowering.PhysicalTypeContext(references, refBuild: metadata, localTypes: localTypes),
                    typeArg: false);
                if (function is TypeNode.Fn fn) function = BirTypeLowering.DelegateFqnOf(fn);
                Need(!callback.DotktDelegateSlot.IsPresent, "metadata delegate slot was not consumed");
                Need(SameDelegate(callback.DelegateCtorRef.Value.DeclaringType.Value, expectedCallback)
                    && callback.DelegateCtorRef.Value.DeclaringType.Value is TypeNode.Fqn { Args: [var constructorElement] }
                    && constructorElement == expectedInteger,
                    $"metadata delegate constructor changed its selected frame: {TypeNode.ToJson(callback.DelegateCtorRef.Value.DeclaringType.Value)}");
                Need(SameDelegate(function, expectedCallback), $"metadata delegate function changed its frame: {TypeNode.ToJson(function)}");
                Need(ReferenceEquals(lazy.Args.Value, callbackArguments) && ReferenceEquals(lazy.Args.Value[0], callback)
                    && callbackFile.Types.Value.Length == 0, "metadata delegate materialization changed owning arguments or added an unnecessary adapter");
            }
            Need(upper.MemberRef.Value.Name.Value == "ToUpperInvariant" && upper.ResolvedMemberReturn.Value == text
                && upper.DelegateCtorRef.HasValue && ReferenceEquals(upper.Recv.Value, upperReceiver)
                && joined.MemberRef.Value.ParameterTypes.Value.SequenceEqual(new TypeNode[] { text, text })
                && joined.DelegateCtorRef.HasValue && !joined.ArgTypes.IsPresent,
                "CLR delegate target/constructor role, open signature or receiver ownership changed");
            Need(ReferenceEquals(file.Methods.Value[0], caller) && ReferenceEquals(caller.Body.Value, body) && ReferenceEquals(caller.InlineBir.Value, bytes),
                "resolution replaced declarations/body or inspected opaque executable metadata");

            // The constructor view conversion moves the actual caller operand;
            // this is a fresh wrapper, not a second evaluation of the program.
            var sourceView = new TypeNode.Fqn("System.Collections.Generic.IReadOnlyList", new TypeNode[] { text });
            var actualView = new BirLocal { Binding = new BirLocalBinding(), Sty = sourceView };
            var viewArguments = new IBirExpression[] { actualView };
            var collection = new BirNewClr { Type = new TypeNode.Fqn("System.Collections.ObjectModel.Collection", new TypeNode[] { text }),
                Args = viewArguments, ArgTypes = new TypeNode[] { sourceView },
                MemberSignature = new TypeNode[] { new TypeNode.Fqn("System.Collections.Generic.IList", new TypeNode[] { typeTv }) },
                ConstructorNativeKey = Constructor(typeof(System.Collections.ObjectModel.Collection<>), typeof(IList<>)) };
            ResolveNativeCallsSource(localTypes, references, collection);
            Need(ReferenceEquals(collection.Args.Value, viewArguments) && viewArguments[0] is BirCast cast
                && cast.Type.Value == new TypeNode.Fqn("System.Collections.Generic.IList", new TypeNode[] { text })
                && ReferenceEquals(cast.E.Value, actualView) && !cast.Sty.IsPresent
                && collection.MemberRef.Value.ParameterTypes.Value[0] is TypeNode.Fqn { Args: [TypeNode.Tv { Scope: "type", I: 0 }] },
                "constructor collection view cloned the operand or prematurely closed its selected declaration");

            var alreadyLinked = new BirConstrainedCall { Target = item.Target,
                Super = true, ResolvedMemberParams = Array.Empty<TypeNode>() };
            ResolveNativeCallsSource(localTypes, references, alreadyLinked);
            Need(ReferenceEquals(alreadyLinked.Target, item.Target) && !alreadyLinked.Super.IsPresent
                && alreadyLinked.ResolvedMemberParams.HasValue, "rebound an already selected constrained operand");
            var alreadyResolved = new BirGenericStatic { MemberRef = empty.MemberRef, ResolvedMemberReturn = OptionalField<TypeNode>.Null,
                ResolvedMemberParams = Array.Empty<TypeNode>() };
            ResolveNativeCallsSource(localTypes, references, alreadyResolved);
            Need(alreadyResolved.ResolvedMemberReturn.IsNull && ReferenceEquals(alreadyResolved.MemberRef.Value, empty.MemberRef.Value)
                && !alreadyResolved.ResolvedMemberParams.IsPresent, "generic explicit-null return presence short-circuit changed");
            var task = CoreOwner(references, "System.Threading.Tasks.Task`1", [text]);
            var taskAwaiter = BindDeclaredParameterlessInstance(references, task, "GetAwaiter", new BirLocal { Binding = new BirLocalBinding() });
            var awaiterLink = taskAwaiter.MemberRef.Value;
            // The next phase has no reference catalog here: it must consume the selected MethodDef and dispatch.
            ResolveNativeCallsSource(localTypes, null, taskAwaiter);
            Need(ReferenceEquals(awaiterLink, taskAwaiter.MemberRef.Value) && taskAwaiter.Dispatch.Value == "call"
                && taskAwaiter.ResolvedMemberReturn.Value is TypeNode.Fqn { Args: [TypeNode.Tv { Scope: "type", I: 0 }] }
                && taskAwaiter.Ret.Value is TypeNode.Fqn { Args: [var result] } && result == text,
                "compiler-authored parameterless call did not retain its full plan and close the selected return");
            Refused(() => ResolveNativeCallsSource(localTypes, references, new BirGenericStatic { ResolvedMemberReturn = OptionalField<TypeNode>.Null }),
                "declared-return stamp without its resolved memberRef");
            // A descriptor without a selected declaration fails; no tier searches
            // its owner by name, arity or parameter applicability.
            Refused(() => ResolveNativeCallsSource(localTypes, references, new BirGenericStatic { Type = new TypeNode.Fqn("System.Array"), Method = "Empty",
                TypeArgs = new TypeNode[] { text }, Args = Array.Empty<IBirExpression>(), ResolvedMemberParams = Array.Empty<TypeNode>() }),
                "carries no selected native method");
            Refused(() => ResolveNativeCallsSource(localTypes, references, new BirNativeStatic { Type = text, Method = "Concat",
                Args = new IBirExpression[] { new BirLocal { Binding = new BirLocalBinding(), Sty = obj }, new BirLocal { Binding = new BirLocalBinding(), Sty = obj } },
                ArgTypes = new TypeNode[] { obj, obj }, ResolvedMemberParams = new TypeNode[] { obj, obj }, Ret = text }),
                "carries no selected native method");
            Refused(() => ResolveNativeCallsSource(localTypes, references, new BirNew { Type = builder.Type,
                Args = new IBirExpression[] { new BirLocal { Binding = new BirLocalBinding(), Sty = integer } },
                ArgTypes = new TypeNode[] { integer }, MemberSignature = new TypeNode[] { integer } }),
                "carries no selected constructor");
            Refused(() => ResolveNativeCallsSource(localTypes, references, new BirConstrainedCall { Target = BirConstrainedTarget.Lowered(item.Iface), Method = "get_Item" }), "requires an 'args' array");
            Refused(() => ResolveNativeCallsSource(localTypes, references, new BirNew { Type = builder.Type,
                Args = new IBirExpression[] { new BirLocal { Binding = new BirLocalBinding(), Sty = integer } },
                ArgTypes = new TypeNode[] { integer }, MemberSignature = new TypeNode[] { integer },
                ConstructorDeclarationId = "missing-current-selected-constructor" }), "selects 0 runtime declarations");
        }
        Console.WriteLine("[source native calls] constructors, exact open declarations, dispatch roots, protected/array/delegate roles and owning operands: OK");
    }

    public static class NullableOperandProbe
    {
        public static int Select(int value) => value;
        public static int Select(int? value) => value ?? 0;
    }

    static void AuthoredNullableSignatureSelectsValueOverload()
    {
        var probe = typeof(NullableOperandProbe);
        var core = typeof(object).Assembly.Location;
        var facade = Path.Combine(Path.GetDirectoryName(core)!, "System.Runtime.dll");
        using var refs = ReferenceMetadataIndex.Build(new[] { core, facade, probe.Assembly.Location });
        var owner = new TypeNode.Fqn(probe.FullName) { Assembly = probe.Assembly.GetName().Name };
        var intType = new TypeNode.Fqn("System.Int32");
        var nullableInt = new TypeNode.Nullable(intType);
        foreach (var type in new TypeNode[] { intType, nullableInt })
        {
            var expected = probe.GetMethod(nameof(NullableOperandProbe.Select),
                new[] { type == nullableInt ? typeof(int?) : typeof(int) })!;
            var key = refs.NativeMethodKeyOf(expected);
            BirNativeStatic Call() => new() { Type = owner, Method = expected.Name, ArgTypes = new[] { type } };
            if (Authored(refs, Call()).NativeMethodKey.OrDefault() != key
                || Bound(refs, Call()).NativeMethodKey.OrDefault() != key)
                throw new InvalidOperationException("Compiler-authored selection changed a nullable value parameter");
        }
    }

    public sealed class AliasConstructorProbe
    {
        public AliasConstructorProbe(List<string> items) { }
    }

    static void AliasFactoryUsesCurrentArgumentFrame()
    {
        const string alias = "probe.AliasList";
        var frame = new NullableRepresentationFrame(1, [0], [1, 0]);
        var metadata = new ReferenceDotKtMetadata().Declare(alias, arity: 2, kotlin: true,
            alias: "System.Collections.Generic.List", frame: frame);
        metadata.AliasesByTypeDef[alias] = new("System.Collections.Generic.List", "System.Collections");
        var probe = typeof(AliasConstructorProbe);
        var core = typeof(object).Assembly.Location;
        var framework = Path.GetDirectoryName(core)!;
        using var refs = ReferenceMetadataIndex.DefaultDemandTestIndex(metadata, [
            core, Path.Combine(framework, "System.Runtime.dll"), Path.Combine(framework, "System.Collections.dll"), probe.Assembly.Location,
        ]).AsFixtureCompileStdlib("default-demand");
        var expected = refs.NativeConstructorKeyOf(probe.GetConstructors().Single());
        var owner = new TypeNode.Fqn(probe.FullName) { Assembly = probe.Assembly.GetName().Name };
        var text = new TypeNode.Fqn("System.String");
        var arguments = frame.Close([text], type => type, _ => new TypeNode.Fqn("System.Object"));
        if (AliasConstructorKey(refs, owner, [new TypeNode.Fqn(alias, arguments)], currentFrames: true) != expected
            || AliasConstructorKey(refs, owner, [new TypeNode.Fqn(alias, [text])]) != expected)
            throw new InvalidOperationException("Alias constructors changed the selected declaration across application frames");
    }

    static void ImportedFunctionParametersAreMarked()
    {
        TypeNode value = new TypeNode.Fqn("System.Object");
        var function = new TypeNode.Fn(false, value, [value]);
        var identity = new TypeNode.Fqn("System.Func", [new TypeNode.Fqn("System.Int32"), new TypeNode.Fqn("System.Int32")]);
        foreach (TypeNode slot in new TypeNode[] { function, new TypeNode.Nullable(function), new TypeNode.Mod(false, identity, function),
            new TypeNode.Mod(false, identity, new TypeNode.Nullable(function)) })
        {
            var call = new BirCallInstance();
            MarkFunctionParameters(call, [value, slot]);
            if (call.SelectedFunctionParameters is not [null, { } selected] || selected != function)
                throw new InvalidOperationException("An imported function parameter lost its function type: " + slot);
        }
        var plain = new BirCallInstance();
        MarkFunctionParameters(plain, [value]);
        if (plain.SelectedFunctionParameters != null)
            throw new InvalidOperationException("A parameter without a function type was marked as a function");
    }

    static void QuotedGetterRetainsSelectedDeclaration()
    {
        var core = typeof(Version).Assembly.Location;
        using var refs = ReferenceMetadataIndex.Build([core, typeof(System.Linq.Expressions.Expression).Assembly.Location,
            Path.Combine(Path.GetDirectoryName(core)!, "System.Runtime.dll")]);
        using var pe = new PEReader(File.OpenRead(core));
        var getter = typeof(Version).GetProperty(nameof(Version.Major))!.GetMethod!;
        var key = RawSignatureTypeProvider<object>.MethodKey(pe.GetMetadataReader(),
            (MethodDefinitionHandle)MetadataTokens.Handle(getter.MetadataToken));
        TypeNode input = new TypeNode.Fqn("System.Version");
        TypeNode result = new TypeNode.Fqn("System.Int32");
        var quote = new BirExpressionQuote {
            Input = input, Result = result, ParameterName = "version", Captures = Array.Empty<BirQuoteCapture>(),
            Type = new TypeNode.Fqn("System.Linq.Expressions.Expression", [new TypeNode.Fqn("System.Func", [input, result])]),
            Tree = new BirQuotedOperation { Type = result, Call = new BirQuotedCall {
                Owner = input, Name = nameof(Version.Minor), MethodKey = key, Property = true,
                Arguments = Array.Empty<BirQuotedOperation>(), MethodTypeArgs = Array.Empty<TypeNode>(),
                Receiver = new BirQuotedOperation { Type = input, Parameter = true },
            } },
        };
        var lowered = new ExpressionQuoteBinder(refs, new HashSet<string>(), []).Lower(quote);
        var members = new List<string>();
        lowered.Visit(node => { if (node is BirConstructedMethodInfo method) members.Add(method.MemberRef.Value.Name); });
        if (members is not ["get_Major"])
            throw new InvalidOperationException("Quoted getter was rebound using its presentation name");
        var expression = refs.PlatformTypeNode("System.Linq.Expressions.Expression");
        var parameter = refs.PlatformTypeNode("System.Linq.Expressions.ParameterExpression");
        if (lowered.Stmts.Value.Single() is not BirVariable local || local.Type.Value != parameter
            || local.Init.Value is not BirNativeStatic factory || factory.Type.Value != expression
            || factory.Ret.Value != parameter
            || lowered.Result.Value is not BirGenericStatic lambda || lambda.Type.Value != expression
            || lambda.Args.Value[^1] is not BirNewArray parameters || parameters.Elem.Value != parameter
            || parameters.Elems.Value is not [BirLocal read] || read.Binding != local.Binding)
            throw new InvalidOperationException("Quoted expression factory operands lost their selected framework scope");
    }
}
