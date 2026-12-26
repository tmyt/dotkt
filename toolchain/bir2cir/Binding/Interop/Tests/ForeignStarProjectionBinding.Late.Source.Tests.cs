using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using DotKt.Toolchain;

static partial class ForeignStarProjectionBinding
{
    internal static void SelfTestLateSource()
    {
        static void Need(bool condition, string message)
        { if (!condition) throw new InvalidOperationException("Owning foreign late binding: " + message); }
        var refs = ReferenceMetadataIndex.Build(new[] {
            typeof(object).Assembly.Location, typeof(Enumerable).Assembly.Location,
            Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location), "System.Runtime.dll"),
        });
        BeginBinding(null, resetUsage: true);
        ContinueWithProjection((type, _) => type, type => type);
        var projectedList = new TypeNode.Fqn("System.Collections.Generic.IList`1", new TypeNode[] { new TypeNode.Star() });
        var projectedAccessors = new List<(BirExpressionStatement Statement, MemberRefNode Reference)>();
        foreach (var access in new[] { "get", "set" })
        {
            // The selected CLR setter descriptor retains its declaring T slot;
            // a star-projected value is not permission to write arbitrary Any?.
            var signature = access == "get" ? new[] { Int } : new TypeNode[] { Int, new TypeNode.Tv("type", 0) };
            var item = typeof(IList<>).GetProperty("Item")!;
            var method = (access == "get" ? item.GetMethod : item.SetMethod)!;
            using var metadata = new PEReader(File.OpenRead(method.Module.FullyQualifiedName));
            var key = RawSignatureTypeProvider<object>.MethodKey(metadata.GetMetadataReader(),
                (MethodDefinitionHandle)MetadataTokens.Handle(method.MetadataToken));
            var propertyReceiver = new BirLocal { Binding = new BirLocalBinding(), Sty = projectedList };
            var property = new BirConstrainedCall { Target = BirConstrainedTarget.Native(projectedList, key), Method = "Item", Prop = access, Ret = access == "get" ? AnyN : new TypeNode.Fqn("kotlin.Unit"),
                Recv = propertyReceiver, Sig = signature, Args = signature.Select((type, index) =>
                    (IBirExpression)new BirLocal { Binding = new BirLocalBinding(), Sty = type }).ToArray() };
            projectedAccessors.Add((SourceStatement(property), RuntimeMethodDefinitions.SelectExternal(method, refs).MemberRef.Value));
            Need(refs.TryBindSelectedForeignStarMethod(projectedList, "projectedItem", access, 0, signature,
                    out _, out _, out _, out var boundAccessor, nativeKey: key)
                && boundAccessor.MetadataToken == method.MetadataToken,
                "a foreign property display name displaced the selected accessor");
        }
        RequireRuntimeFallback();
        var ingredients = new HashSet<BirClosureDefinition>(ReferenceEqualityComparer.Instance);
        {
            // The alias mapping selects ICollection<T>.Count, but the
            // projected receiver is not known to implement ICollection<string>.
            var mappedOwner = ClrMemberResolution.CoreOwner(refs, "System.Collections.Generic.ICollection`1", [String]);
            var projectedReceiver = mappedOwner with { Args = [new TypeNode.Star()] };
            var property = new BirPropertyGet { Type = mappedOwner, Name = "Count", Ret = Int, Static = false,
                Recv = new BirLocal { Binding = new BirLocalBinding(), Sty = projectedReceiver } };
            ClrMemberResolution.SelectProjectedStorage(refs, property);
            var countAccessor = refs.ResolveSelectedType(mappedOwner).GetProperty("Count")!.GetMethod!;
            var expected = RuntimeMethodDefinitions.SelectExternal(countAccessor, refs).MemberRef.Value;
            property.Name = "diagnostic-only";
            var codec = ExecutableBirCodec.Codec;
            var roundTrip = (BirPropertyGet)ExecutableBirCodec.ReadExpression(codec, ExecutableBirCodec.EncodeExpression(codec, property));
            DeclarationSelectionCustody.Admit(roundTrip, "mapped property payload");
            var tokens = new List<BirGraphValue>();
            ((BirGraphValue)RewriteSourceCall(roundTrip, refs, ingredients)).Visit(node => {
                if (node is BirMethodDefinition or BirConstructedMethodInfo) tokens.Add(node);
            });
            Need(tokens.Single() is BirMethodDefinition accessorDefinition && accessorDefinition.MemberRef.Value.Equals(expected),
                "mapping changed the selected accessor or treated its preferred view as a proven CLR construction");
            try
            {
                RewriteSourceCall(roundTrip with { Name = "Count", SelectedStorage = default }, refs, ingredients);
                throw new InvalidOperationException("A projected property was accepted without its selected accessor");
            }
            catch (InvalidOperationException error) when (error.Message.Contains("no selected storage declaration")) { }
        }
        var listProjection = new TypeNode.Fqn("System.Collections.Generic.List`1", [new TypeNode.Star()]);
        var enumerator = typeof(IEnumerable<>).GetMethod("GetEnumerator")!;
        using (var metadata = new PEReader(File.OpenRead(enumerator.Module.FullyQualifiedName)))
        {
            // List<T> declares a public GetEnumerator of its own. The
            // selected interface slot has the same argument descriptor.
            var key = RawSignatureTypeProvider<object>.MethodKey(metadata.GetMetadataReader(),
                (MethodDefinitionHandle)MetadataTokens.Handle(enumerator.MetadataToken));
            var interfaceOwner = new TypeNode.Fqn(enumerator.DeclaringType!.FullName!, [String]);
            var openType = refs.ResolveForeignProjectionType(interfaceOwner);
            var declaration = openType.GetMethod(enumerator.Name)!;
            var exactReference = ClrMemberReferences.MemberRefOf(refs, null, declaration, MemberRefNode.Kinds.Method,
                openType, interfaceOwner.Args);
            var expected = RuntimeMethodDefinitions.SelectExternal(exactReference, refs).MemberRef.Value;
            var call = new BirNativeInstance { Type = listProjection, Method = enumerator.Name,
                Recv = new BirLocal { Binding = new BirLocalBinding(), Sty = listProjection }, Args = Array.Empty<IBirExpression>(),
                Sig = Array.Empty<TypeNode>(), Ret = AnyN };
            foreach (var selectedCall in new[] { call with { NativeMethodKey = key },
                call with { MemberRef = BirMemberReference.FromPhysical(exactReference) } })
            {
                var projected = (BirGraphValue)RewriteSourceCall(selectedCall, refs, ingredients);
                var operands = new List<BirGraphValue>();
                projected.Visit(node => { if (node is BirMethodDefinition or BirConstructedMethodInfo) operands.Add(node); });
                Need(selectedCall.MemberRef.HasValue
                    ? operands.Single() is BirConstructedMethodInfo token && token.MemberRef.Value.Equals(exactReference)
                    : operands.Single() is BirMethodDefinition definitionToken && definitionToken.MemberRef.Value.Equals(expected),
                    "star dispatch lost the interface MethodDef or the selected declaring application");
            }
        }
        using (var trusted = ReferenceMetadataIndex.ReferencedSourceTestIndex(out var propertyId))
            Need(SelectForeignMember(projectedList, "element", "get", 0, new[] { Int }, trusted,
                    declarationId: propertyId) is ForeignMethod { Method.Name: "get_Item" },
                "a star-projected call did not use its selected Kotlin declaration ID");
        var delegateParameter = new BirParameter { Name = "foreignDelegate", Type = AnyN };
        var delegateValue = new BirLocal { Binding = delegateParameter.Binding };
        var adapter = SourceDelegateAdapter(delegateValue,
            new TypeNode.Fn(false, String, new TypeNode[] { new TypeNode.Tv("method", 0) }), ingredients);
        var receiver = new BirCallStatic {
            Target = BirStaticTarget.Lowered(new TypeNode.Fqn("probe.Calls")),
            Method = "receiver",
            Ret = AnyN, Args = Array.Empty<IBirExpression>() };
        var preferred = new TypeNode.Fqn("System.Collections.Generic.ICollection", new[] { String });
        var count = new BirCallStatic {
            Target = BirStaticTarget.Lowered(new TypeNode.Fqn(RuntimeOwner)),
            Method = "projectedViewCountErased",
            Args = new IBirExpression[] { receiver, SourceClassRef(preferred), SourceInteger(5) },
            Sig = new[] { AnyN, new TypeNode.Nullable(refs.PlatformTypeNode("System.Type")), Int }, Ret = Int };
        const string countId = "selected-count";
        var insert = ProjectedCollectionSlot.Insert;
        var helpers = new SourceHelperBinder(new[] { new BirFileDeclaration { FileClass = RuntimeOwner,
            Methods = new[] { new BirFunctionDeclaration { Name = count.Method.Value, Static = true, DeclarationId = countId,
                Params = ProjectedCollectionSlot.Count.Signature().Select(type => new BirParameter { Type = type }).ToArray(), Ret = Int } },
        }, new BirFileDeclaration { FileClass = insert.Owner, Methods = new[] {
            new BirFunctionDeclaration { Static = true, Name = insert.Helper, DeclarationId = "insert",
                TypeParams = new[] { new BirTypeParameter { Name = "T" } },
                Params = insert.Signature().Select(type => new BirParameter { Type = type }).ToArray() },
        } } }, references: null);
        Need(helpers.SelectedCollectionSlot(count with { Target = BirStaticTarget.Kotlin("insert",
            owner: new TypeNode.Fqn(insert.Owner)), Method = ProjectedCollectionSlot.Set.Helper }) == insert,
            "a mutation spelling replaced the selected List operation");
        Need(RewriteSourceStaticHelper(count, refs, helpers) == null
            && RewriteSourceStaticHelper(count with { Target = count.Target.WithDeclarationId("another-declaration") }, refs, helpers) == null,
            "a name and invariant view manufactured a new Count selection without the actual compiler helper");
        count.Target = count.Target.WithDeclarationId(countId);
        count.Method = "relocated";
        var statement = SourceStatement(count);
        var file = new BirFileDeclaration { Methods = new[] { new BirFunctionDeclaration {
            Name = "calls", Body = projectedAccessors.Select(entry => (IBirStatement)entry.Statement).Prepend(statement).ToArray(),
        } }, Types = Array.Empty<IBirTypeDeclaration>() };
        var callbacks = new List<string>();
        var before = _nextDelegateAdapter;
        var reports = ApplyLate(new[] { file }, new Dictionary<string, string>(), refs, helpers,
            (actual, types) => { Need(ReferenceEquals(actual, file) && types.Count == 0, "ordinary count unexpectedly created a declaration"); callbacks.Add("admit"); },
            types => { Need(types.Count == 0, "ordinary count projected an unrelated class"); callbacks.Add("project"); });
        Need(callbacks.SequenceEqual(new[] { "admit", "project" }) && reports.Count == 1
            && ReferenceEquals(reports[0].File, file) && reports[0].AppendedTypes.Count == 0
            && UsedRuntimeFallback && _bindProjectedHelpers && _nextDelegateAdapter == before,
            "late entry changed initial usage/adapter state or attachment/admission/projection ordering");
        Need(statement.Expr.Value is BirValueBlock block && block.Stmts.Value[0] is BirVariable actualReceiver
            && ReferenceEquals(actualReceiver.Init.Value, receiver)
            && block.Result.Value is BirConditional { Else.Value: BirCallStatic fallback }
            && ReferenceEquals(fallback, count) && fallback.Args.Value[0] is BirLocal receiverRead
            && receiverRead.Binding == actualReceiver.Binding,
            "late count did not move its actual receiver once or retain the original helper as its fallback");
        foreach (var (projected, expected) in projectedAccessors)
        {
            var tokens = new List<MemberRefNode>();
            ((BirGraphValue)projected.Expr.Value).Visit(node => {
                if (node is BirMethodDefinition definition) tokens.Add(definition.MemberRef.Value);
            });
            Need(tokens.Count == 1 && tokens[0].Equals(expected),
                "late constrained property lost the selected CLR MethodDef or its declaring view");
        }

        // Projected alias invocation consumes the already selected helper, not its source call signature.
        MemberRefNode StaticHelper(string owner, string name) => RuntimeMethodDefinitions.SelectExternal(
            refs.PlatformDefinition(owner).GetMethods(BindingFlags.Public | BindingFlags.Static).Single(
                method => method.Name == name && method.IsGenericMethodDefinition && method.GetParameters().Length == 1), refs).MemberRef.Value;
        var helperReceiver = new BirLocal { Binding = new BirLocalBinding() };
        var declarationSignature = new TypeNode[] { new TypeNode.Fqn("System.Collections.Generic.IEnumerable",
            new TypeNode[] { new TypeNode.Tv("method", 0) }) };
        var selected = StaticHelper("System.Linq.Enumerable", "Count");
        var helper = new BirCallStatic {
            Target = BirStaticTarget.Lowered(new TypeNode.Fqn("System.Linq.Enumerable")).Bound(BirMemberReference.FromPhysical(selected)),
            Method = "Count",
            ProjectedHelperReceiver = 0, TypeArgs = new TypeNode[] { String }, Sig = declarationSignature,
            Ret = Int, Args = new IBirExpression[] { helperReceiver } };
        var rewritten = RewriteSourceStaticHelper(helper, refs);
        Need(rewritten is BirCast { E.Value: BirCallStatic invocation } && invocation.Method.Value == "starProjectionInvokeStaticHelper"
            && invocation.Args.Value[0] is BirMethodDefinition definition && definition.MemberRef.Value.Equals(selected)
            && invocation.Args.Value[2] is BirConstant { Value.Value: BirLiteral.IntegerLiteral { Value: 0 } }
            && invocation.Args.Value[3] is BirNewArray values && ReferenceEquals(values.Elems.Value.Single(), helperReceiver),
            "projected static helper lost its selected definition/receiver index or original argument ownership");

        var selectedReverse = StaticHelper("System.Array", "Reverse");
        var reverse = new BirCallStatic {
            Target = BirStaticTarget.Lowered(new TypeNode.Fqn("System.Array")).Bound(BirMemberReference.FromPhysical(selectedReverse)),
            Method = "Reverse",
            ProjectedHelperReceiver = 0, TypeArgs = new TypeNode[] { String },
            Sig = new TypeNode[] { new TypeNode.Array(new TypeNode.Tv("method", 0)) },
            Ret = new TypeNode.Fqn("kotlin.Unit"), Args = new IBirExpression[] { helperReceiver },
        };
        Need(RewriteSourceStaticHelper(reverse, refs) is BirCallStatic unitHelper
            && unitHelper.Method.Value == "starProjectionInvokeStaticHelperUnit",
            "a native void projected helper must retain the Kotlin Unit return path");
        CheckScopedProjectedOverloads(Need);

        // Exercise the SAME materialization handoff with genuine authored
        // delegate ingredients. Admission must see attachment before projection.
        var holder = SourceStatement(adapter);
        var owner = new BirFunctionDeclaration { Name = "adapt", TypeParams = new[] { new BirTypeParameter { Name = "T" } },
            Params = new[] { delegateParameter },
            Body = new IBirStatement[] { holder } };
        var adapterFile = new BirFileDeclaration { Methods = new[] { owner }, Types = Array.Empty<IBirTypeDeclaration>() };
        IReadOnlyList<BirClassDefinition> admitted = null;
        var materialized = MaterializeSourceAdapters(adapterFile, ingredients, refs,
            (actualFile, types) => {
                Need(ReferenceEquals(actualFile, adapterFile) && types.Count == 1
                    && actualFile.Types.Value.Contains(types[0], ReferenceEqualityComparer.Instance),
                    "admission received a detached/reconstructed declaration");
                admitted = types;
            }, types => Need(ReferenceEquals(types, admitted) && ReferenceEquals(types.Single(), adapterFile.Types.Value.Single()),
                "projection preceded exact-identity admission or re-collected its work"));
        Need(materialized.AppendedTypes.Count == 1 && ReferenceEquals(materialized.AppendedTypes, admitted)
            && ReferenceEquals(holder.Expr.Value, adapter) && !adapter.SynthClass.IsPresent
            && ReferenceEquals(adapter.Captures.Value.Single(), delegateValue),
            "late adapter handoff replaced its original capture or lost its attached declaration");
        BeginBinding(null, resetUsage: true);
        Console.WriteLine("[owning foreign late binding] self-test OK (continued counters, exact Count/static selection, receiver move and attached adapter admission-before-projection)");
    }

    static void CheckScopedProjectedOverloads(Action<bool, string> need)
    {
        var dir = Directory.CreateTempSubdirectory("dotkt-projected-helper-scope-");
        try
        {
            var core = typeof(object).Assembly;
            string Save(string name, Action<ModuleBuilder> build)
            {
                var assembly = new PersistedAssemblyBuilder(new AssemblyName(name), core);
                build(assembly.DefineDynamicModule(name));
                var path = Path.Combine(dir.FullName, name + ".dll");
                assembly.Save(path);
                return path;
            }
            const string payload = "Shared.Payload", left = "HelperLeft", right = "HelperRight", helpers = "ProjectedHelpers";
            const string viewName = "Shared.IView`1", nestedName = "Shared.Nested`1", receiverName = "Shared.Receiver`1";
            const string dualName = "Shared.DualReceiver`1";
            (string Path, Type View, Type Nested) Shapes(string name)
            {
                Type view = null, nested = null;
                var file = Save(name, module => {
                    module.DefineType(payload, TypeAttributes.Public).CreateType();
                    var owner = module.DefineType(viewName, TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract);
                    var slot = owner.DefineGenericParameters("T")[0];
                    owner.DefineMethod("Read", MethodAttributes.Public | MethodAttributes.Abstract | MethodAttributes.Virtual,
                        typeof(object), System.Type.EmptyTypes);
                    owner.DefineMethod("ReadSlot", MethodAttributes.Public | MethodAttributes.Abstract | MethodAttributes.Virtual,
                        slot, System.Type.EmptyTypes);
                    view = owner.CreateType();
                    var argument = module.DefineType(nestedName, TypeAttributes.Public);
                    argument.DefineGenericParameters("T");
                    argument.DefineField("Value", typeof(int), FieldAttributes.Public);
                    nested = argument.CreateType();
                });
                return (file, view, nested);
            }
            var a = Shapes(left);
            var b = Shapes(right);
            var first = a.Path;
            var second = b.Path;
            using var scope = new MetadataLoadContext(new PathAssemblyResolver([core.Location, first, second]), core.GetName().Name);
            var helperPath = Save(helpers, module => {
                var declaring = module.DefineType(helpers, TypeAttributes.Public);
                foreach (var path in new[] { first, second })
                {
                    var method = declaring.DefineMethod("Visit", MethodAttributes.Public | MethodAttributes.Static);
                    var parameter = method.DefineGenericParameters("T")[0];
                    method.SetSignature(typeof(int), null, null,
                        [parameter, scope.LoadFromAssemblyPath(path).GetType(payload, throwOnError: true)], null, null);
                    var il = method.GetILGenerator();
                    il.Emit(OpCodes.Ldc_I4_0);
                    il.Emit(OpCodes.Ret);
                }
                declaring.CreateType();
                var receiver = module.DefineType(receiverName, TypeAttributes.Public | TypeAttributes.Abstract);
                var element = receiver.DefineGenericParameters("T")[0];
                receiver.SetParent(b.Nested.MakeGenericType(element));
                receiver.AddInterfaceImplementation(b.View.MakeGenericType(b.Nested.MakeGenericType(element)));
                var value = receiver.DefineProperty("Value", PropertyAttributes.None, typeof(int), System.Type.EmptyTypes);
                const MethodAttributes accessor = MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.HideBySig;
                var get = receiver.DefineMethod("get_Value", accessor, typeof(int), System.Type.EmptyTypes);
                get.GetILGenerator().Emit(OpCodes.Ldc_I4_0);
                get.GetILGenerator().Emit(OpCodes.Ret);
                value.SetGetMethod(get);
                var set = receiver.DefineMethod("set_Value", accessor, typeof(void), [typeof(int)]);
                set.GetILGenerator().Emit(OpCodes.Ret);
                value.SetSetMethod(set);
                receiver.CreateType();
                var dual = module.DefineType(dualName, TypeAttributes.Public | TypeAttributes.Abstract);
                dual.DefineGenericParameters("T");
                dual.AddInterfaceImplementation(b.View.MakeGenericType(typeof(string)));
                dual.AddInterfaceImplementation(b.View.MakeGenericType(typeof(int)));
                dual.CreateType();
            });
            using var refs = ReferenceMetadataIndex.Build([core.Location, first, second, helperPath]);
            BirCallStatic Call(TypeNode argument, MemberRefNode selectedDefinition) => new() {
                Target = BirStaticTarget.Lowered(new TypeNode.Fqn(helpers) { Assembly = helpers }).Bound(BirMemberReference.FromPhysical(selectedDefinition)),
                Method = "Visit",
                TypeArgs = new TypeNode[] { String }, ProjectedHelperReceiver = 0, Ret = Int,
                Sig = new TypeNode[] { new TypeNode.Tv("method", 0), argument },
                Args = new IBirExpression[] { new BirLocal { Binding = new BirLocalBinding() }, new BirLocal { Binding = new BirLocalBinding() } },
            };
            var declarations = refs.ResolveRefTypeIn(helpers, helpers).GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Where(method => method.Name == "Visit").ToDictionary(method => method.GetParameters()[1].ParameterType.Assembly.GetName().Name);
            foreach (var declaringScope in new[] { right, left })
            {
                var selectedDefinition = RuntimeMethodDefinitions.SelectExternal(declarations[declaringScope], refs).MemberRef.Value;
                // A valid same-name signature from the other assembly must not replace the selected MethodDef.
                var otherScope = declaringScope == left ? right : left;
                var call = Call(new TypeNode.Fqn(payload) { Assembly = otherScope }, selectedDefinition);
                need(RewriteSourceStaticHelper(call, refs) is BirCast { E.Value: BirCallStatic projected }
                    && projected.Args.Value[0] is BirMethodDefinition definition
                    && definition.MemberRef.Value.Equals(selectedDefinition)
                    && definition.MemberRef.Value.ParameterTypes[1] is TypeNode.Fqn { Assembly: { } assembly }
                    && assembly == declaringScope, "projected helper discarded its selected scoped declaration");
            }
            var missingSelection = Call(new TypeNode.Fqn(payload) { Assembly = left },
                RuntimeMethodDefinitions.SelectExternal(declarations[left], refs).MemberRef.Value);
            missingSelection.Target = BirStaticTarget.Lowered(missingSelection.Owner);
            var rejected = false;
            try { RewriteSourceStaticHelper(missingSelection, refs); }
            catch (InvalidOperationException error) when (error.Message.Contains("no selected MethodDef")) { rejected = true; }
            need(rejected, "a projected helper was accepted without its selected MethodDef");
            var receiverOwner = new TypeNode.Fqn(receiverName, [new TypeNode.Star()]) { Assembly = helpers };
            var viewDefinition = refs.ResolveSelectedType(new TypeNode.Fqn(viewName) { Assembly = right });
            var viewMethod = viewDefinition.GetMethod("Read")!;
            var inherited = SelectForeignMember(receiverOwner, "Read", null, 0, [], refs, nativeKey: refs.NativeMethodKeyOf(viewMethod));
            var hint = ClosedViewHintType(receiverOwner with { Args = [String] }, receiverOwner, inherited.DeclaringView, refs);
            need(hint is TypeNode.Fqn {
                    Assembly: right, Args: [TypeNode.Fqn { Assembly: right, Args: [var preferred] }],
                } && preferred == String,
                "the preferred inherited projection lost the selected interface or nested argument TypeDef's scope");
            need(ExactMutableViewDispatch.CloseDeclaring((TypeNode.Fqn)inherited.DeclaringView, [String]) == hint,
                "direct and reflective dispatch constructed different physical views of one selected declaration");
            var dualOwner = new TypeNode.Fqn(dualName, [new TypeNode.Star()]) { Assembly = helpers };
            foreach (var argument in new TypeNode[] { new TypeNode.Fqn("System.String"), new TypeNode.Fqn("System.Int32") })
            {
                var applied = ClrMemberReferences.MemberRefOf(refs, null, viewMethod, MemberRefNode.Kinds.Method,
                    viewDefinition, [argument]);
                var projected = (BirGraphValue)RewriteSourceCall(new BirNativeInstance {
                    Type = dualOwner, Method = viewMethod.Name, Recv = new BirLocal { Binding = new BirLocalBinding(), Sty = dualOwner },
                    Args = Array.Empty<IBirExpression>(), Sig = Array.Empty<TypeNode>(),
                    MemberRef = BirMemberReference.FromPhysical(applied), Ret = AnyN,
                }, refs, new HashSet<BirClosureDefinition>());
                var tokens = new List<BirConstructedMethodInfo>();
                projected.Visit(node => { if (node is BirConstructedMethodInfo token) tokens.Add(token); });
                need(tokens.Single().MemberRef.Value.Equals(applied),
                    "two implementations of the same interface MethodDef lost the selected TypeSpec");
            }
            var callerVariable = new TypeNode.Tv("type", 0);
            var selectedSlot = ClrMemberReferences.MemberRefOf(refs, null, viewDefinition.GetMethod("ReadSlot"),
                MemberRefNode.Kinds.Method, viewDefinition, [callerVariable]);
            var projectedSlot = RewriteSourceCall(new BirNativeInstance {
                Type = dualOwner, Method = "ReadSlot", Recv = new BirLocal { Binding = new BirLocalBinding(), Sty = dualOwner },
                Args = Array.Empty<IBirExpression>(), Sig = Array.Empty<TypeNode>(),
                MemberRef = BirMemberReference.FromPhysical(selectedSlot), Ret = AnyN,
            }, refs, new HashSet<BirClosureDefinition>());
            need(projectedSlot is BirCast { Type.Value: TypeNode.Tv { Scope: "type", I: 0 } },
                "the selected interface argument was substituted again in the projected receiver frame");
            var fieldOwner = new TypeNode.Fqn(nestedName, [String]) { Assembly = right };
            var fieldType = refs.ResolveSelectedType(fieldOwner);
            var field = fieldType.GetField("Value", BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)!;
            var fieldRef = BirMemberReference.FromPhysical(ClrMemberReferences.FieldRefOf(refs, null, field, fieldType, fieldOwner.Args));
            var target = new BirLocal { Binding = new BirLocalBinding(), Sty = receiverOwner };
            foreach (var operation in new BirGraphValue[] {
                new BirPropertyGet { Type = receiverOwner, Name = "Value", Member = "field", MemberRef = fieldRef, Recv = target, Ret = Int },
                new BirPropertySet { Type = receiverOwner, Name = "Value", Member = "field", MemberRef = fieldRef, Recv = target,
                    Value = SourceConstant(Int, new BirLiteral.IntegerLiteral(17)) },
            })
            {
                var result = (BirGraphValue)RewriteSourceCall(operation, refs, new HashSet<BirClosureDefinition>());
                var expected = operation is BirPropertyGet ? "starProjectionGetField" : "starProjectionSetField";
                var calls = new List<BirCallStatic>();
                result.Visit(node => { if (node is BirCallStatic runtime) calls.Add(runtime); });
                var call = calls.Single();
                need(call.Method.Value == expected,
                    "a nearer property accessor replaced an already selected projected field: " + call.Method.Value);
                need(call.Args.Value[1] is BirFieldInfo { FieldType.Value: TypeNode.Fqn { Name: "System.Int32" } } token
                    && token.MemberRef.Value.Equals(TypedCirProjection.ProjectMemberReference(fieldRef)),
                    "projected field dispatch did not carry the selected FieldDef and its declaring application");
            }
        }
        finally { dir.Delete(recursive: true); }
    }
}
