using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ConstFieldLowering
{
    internal static void SourceSelfTest()
    {
        static void Require(bool value, string message)
        { if (!value) throw new InvalidOperationException("Owning const fields: " + message); }
        var refs = ReferenceMetadataIndex.Build(new[] { typeof(object).Assembly.Location });
        foreach (var referenceBuild in new[] { false, true })
        {
            var semantic = new TypeNode.Fqn("kotlin.Int");
            var initial = new BirConstant { Type = semantic, Value = new BirLiteral.IntegerLiteral(17) };
            var field = new BirFieldDeclaration { Name = "value", Type = semantic, Const = true, Static = true, Init = initial };
            var plainInit = new BirConstant { Type = semantic, Value = new BirLiteral.IntegerLiteral(19) };
            var plain = new BirFieldDeclaration { Name = "plain", Type = semantic, Const = false, Init = plainInit };
            var read = LocalFieldDefinitions.Select(new BirStaticFieldGet { OwnerType = new TypeNode.Fqn("ConstFile"), Name = "value" }, field);
            var untouched = LocalFieldDefinitions.Select(new BirStaticFieldGet { OwnerType = new TypeNode.Fqn("ConstFile"), Name = "plain" }, plain);
            var native = typeof(int).GetField(nameof(int.MaxValue));
            var nativeOwner = new TypeNode.Fqn(native.DeclaringType.FullName);
            var selected = new BirStaticFieldGet { OwnerType = nativeOwner, Name = native.Name,
                FieldRef = BirMemberReference.FromPhysical(ClrMemberReferences.MetadataDeclaration(refs, native, nativeOwner)) };
            var body = new IBirStatement[] { new BirExpressionStatement { Expr = read },
                new BirExpressionStatement { Expr = untouched }, new BirExpressionStatement { Expr = selected },
                new BirExpressionStatement { Expr = ClrMemberResolution.RequestUnitSingleton() } };
            var method = new BirFunctionDeclaration { Name = "read", Params = Array.Empty<BirParameter>(), Body = body };
            var fields = new[] { field, plain };
            var methods = new[] { method };
            var decoy = new BirFieldDeclaration { Name = native.Name, Type = semantic, Const = true, Static = true,
                Init = new BirConstant { Type = semantic, Value = new BirLiteral.IntegerLiteral(23) } };
            var root = new BirFileDeclaration { FileClass = "ConstFile", Fields = fields, Methods = methods,
                Types = new IBirTypeDeclaration[] { new BirClassDefinition { Name = nativeOwner.Name, Fields = new[] { decoy } } } };
            ApplyAll(new[] { root }, refs, referenceBuild);
            Require(!field.Init.IsPresent && !field.Const.IsPresent && field.Constant.Value == initial.Value.Value
                && field.Type.Value == new TypeNode.Fqn(referenceBuild ? "int" : "kotlin.Int")
                && (referenceBuild ? field.KotlinType.Value == semantic : !field.KotlinType.IsPresent),
                "literal declaration lost Constant/initializer lifetime or semantic-before-physical reference type");
            Require(((BirExpressionStatement)body[0]).Expr.Value is BirConstant folded
                && folded.Type.Value == semantic && folded.Value.Value == new BirLiteral.IntegerLiteral(17)
                && ((BirExpressionStatement)body[2]).Expr.Value is BirConstant exact
                && exact.Value.Value == new BirLiteral.IntegerLiteral(int.MaxValue)
                && ((BirExpressionStatement)body[3]).Expr.Value is BirStaticFieldGet { PendingStdlibSingleton.HasValue: true },
                "local source type or referenced Constant-table value was not retained in folded reads");
            Require(ReferenceEquals(root.Fields.Value, fields) && ReferenceEquals(root.Methods.Value, methods)
                && ReferenceEquals(method.Body.Value, body) && ReferenceEquals(plain.Init.Value, plainInit)
                && !plain.Const.Value && !plain.Constant.IsPresent
                && ReferenceEquals(((BirExpressionStatement)body[1]).Expr.Value, untouched),
                "constant folding changed continuing declarations/body vectors or ordinary initializer/read identity");
        }
        // Without its selected FieldDef a read has nothing to fold from. Neither the
        // referenced CLR namesake nor a same-named local const may stand in for it.
        static void Rejects(ReferenceMetadataIndex refs, BirStaticFieldGet read, string message, params IBirTypeDeclaration[] types)
        {
            var root = new BirFileDeclaration { FileClass = "MissingFile", Types = types, Methods = new[] {
                new BirFunctionDeclaration { Name = "read", Params = Array.Empty<BirParameter>(),
                    Body = new IBirStatement[] { new BirExpressionStatement { Expr = read } } } } };
            try { ApplyAll(new[] { root }, refs, referenceBuild: false); }
            catch (InvalidOperationException error) when (error.Message.Contains(message, StringComparison.Ordinal)) { return; }
            throw new InvalidOperationException("Owning const fields: a read without exact FieldDef linkage was folded or skipped");
        }
        var maxValue = typeof(int).GetField(nameof(int.MaxValue));
        var int32 = new TypeNode.Fqn(maxValue.DeclaringType.FullName);
        var namesake = new BirClassDefinition { Name = int32.Name, Fields = new[] { new BirFieldDeclaration {
            Name = maxValue.Name, Type = new TypeNode.Fqn("kotlin.Int"), Const = true, Static = true,
            Init = new BirConstant { Type = new TypeNode.Fqn("kotlin.Int"), Value = new BirLiteral.IntegerLiteral(23) } } } };
        Rejects(refs, new BirStaticFieldGet { OwnerType = int32 with { Assembly = maxValue.Module.Assembly.GetName().Name },
            Name = maxValue.Name }, "has no selected FieldDef");
        Rejects(refs, new BirStaticFieldGet { OwnerType = int32, Name = maxValue.Name }, "has no selected FieldDef", namesake);
        var mismatched = BirMemberReference.FromPhysical(ClrMemberReferences.MetadataDeclaration(refs, maxValue, int32));
        mismatched.ReturnType = new TypeNode.Fqn("System.Int64");
        Rejects(refs, new BirStaticFieldGet { OwnerType = int32, Name = maxValue.Name, FieldRef = mismatched },
            "does not resolve to its selected FieldDef");
        ReferenceMetadataIndex.LiteralFieldValueSelfTest();
        Console.WriteLine("[owning const fields] self-test OK (literal storage, local/ref reads, semantic ref type, presence and identity, missing linkage fails)");
    }
}
