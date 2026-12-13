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
        const string mapBase = "ScopedAccessor.BaseMap", mapDerived = "ScopedAccessor.DerivedMap";
        const string reintroducedMap = "ScopedAccessor.ReintroducedMap";
        const string defaultRead = "ScopedAccessor.IDefaultRead", defaultNamesake = "ScopedAccessor.DefaultNamesake";
        const string facadeDefault = "ScopedAccessor.IFacade", hiddenDefault = "ScopedAccessor.IHidden";
        const string newFaceBase = "ScopedAccessor.NewFaceBase";
        const string genericMap = "ScopedAccessor.GenericMap`2";
        const string constrainedFace = "ScopedAccessor.IConstrained`1";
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
            var mapped = module.DefineType(mapBase, TypeAttributes.Public | TypeAttributes.Abstract);
            mapped.AddInterfaceImplementation(contract.Type);
            var explicitBody = DefaultAccessor(mapped, contract.Getters[0].Method, typeof(int), [left.Type]);
            var implicitBody = PublicAccessor(mapped, right.Type);
            mapped.DefineProperty("Item", PropertyAttributes.None, typeof(int), [right.Type]).SetGetMethod(implicitBody);
            var mappedBase = mapped.CreateType();
            module.DefineType(mapDerived, TypeAttributes.Public | TypeAttributes.Abstract, mappedBase).CreateType();
            var hidden = module.DefineType("ScopedAccessor.HiddenMap", TypeAttributes.Public | TypeAttributes.Abstract, mappedBase);
            var hiddenBody = PublicAccessor(hidden, left.Type);
            var redeclared = module.DefineType(reintroducedMap, TypeAttributes.Public | TypeAttributes.Abstract, hidden.CreateType());
            redeclared.AddInterfaceImplementation(contract.Type);
            redeclared.CreateType();
            var dim = module.DefineType(defaultRead, face);
            var dimSlot = PublicAccessor(dim, left.Type);
            dim.DefineProperty("Item", PropertyAttributes.None, typeof(int), [left.Type]).SetGetMethod(dimSlot);
            var dimType = dim.CreateType();
            var hiddenDefaultType = module.DefineType(hiddenDefault, face & ~TypeAttributes.Public);
            hiddenDefaultType.AddInterfaceImplementation(dimType);
            var selectedHiddenBody = DefaultAccessor(hiddenDefaultType, dimSlot, typeof(int), [left.Type]);
            var facade = module.DefineType(facadeDefault, face);
            facade.AddInterfaceImplementation(hiddenDefaultType.CreateType());
            facade.CreateType();
            var defaultOnly = module.DefineType("ScopedAccessor.DefaultOnly", TypeAttributes.Public);
            defaultOnly.AddInterfaceImplementation(dimType);
            var shadow = module.DefineType(defaultNamesake, TypeAttributes.Public, defaultOnly.CreateType());
            var shadowBody = PublicAccessor(shadow, left.Type);
            shadow.CreateType();
            var unmapped = module.DefineType(newFaceBase, TypeAttributes.Public);
            var newFaceBody = PublicAccessor(unmapped, left.Type);
            unmapped.CreateType();
            var generic = module.DefineType(genericMap, TypeAttributes.Public | TypeAttributes.Abstract);
            var mapArgument = generic.DefineGenericParameters("A", "B")[1];
            var appliedFrame = contract.FrameType.MakeGenericType(mapArgument);
            generic.AddInterfaceImplementation(appliedFrame);
            var genericBody = DefaultAccessor(generic, TypeBuilder.GetMethod(appliedFrame, contract.FrameGetter),
                typeof(int), [mapArgument]);
            generic.CreateType();
            var constrained = module.DefineType(constrainedFace, face);
            var ownerParameter = constrained.DefineGenericParameters("T")[0];
            var constrainedMethod = constrained.DefineMethod("Describe",
                MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.Abstract | MethodAttributes.NewSlot,
                typeof(int), []);
            var methodParameter = constrainedMethod.DefineGenericParameters("U")[0];
            methodParameter.SetBaseTypeConstraint(ownerParameter);
            methodParameter.SetInterfaceConstraints(typeof(IDisposable));
            constrained.CreateType();
            var providerPath = Path.Combine(directory.FullName, providerScope + ".dll");
            assembly.Save(providerPath);
            foreach (var roots in new[] { new[] { contract.Path, decoy.Path }, new[] { decoy.Path, contract.Path } })
            {
                using var index = Build([typeof(object).Assembly.Location, left.Path, right.Path, .. roots, providerPath]);
                var owner = new TypeNode.Fqn(provider) { Assembly = providerScope };
                var result = new TypeNode.Fqn("kotlin.Int");
                var leftArgument = new TypeNode.Fqn(payload) { Assembly = leftScope };
                var rightArgument = new TypeNode.Fqn(payload) { Assembly = rightScope };
                var contractOwner = new TypeNode.Fqn(root) { Assembly = rootScope };
                BirOverride Edge(TypeNode.Fqn declaring, int token, string property = "Item", string role = "getter")
                {
                    var method = index.DefinitionOf(declaring).GetMethods(DeclaredInstanceSlots).Single(m => m.MetadataToken == token);
                    return new() { Owner = declaring, Member = property, Kind = role, NativeMethodKey = index.NativeMethodKeyOf(method) };
                }
                (MetadataMethodSlot Contract, MetadataMethodSlot Body)? Select(TypeNode.Fqn selectedProvider, BirOverride edge) =>
                    index.SelectedNativeDefaultAccessor(selectedProvider, edge.Member.Value, edge.Kind.Value == "getter" ? "get" : "set",
                        edge.NativeMethodKey.Value, [edge]);
                (MetadataMethodSlot Contract, MetadataMethodSlot Body)? SelectThroughView(TypeNode.Fqn selectedProvider, BirOverride edge,
                    TypeNode.Fqn declaring, bool indirect = false) =>
                    index.SelectedNativeDefaultAccessor(selectedProvider, edge.Member.Value, edge.Kind.Value == "getter" ? "get" : "set",
                        edge.NativeMethodKey.Value, [edge with { Owner = selectedProvider, NativeMethodKey = default,
                            InheritedTargets = new[] { new BirInheritedOverrideTarget {
                                Owner = declaring, NativeMethodKey = edge.NativeMethodKey, Indirect = indirect,
                            } } }]);
                Verify(leftArgument, 0);
                Verify(rightArgument, 1);
                Verify(new TypeNode.Array(leftArgument), 2);
                Verify(TypeNode.Array.General(leftArgument, 2), 3);
                Verify(new TypeNode.Fqn("kotlin.IntArray"), 4, new TypeNode.Array(new TypeNode.Fqn("System.Int32")));
                var namesake = contractOwner with { Assembly = "ScopedAccessorNamesake" };
                if (Select(owner, Edge(namesake, decoy.Getters[1].Method.MetadataToken)) != null)
                    throw new InvalidOperationException("The default accessor acquired a contract from the namesake assembly");
                var applied = new TypeNode.Fqn(frameProvider, [rightArgument, leftArgument]) { Assembly = providerScope };
                var frameOwner = new TypeNode.Fqn(frameRoot, [leftArgument]) { Assembly = rootScope };
                var frameEdge = Edge(frameOwner, contract.FrameGetter.MetadataToken);
                if (Select(applied, frameEdge) is not { Contract: var frameSlot }
                    || frameSlot.Owner.Owner.Args is not [var argument]
                    || argument != leftArgument || frameSlot.Method.MetadataToken != contract.FrameGetter.MetadataToken
                    || SelectThroughView(applied, frameEdge, frameOwner)?.Contract != frameSlot
                    || SelectThroughView(applied, frameEdge, frameOwner, indirect: true) != null
                    || SelectThroughView(applied, frameEdge, frameOwner with { Args = [rightArgument] }) != null
                    || Select(applied, frameEdge with { Owner = frameOwner with { Args = [rightArgument] } }) != null)
                    throw new InvalidOperationException("Native default accessor lost the selected declaring type arguments");
                VerifyBridge(rightArgument);
                VerifyClassMaps();
                var dimEdge = Edge(new TypeNode.Fqn(defaultRead) { Assembly = providerScope }, dimSlot.MetadataToken);
                if (Select(new TypeNode.Fqn(facadeDefault) { Assembly = providerScope }, dimEdge)
                        is not { Contract: var dimContract, Body: var dimBody }
                    || dimContract.Method.MetadataToken != dimSlot.MetadataToken
                    || dimBody.Method.MetadataToken != selectedHiddenBody.MetadataToken || dimBody.Owner.Owner.Name != hiddenDefault)
                    throw new InvalidOperationException("A public inherited default lost its most specific implementation");
                var constraintOwner = new TypeNode.Fqn(constrainedFace, [rightArgument]) { Assembly = providerScope };
                var constraintMethod = index.DefinitionOf(constraintOwner).GetMethod("Describe");
                var disposable = ClrDefinitionType(typeof(IDisposable));
                var authoredParameters = new[] { new BirTypeParameter { Name = "U", Constraints = new TypeNode[] { rightArgument, disposable } } };
                if (!index.TrySelectedNullableGenericSlot(constraintOwner, false, 0, 1,
                        [rightArgument], KotlinOverrideSlotBridge.MethodTypeParameterShapeKey(authoredParameters, []),
                        out _, out _, out _, out _, out var selectedBounds, out _, out _, out _,
                        semanticConstraints: true, selectedNativeSlot: constraintMethod)
                    || selectedBounds is not [var selectedParameter]
                    || !selectedParameter.Constraints.Value.SequenceEqual(new TypeNode[] { new TypeNode.Tv("type", 0), disposable }))
                    throw new InvalidOperationException("The selected native MethodDef lost its scoped or owner-dependent constraint");
                var write = new TypeNode.Fqn(setterProvider) { Assembly = providerScope };
                var writeEdge = Edge(new TypeNode.Fqn(setterRoot) { Assembly = providerScope }, setter.MetadataToken, "Stored", "setter");
                if (!index.DeclaredMethodImpls(index.DefinitionOf(write)).Any(row => row.DeclarationMethodDef == setter.MetadataToken)
                    || Select(write, writeEdge) is not { Contract: var writeSlot }
                    || writeSlot.Owner.Owner.Name != setterRoot || writeSlot.Owner.Owner.Assembly != providerScope
                    || SelectThroughView(write, writeEdge, (TypeNode.Fqn)writeEdge.Owner.Value)?.Contract != writeSlot
                    || index.DescribeSelectedNativeAccessor(writeSlot).ReturnsValue || writeSlot.Method.MetadataToken != setter.MetadataToken)
                    throw new InvalidOperationException("Native default setter did not retain its same-module MethodDef");

                void Verify(TypeNode argumentType, int slot, TypeNode physicalParameter = null)
                {
                    var token = contract.Getters[slot].Method.MetadataToken;
                    if (Select(owner, Edge(contractOwner, token)) is not { Contract: var target, Body: var body }
                        || target.Owner.Owner.Name != root || target.Owner.Owner.Assembly != rootScope
                        || target.Method.MetadataToken != token || body.Method.IsPublic || body.Method.IsAbstract
                        || index.DescribeSelectedNativeAccessor(target) is not { } method
                        || method.NativeReference?.ParameterTypes is not [var parameter] || parameter != (physicalParameter ?? argumentType))
                        throw new InvalidOperationException("Native default accessor lost the selected MethodImpl declaration");
                }

                void VerifyBridge(TypeNode argumentType)
                {
                    var edge = Edge(contractOwner, contract.Getters[1].Method.MetadataToken);
                    var defaultAccessor = new BirInheritedDefaultAccessor {
                        PropertyName = "Item", PropertyAccessor = "get", Params = new[] { argumentType }, Ret = result,
                        Overrides = new[] { edge },
                        Implementation = new BirInheritedImplementation { Owner = owner, Member = "projectedItem", Kind = "getter", Arity = 0,
                            NativeMethodKey = edge.NativeMethodKey },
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

                void VerifyClassMaps()
                {
                    TypeNode.Fqn Scoped(string name, string scope) => new(name) { Assembly = scope };
                    MethodInfo Declaration(string scope, int token) => index.DefinitionOf(Scoped(root, scope))
                        .GetMethods().Single(method => method.MetadataToken == token);
                    var leftSlot = Declaration(rootScope, contract.Getters[0].Method.MetadataToken);
                    var rightSlot = Declaration(rootScope, contract.Getters[1].Method.MetadataToken);
                    var decoySlot = Declaration("ScopedAccessorNamesake", decoy.Getters[0].Method.MetadataToken);
                    var baseOwner = Scoped(mapBase, providerScope);
                    var derived = Scoped(mapDerived, providerScope);
                    var unmappedOwner = Scoped(newFaceBase, providerScope);
                    var genericOwner = Scoped(genericMap, providerScope) with { Args = [rightArgument, leftArgument] };
                    var redeclaredOwner = Scoped(reintroducedMap, providerScope);
                    var shadowOwner = Scoped(defaultNamesake, providerScope);
                    var defaultSlot = index.DefinitionOf(Scoped(defaultRead, providerScope)).GetMethods()
                        .Single(method => method.MetadataToken == dimSlot.MetadataToken);
                    var closedSlot = index.DefinitionOf(Scoped(frameRoot, rootScope))
                        .GetMethods().Single(method => method.MetadataToken == contract.FrameGetter.MetadataToken);
                    MetadataMethodSlot Target(MethodInfo slot, params TypeNode[] args) =>
                        new(index.MetadataInterfaceRoot(slot.DeclaringType, args), slot);
                    var left = Target(leftSlot);
                    var right = Target(rightSlot);
                    var closed = Target(closedSlot, leftArgument);
                    var defaultTarget = Target(defaultSlot);
                    // The index reads the saved image; select the same MethodDef row there.
                    MethodInfo LoadedBody(TypeNode.Fqn owner, MethodInfo built) => index.DefinitionOf(owner)
                        .GetMethods(DeclaredInstanceSlots).Single(method => method.MetadataToken == built.MetadataToken);
                    var classMethod = index.DefinitionOf(baseOwner).GetMethods(DeclaredInstanceSlots)
                        .Single(method => method.MetadataToken == implicitBody.MetadataToken);
                    var classRow = index.SelectedInheritedNativeClassAccessor(derived, "projectedItem", "get",
                        index.NativeMethodKeyOf(classMethod), []);
                    var privateEdge = Edge(contractOwner, leftSlot.MetadataToken);
                    if (classRow is not { Method: var selectedClass } || selectedClass != classMethod
                        || index.DescribeSelectedNativeAccessor(classRow.Value).NativeReference?.ParameterTypes is not [var selectedParameter]
                        || selectedParameter != rightArgument
                        || index.SelectedInheritedNativeClassAccessor(derived, "Item", "get",
                            privateEdge.NativeMethodKey.Value, [privateEdge]) != null)
                        throw new InvalidOperationException("The inherited accessor did not preserve its class MethodDef or called a private implementation");
                    if (index.BindNativeInterfaceSlot(Scoped(frameProvider, providerScope) with { Args = [rightArgument, leftArgument] },
                            closedSlot) != closed
                        || !index.HasInheritedNativeInterfaceMap(derived, left, explicitOnly: true)
                        || !index.HasInheritedNativeInterfaceMap(derived, right)
                        || index.HasInheritedNativeInterfaceMap(derived, right, explicitOnly: true)
                        || index.HasInheritedNativeInterfaceMap(derived, Target(decoySlot))
                        || !index.InheritsNativeInterfaceBody(derived, baseOwner, LoadedBody(baseOwner, explicitBody), left)
                        || !index.InheritsNativeInterfaceBody(derived, baseOwner, LoadedBody(baseOwner, implicitBody), right)
                        || index.InheritsNativeInterfaceBody(derived, baseOwner, LoadedBody(baseOwner, implicitBody), left)
                        || index.HasInheritedNativeInterfaceMap(unmappedOwner, left)
                        || !index.InheritsNativeInterfaceBody(genericOwner, genericOwner, LoadedBody(genericOwner, genericBody),
                            closed)
                        || index.HasInheritedNativeInterfaceMap(genericOwner, Target(closedSlot, rightArgument))
                        || !index.InheritsNativeInterfaceBody(redeclaredOwner, baseOwner, LoadedBody(baseOwner, explicitBody), left)
                        || index.InheritsNativeInterfaceBody(redeclaredOwner, Scoped("ScopedAccessor.HiddenMap", providerScope),
                            LoadedBody(Scoped("ScopedAccessor.HiddenMap", providerScope), hiddenBody), left)
                        || index.HasInheritedNativeInterfaceMap(shadowOwner, defaultTarget)
                        || index.InheritsNativeInterfaceBody(shadowOwner, shadowOwner, LoadedBody(shadowOwner, shadowBody), defaultTarget)
                        || !index.UsesInheritedNativeBodyForNewInterface(unmappedOwner, unmappedOwner,
                            LoadedBody(unmappedOwner, newFaceBody), Scoped(root, rootScope), leftSlot))
                        throw new InvalidOperationException("Exact inherited interface map selected another slot or body");
                }
            }
        }
        finally { directory.Delete(recursive: true); }

        static MethodBuilder DefaultAccessor(TypeBuilder owner, MethodInfo declaration, Type result, Type[] parameters)
        {
            var body = owner.DefineMethod("explicit_" + declaration.Name, getter | MethodAttributes.Private | MethodAttributes.Final,
                result, parameters);
            var il = body.GetILGenerator();
            if (result != typeof(void)) il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Ret);
            owner.DefineMethodOverride(body, declaration);
            return body;
        }

        static MethodBuilder PublicAccessor(TypeBuilder owner, Type parameter)
        {
            var body = owner.DefineMethod("get_Item", getter | MethodAttributes.Public, typeof(int), [parameter]);
            var il = body.GetILGenerator();
            il.Emit(OpCodes.Ldc_I4_2);
            il.Emit(OpCodes.Ret);
            return body;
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
