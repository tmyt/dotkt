using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Toolchain;

sealed partial class ReferenceMetadataIndex
{
    static void ScopedGeneratedMethodLookupSelfTest()
    {
        var directory = Directory.CreateTempSubdirectory("dotkt-generated-lookup-");
        var context = new AssemblyLoadContext("generated-lookup-test", isCollectible: true);
        const string argumentName = "GeneratedLookup.Argument";
        const string targetName = "GeneratedLookup.Target";
        const string leftScope = "GeneratedLookupLeft", rightScope = "GeneratedLookupRight";

        string Emit(string scope, Action<ModuleBuilder> define)
        {
            var assembly = new PersistedAssemblyBuilder(new AssemblyName(scope), typeof(object).Assembly);
            define(assembly.DefineDynamicModule(scope));
            var path = Path.Combine(directory.FullName, scope + ".dll");
            assembly.Save(path);
            return path;
        }
        string EmitArgument(string scope) => Emit(scope,
            module => module.DefineType(argumentName, TypeAttributes.Public).CreateType());
        Type LoadArgument(string path)
        {
            using var stream = File.OpenRead(path);
            return context.LoadFromStream(stream).GetType(argumentName, throwOnError: true).MakeArrayType();
        }
        try
        {
            var left = EmitArgument(leftScope);
            var right = EmitArgument(rightScope);
            var leftArgument = LoadArgument(left);
            var rightArgument = LoadArgument(right);
            var target = Emit("GeneratedLookupTarget", module => {
                var iface = module.DefineType("GeneratedLookup.IFace`1",
                    TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract);
                var slot = iface.DefineGenericParameters("T")[0];
                iface.DefineMethod("Accept", MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.Abstract,
                    typeof(void), [slot]);
                var ifaceType = iface.CreateType();
                var dual = module.DefineType("GeneratedLookup.Dual", TypeAttributes.Public | TypeAttributes.Abstract);
                dual.AddInterfaceImplementation(ifaceType.MakeGenericType(typeof(string)));
                dual.AddInterfaceImplementation(ifaceType.MakeGenericType(typeof(int)));
                dual.CreateType();
                var owner = module.DefineType(targetName, TypeAttributes.Public);
                void Define(string name, Type parameter) =>
                    owner.DefineMethod(name, MethodAttributes.Public | MethodAttributes.Static, typeof(void), [parameter])
                        .GetILGenerator().Emit(OpCodes.Ret);
                Define("Choose", leftArgument);
                Define("Choose", rightArgument);
                Define("LeftOnly", leftArgument);
                Define("MatrixOnly", typeof(int[,]));
                Define("GuidOnly", typeof(Guid));
                owner.CreateType();

                var arrayTarget = module.DefineType("GeneratedLookup.ArrayTarget`1", TypeAttributes.Public);
                var element = arrayTarget.DefineGenericParameters("T")[0];
                foreach (var parameter in new[] { element.MakeArrayType(), element.MakeArrayType(2) })
                    arrayTarget.DefineMethod("Choose", MethodAttributes.Public | MethodAttributes.Static, typeof(void), [parameter])
                        .GetILGenerator().Emit(OpCodes.Ret);
                arrayTarget.CreateType();
            });
            using var index = Build([typeof(object).Assembly.Location, left, right, target]);
            var targetOwner = new TypeNode.Fqn(targetName) { Assembly = "GeneratedLookupTarget" };
            string Select(string method, string scope)
            {
                TypeNode parameter = new TypeNode.Array(new TypeNode.Fqn(argumentName) { Assembly = scope });
                return index.TryResolveStaticMemberSignature(targetOwner, method, 0, true, [parameter],
                    out var selected, out _)
                    ? selected.GetParameters()[0].ParameterType.GetElementType().Assembly.GetName().Name : null;
            }
            if (Select("Choose", leftScope) != leftScope || Select("Choose", rightScope) != rightScope
                || Select("Choose", null) != null || Select("LeftOnly", rightScope) != null
                || Select("LeftOnly", null) != null)
                throw new InvalidOperationException("Generated method lookup conflated scoped CLR parameter definitions");
            bool Matches(string method, TypeNode parameter) => index.TryResolveStaticMemberSignature(
                targetOwner, method, 0, true, [parameter], out _, out _);
            var intType = new TypeNode.Fqn("System.Int32");
            var guidType = new TypeNode.Fqn("System.Guid") { Assembly = typeof(Guid).Assembly.GetName().Name };
            (string Method, TypeNode Type, bool Match)[] cases = [
                ("MatrixOnly", new TypeNode.Array(intType, Rank: 2, SzArray: false), true),
                ("MatrixOnly", new TypeNode.Array(intType), false),
                ("MatrixOnly", new TypeNode.Fqn("kotlin.IntArray"), false),
                ("GuidOnly", guidType, true),
                ("GuidOnly", new TypeNode.Nullable(guidType), false),
            ];
            foreach (var (method, type, match) in cases)
                if (Matches(method, type) != match)
                    throw new InvalidOperationException($"Generated lookup for {method}({type}) should {(match ? "bind" : "not bind")}");
            if (DeclarationDescribesCallCore(TypeNode.Array.General(intType, 1), new TypeNode.Array(intType), true))
                throw new InvalidOperationException("A general rank-one array and an SZ array describe different CLR slots");
            var arrayElement = new TypeNode.Tv("type", 0);
            var arrayOwner = new TypeNode.Fqn("GeneratedLookup.ArrayTarget`1", [arrayElement]) { Assembly = "GeneratedLookupTarget" };
            foreach (var rank in new[] { 1, 2 })
            {
                var parameter = new TypeNode.Array(arrayElement, rank, SzArray: rank == 1);
                if (!index.TryResolveStaticMemberSignature(arrayOwner, "Choose", 0, true, [parameter],
                        out var method, out _)
                    || method.GetParameters()[0].ParameterType is not { IsArray: true } array
                    || array.GetArrayRank() != rank || array.IsSZArray != parameter.SzArray)
                    throw new InvalidOperationException("Generated descriptor lookup lost the shape of an open CLR array");
            }

            const string interfaceName = "GeneratedLookup.IFace`1";
            var openSlot = index.ResolveRefType(interfaceName).GetMethod("Accept")!;
            using var targetImage = new PEReader(File.OpenRead(target));
            var slotKey = RawSignatureTypeProvider<object>.MethodKey(targetImage.GetMetadataReader(),
                (MethodDefinitionHandle)MetadataTokens.Handle(openSlot.MetadataToken));
            foreach (var argument in new[] { intType, new TypeNode.Fqn("System.String") })
            {
                var missing = new BirCallInstance { OwnerType = new TypeNode.Fqn("GeneratedLookup.Dual"),
                    Method = "Accept", Sig = new TypeNode[] { argument } };
                ClrMemberResolution.ResolveReferencedStaticCalls(missing, index, null, null, null, _ => null, _ => { });
                if (missing.MemberRef.HasValue)
                    throw new InvalidOperationException("An unselected generated receiver call linked by signature");
                var call = missing with {
                    OwnerType = new TypeNode.Fqn(interfaceName, [argument]) { Assembly = "GeneratedLookupTarget" },
                    NativeMethodKey = slotKey,
                };
                ClrMemberResolution.ResolveReferencedStaticCalls(call, index, null, null, null, _ => null, _ => { });
                if (!call.MemberRef.HasValue
                    || call.MemberRef.Value.DeclaringType.OrDefault() is not TypeNode.Fqn { Args.Length: 1 } declaring
                    || declaring.Args[0] != argument
                    || call.Sig.OrDefault() is not [TypeNode.Tv { Scope: "type", I: 0 }])
                    throw new InvalidOperationException("Generated method reference did not preserve the selected interface view and MethodDef signature");
                var selectedReference = call.MemberRef.Value;
                // Later lowering may leave a closed descriptor here. The linked slot is already final.
                call.Sig = new TypeNode[] { argument };
                ClrMemberResolution.ResolveReferencedStaticCalls(call, index, null, null, null, _ => null, _ => { });
                if (!ReferenceEquals(call.MemberRef.Value, selectedReference))
                    throw new InvalidOperationException("A later pass replaced the selected generated MethodDef reference");
            }

            var compile = Emit("DotKt.Private.Stdlib", module => module.DefineType("GeneratedLookup.SourceOnly").CreateType());
            const string shippedScope = "DotKt.Stdlib", shippedType = "GeneratedLookup.LinkOnly";
            var shipped = Emit(shippedScope, module => module.DefineType(shippedType).CreateType());
            using var twins = Build([typeof(object).Assembly.Location, compile, shipped]);
            var linkedArgument = new TypeNode.Fqn(shippedType) { Assembly = shippedScope };
            if (ClrMemberResolution.SelectedPhysicalSlotKey(new TypeNode.Array(linkedArgument), twins, linkedDefinition: true)
                != new TypeNode.Array(linkedArgument))
                throw new InvalidOperationException("Generated signature lost a TypeDef owned by the shipped image");
        }
        finally
        {
            context.Unload();
            directory.Delete(recursive: true);
        }
    }
}
