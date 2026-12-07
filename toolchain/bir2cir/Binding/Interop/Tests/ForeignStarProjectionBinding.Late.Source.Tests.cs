using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using System.Reflection;
using System.Reflection.Emit;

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
        BeginBinding(null, new(), resetUsage: true);
        ContinueWithProjection((type, _) => type, type => type);
        var projectedList = new TypeNode.Fqn("System.Collections.Generic.IList`1", new TypeNode[] { new TypeNode.Star() });
        foreach (var access in new[] { "get", "set" })
        {
            // The selected CLR setter descriptor retains its declaring T slot;
            // a star-projected value is not permission to write arbitrary Any?.
            var signature = access == "get" ? new[] { Int } : new TypeNode[] { Int, new TypeNode.Tv("type", 0) };
            var propertyReceiver = new BirLocal { Name = "list", Sty = projectedList };
            var property = new BirConstrainedCall { Iface = projectedList, Method = "Item", Prop = access,
                Recv = propertyReceiver, Sig = signature, Args = signature.Select((type, index) =>
                    (IBirExpression)new BirLocal { Name = "argument" + index, Sty = type }).ToArray() };
            var input = ReadSourceCall(property);
            Need(input.Property == access && ReferenceEquals(input.Receiver, propertyReceiver)
                && ReferenceEquals(input.Signature, signature), "constrained property lost its accessor role or original operands");
            var selectedAccessor = SelectForeignMember(projectedList, input.Name, input.Property, input.Kind, 0, signature, refs);
            Need(selectedAccessor is ForeignMethod { Method.IsSpecialName: true } accessor && accessor.Method.Name == access + "_Item",
                "constrained property did not select the actual CLR accessor");
        }
        RequireRuntimeFallback();
        var ingredients = new HashSet<BirClosureDefinition>(ReferenceEqualityComparer.Instance);
        var delegateValue = new BirLocal { Name = "foreignDelegate" };
        var adapter = SourceDelegateAdapter(delegateValue,
            new TypeNode.Fn(false, String, new TypeNode[] { new TypeNode.Tv("method", 0) }), ingredients);
        var receiver = new BirCallStatic { Owner = new TypeNode.Fqn("probe.Calls"), Method = "receiver",
            Ret = AnyN, Args = Array.Empty<IBirExpression>() };
        var preferred = new TypeNode.Fqn("System.Collections.Generic.ICollection", new[] { String });
        var count = new BirCallStatic { Owner = new TypeNode.Fqn(RuntimeOwner), Method = "projectedViewCountErased",
            Args = new IBirExpression[] { receiver, SourceClassRef(preferred), SourceInteger(5) },
            Sig = new[] { AnyN, TypeN, Int }, Ret = Int };
        var statement = SourceStatement(count);
        var file = new BirFileDeclaration { Methods = new[] { new BirFunctionDeclaration {
            Name = "count", Body = new IBirStatement[] { statement } } }, Types = Array.Empty<IBirTypeDeclaration>() };
        var callbacks = new List<string>();
        var before = _nextDelegateAdapter;
        var reports = ApplyLate(new[] { file }, new Dictionary<string, string>(), refs,
            (actual, types) => { Need(ReferenceEquals(actual, file) && types.Count == 0, "ordinary count unexpectedly created a declaration"); callbacks.Add("admit"); },
            types => { Need(types.Count == 0, "ordinary count projected an unrelated class"); callbacks.Add("project"); });
        Need(callbacks.SequenceEqual(new[] { "admit", "project" }) && reports.Count == 1
            && ReferenceEquals(reports[0].File, file) && reports[0].AppendedTypes.Count == 0
            && UsedRuntimeFallback && _bindProjectedHelpers && _nextDelegateAdapter == before,
            "late entry changed initial usage/adapter state or attachment/admission/projection ordering");
        Need(statement.Expr.Value is BirValueBlock block && block.Stmts.Value[0] is BirVariable actualReceiver
            && ReferenceEquals(actualReceiver.Init.Value, receiver)
            && block.Result.Value is BirConditional { Else.Value: BirCallStatic fallback }
            && ReferenceEquals(fallback, count) && fallback.Args.Value[0] is BirLocal,
            "late count did not move its actual receiver once or retain the original helper as its fallback");

        // The real reflected static helper selector is also shared by projected
        // aliases; test it with the shipped Enumerable.Count<T> declaration.
        var helperReceiver = new BirLocal { Name = "sequence" };
        var declarationSignature = new TypeNode[] { new TypeNode.Fqn("System.Collections.Generic.IEnumerable",
            new TypeNode[] { new TypeNode.Tv("method", 0) }) };
        var helper = new BirCallStatic { Owner = new TypeNode.Fqn("System.Linq.Enumerable"), Method = "Count",
            ProjectedHelperReceiver = 0, TypeArgs = new TypeNode[] { String }, Sig = declarationSignature,
            Ret = Int, Args = new IBirExpression[] { helperReceiver } };
        Need(refs.TryResolveStaticMemberSignature(new TypeNode.Fqn("System.Linq.Enumerable"), "Count", 1, true,
            declarationSignature, out var selected, out _), "shipped static Count declaration was not selectable");
        var rewritten = RewriteSourceStaticHelper(helper, refs);
        Need(rewritten is BirCast { E.Value: BirCallStatic invocation } && invocation.Method.Value == "starProjectionInvokeStaticHelper"
            && invocation.Args.Value[0] is BirMethodDefinition definition && definition.MemberRef.Value.Equals(
                RuntimeMethodDefinitions.SelectExternal(selected, refs).MemberRef.Value)
            && invocation.Args.Value[2] is BirConstant { Value.Value: BirLiteral.IntegerLiteral { Value: 0 } }
            && invocation.Args.Value[3] is BirNewArray values && ReferenceEquals(values.Elems.Value.Single(), helperReceiver),
            "projected static helper lost its selected definition/receiver index or original argument ownership");

        var reverse = new BirCallStatic {
            Owner = new TypeNode.Fqn("System.Array"), Method = "Reverse",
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
            Params = new[] { new BirParameter { Name = "foreignDelegate", Type = AnyN } },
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
        BeginBinding(null, new(), resetUsage: true);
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
            var first = Save(left, module => module.DefineType(payload, TypeAttributes.Public).CreateType());
            var second = Save(right, module => module.DefineType(payload, TypeAttributes.Public).CreateType());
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
            });
            using var refs = ReferenceMetadataIndex.Build([core.Location, first, second, helperPath]);
            BirCallStatic Call(TypeNode argument) => new() {
                Owner = new TypeNode.Fqn(helpers) { Assembly = helpers }, Method = "Visit",
                TypeArgs = new TypeNode[] { String }, ProjectedHelperReceiver = 0, Ret = Int,
                Sig = new TypeNode[] { new TypeNode.Tv("method", 0), argument },
                Args = new IBirExpression[] { new BirLocal { Name = "receiver" }, new BirLocal { Name = "payload" } },
            };
            foreach (var declaringScope in new[] { right, left })
            {
                var call = Call(new TypeNode.Fqn(payload) { Assembly = declaringScope });
                need(RewriteSourceStaticHelper(call, refs) is BirCast { E.Value: BirCallStatic projected }
                    && projected.Args.Value[0] is BirMethodDefinition definition
                    && definition.MemberRef.Value.ParameterTypes[1] is TypeNode.Fqn { Assembly: { } assembly }
                    && assembly == declaringScope, "projected helper signature selected a same-name parameter from the wrong assembly");
            }
            var rejected = false;
            try { RewriteSourceStaticHelper(Call(new TypeNode.Fqn(payload)), refs); }
            catch (InvalidOperationException) { rejected = true; }
            need(rejected, "an unscoped same-name parameter selected a projected helper");
        }
        finally { dir.Delete(recursive: true); }
    }
}
