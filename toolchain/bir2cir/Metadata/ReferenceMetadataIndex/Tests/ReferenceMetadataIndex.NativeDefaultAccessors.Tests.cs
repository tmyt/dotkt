using System.Reflection;
using System.Reflection.Emit;
using DotKt.Bir;
using DotKt.Bir.Lowering;

sealed partial class ReferenceMetadataIndex
{
    static void ScopedNativeDefaultAccessorRows()
    {
        const string payload = "ScopedAccessor.Payload", root = "ScopedAccessor.IRoot", provider = "ScopedAccessor.IDefault";
        const string frameRoot = "ScopedAccessor.IFrameRoot`1", frameProvider = "ScopedAccessor.IFrame`2";
        const string setterRoot = "ScopedAccessor.IWritable", setterProvider = "ScopedAccessor.IDefaultWrite";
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
            Type[] argumentTypes = [left.Type, right.Type, left.Type.MakeArrayType(), left.Type.MakeArrayType(2),
                typeof(int[]), typeof(int[,])];
            var contract = Contract(rootScope, argumentTypes);
            var decoy = Contract("ScopedAccessorNamesake", argumentTypes);
            var assembly = new PersistedAssemblyBuilder(new AssemblyName(providerScope), typeof(object).Assembly);
            var module = assembly.DefineDynamicModule(providerScope);
            var impl = module.DefineType(provider, face);
            impl.AddInterfaceImplementation(contract.Type);
            foreach (var declaration in contract.Getters)
                DefaultAccessor(impl, declaration.Method, typeof(int), declaration.Parameters);
            impl.CreateType();
            var frame = module.DefineType(frameProvider, face);
            var second = frame.DefineGenericParameters("A", "B")[1];
            var inherited = contract.FrameType.MakeGenericType(second);
            frame.AddInterfaceImplementation(inherited);
            DefaultAccessor(frame, TypeBuilder.GetMethod(inherited, contract.FrameGetter), typeof(int), [second]);
            frame.CreateType();
            var writable = module.DefineType(setterRoot, face);
            var setter = writable.DefineMethod("set_Stored", getter | MethodAttributes.Public | MethodAttributes.Abstract,
                typeof(void), [typeof(int)]);
            writable.DefineProperty("Stored", PropertyAttributes.None, typeof(int), []).SetSetMethod(setter);
            var writableDefault = module.DefineType(setterProvider, face);
            writableDefault.AddInterfaceImplementation(writable.CreateType());
            DefaultAccessor(writableDefault, setter, typeof(void), [typeof(int)]);
            writableDefault.CreateType();
            var providerPath = Path.Combine(directory.FullName, providerScope + ".dll");
            assembly.Save(providerPath);
            foreach (var roots in new[] { new[] { contract.Path, decoy.Path }, new[] { decoy.Path, contract.Path } })
            {
                using var index = Build([typeof(object).Assembly.Location, left.Path, right.Path, .. roots, providerPath]);
                var owner = new TypeNode.Fqn(provider) { Assembly = providerScope };
                var result = new TypeNode.Fqn("kotlin.Int");
                var leftArgument = new TypeNode.Fqn(payload) { Assembly = leftScope };
                var rightArgument = new TypeNode.Fqn(payload) { Assembly = rightScope };
                Verify(leftArgument, 0);
                Verify(rightArgument, 1);
                Verify(new TypeNode.Array(leftArgument), 2);
                Verify(TypeNode.Array.General(leftArgument, 2), 3);
                Verify(new TypeNode.Fqn("kotlin.IntArray"), 4, new TypeNode.Array(new TypeNode.Fqn("System.Int32")));
                if (index.TryNativeDefaultAccessor(owner, "Item", "get", [new TypeNode.Fqn(payload)], result, out _, out _))
                    throw new InvalidOperationException("An ambiguous default accessor acquired a namesake parameter TypeDef");
                var applied = new TypeNode.Fqn(frameProvider, [rightArgument, leftArgument]) { Assembly = providerScope };
                if (!index.TryNativeDefaultAccessor(applied, "Item", "get", [leftArgument], result, out var frameOwner, out var frameMethod)
                    || frameOwner.Name != frameRoot || frameOwner.Assembly != rootScope || frameOwner.Args is not [var argument]
                    || argument != leftArgument || frameMethod.MetadataToken != contract.FrameGetter.MetadataToken
                    || index.TryNativeDefaultAccessor(applied, "Item", "get", [rightArgument], result, out _, out _))
                    throw new InvalidOperationException("Native default accessor lost the selected declaring type arguments");
                var unresolved = new TypeNode.Fqn(payload);
                if (index.TryNativeDefaultAccessor(applied with { Args = [rightArgument, unresolved] },
                        "Item", "get", [unresolved], result, out _, out _))
                    throw new InvalidOperationException("An ambiguous provider argument acquired an unscoped default accessor");
                VerifyBridge(rightArgument);
                var write = new TypeNode.Fqn(setterProvider) { Assembly = providerScope };
                if (!index.DeclaredMethodImpls(index.CallerDefinition(write)).Any(row => row.DeclarationMethodDef == setter.MetadataToken)
                    || !index.TryNativeDefaultAccessor(write, "Stored", "set", [result], new TypeNode.Fqn("kotlin.Unit"),
                        out var writeOwner, out var writeMethod)
                    || writeOwner.Name != setterRoot || writeOwner.Assembly != providerScope
                    || writeMethod.ReturnsValue || writeMethod.MetadataToken != setter.MetadataToken)
                    throw new InvalidOperationException("Native default setter did not retain its same-module MethodDef");

                void Verify(TypeNode argumentType, int slot, TypeNode physicalParameter = null)
                {
                    if (!index.TryNativeDefaultAccessor(owner, "Item", "get", [argumentType], result, out var selected, out var method)
                        || selected.Name != root || selected.Assembly != rootScope
                        || method.MetadataToken != contract.Getters[slot].Method.MetadataToken
                        || method.NativeReference?.ParameterTypes is not [var parameter] || parameter != (physicalParameter ?? argumentType))
                        throw new InvalidOperationException("Native default accessor lost the selected MethodImpl declaration");
                }

                void VerifyBridge(TypeNode argumentType)
                {
                    var defaultAccessor = new BirInheritedDefaultAccessor {
                        PropertyName = "Item", PropertyAccessor = "get", Params = new[] { argumentType }, Ret = result,
                        Implementation = new BirInheritedImplementation { Owner = owner, Member = "Item", Kind = "getter", Arity = 0 },
                    };
                    var source = new BirClassDefinition {
                        Kind = "class", Name = "AccessorConsumer", Interfaces = new TypeNode[] { owner },
                        InheritedDefaultAccessors = new[] { defaultAccessor },
                    };
                    var file = new BirFileDeclaration { FileClass = "AccessorProbe", Types = new IBirTypeDeclaration[] { source } };
                    var selection = KotlinOverrideSlotBridge.SelectedInheritedImplementationsSource(source,
                        KotlinOverrideSlotBridge.CreateSourceSelection([file]), index, _ => false, (_, _) => true).Single();
                    var bridge = KotlinOverrideSlotBridge.BuildBridgeSource(source, selection, [argumentType],
                        selection.Method.Ret.Value, "accessor-forwarder", _ => false, index, physicalImplementation: true);
                    if (((BirReturn)bridge.Body.Value.Single()).Value.Value is not BirCallInstance call
                        || !call.DotktDeclarationIdentityBound.OrDefault() || !call.MemberRef.HasValue
                        || call.MemberRef.Value.Assembly.Value != rootScope || call.MemberRef.Value.ParameterTypes.Value is not [var parameter]
                        || parameter != argumentType)
                        throw new InvalidOperationException("Native default accessor bridge lost its exact callable reference");
                }
            }
        }
        finally { directory.Delete(recursive: true); }

        static void DefaultAccessor(TypeBuilder owner, MethodInfo declaration, Type result, Type[] parameters)
        {
            var body = owner.DefineMethod("explicit_" + declaration.Name, getter | MethodAttributes.Private | MethodAttributes.Final,
                result, parameters);
            var il = body.GetILGenerator();
            if (result != typeof(void)) il.Emit(OpCodes.Ldc_I4_1);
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
