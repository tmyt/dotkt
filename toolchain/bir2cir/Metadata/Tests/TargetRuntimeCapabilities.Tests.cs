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
        void Compile(string[] refs, BirTargetRuntime runtime, string attributeScope, string kindScope)
        {
            var files = Bir2Cir.Lower([probe], new BirLoweringOptions { CompileReferences = refs, TargetRuntime = runtime });
            var selected = files.SelectMany(file => file.Model.Methods).SelectMany(method => method.Attrs.OrEmpty())
                .Single(attribute => attribute.Attr is TypeNode.Fqn { Name: AttributeName });
            Require(selected.Attr is TypeNode.Fqn { Assembly: var actualAttribute } && actualAttribute == attributeScope
                && selected.AttrAssembly == attributeScope, $"incorrect CIR attribute scope for {attributeScope}");
            Require(selected.MemberRef is { Kind: MemberRefNode.Kinds.Ctor, DeclaringType: TypeNode.Fqn { Name: AttributeName } } ctor
                && ctor.Assembly == attributeScope, $"incorrect CIR constructor scope for {attributeScope}");
            Require(IsKind(selected.ArgTypes, kindScope) && IsKind(selected.MemberRef.ParameterTypes, kindScope)
                && selected.Args is [AttributeArgument.Int32Value { Value: (int)AccessorKind.Method }],
                $"incorrect CIR enum argument or constructor slot for {kindScope}");
        }

        // An optional .NET 8 pack also runs this probe against the actual target surface.
        if (olderReferences != null) Compile(olderReferences, floor8, "System.Runtime", "System.Runtime");
        Compile(targetReferences, floor10, "System.Runtime", "System.Runtime");
        if (olderReferences != null) Compile(olderReferences, floor8, "System.Runtime", "System.Runtime");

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
            // Keep both pairs present as decoys. Only System.Runtime's forwarders distinguish the compile sets.
            string[] candidates = [core, kindA, kindB, attributeA, attributeB];
            Compile([.. candidates, facadeA], floor8, "AccessorAttributeA", "AccessorKindA");
            Compile([.. candidates, facadeB], floor10, "AccessorAttributeB", "AccessorKindB");
            Compile([.. candidates, facadeA], floor8, "AccessorAttributeA", "AccessorKindA");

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

    static BirBuffer AccessorProbe()
    {
        const string id = "accessor-target";
        var owner = new TypeNode.Fqn("AccessorTarget");
        var integer = new TypeNode.Fqn("kotlin.Int");
        var receiver = new BirParameter { Name = "receiver", Type = owner };
        var file = new BirFileDeclaration {
            FileClass = "AccessorCaller", Fields = Array.Empty<BirFieldDeclaration>(),
            Types = new IBirTypeDeclaration[] { new BirClassDefinition { Name = owner.Name, Kind = "class", Vis = "public",
                Fields = Array.Empty<BirFieldDeclaration>(), Ctors = Array.Empty<BirConstructor>(),
                Properties = Array.Empty<BirPropertyDeclaration>(), Methods = new[] { new BirFunctionDeclaration {
                    Name = "read", Vis = "private", DeclarationId = id, Params = Array.Empty<BirParameter>(), Ret = integer,
                    Body = new IBirStatement[] { new BirReturn { Value = OptionalField<IBirExpression>.Of(
                        new BirConstant { Type = integer, Value = new BirLiteral.IntegerLiteral(1) }) } },
                } } } },
            Methods = new[] { new BirFunctionDeclaration {
                Name = "read", Vis = "public", DeclarationId = "accessor-caller", Params = new[] { receiver }, Ret = integer,
                Body = new IBirStatement[] { new BirReturn { Value = OptionalField<IBirExpression>.Of(new BirCallInstance {
                    Target = BirInstanceTarget.Kotlin(owner, id), Method = "read", Sig = Array.Empty<TypeNode>(),
                    Args = Array.Empty<IBirExpression>(),
                    Recv = OptionalField<IBirExpression>.Of(new BirLocal { Binding = receiver.Binding, Sty = owner }),
                    MemberVisibility = "private", MemberReturnType = integer, MemberSignature = Array.Empty<TypeNode>(),
                    DynRet = integer, Sty = integer,
                }) } },
            } },
        };
        return new("unsafe-accessor-target", BirFileCodec.Encode(file), BirFormat.MessagePack);
    }

    static PersistedAssemblyBuilder FixtureAssembly(string scope) =>
        new(new AssemblyName(scope) { Version = new(99, 0) }, typeof(object).Assembly);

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
