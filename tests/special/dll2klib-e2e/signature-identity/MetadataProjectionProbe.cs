#nullable enable
using System.Collections;
using System.Buffers;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;

internal static class MetadataProjectionProbe
{
    private const string Nullable = "System.Runtime.CompilerServices.NullableAttribute";

    public static void Run(Assembly tool)
    {
        var attributes = tool.GetType("MetadataAttributes", true)!;
        var find = attributes.GetMethod("Find")!;
        var typeFacts = attributes.GetMethod("TypeFacts", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var validate = attributes.GetMethod("ValidateTypeMetadata", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var owners = tool.GetType("SignatureDecoderSeeds", true)!.GetMethod("DiscoverStaticTypeOwners",
            BindingFlags.Static | BindingFlags.NonPublic)!;
        object Attributes(Image image) => Activator.CreateInstance(attributes, image.Reader)!;
        object? Find(object instance, EntityHandle owner) => find.Invoke(instance, [owner, Nullable, false]);
        object? StaticFacts(object instance, TypeDefinitionHandle owner)
        {
            var facts = typeFacts.Invoke(instance, [owner]);
            return facts?.GetType().GetProperty("Statics")!.GetValue(facts);
        }

        using (var image = Build(tool))
        {
            var instance = Attributes(image);
            Parallel.For(0, 256, _ =>
            {
                var result = Find(instance, image.Owner);
                Check(result?.GetType().GetProperty("ByteValue")!.GetValue(result) is byte value && value == 2,
                    "malformed nullable sibling hid the valid attribute");
            });
            var body = StaticFacts(instance, image.Physical);
            Check(body?.GetType().GetProperty("Owner")!.GetValue(body) as string == "Fixture.Owner",
                "trusted carrier was lost or a foreign same-name constructor was trusted");
            var bindings = (IDictionary)owners.Invoke(null, [image.Reader])!;
            Check(bindings.Count == 1 && Equals(bindings[image.Physical], image.Owner),
                "static carrier did not retain its exact generic owner");
        }
        using (var image = Build(tool, nullableNamespace: "Other"))
            Check(Find(Attributes(image), image.Owner) is null, "constructor cache leaked across metadata readers");
        foreach (var mode in new[] { (Compiler: false, Generated: true), (Compiler: true, Generated: false) })
        {
            using var image = Build(tool, compiler: mode.Compiler, generated: mode.Generated, malformed: true);
            Check(StaticFacts(Attributes(image), image.Physical) is null, "untrusted carrier became active");
            Check(((IDictionary)owners.Invoke(null, [image.Reader])!).Count == 0,
                "untrusted static carrier changed ownership");
        }
        foreach (var mode in new[] { (Copies: 2, Malformed: false), (Copies: 1, Malformed: true) })
        {
            using var image = Build(tool, copies: mode.Copies, malformed: mode.Malformed);
            Invalid(() => StaticFacts(Attributes(image), image.Physical));
            Invalid(() => owners.Invoke(null, [image.Reader]));
        }
        using (var image = Build(tool, owner: "Fixture.Missing"))
            Invalid(() => owners.Invoke(null, [image.Reader]));
        using (var image = Build(tool, wrongTarget: true))
            Invalid(() => validate.Invoke(Attributes(image), null));
        Console.WriteLine("Metadata attribute trust, reader isolation and static ownership: PASS");
        AccessorAssociations(tool);
        ReferenceCatalog(tool);
    }

    private static void ReferenceCatalog(Assembly tool)
    {
        var core = typeof(object).Assembly;
        var coreName = core.GetName();
        var facadePath = Path.Combine(Path.GetDirectoryName(core.Location)!, "System.Runtime.dll");
        var facadeName = AssemblyName.GetAssemblyName(facadePath);
        var snapshotType = tool.GetType("ReferenceMetadataSnapshot", true)!;
        var catalogType = tool.GetType("PublicTypeCatalog", true)!;
        using var snapshot = (IDisposable)snapshotType.GetMethod("Open")!.Invoke(null, [core.Location])!;
        using var facade = (IDisposable)snapshotType.GetMethod("Open")!.Invoke(null, [facadePath])!;
        var snapshots = Array.CreateInstance(snapshotType, 2);
        snapshots.SetValue(snapshot, 0);
        snapshots.SetValue(facade, 1);
        using var catalog = (IDisposable)catalogType.GetMethod("Discover")!.Invoke(null, [snapshots])!;
        SourceOwnership(tool, catalog);
        var resolve = catalogType.GetMethod("TryResolveDefinition")!;

        var md = new MetadataBuilder();
        md.AddModule(0, md.GetOrAddString("SignatureUse"), md.GetOrAddGuid(Guid.NewGuid()), default, default);
        TypeReferenceHandle Reference(AssemblyName identity, byte[] token, string ns = "System", string name = "Object")
        {
            var assembly = md.AddAssemblyReference(md.GetOrAddString(identity.Name!), new Version(1, 0, 0, 0),
                default, md.GetOrAddBlob(token), 0, default);
            return md.AddTypeReference(assembly, md.GetOrAddString(ns), md.GetOrAddString(name));
        }
        TypeSpecificationHandle Constructed(AssemblyName identity, byte[] key)
        {
            var head = Reference(identity, key, "System.Collections.Generic", "IEnumerable`1");
            var signature = new BlobBuilder();
            new BlobEncoder(signature).TypeSpecificationSignature().GenericInstantiation(head, 1, isValueType: false)
                .AddArgument().Int32();
            return md.AddTypeSpecification(md.GetOrAddBlob(signature));
        }
        var token = coreName.GetPublicKeyToken()!;
        var good = Reference(coreName, token);
        var forwarded = Reference(facadeName, facadeName.GetPublicKeyToken()!);
        byte[] differentKey = [.. token];
        differentKey[0] ^= 0xff;
        var sameDefinition = catalogType.GetMethod("SameScopedDefinition", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var otherVersion = new AssemblyName(coreName.FullName) { Version = new Version(coreName.Version!.Major + 1, 0) };
        var wrongKey = new AssemblyName(otherVersion.FullName);
        wrongKey.SetPublicKeyToken(differentKey);
        var wrongCulture = new AssemblyName(otherVersion.FullName) { CultureName = "ja-JP" };
        bool SameScope(AssemblyName candidate) =>
            sameDefinition.Invoke(catalog, ["System.Object", coreName.FullName, candidate.FullName]) is true;
        Check(SameScope(otherVersion), "selected declaration key rejected an equivalent version");
        Check(!SameScope(wrongKey) && !SameScope(wrongCulture),
            "selected declaration key accepted a different signing key or culture");
        var bad = Reference(coreName, differentKey);
        var goodConstruction = Constructed(coreName, token);
        var forwardedConstruction = Constructed(facadeName, facadeName.GetPublicKeyToken()!);
        var badConstruction = Constructed(coreName, differentKey);
        var blob = new BlobBuilder();
        new MetadataRootBuilder(md).Serialize(blob, 0, 0);
        using var metadata = MetadataReaderProvider.FromMetadataImage(blob.ToImmutableArray());
        var reader = metadata.GetMetadataReader();
        bool Resolve(EntityHandle reference) => resolve.Invoke(catalog, [reader, reference, null, null, true]) is true;
        Check(Resolve(good), "signature identity rejected a compile-set version substitution");
        Check(Resolve(forwarded), "signature identity rejected a signed forwarding assembly");
        Check(!Resolve(bad), "signature identity accepted a different signing key");
        Check(Resolve(goodConstruction) && !Resolve(badConstruction),
            "a constructed type lost the exact assembly identity of its generic definition");
        Check(Resolve(forwardedConstruction), "a forwarded generic definition lost its exact TypeDef");
        using var scratch = new ProtocolFixture(coreName, facadeName);
        using var binding = (IDisposable)snapshotType.GetMethod("Open")!.Invoke(null, [scratch.BindingPath])!;
        using var namesake = (IDisposable)snapshotType.GetMethod("Open")!.Invoke(null, [scratch.NamesakePath])!;
        var viewsType = tool.GetType("SourceInterfaceViews", true)!;
        void CheckView(IDisposable target, string targetPath, (string Name, string Assembly)? expected)
        {
            var inputs = Array.CreateInstance(snapshotType, 3);
            inputs.SetValue(binding, 0);
            inputs.SetValue(facade, 1);
            inputs.SetValue(target, 2);
            using var types = (IDisposable)catalogType.GetMethod("Discover")!.Invoke(null, [inputs])!;
            var views = viewsType.GetMethod("Discover")!.Invoke(null, [inputs, types])!;
            Check(Equals(viewsType.GetMethod("View")!.Invoke(views, [targetPath, "System.IDisposable"]), expected),
                "a protocol binding lost its selected CLR provider or declaring Kotlin assembly");
        }
        CheckView(snapshot, core.Location, ("Fixture.Resource", "Binding"));
        CheckView(namesake, scratch.NamesakePath, null);
        using var objectFacade = (IDisposable)snapshotType.GetMethod("Open")!.Invoke(null, [scratch.ObjectFacadePath])!;
        var coreInputs = Array.CreateInstance(snapshotType, 3);
        coreInputs.SetValue(snapshot, 0);
        coreInputs.SetValue(objectFacade, 1);
        coreInputs.SetValue(binding, 2);
        using var coreTypes = (IDisposable)catalogType.GetMethod("Discover")!.Invoke(null, [coreInputs])!;
        var consumer = new MetadataBuilder();
        consumer.AddModule(0, consumer.GetOrAddString("ImplicitSignatureUse"), consumer.GetOrAddGuid(Guid.NewGuid()), default, default);
        consumer.AddAssemblyReference(consumer.GetOrAddString("ObjectFacade"), new Version(1, 0), default, default, 0, default);
        var consumerBlob = new BlobBuilder();
        new MetadataRootBuilder(consumer).Serialize(consumerBlob, 0, 0);
        using var consumerMetadata = MetadataReaderProvider.FromMetadataImage(consumerBlob.ToImmutableArray());
        var implicitType = catalogType.GetMethod("ResolveCoreSignatureType", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(coreTypes, [consumerMetadata.GetMetadataReader(), "System.IntPtr"])!;
        var definingReader = (MetadataReader)implicitType.GetType().GetProperty("Reader")!.GetValue(implicitType)!;
        Check(definingReader.GetString(definingReader.GetAssemblyDefinition().Name) == coreName.Name,
            "implicit signature type did not follow Object to the defining core library");
        Console.WriteLine("Exact signature reference identity allows version substitution, not key substitution: PASS");
    }

    private sealed class ProtocolFixture : IDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("dotkt-protocol-provider-");
        public string BindingPath => Path.Combine(directory.FullName, "Binding.dll");
        public string NamesakePath => Path.Combine(directory.FullName, "Namesake.dll");
        public string ObjectFacadePath => Path.Combine(directory.FullName, "ObjectFacade.dll");

        public ProtocolFixture(AssemblyName core, AssemblyName facade)
        {
            Write(NamesakePath, core.Name!, "System", "IDisposable", null);
            Write(BindingPath, "Binding", "Fixture", "Resource", facade);
            Write(ObjectFacadePath, "ObjectFacade", "System", "Object", core, forwarder: true);
        }

        private static void Write(string path, string assembly, string ns, string name, AssemblyName? provider, bool forwarder = false)
        {
            var md = new MetadataBuilder();
            StringHandle S(string s) => md.GetOrAddString(s);
            md.AddModule(0, S(assembly), md.GetOrAddGuid(Guid.NewGuid()), default, default);
            md.AddAssembly(S(assembly), new Version(1, 0), default, default, 0, AssemblyHashAlgorithm.None);
            var fields = MetadataTokens.FieldDefinitionHandle(1);
            var methods = MetadataTokens.MethodDefinitionHandle(1);
            md.AddTypeDefinition(0, default, S("<Module>"), default, fields, methods);
            AssemblyReferenceHandle Reference(AssemblyName identity) =>
                md.AddAssemblyReference(S(identity.Name!), identity.Version!, default,
                    md.GetOrAddBlob(identity.GetPublicKeyToken()!), 0, default);
            if (forwarder)
                md.AddExportedType((TypeAttributes)0x00200000, S(ns), S(name), Reference(provider!), 0);
            else
            {
                var protocol = md.AddTypeDefinition(TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract,
                    S(ns), S(name), default, fields, methods);
                if (provider != null)
                {
                    var scope = Reference(provider);
                    md.AddTypeDefinition(TypeAttributes.Public, S("System"), S("IntPtr"), default, fields, methods);
                    var attribute = md.AddTypeReference(scope, S("kotlin.clr"), S("ClrTypeAlias"));
                    var ctor = md.AddMemberReference(attribute, S(".ctor"), md.GetOrAddBlob(new byte[] { 0x20, 2, 1, 0x0e, 0x0e }));
                    var payload = new BlobBuilder();
                    payload.WriteUInt16(1);
                    payload.WriteSerializedString("System.IDisposable");
                    payload.WriteSerializedString(provider.Name);
                    payload.WriteUInt16(0);
                    md.AddCustomAttribute(protocol, ctor, md.GetOrAddBlob(payload));
                }
            }
            var image = new BlobBuilder();
            new ManagedPEBuilder(new PEHeaderBuilder(imageCharacteristics: Characteristics.Dll),
                new MetadataRootBuilder(md), new BlobBuilder(), flags: CorFlags.ILOnly).Serialize(image);
            File.WriteAllBytes(path, image.ToArray());
        }

        public void Dispose() => directory.Delete(recursive: true);
    }

    private static void AccessorAssociations(Assembly tool)
    {
        var md = new MetadataBuilder();
        StringHandle S(string name) => md.GetOrAddString(name);
        BlobHandle B(params byte[] bytes) => md.GetOrAddBlob(bytes);
        md.AddModule(0, S("Accessors"), md.GetOrAddGuid(Guid.NewGuid()), default, default);
        var firstField = MetadataTokens.FieldDefinitionHandle(1);
        var firstMethod = MetadataTokens.MethodDefinitionHandle(1);
        md.AddTypeDefinition(0, default, S("<Module>"), default, firstField, firstMethod);
        var owner = md.AddTypeDefinition(TypeAttributes.Public, S("Fixture"), S("Owner"),
            default, firstField, firstMethod);
        var getter = md.AddMethodDefinition(MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.SpecialName,
            MethodImplAttributes.IL, S("get_Shared"), B(0, 0, 8), 0, MetadataTokens.ParameterHandle(1));
        var setter = md.AddMethodDefinition(MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.SpecialName,
            MethodImplAttributes.IL, S("set_Shared"), B(0, 1, 1, 8), 0, MetadataTokens.ParameterHandle(1));
        md.AddPropertyMap(owner, MetadataTokens.PropertyDefinitionHandle(1));
        foreach (var name in new[] { "A", "B", "C" })
        {
            var property = md.AddProperty(0, S(name), B(8, 0, 8));
            md.AddMethodSemantics(property, MethodSemanticsAttributes.Getter, getter);
            if (name == "A") md.AddMethodSemantics(property, MethodSemanticsAttributes.Setter, setter);
        }
        var image = new BlobBuilder();
        new MetadataRootBuilder(md).Serialize(image, 0, 0);
        using var provider = MetadataReaderProvider.FromMetadataImage(image.ToImmutableArray());
        var attributeType = tool.GetType("MetadataAttributes", true)!;
        var attributes = Activator.CreateInstance(attributeType, provider.GetMetadataReader())!;
        var association = attributeType.GetMethod("NativePropertyAccessor", BindingFlags.Instance | BindingFlags.NonPublic)!;
        (PropertyDefinitionHandle Row, string Name, string Kind)? Read(MethodDefinitionHandle method) =>
            ((PropertyDefinitionHandle Row, string Name, string Kind)?)association.Invoke(attributes, [method]);
        Check(Read(getter) is null && Read(setter) == (MetadataTokens.PropertyDefinitionHandle(1), "A", "set"),
            "a third property resurrected an ambiguous getter or poisoned an independent setter");
        Console.WriteLine("Property accessor ambiguity stays unresolved after further rows: PASS");
    }

    private static void SourceOwnership(Assembly tool, IDisposable catalog)
    {
        var cacheType = tool.GetType("ExternalSignatureDecoderCache", true)!;
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var constructor = cacheType.GetConstructor(flags, null, [typeof(string), catalog.GetType()], null)
            ?? throw new InvalidOperationException("ExternalSignatureDecoderCache constructor with a reference catalog is missing");
        var ownedGet = cacheType.GetMethod("Get", flags, null, [typeof(string)], null)!;
        var borrowedGet = cacheType.GetMethod("Get", flags, null, [typeof(string), typeof(MetadataReader)], null)!;
        IDisposable Cache() => (IDisposable)constructor.Invoke([null, catalog]);
        FileStream? OwnedFile(object source) => (FileStream?)source.GetType().GetField("_file", flags)!.GetValue(source);
        var path = tool.Location;
        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream, PEStreamOptions.PrefetchMetadata);
        var reader = pe.GetMetadataReader();
        foreach (var seed in new[] { "race", "owned", "borrowed" })
        {
            var cache = Cache();
            object? expected = seed switch
            {
                "owned" => ownedGet.Invoke(cache, [path]),
                "borrowed" => borrowedGet.Invoke(cache, [path, reader]),
                _ => null,
            };
            var values = new object[128];
            try
            {
                Parallel.For(0, values.Length, index => values[index] = index % 2 == 0
                    ? ownedGet.Invoke(cache, [path])! : borrowedGet.Invoke(cache, [path, reader])!);
                expected ??= values[0];
                Check(values.All(value => ReferenceEquals(value, expected)), "competing source lookups disagreed");
                var file = OwnedFile(expected);
                Check(seed != "owned" || file is not null, "owned source lost its file ownership");
                Check(seed != "borrowed" || file is null, "borrowed source opened an owned PE");
                cache.Dispose();
                Check(file is null || file.SafeFileHandle.IsClosed, "owned source file survived cache disposal");
                reader.GetModuleDefinition();
            }
            finally { cache.Dispose(); }
        }
        var malformed = Path.GetTempFileName();
        try
        {
            using var cache = Cache();
            try { ownedGet.Invoke(cache, [malformed]); throw new Exception("empty PE unexpectedly loaded"); }
            catch (TargetInvocationException error) when (error.InnerException is BadImageFormatException or InvalidDataException) { }
            using var exclusive = File.Open(malformed, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
        finally { File.Delete(malformed); }
        Console.WriteLine("Concurrent owned/borrowed decoder sources and failed-source cleanup: PASS");
    }

    private static Image Build(Assembly tool, bool compiler = true, bool generated = true, int copies = 1,
        bool malformed = false, bool wrongTarget = false, string owner = "Fixture.Owner",
        string nullableNamespace = "System.Runtime.CompilerServices")
    {
        var md = new MetadataBuilder();
        StringHandle S(string text) => md.GetOrAddString(text);
        BlobHandle B(params byte[] bytes) => md.GetOrAddBlob(bytes);
        md.AddModule(0, S("ProjectionProbe"), md.GetOrAddGuid(Guid.NewGuid()), default, default);
        var assembly = md.AddAssembly(S("ProjectionProbe"), new Version(1, 0), default, default, 0,
            AssemblyHashAlgorithm.None);
        var runtime = md.AddAssemblyReference(S("System.Runtime"), new Version(10, 0), default,
            B(0xb0, 0x3f, 0x5f, 0x7f, 0x11, 0xd5, 0x0a, 0x3a), 0, default);
        var firstField = MetadataTokens.FieldDefinitionHandle(1);
        var firstMethod = MetadataTokens.MethodDefinitionHandle(1);
        var afterConstructor = MetadataTokens.MethodDefinitionHandle(2);
        md.AddTypeDefinition(0, default, S("<Module>"), default, firstField, firstMethod);
        var attribute = md.AddTypeDefinition(TypeAttributes.Public, S("DotKt.Runtime.CompilerServices"),
            S("KotlinTypeMetadataAttribute"), default, firstField, firstMethod);
        var semantic = md.AddTypeDefinition(TypeAttributes.Public, S("Fixture"), S("Owner`1"),
            default, firstField, afterConstructor);
        md.AddGenericParameter(semantic, 0, S("T"), 0);
        var physical = md.AddTypeDefinition(TypeAttributes.Public, S("Fixture"), S("Carrier"),
            default, firstField, afterConstructor);
        MemberReferenceHandle Ctor(EntityHandle parent, params byte[] signature) =>
            md.AddMemberReference(parent, S(".ctor"), B(signature));
        var generatedCtor = Ctor(md.AddTypeReference(runtime, S("System.Runtime.CompilerServices"),
            S("CompilerGeneratedAttribute")), 0x20, 0, 1);
        var metadataCtor = Ctor(md.AddTypeReference(runtime, S("System.Reflection"), S("AssemblyMetadataAttribute")),
            0x20, 2, 1, 0x0e, 0x0e);
        var nullableCtor = Ctor(md.AddTypeReference(runtime, S(nullableNamespace), S("NullableAttribute")),
            0x20, 1, 1, 0x05);
        var foreignCtor = Ctor(md.AddTypeReference(runtime, S("DotKt.Runtime.CompilerServices"),
            S("KotlinTypeMetadataAttribute")), 0x20, 2, 1, 0x0e, 0x1d, 0x05);
        var carrierCtor = md.AddMethodDefinition(MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName,
            MethodImplAttributes.Runtime, S(".ctor"), B(0x20, 2, 1, 0x0e, 0x1d, 0x05), 0, MetadataTokens.ParameterHandle(1));
        if (compiler)
            md.AddCustomAttribute(assembly, metadataCtor, Blob(blob =>
            {
                Text(blob, "DotKt.Compiler");
                Text(blob, "metadata-v1");
            }));
        if (generated) md.AddCustomAttribute(attribute, generatedCtor, B(1, 0, 0, 0));
        md.AddCustomAttribute(semantic, nullableCtor, B(0));
        md.AddCustomAttribute(semantic, nullableCtor, B(1, 0, 2, 0, 0));
        md.AddCustomAttribute(physical, foreignCtor, B(0));
        var carrier = tool.GetType("DotKt.Bir.BirCarrier", true)!;
        var version = (string)carrier.GetField("MessagePackV1")!.GetRawConstantValue()!;
        var content = new ArrayBufferWriter<byte>();
        var writer = new MessagePack.MessagePackWriter(content);
        writer.WriteMapHeader(1);
        writer.Write(7);
        writer.WriteMapHeader(1);
        writer.Write("owner");
        writer.Write(owner);
        writer.Flush();
        var bytes = content.WrittenSpan.ToArray();
        for (var index = 0; index < copies; index++)
            md.AddCustomAttribute(wrongTarget ? assembly : physical, carrierCtor,
                malformed ? B(0) : Blob(blob =>
                {
                    Text(blob, version);
                    blob.WriteInt32(bytes.Length);
                    blob.WriteBytes(bytes);
                }));
        var image = new BlobBuilder();
        new MetadataRootBuilder(md).Serialize(image, 0, 0);
        return new Image(MetadataReaderProvider.FromMetadataImage(image.ToImmutableArray()), semantic, physical);

        BlobHandle Blob(Action<BlobBuilder> write)
        {
            var blob = new BlobBuilder();
            blob.WriteUInt16(1);
            write(blob);
            blob.WriteUInt16(0);
            return md.GetOrAddBlob(blob);
        }
    }

    private static void Text(BlobBuilder blob, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        blob.WriteCompressedInteger(bytes.Length);
        blob.WriteBytes(bytes);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static void Invalid(Action action)
    {
        try { action(); }
        catch (TargetInvocationException error) when (error.InnerException is InvalidDataException) { return; }
        throw new Exception("malformed current metadata was accepted");
    }

    private sealed record Image(MetadataReaderProvider Provider, TypeDefinitionHandle Owner,
        TypeDefinitionHandle Physical) : IDisposable
    {
        public MetadataReader Reader => Provider.GetMetadataReader();
        public void Dispose() => Provider.Dispose();
    }
}
