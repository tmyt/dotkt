using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class UnsafeAccessorLowering
{
    internal static void FamilyAccessSelfTest()
    {
        TypeNode.Fqn Owner(string name, string scope) => new(name, new TypeNode[] { new TypeNode.Tv(scope, 0) });
        BirTypeParameter[] Parameters() => new[] { new BirTypeParameter { Name = "T" } };
        BirCallInstance Call(IBirExpression receiver, string scope, string method = "read") => new() {
            Target = BirInstanceTarget.Lowered(Owner("Base", scope)), Recv = OptionalField<IBirExpression>.Of(receiver), Method = method, Virtual = true,
            Sig = Array.Empty<TypeNode>(), Args = Array.Empty<IBirExpression>(), Ret = new TypeNode.Tv(scope, 0),
        };
        var own = Call(new BirThis(), "type");
        var receiver = SourceParameter("receiver", Owner("Derived", "method"));
        var baseReceiver = SourceParameter("receiver", Owner("Base", "method"));
        var other = Call(SourceLocal(receiver), "method");
        var variable = new BirVariable { Name = "receiver", Type = Owner("Derived", "method"),
            Init = OptionalField<IBirExpression>.Of(SourceLocal(receiver)) };
        var alias = Call(new BirLocal { Binding = variable.Binding }, "method");
        var block = new BirValueBlock { Stmts = new IBirStatement[] { variable }, Result = OptionalField<IBirExpression>.Of(alias) };
        var field = new BirFieldGet { OwnerType = Owner("Base", "type"), Recv = OptionalField<IBirExpression>.Of(new BirThis()), Name = "slot" };
        var bound = new BirNewBoundDelegate { OwnerType = Owner("Base", "type"), Recv = OptionalField<IBirExpression>.Of(new BirThis()),
            Method = "read", Sig = Array.Empty<TypeNode>(), FuncType = new TypeNode.Fn(false, new TypeNode.Tv("type", 0), Array.Empty<TypeNode>()) };
        var invalid = Call(SourceLocal(baseReceiver), "method");
        var privateCrossing = Call(new BirThis(), "type", "hidden");
        var capturedReceiver = new BirFieldGet { OwnerType = Owner("Capture", "type"),
            Recv = OptionalField<IBirExpression>.Of(new BirThis()), Name = "outer" };
        var captured = Call(capturedReceiver, "type");
        var function = new TypeNode.Fn(false, new TypeNode.Tv("type", 0), new TypeNode[] { new TypeNode.Tv("type", 0) });
        var functionCall = Call(new BirThis(), "type", "transform");
        functionCall.Sig = new TypeNode[] { function }; functionCall.Ret = function;
        functionCall.Args = new IBirExpression[] { new BirConstant {
            Type = new TypeNode.Nullable(function), Value = new BirLiteral.NullLiteral() } };
        var use = new BirFunctionDeclaration { Name = "use", TypeParams = new[] { new BirTypeParameter { Name = "U" } },
            Params = new[] { receiver, baseReceiver },
            Body = new IBirStatement[] { SourceTestStatement(own), SourceTestStatement(other), SourceTestStatement(block),
                SourceTestStatement(field), SourceTestStatement(bound), SourceTestStatement(invalid), SourceTestStatement(privateCrossing),
                SourceTestStatement(functionCall) } };
        var invoke = new BirFunctionDeclaration { Name = "invoke", Params = Array.Empty<BirParameter>(),
            Body = new IBirStatement[] { SourceTestStatement(captured) } };
        var baseType = new BirClassDefinition { Name = "Base", NestedIn = "Container", Vis = "private", TypeParams = Parameters(),
            Fields = new[] { new BirFieldDeclaration { Name = "slot", Vis = "protected", Type = new TypeNode.Tv("type", 0) } },
            Methods = new[] {
                new BirFunctionDeclaration { Name = "read", Vis = "protected", Params = Array.Empty<BirParameter>(), Ret = new TypeNode.Tv("type", 0) },
                new BirFunctionDeclaration { Name = "hidden", Vis = "private", Params = Array.Empty<BirParameter>(), Ret = new TypeNode.Tv("type", 0) },
                new BirFunctionDeclaration { Name = "transform", Vis = "protected", Params = new[] { SourceParameter("block", function) }, Ret = function },
            } };
        var derived = new BirClassDefinition { Name = "Derived", NestedIn = "Container", Vis = "private", TypeParams = Parameters(),
            Base = Owner("Base", "type"), Methods = new[] { use } };
        var carrier = new BirClassDefinition { Name = "Capture", NestedIn = "Derived", CapturedTypeParams = Parameters(),
            Fields = new[] { new BirFieldDeclaration { Name = "outer", Type = Owner("Derived", "type") } }, Methods = new[] { invoke } };
        LocalFieldDefinitions.Select(field, baseType.Fields.Value[0]);
        LocalFieldDefinitions.Select(capturedReceiver, carrier.Fields.Value[0]);
        foreach (var useSite in new BirGraphValue[] { own, other, alias, bound, invalid, captured })
            useSite.LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(baseType.Methods.Value[0]);
        privateCrossing.LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(baseType.Methods.Value[1]);
        functionCall.LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(baseType.Methods.Value[2]);
        var root = new BirFileDeclaration { FileClass = "FamilyProbe", Methods = Array.Empty<BirFunctionDeclaration>(), Types = new IBirTypeDeclaration[] {
            new BirClassDefinition { Name = "Container", Vis = "public" }, baseType, derived, carrier,
            new BirInterfaceDefinition { Name = "Face", TypeParams = Parameters() },
            new BirClassDefinition { Name = "Implementation", TypeParams = Parameters(), Interfaces = new TypeNode[] { Owner("Face", "type") } },
            new BirClassDefinition { Name = "System.Func", Vis = "public", TypeParams = new[] { new BirTypeParameter { Name = "T" }, new BirTypeParameter { Name = "R" } } },
        } };
        var direct = new BirGraphValue[] { own, other, alias, field, bound, captured, functionCall };
        var snapshots = direct.Select(n => n.DeepClone()).ToArray();
        ApplyAll(new[] { root }, SourceTestReferences.Value, new SourceAccessTestTransitions(), new());
        RequireSourceAccess(ReferenceEquals(SourceTestExpression(use, 0), own) && ReferenceEquals(SourceTestExpression(use, 1), other)
            && ReferenceEquals(((BirValueBlock)SourceTestExpression(use, 2)).Result.Value, alias)
            && ReferenceEquals(SourceTestExpression(use, 3), field) && ReferenceEquals(SourceTestExpression(use, 4), bound)
            && ReferenceEquals(SourceTestExpression(invoke, 0), captured) && ReferenceEquals(SourceTestExpression(use, 7), functionCall),
            "legal family edges lost their actual continuing occurrences");
        for (var index = 0; index < direct.Length; index++)
            RequireSourceAccess(direct[index].StructurallyEquals(snapshots[index]), "legal family edge changed owner/frame/dispatch");
        bool CallsRelay(int index) => SourceTestExpression(use, index) is BirCallInstance { LocalMethodDefinition: { } selected }
            && baseType.Methods.Value.Any(method => method.Generated.OrDefault() && ReferenceEquals(method.LocalMethodDefinition, selected));
        RequireSourceAccess(CallsRelay(5) && CallsRelay(6), "arbitrary base receiver/private crossing bypassed its access relay");
        var types = SupertypeGraph.CollectSource(new[] { root });
        RequireSourceAccess(SupertypeGraph.ReachesDeclaration(Owner("Implementation", "type"), Owner("Face", "type"), types, null)
            && !SupertypeGraph.ReachesClassDeclaration(Owner("Implementation", "type"), Owner("Face", "type"), types, null),
            "interface implementation granted class-family permission");
        FamilySignatureVisibilitySelfTest();
        Console.WriteLine("[protected family] self-test OK (lexical scopes, physical function/capture storage, exact frames and negative crossings)");
    }

    static void FamilySignatureVisibilitySelfTest()
    {
        var core = typeof(object).Assembly.Location;
        var declaring = typeof(TargetRuntimeCapabilities).Assembly;
        var capability = typeof(TargetRuntimeCapabilities).FullName!;
        using var references = ReferenceMetadataIndex.Build([
            core, Path.Combine(Path.GetDirectoryName(core)!, "System.Runtime.dll"), declaring.Location,
        ]);
        var marker = references.ResolveRefTypeIn(capability, declaring.GetName().Name);
        RequireSourceAccess(marker is { IsVisible: false }, "fixture modifier is not a real inaccessible reference TypeDef");
        var inaccessible = references.ScopedTypeNode(marker);
        var objectType = references.ScopedTypeNode(references.CoreType("System.Object"));
        var ownerType = new TypeNode.Fqn("FamilyVisibilityBase");
        var owner = new BirClassDefinition { Name = ownerType.Name, Kind = "class", Vis = "public" };
        var caller = new BirClassDefinition { Name = "FamilyVisibilitySub", Kind = "class", Vis = "public", Base = ownerType };
        bool Allows(TypeNode signature, bool withNamesake)
        {
            IBirTypeDeclaration[] declarations = withNamesake
                ? [owner, caller, new BirClassDefinition { Name = capability, Kind = "class", Vis = "public" }]
                : [owner, caller];
            var root = new BirFileDeclaration { Types = declarations };
            CollectSourceHosts([root], out var hosts);
            var context = new SourceAccessContext([root], hosts, references, transitions: null, new());
            return context.Allows(hosts[caller.Name.Value], new BirThis(), ownerType, "protected",
                isStatic: false, new Dictionary<BirLocalBinding, TypeNode>(), [signature]);
        }
        RequireSourceAccess(Allows(new TypeNode.Mod(false, inaccessible, objectType), withNamesake: false)
            && Allows(new TypeNode.Mod(true, inaccessible, objectType), withNamesake: false),
            "signature-only modifiers took away legal family access");
        RequireSourceAccess(!Allows(inaccessible, withNamesake: true)
            && !Allows(new TypeNode.Mod(false, objectType, inaccessible), withNamesake: true),
            "another assembly's inaccessible value type gained local namesake permission");
    }
}
