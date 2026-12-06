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
        BirFunctionDeclaration Method(BirParameter value) => new() {
            Name = "Take", Params = new[] { value }, Ret = physical, NullableGenericRet = foreign,
            Body = new IBirStatement[] { new BirReturn { Value = new BirLocal { Name = value.Name.Value } } },
        };
        var method = Method(parameter);
        var stampedMethod = Method(stamped);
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
        CheckNativeSlotOccupancy();
        Console.WriteLine("[owning foreign boundary] self-test OK (selected parameter/return and record consumption)");
    }

    static void CheckNativeSlotOccupancy()
    {
        const string scope = "NativeSlotOccupancy";
        const MethodAttributes virtualSlot = MethodAttributes.Public | MethodAttributes.Virtual;
        const TypeAttributes face = TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract;
        var directory = Directory.CreateTempSubdirectory("dotkt-native-slot-occupancy-");
        try
        {
            var assembly = new PersistedAssemblyBuilder(new AssemblyName(scope), typeof(object).Assembly);
            var module = assembly.DefineDynamicModule(scope);
            var crossing = typeof(List<int?>);
            Type Interface(string name, Type result, bool defaultBody = false)
            {
                var builder = module.DefineType(name, face);
                Define(builder, "Read", virtualSlot | MethodAttributes.NewSlot, result, defaultBody);
                return builder.CreateType();
            }
            static MethodBuilder Define(TypeBuilder type, string name, MethodAttributes flags, Type result, bool body)
            {
                var method = type.DefineMethod(name, body ? flags : flags | MethodAttributes.Abstract, result, []);
                if (body)
                {
                    var il = method.GetILGenerator();
                    il.Emit(OpCodes.Ldnull);
                    il.Emit(OpCodes.Ret);
                }
                return method;
            }
            Type Class(string name, Type parent, bool abstractType, Action<TypeBuilder> define)
            {
                var builder = module.DefineType(name, TypeAttributes.Public |
                    (abstractType ? TypeAttributes.Abstract : 0), parent);
                define(builder);
                return builder.CreateType();
            }
            var narrow = Interface("INarrow", crossing);
            var wide = Interface("IWide", typeof(object), defaultBody: true);
            var sameShape = Interface("ISameShape", crossing);
            var inheritedDefault = Interface("IDefault", crossing, defaultBody: true);
            var provided = Class("Provided", typeof(object), false, type => {
                type.AddInterfaceImplementation(narrow);
                var body = Define(type, "ArbitraryBody", MethodAttributes.Private | MethodAttributes.Virtual |
                    MethodAttributes.NewSlot | MethodAttributes.Final, crossing, true);
                type.DefineMethodOverride(body, narrow.GetMethod("Read"));
            });
            var implicitProvided = Class("ImplicitProvided", typeof(object), false, type => {
                type.AddInterfaceImplementation(narrow);
                Define(type, "Read", virtualSlot | MethodAttributes.NewSlot, crossing, true);
            });
            var abstractBase = Class("AbstractBase", typeof(object), true, type =>
                Define(type, "Read", virtualSlot | MethodAttributes.NewSlot, crossing, false));
            var filled = Class("Filled", abstractBase, false, type => Define(type, "Read", virtualSlot, crossing, true));
            var newSlot = Class("NewSlot", abstractBase, true, type =>
                Define(type, "Read", virtualSlot | MethodAttributes.NewSlot, crossing, true));
            var reabstracted = Class("Reabstracted", filled, true, type => Define(type, "Read", virtualSlot, crossing, false));
            var privateSlot = Class("PrivateSlot", abstractBase, true, type => Define(type, "Read",
                MethodAttributes.Private | MethodAttributes.Virtual | MethodAttributes.NewSlot, crossing, true));
            var reusePrivate = Class("ReusePrivate", privateSlot, true, type => Define(type, "Read", virtualSlot, crossing, true));
            var reusedAbstract = Class("ReusedAbstract", abstractBase, true, type => Define(type, "Read", virtualSlot, crossing, false));
            var renamedBody = Class("RenamedBody", reusedAbstract, false, type => type.DefineMethodOverride(
                Define(type, "Provide", virtualSlot | MethodAttributes.NewSlot, crossing, true), abstractBase.GetMethod("Read")));
            var missingInterfaceBody = Class("MissingInterfaceBody", typeof(object), true, type => type.AddInterfaceImplementation(narrow));
            var fillsInheritedInterface = Class("FillsInheritedInterface", missingInterfaceBody, false, type =>
                Define(type, "Read", virtualSlot | MethodAttributes.NewSlot, crossing, true));
            void GenericRead(TypeBuilder owner, bool body, GenericParameterAttributes constraint) =>
                Define(owner, "Read", virtualSlot | MethodAttributes.NewSlot, crossing, body)
                    .DefineGenericParameters("T")[0].SetGenericParameterAttributes(constraint);
            var genericFace = module.DefineType("IGeneric", face);
            GenericRead(genericFace, body: false, GenericParameterAttributes.None);
            var unbounded = genericFace.CreateType();
            var genericBody = Class("GenericBody", typeof(object), false, type =>
                GenericRead(type, body: true, GenericParameterAttributes.None));
            var constrainedBody = Class("ConstrainedBody", typeof(object), false, type =>
                GenericRead(type, body: true, GenericParameterAttributes.ReferenceTypeConstraint));
            var olderVirtual = Class("OlderVirtual", typeof(object), false, type =>
                Define(type, "Read", virtualSlot | MethodAttributes.NewSlot, crossing, true));
            var newerVirtual = Class("NewerVirtual", olderVirtual, false, type =>
                Define(type, "Read", virtualSlot | MethodAttributes.NewSlot, crossing, true));
            var abstractInterface = module.DefineType("IReabstracting", face);
            abstractInterface.AddInterfaceImplementation(narrow);
            abstractInterface.DefineMethodOverride(Define(abstractInterface, "HiddenRead", MethodAttributes.Private |
                MethodAttributes.Virtual | MethodAttributes.NewSlot | MethodAttributes.Final, crossing, false), narrow.GetMethod("Read"));
            var fillsReabstractedInterface = Class("FillsReabstractedInterface", typeof(object), false, type => {
                type.AddInterfaceImplementation(abstractInterface.CreateType());
                Define(type, "Read", virtualSlot | MethodAttributes.NewSlot, crossing, true);
            });
            var path = Path.Combine(directory.FullName, scope + ".dll");
            assembly.Save(path);
            using var refs = ReferenceMetadataIndex.Build([typeof(object).Assembly.Location, path]);
            TypeNode.Fqn Owner(Type type) => new(type.FullName) { Assembly = scope };
            void Check(string name, Type parent, Type[] faces, BirFunctionDeclaration[] methods = null) => CheckImplementedSlots(
                [(new BirFileDeclaration { FileClass = "SlotConsumer", Types = new IBirTypeDeclaration[] {
                    new BirClassDefinition { Kind = "class", Name = name,
                        Base = parent == null ? default : OptionalField<TypeNode>.Of(Owner(parent)),
                        Interfaces = faces.Select(type => (TypeNode)Owner(type)).ToArray(),
                        Methods = methods ?? [],
                    },
                } }, "native-crossing-slots")], refs);
            void Reject(string owner, Type parent, params Type[] faces)
            {
                try { Check("Uninhabitable", parent, faces); }
                catch (InvalidOperationException ex) when (ex.Message.Contains($"derives from '{owner}'", StringComparison.Ordinal)
                    && ex.Message.Contains("at its return", StringComparison.Ordinal)) { return; }
                throw new InvalidOperationException($"A different CLR declaration discharged the {owner}.Read slot");
            }
            Reject(narrow.FullName, null, wide, narrow);
            Reject(narrow.FullName, null, narrow, wide);
            Reject(sameShape.FullName, provided, sameShape);
            Reject(abstractBase.FullName, newSlot);
            Reject(abstractBase.FullName, reusePrivate);
            Reject(reabstracted.FullName, reabstracted);
            Check("Explicit", provided, []);
            Check("Implicit", implicitProvided, []);
            Check("Concrete", filled, []);
            Check("IntroducedNativeSlot", filled, [narrow]);
            Check("IntroducedSiblingSlot", implicitProvided, [sameShape]);
            Check("IntroducedGenericSlot", genericBody, [unbounded]);
            Reject(narrow.FullName, newerVirtual, narrow);
            Reject(unbounded.FullName, constrainedBody, unbounded);
            Check("Default", null, [inheritedDefault]);
            Check("SharedClassSlot", renamedBody, []);
            Check("FillsInherited", fillsInheritedInterface, []);
            Check("ReabstractedInterface", fillsReabstractedInterface, []);

            BirFunctionDeclaration Body(string name, Type target)
            {
                var owner = Owner(target);
                var definition = ClrMemberResolution.ResolveOwnerType(owner, refs);
                var reference = ClrMemberResolution.MemberRefOf(new HashSet<string>(), refs, definition.GetMethod("Read"),
                    "method", definition, []);
                var body = new BirFunctionDeclaration { Name = name, Override = true,
                    Params = Array.Empty<BirParameter>(), Ret = new TypeNode.Fqn("object"),
                    Body = new IBirStatement[] { new BirReturn { Value = new BirConstant {
                        Value = new BirLiteral.NullLiteral(), Type = new TypeNode.Fqn("object"),
                    } } },
                };
                var selected = BirMemberReference.FromPhysical(reference);
                if (target.IsInterface)
                    body.ClrInterfaceImpls = new[] { new BirMethodImpl { Owner = owner, MemberRef = selected } };
                else body.ClrOverrideRef = selected;
                return body;
            }
            // The body's spelling alone does not make it the inherited narrow slot.
            Check("Unrelated", provided, [wide], [Body("Read", wide)]);
            void RejectBody(Type target, Type parent, params Type[] faces)
            {
                try { Check("Renamed", parent, faces, [Body("RenamedRead", target)]); }
                catch (InvalidOperationException error) when (error.Message.Contains(
                    $"'Renamed' derives from '{target.FullName}'", StringComparison.Ordinal)
                    && error.Message.Contains("at its return", StringComparison.Ordinal)) { return; }
                throw new InvalidOperationException("A renamed overriding body escaped its selected CLR slot check");
            }
            // Check both occupied slots: the finalized per-body link is the only evidence of reimplementation.
            RejectBody(implicitProvided, implicitProvided);
            RejectBody(inheritedDefault, null, inheritedDefault);
            RejectBody(narrow, filled, narrow);
        }
        finally { directory.Delete(recursive: true); }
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
