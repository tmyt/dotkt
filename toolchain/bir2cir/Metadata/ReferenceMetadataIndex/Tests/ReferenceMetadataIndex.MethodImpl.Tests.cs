using System.Reflection;
using System.Reflection.Emit;
using DotKt.Bir;
using static ReferenceMetadataReader;

sealed partial class ReferenceMetadataIndex
{
    static void ScopedMethodImplRows()
    {
        const string bodyOwner = "MethodImplScope.Provider", contract = "MethodImplScope.Contract";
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
                if (left.MetadataToken != right.MetadataToken || left.DeclaringReference.ModuleVersionId == right.DeclaringReference.ModuleVersionId)
                    throw new InvalidOperationException("MethodImpl test requires different modules with equal body tokens");

                MemberBinding Verify(string scope, string member, string wrong)
                {
                    var owner = new TypeNode.Fqn(bodyOwner) { Assembly = scope };
                    var selected = index.ValueSlotBridge(owner, contract, member);
                    if (selected?.DeclaringReference?.AssemblyName != scope || index.ValueSlotBridge(owner, contract, wrong) != null)
                        throw new InvalidOperationException("MethodImpl lookup borrowed another module's body");
                    var row = index.MethodImplRows(selected).Single();
                    if (row.DeclarationMember != member || row.DeclarationOwner.Name != contract + "`1"
                        || row.DeclarationOwner.Assembly != scope || row.DeclarationOwner.Args is not [TypeNode.Array array]
                        || array.Rank != 2 || array.SzArray || array.Elem is not TypeNode.Fqn { Name: "MethodImplScope.Argument" } element
                        || element.Assembly != scope)
                        throw new InvalidOperationException("The exact MethodImpl declaration or its constructed owner was lost");
                    var constraints = index.MethodImplDeclarationConstraints(row);
                    if (constraints is not [var parameter] || !parameter.SpecialConstraints.HasValue
                        || !parameter.SpecialConstraints.Value.SequenceEqual(new[] { scope == first ? "class" : "new" }))
                        throw new InvalidOperationException("MethodImpl constraints came from a competing declaration");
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
            var body = provider.DefineMethod("Bridge", MethodAttributes.Private | MethodAttributes.Virtual | MethodAttributes.NewSlot |
                MethodAttributes.Final, typeof(int), Type.EmptyTypes);
            body.DefineGenericParameters("U")[0].SetGenericParameterAttributes(constraint);
            var il = body.GetILGenerator();
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Ret);
            provider.DefineMethodOverride(body, TypeBuilder.GetMethod(application, method));
            provider.CreateType();
            var path = Path.Combine(directory.FullName, scope + ".dll");
            assembly.Save(path);
            return path;
        }
    }
}
