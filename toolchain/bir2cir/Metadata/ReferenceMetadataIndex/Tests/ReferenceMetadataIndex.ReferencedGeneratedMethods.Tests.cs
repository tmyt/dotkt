using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;
using DotKt.Bir;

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
                var owner = module.DefineType(targetName, TypeAttributes.Public);
                void Define(string name, Type parameter) =>
                    owner.DefineMethod(name, MethodAttributes.Public | MethodAttributes.Static, typeof(void), [parameter])
                        .GetILGenerator().Emit(OpCodes.Ret);
                Define("Choose", leftArgument);
                Define("Choose", rightArgument);
                Define("LeftOnly", leftArgument);
                owner.CreateType();
            });
            using var index = Build([typeof(object).Assembly.Location, left, right, target]);
            string Select(string method, string scope)
            {
                TypeNode parameter = new TypeNode.Array(new TypeNode.Fqn(argumentName) { Assembly = scope });
                return index.TryResolveStaticMemberSignature(targetName, method, 0, true, [parameter], null,
                    out _, out var selected, out _)
                    ? selected.GetParameters()[0].ParameterType.GetElementType().Assembly.GetName().Name : null;
            }
            if (Select("Choose", leftScope) != leftScope || Select("Choose", rightScope) != rightScope
                || Select("Choose", null) != null || Select("LeftOnly", rightScope) != null)
                throw new InvalidOperationException("Generated method lookup conflated scoped CLR parameter definitions");
        }
        finally
        {
            context.Unload();
            directory.Delete(recursive: true);
        }
    }
}
