using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using static TargetRuntimeCapabilities;

static class TargetRuntimeCapabilitiesTests
{
    internal static void Run(string[] targetReferences, string[] olderReferences)
    {
        var floor8 = BirTargetRuntime.FromFrameworkMoniker(".NETCoreApp,Version=v8.0");
        var floor9 = BirTargetRuntime.FromFrameworkMoniker(".NETCoreApp,Version=v9.0");
        var floor10 = BirTargetRuntime.FromFrameworkMoniker(".NETCoreApp,Version=v10.0");
        var unknown = BirTargetRuntime.FromFrameworkMoniker(null);
        var differentFamily = BirTargetRuntime.FromFrameworkMoniker(".NETStandard,Version=v10.0");

        string Query(string[] compileReferences, BirTargetRuntime runtime, bool generic)
        {
            using var references = ReferenceMetadataIndex.Build(compileReferences, targetRuntime: runtime);
            var capabilities = references.RuntimeCapabilities;
            var selected = capabilities.UnsafeAccessor(AccessorKind.Method, named: true);
            Require(selected != null && selected.Constructor.ParameterTypes is [TypeNode.Fqn { Name: KindName }]
                && selected.NameType is TypeNode.Fqn { Name: "System.String" }, "invalid selected framework encoding");
            Require(capabilities.SupportsGenericUnsafeAccessor(AccessorKind.Method, named: true) == generic,
                $"incorrect generic capability for {runtime}");
            return selected.Constructor.ToJson();
        }

        // Exactly the same metadata, including any unrelated RuntimeFeature markers, for all floors.
        var fixedEncoding = Query(targetReferences, floor8, generic: false);
        foreach (var (floor, expected) in new[] { (floor9, true), (floor10, true), (unknown, false), (differentFamily, false) })
            Require(Query(targetReferences, floor, expected) == fixedEncoding, "the floor changed the metadata binding");

        var probe = AccessorProbe();
        void Compile(string[] refs, BirTargetRuntime runtime, string attributeScope, string kindScope, bool genericHost)
        {
            var files = Bir2Cir.Lower([probe], new BirLoweringOptions { CompileReferences = refs, TargetRuntime = runtime });
            var model = files.Single(file => file.Model.FileClass == "AccessorCaller").Model;
            var caller = model.Types.Single(type => type.Name == "GenericAccessorCaller");
            var control = CallIn(model.Methods.Single(method => method.Name == "read"));
            Require(control.Owner.OrDefault() is TypeNode.Fqn { Name: "AccessorCaller", Args: null },
                "the nongeneric control no longer calls an accessor on its host");
            var controlAccessor = SelectedHelper(model.Methods, control);
            VerifyEncoding(controlAccessor);

            var entry = CallIn(caller.Methods.Value.Single(method => method.Name == "read"));
            var host = model.Types.Single(type => type.Name == ((TypeNode.Fqn)entry.Owner.Value).Name);
            var entryMethod = SelectedHelper(host.Methods.Value, entry);
            Require(caller.TypeParams.OrEmpty().Length == 1 && (genericHost
                ? host == caller && entry.Owner.Value is TypeNode.Fqn { Args: [TypeNode.Tv { Scope: "type", I: 0 }] }
                : host.TypeParams.OrEmpty().Length == 0 && host.CapturedTypeParams.OrEmpty().Length == 0
                    && host.Vis.OrDefault() == "internal" && entryMethod.Vis.OrDefault() == "internal"
                    && entry.Owner.Value is TypeNode.Fqn { Args: null }
                    && caller.Methods.Value.All(method => !method.Extern.OrDefault())),
                $"unexpected accessor host for {runtime}");
            var accessor = genericHost ? entryMethod : SelectedHelper(host.Methods.Value, CallIn(entryMethod));
            VerifyEncoding(accessor);
            Require(entry.Sig.Value.SequenceEqual(accessor.Params.Select(p => p.Type))
                && entry.CalleeRet.Value == accessor.Ret
                && accessor.Params.Select(p => p.Type).SequenceEqual(controlAccessor.Params.Select(p => p.Type))
                && accessor.Params is [{ Type: TypeNode.Fqn { Name: "AccessorTarget", Args: null } }]
                && accessor.Ret == controlAccessor.Ret && accessor.TypeParams.OrEmpty().Length == 0,
                "the generic caller changed the selected declaration signature");

            void VerifyEncoding(CirMethod accessor)
            {
                Require(accessor.Vis.OrDefault() == "private" && accessor.Extern.OrDefault(), "accessor is not private extern");
                var selected = accessor.Attrs.OrEmpty().Single(attribute => attribute.Attr is TypeNode.Fqn { Name: AttributeName });
                Require(selected.Attr is TypeNode.Fqn { Assembly: var actualAttribute } && actualAttribute == attributeScope
                    && selected.AttrAssembly == attributeScope, $"incorrect CIR attribute scope for {attributeScope}");
                Require(selected.MemberRef is { Kind: MemberRefNode.Kinds.Ctor, DeclaringType: TypeNode.Fqn { Name: AttributeName } } ctor
                    && ctor.Assembly == attributeScope, $"incorrect CIR constructor scope for {attributeScope}");
                Require(IsKind(selected.ArgTypes, kindScope) && IsKind(selected.MemberRef.ParameterTypes, kindScope)
                    && selected.Args is [AttributeArgument.Int32Value { Value: (int)AccessorKind.Method }]
                    && selected.NamedArgs is [{ Name: NameProperty, Value: AttributeArgument.TextValue { Value: "selectedRead" } }],
                    $"incorrect CIR selected member, enum argument or constructor slot for {kindScope}");
            }
        }

        // Hold the surface and BIR fixed while varying the floor in one compiler process.
        // An optional .NET 8 pack also runs against the actual older target surface.
        if (olderReferences != null) Compile(olderReferences, floor8, "System.Runtime", "System.Runtime", genericHost: false);
        Compile(targetReferences, floor8, "System.Runtime", "System.Runtime", genericHost: false);
        Compile(targetReferences, floor9, "System.Runtime", "System.Runtime", genericHost: true);
        Compile(targetReferences, floor10, "System.Runtime", "System.Runtime", genericHost: true);
        Compile(targetReferences, unknown, "System.Runtime", "System.Runtime", genericHost: false);
        if (olderReferences != null) Compile(olderReferences, floor8, "System.Runtime", "System.Runtime", genericHost: false);

        VerifyMethodRelay(olderReferences ?? targetReferences, floor8, floor9);

        using (var references = ReferenceMetadataIndex.Build(targetReferences))
            MemberCallSubstitution.StdlibLeavesSourceSelfTest(references, legacySurface: false);
        if (olderReferences != null)
        {
            using var references = ReferenceMetadataIndex.Build(olderReferences);
            Require(!references.RuntimeCapabilities.SupportsOrderedDictionary(),
                "a compiler reference pack without OrderedDictionary enabled the optional declarations");
            MemberCallSubstitution.StdlibLeavesSourceSelfTest(references, legacySurface: true);
        }

        var fixture = Directory.CreateTempSubdirectory("dotkt-target-accessors-");
        try
        {
            var folder = fixture.FullName;
            // The fixture core and each System.Runtime facade make up the synthetic platform pack.
            var sourceCore = typeof(object).Assembly.Location;
            var core = Path.Combine(folder, Path.GetFileName(sourceCore));
            File.Copy(sourceCore, core);
            var kindA = KindImage(folder, "AccessorKindA", out var typeA);
            var kindB = KindImage(folder, "AccessorKindB", out var typeB);
            var attributeA = AccessorImage(folder, "AccessorAttributeA", typeA, typeof(string));
            var attributeB = AccessorImage(folder, "AccessorAttributeB", typeB, typeof(string));
            var facadeA = RuntimeFacade(folder, attributeA, kindA);
            var facadeB = RuntimeFacade(folder, attributeB, kindB);
            VerifyOrderedDictionarySurface(folder, core, facadeA, kindA, attributeA);
            // Keep both pairs present as decoys. Only System.Runtime's forwarders distinguish the compile sets.
            string[] candidates = [core, kindA, kindB, attributeA, attributeB];
            Compile([.. candidates, facadeA], floor8, "AccessorAttributeA", "AccessorKindA", genericHost: false);
            Compile([.. candidates, facadeB], floor10, "AccessorAttributeB", "AccessorKindB", genericHost: true);
            Compile([.. candidates, facadeA], floor8, "AccessorAttributeA", "AccessorKindA", genericHost: false);

            var wrongName = AccessorImage(folder, "AccessorWrongName", typeA, typeof(int));
            using var references = ReferenceMetadataIndex.Build(
                [core, kindA, attributeA, wrongName, RuntimeFacade(folder, wrongName, kindA)], targetRuntime: floor10);
            var capabilities = references.RuntimeCapabilities;
            Require(capabilities.UnsafeAccessor(AccessorKind.Constructor, named: false)?.Constructor.Assembly == "AccessorWrongName"
                && capabilities.UnsafeAccessor(AccessorKind.Method, named: true) == null
                && !capabilities.SupportsGenericUnsafeAccessor(AccessorKind.Method, named: true),
                "a wrong scoped Name signature or an unscoped decoy satisfied the named encoding");

            // A valid signature can refer to a dependency omitted from this compilation.
            var optional = FixtureAssembly("AccessorOptionalDependency").DefineDynamicModule("AccessorOptionalDependency.dll")
                .DefineType("OptionalName", TypeAttributes.Public).CreateType();
            var partial = AccessorImage(folder, "AccessorPartial", typeA, optional);
            using var partialReferences = ReferenceMetadataIndex.Build(
                [core, kindA, partial, RuntimeFacade(folder, partial, kindA)], targetRuntime: floor10);
            Require(partialReferences.RuntimeCapabilities.UnsafeAccessor(AccessorKind.Constructor, named: false)
                is { NameType: null }, "an unused Name signature prevented binding a constructor accessor");

            using var missing = ReferenceMetadataIndex.Build([core, kindA, attributeA], targetRuntime: floor10);
            Require(missing.RuntimeCapabilities.UnsafeAccessor(AccessorKind.Method, named: true) == null
                && !missing.RuntimeCapabilities.SupportsGenericUnsafeAccessor(AccessorKind.Method, named: true),
                "the core library or an unscoped decoy supplied a missing contract");
        }
        finally { fixture.Delete(recursive: true); }
        Console.WriteLine("[target runtime capabilities] scoped metadata and runtime floors are independent; interleaving preserved bindings");
    }

    static bool IsKind(TypeNode[] signature, string scope) =>
        signature is [TypeNode.Fqn { Name: KindName, Assembly: var actual }] && actual == scope;

    static CirCallStatic CallIn(CirMethod method) => (CirCallStatic)((CirReturn)method.Body.Value.Single()).Value.Value;

    static CirMethod SelectedHelper(CirMethod[] methods, CirCallStatic call) =>
        methods.Single(method => call.LocalMethodDefinitionSlot.HasValue && method.LocalMethodDefinitionSlot == call.LocalMethodDefinitionSlot);

    static void VerifyMethodRelay(string[] references, BirTargetRuntime floor8, BirTargetRuntime floor9)
    {
        const string ownerName = "RelayOwner";
        const string id = "selected-relay-target";
        var owner = new TypeNode.Fqn(ownerName);
        var text = new TypeNode.Fqn("kotlin.String");
        var formal = new TypeNode.Tv("method", 0);
        var sourceParameter = new BirParameter { Name = "value", Type = formal };
        var target = new BirFunctionDeclaration {
            Name = "selected", Vis = "private", Static = true, DeclarationId = id,
            Ret = formal, Params = new[] { sourceParameter },
            Body = new IBirStatement[] { new BirReturn { Value = new BirLocal { Binding = sourceParameter.Binding, Sty = formal } } },
            TypeParams = new[] { new BirTypeParameter { Name = "M", Constraints = new TypeNode[] { text } } },
        };
        var decoy = RuntimeMethodDefinitions.CloneForNewDefinitions(target);
        decoy.Name = "pick"; decoy.DeclarationId = "decoy-relay-target";
        var input = new BirParameter { Name = "value", Type = text };
        var call = new BirCallStatic {
            Target = BirStaticTarget.Kotlin(id, OptionalField<TypeNode>.Null, calleeOwner: owner), Method = "pick",
            TypeArgs = new TypeNode[] { text }, Sig = new TypeNode[] { formal },
            Args = new IBirExpression[] { new BirLocal { Binding = input.Binding, Sty = text } }, Ret = text, Sty = text, MemberVisibility = "private",
        };
        var file = new BirFileDeclaration {
            FileClass = "RelayCaller", Types = new IBirTypeDeclaration[] {
                new BirClassDefinition { Name = ownerName, Kind = "class", Vis = "public", Methods = new[] { decoy, target } },
            },
            Methods = new[] { new BirFunctionDeclaration {
                Name = "call", Vis = "public", Static = true, Ret = text, DeclarationId = "relay-caller",
                Params = new[] { input }, Body = new IBirStatement[] { new BirReturn { Value = call } },
            } },
        };
        var inputFile = new BirBuffer("method-relay-target", BirFileCodec.Encode(file), BirFormat.MessagePack);
        CirFileDeclaration Lower(BirTargetRuntime floor) => Bir2Cir.Lower([inputFile], new BirLoweringOptions {
            CompileReferences = references, TargetRuntime = floor,
        }).Single(f => f.Model.FileClass == "RelayCaller").Model;
        static CirCallStatic ReturnedCall(CirMethod method)
        {
            var expression = ((CirReturn)method.Body.Value.Single()).Value.Value;
            while (expression is CirCast cast) expression = cast.E;
            return (CirCallStatic)expression;
        }
        var old = Lower(floor8);
        var host = old.Types.Single(t => t.Name == ownerName);
        var caller = old.Methods.Single(m => m.Name == "call");
        var outer = ReturnedCall(caller);
        var relay = SelectedHelper(host.Methods.Value, outer);
        var inner = ReturnedCall(relay);
        var selected = SelectedHelper(host.Methods.Value, inner);
        Require(selected.Name == target.Name.Value && selected.Vis.OrDefault() == "private"
            && relay.Vis.OrDefault() == "internal" && relay.Static && !relay.Extern.OrDefault()
            && relay.Params.Select(p => p.Type).SequenceEqual(selected.Params.Select(p => p.Type))
            && relay.Ret == selected.Ret && relay.TypeParams.OrEmpty().Length == selected.TypeParams.OrEmpty().Length
            && relay.TypeParams.OrEmpty().Zip(selected.TypeParams.OrEmpty()).All(p => p.First.Constraints.OrEmpty().SequenceEqual(p.Second.Constraints.OrEmpty())),
            "relay changed the selected declaration, visibility, or physical signature");
        Require(outer.Args.Length == 1 && inner.Args.Length == 1
            && outer.Owner.OrDefault() is TypeNode.Fqn { Name: ownerName }
            && inner.Owner.OrDefault() is TypeNode.Fqn { Name: ownerName }
            && outer.TypeArgs.OrEmpty().Length == relay.TypeParams.OrEmpty().Length
            && outer.TypeArgs.Value[0] == caller.Params.Single().Type
            && inner.TypeArgs.OrEmpty().SequenceEqual(Enumerable.Range(0, selected.TypeParams.OrEmpty().Length)
                .Select(i => (TypeNode)new TypeNode.Tv("method", i))),
            "static relay changed its open method frame or added a dummy receiver operand");
        var modern = Lower(floor9);
        Require(modern.Types.Single(t => t.Name == ownerName).Methods.Value.All(m => m.Vis.OrDefault() != "internal")
            && modern.Methods.Any(m => m.Extern.OrDefault() && m.Attrs.OrEmpty().Any(a => a.Attr is TypeNode.Fqn { Name: AttributeName })),
            "generic relay replaced a supported accessor");
    }

    static BirBuffer AccessorProbe()
    {
        const string id = "accessor-target";
        var owner = new TypeNode.Fqn("AccessorTarget");
        var integer = new TypeNode.Fqn("kotlin.Int");
        BirFunctionDeclaration Use(string callerId)
        {
            var receiver = new BirParameter { Name = "receiver", Type = owner };
            return new BirFunctionDeclaration {
                Name = "read", Vis = "public", DeclarationId = callerId, Params = new[] { receiver }, Ret = integer,
                Body = new IBirStatement[] { new BirReturn { Value = OptionalField<IBirExpression>.Of(new BirCallInstance {
                    Target = BirInstanceTarget.Kotlin(owner, id), Method = "read", Sig = Array.Empty<TypeNode>(),
                    Args = Array.Empty<IBirExpression>(),
                    Recv = OptionalField<IBirExpression>.Of(new BirLocal { Binding = receiver.Binding, Sty = owner }),
                    MemberVisibility = "private", MemberReturnType = integer, MemberSignature = Array.Empty<TypeNode>(),
                    DynRet = integer, Sty = integer,
                }) } },
            };
        }
        BirFunctionDeclaration Target(string name, string identity, int result) => new() {
            Name = name, Vis = "private", DeclarationId = identity, Params = Array.Empty<BirParameter>(), Ret = integer,
            Body = new IBirStatement[] { new BirReturn { Value = OptionalField<IBirExpression>.Of(
                new BirConstant { Type = integer, Value = new BirLiteral.IntegerLiteral(result) }) } },
        };
        var file = new BirFileDeclaration {
            FileClass = "AccessorCaller", Fields = Array.Empty<BirFieldDeclaration>(),
            Methods = new[] { Use("accessor-caller") },
            Types = new IBirTypeDeclaration[] {
                new BirClassDefinition { Name = owner.Name, Kind = "class", Vis = "public",
                    Fields = Array.Empty<BirFieldDeclaration>(), Ctors = Array.Empty<BirConstructor>(),
                    Properties = Array.Empty<BirPropertyDeclaration>(),
                    Methods = new[] { Target("read", "decoy-target", 2), Target("selectedRead", id, 1) } },
                new BirClassDefinition { Name = "GenericAccessorCaller", Kind = "class", Vis = "public",
                    TypeParams = new[] { new BirTypeParameter { Name = "T" } }, Methods = new[] { Use("generic-accessor-caller") } },
            },
        };
        return new("unsafe-accessor-target", BirFileCodec.Encode(file), BirFormat.MessagePack);
    }

    static PersistedAssemblyBuilder FixtureAssembly(string scope) =>
        new(new AssemblyName(scope) { Version = new(99, 0) }, typeof(object).Assembly);

    static void VerifyOrderedDictionarySurface(string folder, params string[] common)
    {
        var decoy = Create("OrderedDictionaryDecoy", "decoy", validAdd: true);
        var selected = Create(CollectionsScope, "selected", validAdd: true);
        var wrong = Create(CollectionsScope, "wrong", validAdd: false);
        var restrictedValue = Create(CollectionsScope, "struct-value", validAdd: true, structValue: true);

        Query(null, false);
        Query(selected, true);
        Query(wrong, false);
        Query(restrictedValue, false);
        Query(selected, true);

        void Query(string framework, bool expected)
        {
            using var references = ReferenceMetadataIndex.Build(framework == null ? [.. common, decoy] : [.. common, decoy, framework]);
            Require(references.RuntimeCapabilities.SupportsOrderedDictionary() == expected,
                "ordered dictionary availability did not use the scoped constructor and Add declarations");
        }

        string Create(string assemblyName, string filename, bool validAdd, bool structValue = false)
        {
            var assembly = FixtureAssembly(assemblyName);
            var module = assembly.DefineDynamicModule(assemblyName + ".dll");
            var type = module.DefineType(OrderedDictionaryName, TypeAttributes.Public);
            var slots = type.DefineGenericParameters("TKey", "TValue");
            if (structValue)
            {
                slots[1].SetGenericParameterAttributes(GenericParameterAttributes.NotNullableValueTypeConstraint
                    | GenericParameterAttributes.DefaultConstructorConstraint);
                slots[1].SetBaseTypeConstraint(typeof(ValueType));
            }
            var ctor = type.DefineConstructor(MethodAttributes.Public, CallingConventions.Standard,
                [typeof(int), typeof(IEqualityComparer<>).MakeGenericType(slots[0])]);
            var il = ctor.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Call, typeof(object).GetConstructor(Type.EmptyTypes)!);
            il.Emit(OpCodes.Ret);
            type.DefineMethod("Add", MethodAttributes.Public, typeof(void), validAdd ? slots : [slots[1], slots[0]])
                .GetILGenerator().Emit(OpCodes.Ret);
            type.CreateType();
            var file = Path.Combine(folder, filename + ".System.Collections.dll");
            assembly.Save(file);
            return file;
        }
    }

    static string KindImage(string folder, string scope, out Type type)
    {
        var assembly = FixtureAssembly(scope);
        var kind = assembly.DefineDynamicModule(scope + ".dll").DefineEnum(KindName, TypeAttributes.Public, typeof(int));
        kind.DefineLiteral("Constructor", 0);
        kind.DefineLiteral("Method", 1);
        type = kind.CreateType();
        var path = Path.Combine(folder, scope + ".dll");
        assembly.Save(path);
        return path;
    }

    static string AccessorImage(string folder, string scope, Type kind, Type nameType)
    {
        var assembly = FixtureAssembly(scope);
        var module = assembly.DefineDynamicModule(scope + ".dll");
        var attribute = module.DefineType(AttributeName, TypeAttributes.Public | TypeAttributes.Sealed, typeof(Attribute));
        var ctor = attribute.DefineConstructor(MethodAttributes.Public, CallingConventions.Standard, [kind]);
        var il = ctor.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Call, typeof(Attribute).GetConstructor(BindingFlags.NonPublic | BindingFlags.Instance, Type.EmptyTypes)!);
        il.Emit(OpCodes.Ret);
        var property = attribute.DefineProperty(NameProperty, PropertyAttributes.None, nameType, Type.EmptyTypes);
        var setter = attribute.DefineMethod("set_Name", MethodAttributes.Public | MethodAttributes.SpecialName, typeof(void), [nameType]);
        setter.GetILGenerator().Emit(OpCodes.Ret);
        property.SetSetMethod(setter);
        attribute.CreateType();

        var path = Path.Combine(folder, scope + ".dll");
        assembly.Save(path);
        return path;
    }

    static string RuntimeFacade(string folder, string attributePath, string kindPath)
    {
        const string scope = "System.Runtime";
        var assembly = FixtureAssembly(scope);
        assembly.DefineDynamicModule(scope + ".dll");
        var metadata = assembly.GenerateMetadata(out var bodies, out var fields);
        var core = typeof(object).Assembly;
        var coreReference = Reference(core.GetName());
        foreach (var type in core.GetExportedTypes().Where(type => !type.IsNested && type.FullName is not (AttributeName or KindName)))
            Forward(type.FullName, coreReference);
        Forward(AttributeName, Reference(AssemblyName.GetAssemblyName(attributePath)));
        Forward(KindName, Reference(AssemblyName.GetAssemblyName(kindPath)));
        var image = new BlobBuilder();
        new ManagedPEBuilder(new PEHeaderBuilder(imageCharacteristics: Characteristics.ExecutableImage | Characteristics.Dll),
            new MetadataRootBuilder(metadata), bodies, mappedFieldData: fields).Serialize(image);
        var path = Path.Combine(folder, Path.GetFileNameWithoutExtension(attributePath) + ".System.Runtime.dll");
        File.WriteAllBytes(path, image.ToArray());
        return path;

        AssemblyReferenceHandle Reference(AssemblyName name) => metadata.AddAssemblyReference(
            metadata.GetOrAddString(name.Name!), name.Version!, default, metadata.GetOrAddBlob(name.GetPublicKeyToken() ?? []), default, default);

        void Forward(string name, AssemblyReferenceHandle target)
        {
            var split = name.LastIndexOf('.');
            metadata.AddExportedType(TypeAttributes.Public | (TypeAttributes)0x00200000,
                split < 0 ? default : metadata.GetOrAddString(name[..split]), metadata.GetOrAddString(name[(split + 1)..]), target, 0);
        }
    }

    static void Require(bool success, string message)
    {
        if (!success) throw new InvalidOperationException("Target runtime capabilities: " + message);
    }
}
