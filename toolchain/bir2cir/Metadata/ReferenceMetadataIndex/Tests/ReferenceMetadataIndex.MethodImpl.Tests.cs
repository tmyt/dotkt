using System.Reflection;
using System.Reflection.Emit;
using DotKt.Bir;
using static ReferenceMetadataReader;

sealed partial class ReferenceMetadataIndex
{
    static void ScopedMethodImplRows()
    {
        const string bodyOwner = "MethodImplScope.Provider", contract = "MethodImplScope.Contract";
        const string genericOwner = "MethodImplScope.GenericProvider,Impl`2", genericContract = "MethodImplScope.GenericContract`1";
        const string bound = "MethodImplScope.IBound";
        const string first = "MethodImplScopeA", second = "MethodImplScopeB";
        var directory = Directory.CreateTempSubdirectory("dotkt-methodimpl-scope-");
        try
        {
            var a = Emit(first, "First");
            var b = Emit(second, "Second");
            foreach (var order in new[] { new[] { a, b }, new[] { b, a } })
            {
                using var index = Build([typeof(object).Assembly.Location, .. order]);
                var left = Verify(first, "First", "Second");
                var right = Verify(second, "Second", "First");
                if (left.MetadataToken != right.MetadataToken || left.Module.ModuleVersionId == right.Module.ModuleVersionId)
                    throw new InvalidOperationException("MethodImpl test requires different modules with equal body tokens");

                MethodInfo Verify(string scope, string member, string wrong)
                {
                    var owner = new TypeNode.Fqn(bodyOwner) { Assembly = scope };
                    var selected = index.ValueSlotBridge(owner, contract, member);
                    if (selected?.Module.Assembly.GetName().Name != scope || index.ValueSlotBridge(owner, contract, wrong) != null)
                        throw new InvalidOperationException("MethodImpl lookup borrowed another module's body");
                    var reference = ClrMemberReferences.MemberRefOf(index, null, selected, "method", selected.DeclaringType,
                        owner.Args, exactSignature: true);
                    if (reference.Assembly != scope || reference.ReturnType is not TypeNode.Fqn { Name: "System.Int32" }
                        || reference.ParameterTypes.Length != 0 || reference.GenericArity != 1)
                        throw new InvalidOperationException("Value-slot operand did not retain the selected MethodImpl body");
                    var row = index._methodImplsByBody[new(scope, selected.Module.ModuleVersionId, selected.MetadataToken)].Single();
                    if (row.DeclarationMember != member || row.DeclarationOwner.Name != contract + "`1"
                        || row.DeclarationOwner.Assembly != scope || row.DeclarationOwner.Args is not [TypeNode.Array array]
                        || array.Rank != 2 || array.SzArray || array.Elem is not TypeNode.Fqn { Name: "MethodImplScope.Argument" } element
                        || element.Assembly != scope)
                        throw new InvalidOperationException("The exact MethodImpl declaration or its constructed owner was lost");
                    var constraints = index.MethodImplDeclarationConstraints(row);
                    if (constraints is not [var parameter] || !parameter.SpecialConstraints.HasValue
                        || !parameter.SpecialConstraints.Value.SequenceEqual(new[] { scope == first ? "class" : "new" }))
                        throw new InvalidOperationException("MethodImpl constraints came from a competing declaration");
                    // Start at the selected reflected body to test the PE/reflection join independently of type lookup.
                    var generic = index._membersByPhysicalOwner.Values.SelectMany(bodies => bodies).Single(body =>
                        body.DeclaringReference.AssemblyName == scope && body.Name == "GenericBridge");
                    var genericRow = index.MethodImplRows(generic).Single();
                    var genericConstraints = index.MethodImplDeclarationConstraints(genericRow).Single().Constraints.Value;
                    if (genericConstraints?.Length != 2 || !genericConstraints.Contains(new TypeNode.Tv("type", 1))
                        || !genericConstraints.Any(value => value is TypeNode.Fqn { Name: bound } nominal && nominal.Assembly == scope))
                        throw new InvalidOperationException("MethodImpl constraints lost their constructed declaring frame or nominal scope");
                    return selected;
                }
            }
        }
        finally { directory.Delete(recursive: true); }

        string Emit(string scope, string member)
        {
            var assembly = new PersistedAssemblyBuilder(new AssemblyName(scope), typeof(object).Assembly);
            var module = assembly.DefineDynamicModule(scope);
            assembly.SetCustomAttribute(new CustomAttributeBuilder(
                typeof(AssemblyMetadataAttribute).GetConstructor([typeof(string), typeof(string)]),
                [DotKtAssemblyMarkerKey, DotKtAssemblyMarkerValue]));
            var argument = module.DefineType("MethodImplScope.Argument", TypeAttributes.Public).CreateType();
            var face = module.DefineType(contract + "`1", TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract);
            face.DefineGenericParameters("T");
            const MethodAttributes slot = MethodAttributes.Public | MethodAttributes.Abstract | MethodAttributes.Virtual | MethodAttributes.NewSlot;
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
            var path = Path.Combine(directory.FullName, scope + ".dll");
            assembly.Save(path);
            return path;
        }
    }
}
