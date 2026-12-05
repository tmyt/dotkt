using System.Reflection;
using System.Reflection.Emit;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ForeignNullableGenericCrossing
{
    internal static void SelfTest()
    {
        var integer = new TypeNode.Fqn("System.Int32");
        var nullable = new TypeNode.Nullable(integer);
        var foreign = new TypeNode.Fqn("System.Collections.Generic.List`1", new TypeNode[] { nullable });
        var unit = new TypeNode.Fqn("void");
        var reference = new BirMemberReference {
            Name = "Scalar", DeclaringType = new TypeNode.Fqn("Boundary"), GenericArity = 0,
            ParameterTypes = new TypeNode[] { nullable }, ReturnType = unit,
        };
        var scalar = new BirNativeStatic {
            Type = new TypeNode.Fqn("Boundary"), Method = "Scalar", MemberRef = reference, ResolvedMemberReturn = unit,
        };
        Check(scalar, "owning-boundary");
        if (scalar.ResolvedMemberReturn.IsPresent || !ReferenceEquals(scalar.MemberRef.Value, reference)
            || reference.ParameterTypes.Value[0] != nullable)
            throw new InvalidOperationException("Foreign validation changed an inhabitable scalar signature or kept its consumed return stamp");

        static void Refused(Action check, string position)
        {
            try { check(); }
            catch (InvalidOperationException error) when (error.Message.Contains(position, StringComparison.Ordinal)) { return; }
            throw new InvalidOperationException("Owning foreign validation did not check its selected declaration's " + position);
        }
        var parameterCrossing = new BirNativeStatic {
            Type = new TypeNode.Fqn("Boundary"), Method = "Parameter", ResolvedMemberReturn = unit,
            MemberRef = new BirMemberReference { ParameterTypes = new TypeNode[] { foreign }, ReturnType = unit },
        };
        Refused(() => Check(parameterCrossing, "owning-boundary"), "parameter 0");
        var returnCrossing = new BirNativeStatic {
            Type = new TypeNode.Fqn("Boundary"), Method = "Return", Ret = new TypeNode.Fqn("object"),
            ResolvedMemberReturn = foreign,
            MemberRef = new BirMemberReference { ParameterTypes = Array.Empty<TypeNode>(), ReturnType = foreign },
        };
        Refused(() => Check(returnCrossing, "owning-boundary"), "return");
        var readonlyNullable = new TypeNode.Fqn("System.Collections.Generic.IReadOnlyCollection`1", new TypeNode[] { nullable });
        Refused(() => CheckParameters(new[] { readonlyNullable }, "owning-boundary", "Boundary", "Unattested"), "parameter 0");
        Refused(() => CheckParameters(new TypeNode[] { new TypeNode.ByRef(readonlyNullable) }, "owning-boundary", "Boundary", "Ref"), "parameter 0");
        Refused(() => Check(new BirNativeStatic { Type = new TypeNode.Fqn("Boundary"), Method = "NativeOnlyReturn",
            Ret = new TypeNode.Fqn("object"), ResolvedMemberReturn = readonlyNullable,
            MemberRef = new BirMemberReference { ParameterTypes = Array.Empty<TypeNode>(), ReturnType = readonlyNullable } }, "owning-boundary"), "return");

        var physical = NullableGenericErasure.ErasedLoweredSlot(foreign);
        var parameter = new BirParameter { Name = "value", Type = physical, NullableGeneric = foreign };
        var pending = new BirPendingSlotMetadata { Erased = foreign };
        var stamped = new BirParameter { Name = "value", Type = parameter.Type, RoundtripSlot = pending };
        var refs = ReferenceMetadataIndex.Build(Array.Empty<string>());
        var slot = new Slot { Name = "Take", Arity = 0, Params = new TypeNode[] { foreign }, Ret = foreign };
        BirFunctionDeclaration Method(BirParameter value) => new() {
            Name = "Take", Params = new[] { value }, Ret = physical, NullableGenericRet = foreign,
            Body = new IBirStatement[] { new BirReturn { Value = new BirLocal { Name = value.Name.Value } } },
        };
        var method = Method(parameter);
        var stampedMethod = Method(stamped);
        if (!Declares(new[] { method }, slot, refs) || !Declares(new[] { stampedMethod }, slot, refs)
            || PreErasureTypeOf(stamped) != foreign
            || Declares(new[] { Method(new BirParameter { Name = "sibling", Type = parameter.Type }) }, slot, refs))
            throw new InvalidOperationException("Owning slot validation lost raw/stamped source correspondence or confused an erased sibling");

        var field = new BirFieldDeclaration { Name = "value", Type = physical, NullableGeneric = foreign };
        var property = new BirPropertyDeclaration { Name = "Value", Type = physical, NullableGeneric = foreign };
        stampedMethod.Name = "StampedTake";
        var owner = new BirClassDefinition { Name = "BoundaryOwner", Kind = "class", Fields = new[] { field },
            Properties = new[] { property }, Methods = new[] { method, stampedMethod } };
        var root = new BirFileDeclaration { FileClass = "BoundaryFile", Types = new IBirTypeDeclaration[] { owner } };
        CheckImplementedSlots(new[] { (root, "owning-boundary") }, refs);
        var capture = new BirCaptureDescriptor { Name = "captured", Type = physical, NullableGeneric = foreign };
        DropSlotRecords(capture);
        if (parameter.NullableGeneric.IsPresent || field.NullableGeneric.IsPresent || property.NullableGeneric.IsPresent
            || method.NullableGenericRet.IsPresent || stampedMethod.NullableGenericRet.IsPresent || capture.NullableGeneric.IsPresent
            || !ReferenceEquals(stamped.RoundtripSlot.Value, pending) || !ReferenceEquals(pending.Erased.Value, foreign))
            throw new InvalidOperationException("Owning slot validation did not consume the raw stash or modified pending output metadata");
        CheckScopedInheritedSlots();
        Console.WriteLine("[owning foreign boundary] self-test OK (selected parameter/return, source-slot correspondence, record consumption)");
    }

    static void CheckScopedInheritedSlots()
    {
        const string common = "Crossing.IContract";
        const string left = "CrossingLeft", right = "CrossingRight";
        var directory = Directory.CreateTempSubdirectory("dotkt-crossing-scope-");
        try
        {
            string Emit(string scope, string view, Type result)
            {
                var assembly = new PersistedAssemblyBuilder(new AssemblyName(scope), typeof(object).Assembly);
                var module = assembly.DefineDynamicModule(scope);
                const TypeAttributes face = TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Interface;
                var contract = module.DefineType(common, face);
                contract.DefineMethod("Read", MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.Abstract, result, []);
                var parent = contract.CreateType();
                var distinct = module.DefineType(view, face);
                distinct.AddInterfaceImplementation(parent);
                distinct.CreateType();
                var path = Path.Combine(directory.FullName, scope + ".dll");
                assembly.Save(path);
                return path;
            }
            using var refs = ReferenceMetadataIndex.Build([typeof(object).Assembly.Location,
                Emit(left, "Crossing.ILeft", typeof(List<int?>)), Emit(right, "Crossing.IRight", typeof(int))]);
            BirClassDefinition Derive(string name, string parent, string scope, bool isAbstract = false) => new() {
                Kind = "class", Name = name, Abstract = isAbstract,
                Interfaces = new TypeNode[] { new TypeNode.Fqn(parent) { Assembly = scope } },
            };
            var warm = Derive("Warm", "Crossing.ILeft", left, isAbstract: true);
            var healthy = Derive("Healthy", "Crossing.IRight", right);
            healthy.Methods = new[] { new BirFunctionDeclaration { Name = "Read", Override = true, Params = Array.Empty<BirParameter>(),
                Ret = new TypeNode.Fqn("System.Int32"), Body = new IBirStatement[] { new BirReturn { Value = new BirConstant {
                    Type = new TypeNode.Fqn("System.Int32"), Value = new BirLiteral.IntegerLiteral(42),
                } } } } };
            var bad = Derive("Uninhabitable", "Crossing.ILeft", left);
            void Check(params IBirTypeDeclaration[] types) => CheckImplementedSlots(
                [(new BirFileDeclaration { FileClass = "ScopeProbe", Types = types }, "scoped-foreign-boundary")], refs);
            void Reject(params IBirTypeDeclaration[] types)
            {
                try { Check(types); }
                catch (InvalidOperationException error) when (error.Message.Contains("'Uninhabitable'", StringComparison.Ordinal)
                    && error.Message.Contains("'Read'", StringComparison.Ordinal)
                    && error.Message.Contains("at its return", StringComparison.Ordinal)) { return; }
                throw new InvalidOperationException("Scoped inherited slot validation used a different declaration in place of the crossing");
            }
            Check(warm, healthy);
            Reject(healthy, bad);
            Reject(new BirInterfaceDefinition { Kind = "interface", Name = common, Abstract = true }, bad);
        }
        finally { directory.Delete(recursive: true); }
    }
}
