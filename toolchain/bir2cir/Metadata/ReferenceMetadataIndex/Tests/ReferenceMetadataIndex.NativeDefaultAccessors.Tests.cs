using System.Reflection;
using System.Reflection.Emit;
using DotKt.Bir;

sealed partial class ReferenceMetadataIndex
{
    static void ScopedNativeDefaultAccessorRows()
    {
        const string payload = "ScopedAccessor.Payload", root = "ScopedAccessor.IRoot", provider = "ScopedAccessor.IDefault";
        const string frameRoot = "ScopedAccessor.IFrameRoot`1", frameProvider = "ScopedAccessor.IFrame`2";
        const string leftScope = "ScopedAccessorLeft", rightScope = "ScopedAccessorRight";
        const string rootScope = "ScopedAccessorRoot", providerScope = "ScopedAccessorProvider";
        const TypeAttributes face = TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract;
        const MethodAttributes getter = MethodAttributes.Virtual | MethodAttributes.NewSlot | MethodAttributes.HideBySig
            | MethodAttributes.SpecialName;
        var directory = Directory.CreateTempSubdirectory("dotkt-default-accessor-");
        try
        {
            var left = Payload(leftScope);
            var right = Payload(rightScope);
            var contract = Contract(rootScope, left.Type, right.Type);
            var decoy = Contract("ScopedAccessorNamesake", left.Type, right.Type);
            var assembly = new PersistedAssemblyBuilder(new AssemblyName(providerScope), typeof(object).Assembly);
            var module = assembly.DefineDynamicModule(providerScope);
            var impl = module.DefineType(provider, face);
            impl.AddInterfaceImplementation(contract.Type);
            foreach (var declaration in contract.Getters)
                DefaultGetter(impl, declaration.Method, declaration.Parameters);
            impl.CreateType();
            var frame = module.DefineType(frameProvider, face);
            var second = frame.DefineGenericParameters("A", "B")[1];
            var inherited = contract.FrameType.MakeGenericType(second);
            frame.AddInterfaceImplementation(inherited);
            DefaultGetter(frame, TypeBuilder.GetMethod(inherited, contract.FrameGetter), [second]);
            frame.CreateType();
            var providerPath = Path.Combine(directory.FullName, providerScope + ".dll");
            assembly.Save(providerPath);
            foreach (var roots in new[] { new[] { contract.Path, decoy.Path }, new[] { decoy.Path, contract.Path } })
            {
                using var index = Build([typeof(object).Assembly.Location, left.Path, right.Path, .. roots, providerPath]);
                var owner = new TypeNode.Fqn(provider) { Assembly = providerScope };
                var result = new TypeNode.Fqn("kotlin.Int");
                Verify(leftScope, contract.Getters[0].Method.MetadataToken);
                Verify(rightScope, contract.Getters[1].Method.MetadataToken);
                if (index.TryNativeDefaultAccessor(owner, "Item", "get", [new TypeNode.Fqn(payload)], result, out _, out _))
                    throw new InvalidOperationException("An ambiguous default accessor acquired a namesake parameter TypeDef");
                var leftArgument = new TypeNode.Fqn(payload) { Assembly = leftScope };
                var rightArgument = new TypeNode.Fqn(payload) { Assembly = rightScope };
                var applied = new TypeNode.Fqn(frameProvider, [rightArgument, leftArgument]) { Assembly = providerScope };
                if (!index.TryNativeDefaultAccessor(applied, "Item", "get", [leftArgument], result, out var frameOwner, out var frameMethod)
                    || frameOwner.Name != frameRoot || frameOwner.Assembly != rootScope || frameOwner.Args is not [var argument]
                    || argument != leftArgument || frameMethod.MetadataToken != contract.FrameGetter.MetadataToken
                    || index.TryNativeDefaultAccessor(applied, "Item", "get", [rightArgument], result, out _, out _))
                    throw new InvalidOperationException("Native default accessor lost the selected declaring type arguments");

                void Verify(string scope, int token)
                {
                    if (!index.TryNativeDefaultAccessor(owner, "Item", "get", [new TypeNode.Fqn(payload) { Assembly = scope }],
                            result, out var selected, out var method)
                        || selected.Name != root || selected.Assembly != rootScope || method.MetadataToken != token)
                        throw new InvalidOperationException("Native default accessor lost the selected MethodImpl declaration");
                }
            }
        }
        finally { directory.Delete(recursive: true); }

        static void DefaultGetter(TypeBuilder owner, MethodInfo declaration, Type[] parameters)
        {
            var body = owner.DefineMethod("explicit_get_Item", getter | MethodAttributes.Private | MethodAttributes.Final,
                typeof(int), parameters);
            var il = body.GetILGenerator();
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Ret);
            owner.DefineMethodOverride(body, declaration);
        }

        (string Path, Type Type) Payload(string scope)
        {
            var assembly = new PersistedAssemblyBuilder(new AssemblyName(scope), typeof(object).Assembly);
            var type = assembly.DefineDynamicModule(scope).DefineType(payload, TypeAttributes.Public).CreateType();
            var path = Path.Combine(directory.FullName, scope + ".dll");
            assembly.Save(path);
            return (path, type);
        }

        (string Path, Type Type, (MethodInfo Method, Type[] Parameters)[] Getters, Type FrameType, MethodInfo FrameGetter)
            Contract(string scope, params Type[] arguments)
        {
            var assembly = new PersistedAssemblyBuilder(new AssemblyName(scope), typeof(object).Assembly);
            var module = assembly.DefineDynamicModule(scope);
            var owner = module.DefineType(root, face);
            var methods = arguments.Select(type => AddGetter(owner, type)).ToArray();
            var definition = owner.CreateType();
            var frame = module.DefineType(frameRoot, face);
            var parameter = frame.DefineGenericParameters("T")[0];
            var frameGetter = AddGetter(frame, parameter).Method;
            var frameDefinition = frame.CreateType();
            var path = Path.Combine(directory.FullName, scope + ".dll");
            assembly.Save(path);
            return (path, definition, methods, frameDefinition, frameGetter);

            static (MethodInfo Method, Type[] Parameters) AddGetter(TypeBuilder owner, Type type)
            {
                Type[] parameters = [type];
                var method = owner.DefineMethod("get_Item", getter | MethodAttributes.Public | MethodAttributes.Abstract,
                    typeof(int), parameters);
                var property = owner.DefineProperty("Item", PropertyAttributes.None, typeof(int), parameters);
                property.SetGetMethod(method);
                return (method, parameters);
            }
        }
    }
}
