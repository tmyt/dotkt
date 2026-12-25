using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using DotKt.Toolchain;

static partial class NetInteropBinding
{
    static void SelectedConversionSelfTest()
    {
        using var refs = ReferenceMetadataIndex.Build(new[] { typeof(object).Assembly.Location });
        using var stream = File.OpenRead(typeof(decimal).Assembly.Location);
        using var pe = new PEReader(stream);
        var metadata = pe.GetMetadataReader();
        var owner = new TypeNode.Fqn("System.Decimal");
        foreach (var target in new[] { typeof(int), typeof(long) })
        {
            var declaration = typeof(decimal).GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .Single(method => method.Name == "op_Explicit" && method.ReturnType == target &&
                    method.GetParameters() is [var parameter] && parameter.ParameterType == typeof(decimal));
            var key = RawSignatureTypeProvider<object>.MethodKey(metadata,
                (MethodDefinitionHandle)MetadataTokens.Handle(declaration.MetadataToken));
            var resultType = new TypeNode.Fqn(target.FullName!);
            var markerType = new TypeNode.Fqn("kotlin.clr.ClrConversionTarget", new TypeNode[] { resultType });
            BirFileDeclaration Make() => new() { FileClass = "ConversionTest", Methods = new[] {
                new BirFunctionDeclaration { Name = "test", Body = new IBirStatement[] {
                    new BirReturn { Value = new BirCallStatic {
                        Target = BirStaticTarget.Native(key, ownerType: owner, externalMember: new BirExternalMemberBinding { Owner = SourceDeclarationType.Create(owner),
                            Member = "op_Explicit", ConversionTarget = true }), Method = "op_Explicit", Ret = resultType, Sty = resultType,
                        Sig = new TypeNode[] { owner, markerType },
                        Args = new IBirExpression[] { new BirLocal { Binding = new BirLocalBinding(), Sty = owner },
                            new BirCallStatic {
                                Target = BirStaticTarget.Kotlin("selector", ownerType: new TypeNode.Fqn("ActualLocal")),
                                Method = "selector",
                                Ret = markerType, Sty = markerType, Args = Array.Empty<IBirExpression>(), Sig = Array.Empty<TypeNode>() } },
                    } },
                } },
            } };
            foreach (var binary in new[] { false, true })
            {
                var file = Make();
                if (binary) file = BirFileCodec.Decode(BirFileCodec.Encode(file));
                var original = (BirCallStatic)((BirReturn)file.Methods.Value[0].Body.Value[0]).Value.Value;
                var source = original.Args.Value[0]; var selector = original.Args.Value[1];
                Apply(file, refs);
                var block = (BirValueBlock)((BirReturn)file.Methods.Value[0].Body.Value[0]).Value.Value;
                var variable = (BirVariable)block.Stmts.Value[0];
                var bound = (BirNativeStatic)block.Result.Value;
                if (block.Stmts.Value.Length != 2 || !ReferenceEquals(variable.Init.Value, source) ||
                    !ReferenceEquals(((BirExpressionStatement)block.Stmts.Value[1]).Expr.Value, selector) ||
                    bound.Args.Value is not [BirLocal local] || local.Binding != variable.Binding ||
                    bound.Ret.Value != resultType || bound.Sty.Value != resultType || bound.NativeMethodKey.Value != key)
                    throw new InvalidOperationException("Selected conversion changed its exact return-only declaration or owning evaluation order");
                ClrMemberResolution.Apply(file, refs, null);
                if (bound.MemberRef.Value.ReturnType.Value != resultType || bound.MemberRef.Value.Name.Value != "op_Explicit" ||
                    bound.NativeMethodKey.IsPresent)
                    throw new InvalidOperationException("Native binding did not consume the exact selected conversion key");
            }
        }
        Console.WriteLine("[selected native conversions] self-test OK (return-only keys, selector MOVE/order, physical authority and MessagePack)");
    }
}
