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

        // CI can run this with just the supported SDK's pack. An additional .NET 8
        // targeting pack exercises distinct universes without installing its runtime.
        olderReferences ??= targetReferences;
        var probe = AccessorProbe();
        string Compile(string[] refs, BirTargetRuntime runtime)
        {
            var files = Bir2Cir.Lower([probe], new BirLoweringOptions { CompileReferences = refs, TargetRuntime = runtime });
            var selected = files.SelectMany(file => file.Model.Methods).SelectMany(method => method.Attrs.OrEmpty())
                .Single(attribute => attribute.Attr is TypeNode.Fqn { Name: AttributeName });
            return selected.MemberRef.ToJson();
        }

        var earlier = Compile(olderReferences, floor8);
        Require(Compile(targetReferences, floor10) == fixedEncoding, "lowering did not consume the selected metadata");
        var later = Compile(olderReferences, floor8);
        Require(earlier == later, "an intervening compile changed the earlier target binding");

        var fixture = Directory.CreateTempSubdirectory("dotkt-target-accessors-");
        try
        {
            var core = typeof(object).Assembly;
            var decoy = AccessorImage(fixture.FullName, "AccessorDecoy", typeof(string));
            var scoped = AccessorImage(fixture.FullName, "System.Runtime", typeof(int));
            using var references = ReferenceMetadataIndex.Build([core.Location, decoy, scoped], targetRuntime: floor10);
            var capabilities = references.RuntimeCapabilities;
            Require(capabilities.UnsafeAccessor(AccessorKind.Constructor, named: false)?.Constructor.Assembly == "System.Runtime"
                && capabilities.UnsafeAccessor(AccessorKind.Method, named: true) == null
                && !capabilities.SupportsGenericUnsafeAccessor(AccessorKind.Method, named: true),
                "a wrong scoped Name signature or an unscoped decoy satisfied the named encoding");

            using var missing = ReferenceMetadataIndex.Build([core.Location, decoy], targetRuntime: floor10);
            Require(missing.RuntimeCapabilities.UnsafeAccessor(AccessorKind.Method, named: true) == null
                && !missing.RuntimeCapabilities.SupportsGenericUnsafeAccessor(AccessorKind.Method, named: true),
                "the core library or an unscoped decoy supplied a missing contract");
        }
        finally { fixture.Delete(recursive: true); }
        Console.WriteLine("[target runtime capabilities] scoped metadata and runtime floors are independent; interleaving preserved bindings");
    }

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

    static string AccessorImage(string folder, string scope, Type nameType)
    {
        var core = typeof(object).Assembly;
        var assembly = new PersistedAssemblyBuilder(new AssemblyName(scope) { Version = new(99, 0) }, core);
        var module = assembly.DefineDynamicModule(scope + ".dll");
        var kind = module.DefineEnum(KindName, TypeAttributes.Public, typeof(int));
        kind.DefineLiteral("Constructor", 0);
        kind.DefineLiteral("Method", 1);
        kind.CreateType();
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
        if (scope != "System.Runtime") { assembly.Save(path); return path; }
        // Supply actual core primitives in the fixture's System.Runtime facade.
        var metadata = assembly.GenerateMetadata(out var bodies, out var fields);
        var coreName = core.GetName();
        var coreReference = metadata.AddAssemblyReference(metadata.GetOrAddString(coreName.Name!), coreName.Version!,
            default, metadata.GetOrAddBlob(coreName.GetPublicKeyToken()), default, default);
        foreach (var type in core.GetExportedTypes().Where(type => !type.IsNested && type.FullName is not (AttributeName or KindName)))
            metadata.AddExportedType(TypeAttributes.Public | (TypeAttributes)0x00200000,
                metadata.GetOrAddString(type.Namespace ?? ""), metadata.GetOrAddString(type.Name), coreReference, 0);
        var image = new BlobBuilder();
        new ManagedPEBuilder(new PEHeaderBuilder(imageCharacteristics: Characteristics.ExecutableImage | Characteristics.Dll),
            new MetadataRootBuilder(metadata), bodies, mappedFieldData: fields).Serialize(image);
        File.WriteAllBytes(path, image.ToArray());
        return path;
    }

    static void Require(bool success, string message)
    {
        if (!success) throw new InvalidOperationException("Target runtime capabilities: " + message);
    }
}
