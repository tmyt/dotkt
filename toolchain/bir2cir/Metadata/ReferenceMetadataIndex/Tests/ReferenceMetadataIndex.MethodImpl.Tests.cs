using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Toolchain;
using static ReferenceMetadataReader;

sealed partial class ReferenceMetadataIndex
{
    static void ScopedMethodImplRows()
    {
        const string bodyOwner = "MethodImplScope.Provider", contract = "MethodImplScope.Contract";
        const string genericOwner = "MethodImplScope.GenericProvider,Impl`2", genericContract = "MethodImplScope.GenericContract`1";
        const string collisionOwner = "MethodImplScope.CollisionProvider", collisionContract = "MethodImplScope.IOverload`1";
        const string simpleContract = "MethodImplScope.ISimple";
        const string bound = "MethodImplScope.IBound";
        const string first = "MethodImplScopeA", second = "MethodImplScopeB";
        const string shadow = "MethodImplScopeShadow";
        const MethodAttributes slot = MethodAttributes.Public | MethodAttributes.Abstract | MethodAttributes.Virtual | MethodAttributes.NewSlot;
        var directory = Directory.CreateTempSubdirectory("dotkt-methodimpl-scope-");
        try
        {
            var foreign = new PersistedAssemblyBuilder(new AssemblyName(shadow), typeof(object).Assembly);
            var foreignFace = foreign.DefineDynamicModule(shadow).DefineType(contract + "`1",
                TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract);
            foreignFace.DefineGenericParameters("T");
            MethodBuilder ForeignSlot(string name)
            {
                var method = foreignFace.DefineMethod(name, slot, typeof(int), Type.EmptyTypes);
                method.DefineGenericParameters("U");
                return method;
            }
            var shadowFirst = ForeignSlot("First");
            var shadowSecond = ForeignSlot("Second");
            var foreignDefinition = foreignFace.CreateType();
            var shadowPath = Path.Combine(directory.FullName, shadow + ".dll");
            foreign.Save(shadowPath);
            var a = Emit(first, "First", foreignDefinition, shadowFirst);
            var b = Emit(second, "Second", foreignDefinition, shadowSecond);
            foreach (var order in new[] { new[] { a, b }, new[] { b, a } })
            {
                using var index = Build([typeof(object).Assembly.Location, shadowPath, .. order]);
                var left = Verify(first, "First");
                var right = Verify(second, "Second");
                if (left.MetadataToken != right.MetadataToken || left.Module.ModuleVersionId == right.Module.ModuleVersionId)
                    throw new InvalidOperationException("MethodImpl test requires different modules with equal body tokens");
                VerifyClosedCollision(first);
                VerifyClosedCollision(second);

                MethodInfo Verify(string scope, string member)
                {
                    var owner = new TypeNode.Fqn(bodyOwner) { Assembly = scope };
                    var argument = new TypeNode.Array(new TypeNode.Fqn("MethodImplScope.Argument") { Assembly = scope }, 2, false);
                    MetadataMethodSlot Target(string assembly)
                    {
                        var face = index.ResolveRefTypeIn(contract + "`1", assembly);
                        var declaration = face.GetMethods().Single(method => method.Name == member && method.ReturnType.FullName == "System.Int32");
                        return new(index.MetadataInterfaceRoot(face, [argument]), declaration);
                    }
                    var selected = index.DeclaredValueSlotBody(owner, Target(scope))?.Method;
                    var alternate = index.DeclaredValueSlotBody(owner, Target(shadow))?.Method;
                    if (selected?.Name != "Bridge" || selected.Module.Assembly.GetName().Name != scope || alternate?.Name != "ShadowBridge")
                        throw new InvalidOperationException("MethodImpl lookup borrowed another module's body");
                    var reference = ClrMemberReferences.MemberRefOf(index, null, selected, "method", selected.DeclaringType,
                        owner.Args);
                    if (reference.Assembly != scope || reference.ReturnType is not TypeNode.Fqn { Name: "System.Int32" }
                        || reference.ParameterTypes.Length != 0 || reference.GenericArity != 1)
                        throw new InvalidOperationException("Value-slot operand did not retain the selected MethodImpl body");
                    var row = index._methodImplsByBody[new(scope, selected.Module.ModuleVersionId, selected.MetadataToken)].Single();
                    if (row.DeclarationMember != member || row.DeclarationOwner.Name != contract + "`1"
                        || row.DeclarationOwner.Assembly != scope || row.DeclarationOwner.Args is not [TypeNode.Array array]
                        || array.Rank != 2 || array.SzArray || array.Elem is not TypeNode.Fqn { Name: "MethodImplScope.Argument" } element
                        || element.Assembly != scope)
                        throw new InvalidOperationException("The exact MethodImpl declaration or its constructed owner was lost");
                    var binding = index.DeclaredMembersOf(new ReferenceTypeKey(scope, bodyOwner)).Single(candidate =>
                        candidate.DeclaringReference == DeclaringReference.Of(selected.DeclaringType) && candidate.MetadataToken == selected.MetadataToken);
                    var constraints = index.ReferencedMethodImplRows(binding, [binding]).Single().TypeParams;
                    if (constraints is not [var parameter] || !parameter.SpecialConstraints.HasValue
                        || !parameter.SpecialConstraints.Value.SequenceEqual(new[] { scope == first ? "class" : "new" }))
                        throw new InvalidOperationException("MethodImpl constraints came from a competing declaration");
                    var read = selected.DeclaringType.GetMethod("Read");
                    var sourceId = $"{read.Module.ModuleVersionId:N}:{read.MetadataToken:X8}";
                    if (!index.TrySelectedInheritedKotlinDeclaration(owner, sourceId, out var callable))
                        throw new InvalidOperationException("Fixture's selected Kotlin MethodDef is missing");
                    var linked = index.ReferencedMethodImpls(callable).Single();
                    if (linked.SourceDeclaration != callable.MethodDefinition || linked.Declaration != Target(scope).Method
                        || linked.DeclarationOwner != row.DeclarationOwner)
                        throw new InvalidOperationException("Imported bridge did not keep its selected Kotlin MethodDef and PE slot");
                    var hot = callable.MethodDefinition;
                    var bindingRef = BirMemberReference.FromPhysical(ClrMemberReferences.MemberRefOf(index, null, hot,
                        "method", hot.DeclaringType, []));
                    foreach (var alreadyLinked in new[] { false, true })
                    {
                        var continuation = new TypeNode.Fqn("System.Object");
                        var call = new BirNativeInstance { Type = owner, Recv = new BirThis(), Ret = continuation,
                            Args = new IBirExpression[] { new BirDefaultValue { Type = continuation } } };
                        ClrMemberResolution.LinkReferencedColdCall(null, index, call, owner,
                            alreadyLinked ? null : index.NativeMethodKeyOf(hot), alreadyLinked ? bindingRef : null,
                            [continuation], call.Args.Value, instance: true, superCall: !alreadyLinked,
                            linkedDispatch: alreadyLinked ? "call" : null);
                        var entry = index.ResolveSelectedMethod(call.MemberRef.Value);
                        if (entry?.Name != "ContinueRead" || entry.Module != hot.Module || entry.DeclaringType != hot.DeclaringType
                            || call.Dispatch.Value != "call")
                            throw new InvalidOperationException("Cold call lost its exact producer declaration or nonvirtual dispatch");
                    }
                    try
                    {
                        var other = index.ResolveRefTypeIn(bodyOwner, scope == first ? second : first).GetMethod("Read");
                        index.ReferencedMethodImpls(callable with { DeclarationId = $"{other.Module.ModuleVersionId:N}:{other.MetadataToken:X8}" });
                        throw new InvalidOperationException("Accepted an unrelated Kotlin declaration ID on a selected MethodDef");
                    }
                    catch (InvalidOperationException error) when (error.Message.Contains("has no matching referenced MethodDef")) { }
                    // Start at the selected reflected body to test the PE/reflection join independently of type lookup.
                    var generic = index._membersByTypeDef.Values.SelectMany(bodies => bodies).Single(body =>
                        body.DeclaringReference.AssemblyName == scope && body.Name == "GenericBridge");
                    var selectedGeneric = index.ReferencedMethodImplRows(generic, [generic]).Single();
                    var genericConstraints = selectedGeneric.TypeParams.Single().Constraints.Value;
                    if (genericConstraints?.Length != 2 || !genericConstraints.Contains(new TypeNode.Tv("type", 1))
                        || !genericConstraints.Any(value => value is TypeNode.Fqn { Name: bound } nominal && nominal.Assembly == scope))
                        throw new InvalidOperationException("MethodImpl constraints lost their constructed declaring frame or nominal scope");
                    var descriptor = KotlinOverrideSlotBridge.ImportedMethodImplDescriptor(selectedGeneric,
                        selectedGeneric.DeclarationOwner, selectedGeneric.Parameters, selectedGeneric.Return, selectedGeneric.TypeParams);
                    // Exercise the Kotlin-owned interface branch with the same
                    // two real PE TypeDefs. Carrier admission is tested separately.
                    foreach (var declaring in index.Assemblies.Where(candidate => candidate.DotKt.PhysicalTypeShapes.ContainsKey(genericContract)))
                        declaring.DotKt.KotlinAbiTypeDefs.Add(genericContract);
                    Stamp(new BirFunctionDeclaration { Name = "genericForward", ClrInterfaceImpls = new[] { descriptor } });
                    if (descriptor.MemberRef.Value.Assembly.Value != scope)
                        throw new InvalidOperationException("MethodImpl constraint verification lost the selected declaration");
                    return selected;
                }

                void Stamp(BirFunctionDeclaration method)
                {
                    var consumer = new BirClassDefinition { Name = "Consumer", Kind = "class", Methods = new[] { method },
                        Interfaces = method.ClrInterfaceImpls.Value.Select(descriptor => descriptor.Owner.Value).Distinct().ToArray() };
                    ClrMemberResolution.ResolveInterfaceSlots(null,
                        [new BirFileDeclaration { Types = new IBirTypeDeclaration[] { consumer } }], index);
                }

                void VerifyClosedCollision(string scope)
                {
                    var source = index.DeclaredMembersOf(new ReferenceTypeKey(scope, collisionOwner)).Single(body =>
                        body.DeclaringReference.AssemblyName == scope && body.Name == "BridgeBoth");
                    var rows = index.ReferencedMethodImplRows(source, [source]);
                    if (rows.Count != 3 || index.MethodImplRows(source).Count(row => row.DeclarationToken >> 24 == 0x06) != 1)
                        throw new InvalidOperationException("Expected both constructed MemberRefs and a same-module MethodDef");
                    var bridge = new BirFunctionDeclaration { Name = "forward" };
                    foreach (var selected in rows)
                    {
                        var descriptor = KotlinOverrideSlotBridge.ImportedMethodImplDescriptor(selected,
                            selected.DeclarationOwner, selected.Parameters, selected.Return, selected.TypeParams);
                        KotlinOverrideSlotBridge.AddSourceImpl(bridge, descriptor, isInterface: true);
                    }
                    Stamp(bridge);
                    var targets = bridge.ClrInterfaceImpls.Value.Select(value => value.MemberRef.Value).ToArray();
                    if (targets.Length != 3 || targets.Any(target => target.Assembly.Value != scope))
                        throw new InvalidOperationException("Different selected MethodImpl declarations collapsed after application");
                    var overloads = targets.Where(target => target.DeclaringType.Value is TypeNode.Fqn { Name: collisionContract }).ToArray();
                    if (overloads.Length != 2 || !overloads.Any(target => target.ParameterTypes.Value is [TypeNode.Tv { Scope: "type", I: 0 }])
                        || !overloads.Any(target => target.ParameterTypes.Value is [TypeNode.Fqn { Name: "System.String" }])
                        || targets.Count(target => target.DeclaringType.Value is TypeNode.Fqn { Name: simpleContract }) != 1)
                        throw new InvalidOperationException("A MethodImpl operand did not retain its recorded open declaration");
                    var selectedOverloads = rows.Where(row => row.DeclarationOwner.Name == collisionContract).ToArray();
                    foreach (var ordered in new[] { selectedOverloads, selectedOverloads.Reverse().ToArray() })
                    {
                        var owner = ordered[0].DeclarationOwner;
                        var implementation = new BirFunctionDeclaration { Name = "Put", DeclarationId = "consumer-put",
                            Vis = "public", Abstract = false, Virtual = true,
                            Params = new[] { new BirParameter { Name = "value", Type = new TypeNode.Fqn("System.String") } },
                            Ret = MemberRefNode.Void, Body = Array.Empty<IBirStatement>(),
                            Overrides = ordered.Select(row => new BirOverride {
                                Owner = row.DeclarationOwner, Member = row.Declaration.Name, Kind = "method", Arity = 0,
                                NativeMethodKey = index.NativeMethodKeyOf(row.Declaration),
                            }).ToArray(),
                        };
                        var consumer = new BirInterfaceDefinition { Name = "ConsumerFace", Kind = "interface",
                            Interfaces = new TypeNode[] { owner }, Methods = new[] { implementation } };
                        var roots = new[] { new BirFileDeclaration { Types = new IBirTypeDeclaration[] { consumer } } };
                        KotlinOverrideSlotBridge.ApplyAll(roots, _ => false, index, new HashSet<string> { "ConsumerFace" },
                            false, null, null, null, _ => false);
                        var attached = consumer.Methods.Value.Where(method => method.ClrInterfaceImpls.HasValue)
                            .SelectMany(method => method.ClrInterfaceImpls.Value).ToArray();
                        if (attached.Length != 2 || !attached.Select(row => row.SelectedReferenceMethod).ToHashSet()
                                .SetEquals(ordered.Select(row => row.Declaration)))
                            throw new InvalidOperationException("The override walk lost one of two selected equal-shape MethodDefs");
                        ClrMemberResolution.ResolveInterfaceSlots(null, roots, index);
                    }
                    var modifiedBody = index.DeclaredMembersOf(new ReferenceTypeKey(scope, collisionOwner))
                        .Single(body => body.Name == "ModifiedBridge");
                    var modified = index.ReferencedMethodImplRows(modifiedBody, [modifiedBody]).Single();
                    if (modified.Parameters is not [TypeNode.Mod { Req: false, Of: TypeNode.Array }])
                        throw new InvalidOperationException("Imported MethodImpl lost its selected signature's custom modifier");
                    var descriptorWithModifier = KotlinOverrideSlotBridge.ImportedMethodImplDescriptor(modified,
                        modified.DeclarationOwner, modified.Parameters, modified.Return, modified.TypeParams);
                    Stamp(new BirFunctionDeclaration { Name = "modifiedForward", ClrInterfaceImpls = new[] { descriptorWithModifier } });
                    if (descriptorWithModifier.MemberRef.Value.ParameterTypes.Value is not [TypeNode.Mod { Req: false }])
                        throw new InvalidOperationException("Selected MethodImpl custom modifier did not reach the emitted operand");
                }
            }
        }
        finally { directory.Delete(recursive: true); }

        string Emit(string scope, string member, Type foreign, MethodBuilder foreignMethod)
        {
            var assembly = new PersistedAssemblyBuilder(new AssemblyName(scope), typeof(object).Assembly);
            var module = assembly.DefineDynamicModule(scope);
            assembly.SetCustomAttribute(new CustomAttributeBuilder(
                typeof(AssemblyMetadataAttribute).GetConstructor([typeof(string), typeof(string)]),
                [DotKtAssemblyMarkerKey, DotKtAssemblyMarkerValue]));
            var argument = module.DefineType("MethodImplScope.Argument", TypeAttributes.Public).CreateType();
            var face = module.DefineType(contract + "`1", TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract);
            face.DefineGenericParameters("T");
            var constraint = scope == first ? GenericParameterAttributes.ReferenceTypeConstraint
                : GenericParameterAttributes.DefaultConstructorConstraint;
            var alternative = scope == first ? GenericParameterAttributes.DefaultConstructorConstraint
                : GenericParameterAttributes.ReferenceTypeConstraint;
            var method = face.DefineMethod(member, slot, typeof(int), Type.EmptyTypes);
            method.DefineGenericParameters("U")[0].SetGenericParameterAttributes(constraint);
            face.DefineMethod(member, slot, typeof(string), Type.EmptyTypes)
                .DefineGenericParameters("U")[0].SetGenericParameterAttributes(alternative);
            var application = face.CreateType().MakeGenericType(argument.MakeArrayType(2));
            var provider = module.DefineType(bodyOwner, TypeAttributes.Public | TypeAttributes.Abstract);
            ConstructorInfo Carrier(string name)
            {
                var type = module.DefineType("DotKt.Runtime.CompilerServices." + name,
                    TypeAttributes.NotPublic | TypeAttributes.Sealed, typeof(Attribute));
                type.SetCustomAttribute(new CustomAttributeBuilder(typeof(CompilerGeneratedAttribute).GetConstructor([]), []));
                var constructor = type.DefineConstructor(MethodAttributes.Public, CallingConventions.Standard, [typeof(string), typeof(byte[])]);
                var code = constructor.GetILGenerator();
                code.Emit(OpCodes.Ldarg_0);
                code.Emit(OpCodes.Call, typeof(Attribute).GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic, null, [], null));
                code.Emit(OpCodes.Ret);
                type.CreateType();
                return constructor;
            }
            provider.AddInterfaceImplementation(application);
            var overload = provider.DefineMethod("Bridge", MethodAttributes.Family | MethodAttributes.HideBySig,
                typeof(string), Type.EmptyTypes);
            overload.DefineGenericParameters("U")[0].SetGenericParameterAttributes(constraint);
            var alternateBody = overload.GetILGenerator();
            alternateBody.Emit(OpCodes.Ldnull);
            alternateBody.Emit(OpCodes.Ret);
            var body = provider.DefineMethod("Bridge", MethodAttributes.Private | MethodAttributes.Virtual | MethodAttributes.NewSlot |
                MethodAttributes.Final, typeof(int), Type.EmptyTypes);
            body.DefineGenericParameters("U")[0].SetGenericParameterAttributes(constraint);
            var il = body.GetILGenerator();
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Ret);
            provider.DefineMethodOverride(body, TypeBuilder.GetMethod(application, method));
            var source = provider.DefineMethod("Read", MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.NewSlot,
                typeof(int), Type.EmptyTypes);
            var readIl = source.GetILGenerator();
            readIl.Emit(OpCodes.Ldc_I4_1);
            readIl.Emit(OpCodes.Ret);
            var bindingCtor = Carrier("KotlinClrBindingAttribute");
            source.SetCustomAttribute(new CustomAttributeBuilder(bindingCtor,
                [BirCarrier.MessagePackV1, MemberMetadataCodec.Encode(new(Callable: new("")), MemberMetadataTarget.Method)]));
            MethodBuilder continuation = null;
            foreach (var name in new[] { "ContinueRead", "Read$dotkt_suspend" })
            {
                var entry = provider.DefineMethod(name, MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.NewSlot,
                    typeof(object), [typeof(object)]);
                if (name == "ContinueRead") continuation = entry;
                var entryIl = entry.GetILGenerator();
                entryIl.Emit(OpCodes.Ldnull);
                entryIl.Emit(OpCodes.Ret);
            }
            var shadowApplication = foreign.MakeGenericType(argument.MakeArrayType(2));
            provider.AddInterfaceImplementation(shadowApplication);
            var shadowBody = provider.DefineMethod("ShadowBridge", MethodAttributes.Private | MethodAttributes.Virtual
                | MethodAttributes.NewSlot | MethodAttributes.Final, typeof(int), Type.EmptyTypes);
            shadowBody.DefineGenericParameters("U");
            var shadowIl = shadowBody.GetILGenerator();
            shadowIl.Emit(OpCodes.Ldc_I4_2);
            shadowIl.Emit(OpCodes.Ret);
            provider.DefineMethodOverride(shadowBody, TypeBuilder.GetMethod(shadowApplication, foreignMethod));
            provider.CreateType();

            var marker = module.DefineType(bound, TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract).CreateType();
            var genericFace = module.DefineType(genericContract, TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract);
            var input = genericFace.DefineGenericParameters("T")[0];
            var read = genericFace.DefineMethod("Read", slot, typeof(int), Type.EmptyTypes);
            var required = read.DefineGenericParameters("U")[0];
            required.SetBaseTypeConstraint(input);
            required.SetInterfaceConstraints(marker);
            var genericProvider = module.DefineType(genericOwner, TypeAttributes.Public | TypeAttributes.Abstract);
            var secondArgument = genericProvider.DefineGenericParameters("A", "B")[1];
            var appliedFace = genericFace.CreateType().MakeGenericType(secondArgument);
            genericProvider.AddInterfaceImplementation(appliedFace);
            var genericBody = genericProvider.DefineMethod("GenericBridge", MethodAttributes.Private | MethodAttributes.Virtual |
                MethodAttributes.NewSlot | MethodAttributes.Final, typeof(int), Type.EmptyTypes);
            var actual = genericBody.DefineGenericParameters("U")[0];
            actual.SetBaseTypeConstraint(secondArgument);
            actual.SetInterfaceConstraints(marker);
            var genericIl = genericBody.GetILGenerator();
            genericIl.Emit(OpCodes.Ldc_I4_1);
            genericIl.Emit(OpCodes.Ret);
            genericProvider.DefineMethodOverride(genericBody, TypeBuilder.GetMethod(appliedFace, read));
            genericProvider.CreateType();

            var overloads = module.DefineType(collisionContract, TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract);
            var variable = overloads.DefineGenericParameters("T").Single();
            // After applying string, these distinct open declarations have exactly the same closed signature.
            var variableSlot = overloads.DefineMethod("Put", slot, typeof(void), [variable]);
            var stringSlot = overloads.DefineMethod("Put", slot, typeof(void), [typeof(string)]);
            var closed = overloads.CreateType().MakeGenericType(typeof(string));
            var simple = module.DefineType(simpleContract, TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract);
            var simpleSlot = simple.DefineMethod("Put", slot, typeof(void), [typeof(string)]);
            var modifiedSlot = simple.DefineMethod("Modified", slot);
            modifiedSlot.SetSignature(typeof(void), null, null, [typeof(int[])], null, [[typeof(IsConst)]]);
            var both = module.DefineType(collisionOwner, TypeAttributes.Public | TypeAttributes.Abstract);
            both.AddInterfaceImplementation(closed);
            both.AddInterfaceImplementation(simple.CreateType());
            var bridge = both.DefineMethod("BridgeBoth", MethodAttributes.Private | MethodAttributes.Virtual |
                MethodAttributes.NewSlot | MethodAttributes.Final, typeof(void), [typeof(string)]);
            bridge.GetILGenerator().Emit(OpCodes.Ret);
            both.DefineMethodOverride(bridge, TypeBuilder.GetMethod(closed, variableSlot));
            both.DefineMethodOverride(bridge, TypeBuilder.GetMethod(closed, stringSlot));
            both.DefineMethodOverride(bridge, simpleSlot);
            var modifiedBridge = both.DefineMethod("ModifiedBridge", MethodAttributes.Private | MethodAttributes.Virtual |
                MethodAttributes.NewSlot | MethodAttributes.Final);
            modifiedBridge.SetSignature(typeof(void), null, null, [typeof(int[])], null, [[typeof(IsConst)]]);
            modifiedBridge.GetILGenerator().Emit(OpCodes.Ret);
            both.DefineMethodOverride(modifiedBridge, modifiedSlot);
            both.CreateType();
            var path = Path.Combine(directory.FullName, scope + ".dll");
            var metadata = assembly.GenerateMetadata(out var codeStream, out var fields);
            var target = new byte[sizeof(int)];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(target, source.MetadataToken);
            Attach(continuation, MemberMetadataCodec.Encode(new(Link: new(MethodRole.Continuation, target)), MemberMetadataTarget.Method));
            var operands = new DefinitionOperands(new Dictionary<string, string> { ["source"] = "source" });
            var origin = MemberMetadataCodec.Encode(new(Origin: new(SourceDeclaration: "source")), MemberMetadataTarget.Method, operands: operands);
            target.CopyTo(origin, operands.Fixups.Single().Offset);
            Attach(body, origin);
            void Attach(MethodBuilder method, byte[] payload)
            {
                var blob = new BlobBuilder();
                blob.WriteUInt16(1);
                blob.WriteSerializedString(BirCarrier.MessagePackV1);
                blob.WriteInt32(payload.Length);
                blob.WriteBytes(payload);
                blob.WriteUInt16(0);
                metadata.AddCustomAttribute(MetadataTokens.EntityHandle(method.MetadataToken),
                    MetadataTokens.EntityHandle(bindingCtor.MetadataToken), metadata.GetOrAddBlob(blob));
            }
            var image = new BlobBuilder();
            new ManagedPEBuilder(PEHeaderBuilder.CreateLibraryHeader(), new MetadataRootBuilder(metadata),
                codeStream, mappedFieldData: fields).Serialize(image);
            File.WriteAllBytes(path, image.ToArray());
            return path;
        }
    }
}
