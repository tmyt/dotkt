using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using DotKt.Toolchain;

static class ResolverProbe
{
    static readonly string Core = typeof(object).Assembly.Location;

    public static void Run()
    {
        var directory = Directory.CreateTempSubdirectory("dotkt-resolver-");
        try
        {
            string Emit(string name, Action<MetadataBuilder> declarations, bool module = false)
            {
                var metadata = new MetadataBuilder();
                var fileName = name + (module ? ".netmodule" : ".dll");
                metadata.AddModule(0, metadata.GetOrAddString(fileName), metadata.GetOrAddGuid(Guid.NewGuid()), default, default);
                if (!module) metadata.AddAssembly(metadata.GetOrAddString(name), new Version(1, 2, 3, 4),
                    default, default, default, AssemblyHashAlgorithm.None);
                metadata.AddTypeDefinition(TypeAttributes.NotPublic, default, metadata.GetOrAddString("<Module>"),
                    default, MetadataTokens.FieldDefinitionHandle(1), MetadataTokens.MethodDefinitionHandle(1));
                declarations(metadata);
                var image = new BlobBuilder();
                new ManagedPEBuilder(new PEHeaderBuilder(imageCharacteristics: Characteristics.ExecutableImage | Characteristics.Dll),
                    new MetadataRootBuilder(metadata), new BlobBuilder()).Serialize(image);
                var path = Path.Combine(directory.FullName, fileName);
                File.WriteAllBytes(path, image.ToArray());
                return path;
            }
            TypeDefinitionHandle Type(MetadataBuilder metadata, string space, string name, TypeAttributes flags = TypeAttributes.Public) =>
                metadata.AddTypeDefinition(flags, metadata.GetOrAddString(space), metadata.GetOrAddString(name), default,
                    MetadataTokens.FieldDefinitionHandle(1), MetadataTokens.MethodDefinitionHandle(1));
            var first = Emit("First", metadata =>
            {
                Type(metadata, "Physical", "Value");
                var outer = Type(metadata, "Physical", "Outer");
                var inner = Type(metadata, "", "Inner", TypeAttributes.NestedPrivate);
                metadata.AddNestedType(inner, outer);
                Type(metadata, "", "Global");
                Type(metadata, "", "Owner");
                Type(metadata, "", "Owner ");
                var spaced = Type(metadata, "", " Owner");
                metadata.AddNestedType(Type(metadata, "", "Inner", TypeAttributes.NestedPrivate), spaced);
                Type(metadata, "Physical", " Owner");
                Type(metadata, "Physical", "Odd+Name");
                Type(metadata, "Physical", "Odd+Name ");
                Type(metadata, "Physical", "Hidden", TypeAttributes.NotPublic);
                Type(metadata, "System", "Int32", TypeAttributes.NotPublic);
            });
            var second = Emit("Second", metadata => Type(metadata, "Physical", "Value"));
            string Forward(string name, string target) => Emit(name, metadata =>
            {
                var owner = metadata.AddAssemblyReference(metadata.GetOrAddString(target), new Version(1, 2, 3, 4), default, default, default, default);
                metadata.AddExportedType(TypeAttributes.Public | (TypeAttributes)0x00200000,
                    metadata.GetOrAddString("Physical"), metadata.GetOrAddString("Value"), owner, 0);
                metadata.AddExportedType(TypeAttributes.Public | (TypeAttributes)0x00200000,
                    default, metadata.GetOrAddString(" Owner"), owner, 0);
                metadata.AddExportedType(TypeAttributes.Public | (TypeAttributes)0x00200000,
                    metadata.GetOrAddString("Physical"), metadata.GetOrAddString("Odd+Name "), owner, 0);
            });
            var forward = Forward("Forward", "First");
            var chain = Forward("Chain", "Forward");
            var missingForward = Forward("MissingForward", "Absent");
            var module = Emit("Extra", metadata => Type(metadata, "ModuleOnly", "Hidden", TypeAttributes.NotPublic), module: true);
            var multi = Emit("Multi", metadata => metadata.AddAssemblyFile(metadata.GetOrAddString(Path.GetFileName(module)), default, containsMetadata: true));

            // ilemit has no unscoped search: every external type names its assembly, and only the types the emitter
            // must itself name come from the core assembly.
            using (var scoped = new TargetReferenceUniverse([Core, first, second, forward, chain, multi, missingForward]))
            {
                var value = scoped.ResolveType("Physical.Value", "First");
                if (value.Assembly.GetName().Name != "First" || !scoped.Owns(value)
                    || scoped.ResolveType("Physical.Value", "Forward") != value
                    || scoped.ResolveType("Physical.Value", "Chain") != value
                    || scoped.ResolveType("Physical.Value", "second").Assembly.GetName().Name != "Second"
                    || scoped.ResolveType("Physical.Value", "First") != value)
                    throw new Exception("A scoped TypeRef did not select its own (or forwarded) definition");
                var outer = scoped.ResolveType("Physical.Outer", "First");
                if (scoped.ResolveType("Physical.Outer+Inner", "First").DeclaringType != outer
                    || scoped.ResolveType("Physical.Hidden", "First").IsPublic
                    || scoped.ResolveType("ModuleOnly.Hidden", "Multi").Module.Name != Path.GetFileName(module))
                    throw new Exception("Nested, non-public or module-defined scoped types were lost");
                foreach (var (name, assembly) in new[] { ("Physical.Value", "MissingForward"), ("Physical.Value", "Absent"),
                             ("Missing.Type", "First"), ("Physical.Outer+Missing", "First") })
                    if (Capture(() => scoped.ResolveType(name, assembly)).error != typeof(InvalidOperationException))
                        throw new Exception($"Unresolvable scoped type {assembly}:{name} was accepted");
                if (scoped.CoreType("System.String") != scoped.CoreAssembly.GetType("System.String")
                    || Capture(() => scoped.CoreType("Physical.Value")).error != typeof(InvalidOperationException))
                    throw new Exception("A core type was searched for outside the core assembly");
            }
            using (var exact = new TargetReferenceUniverse([Core, first, forward, chain]))
            {
                var spaced = exact.ResolveType(" Owner", "First");
                if (spaced.Name != " Owner" || spaced == exact.ResolveType("Owner", "First")
                    || exact.ResolveType("Owner ", "First").Name != "Owner "
                    || exact.ResolveType("Physical. Owner", "First").Name != " Owner"
                    || exact.ResolveType(" Owner+Inner", "Chain").DeclaringType != spaced)
                    throw new Exception("Exact whitespace in local or forwarded TypeDef names was lost");
                var escaped = Capture(() => exact.ResolveType("Physical.Odd\\+Name ", "Chain"));
                if (escaped.type != exact.ResolveType("Physical.Odd\\+Name ", "First"))
                    throw new Exception($"Exact forwarded escaped name was lost: {escaped}");
            }
            using (var owned = new TargetReferenceUniverse([Core, first, second]))
            {
                if (owned.CoreType("System.Int32").Assembly != owned.CoreAssembly
                    || owned.ResolveType("System.Int32", "First").Assembly.GetName().Name != "First")
                    throw new Exception("A core CLI primitive and a scoped nominal TypeRef must remain distinct");
            }

            // Compare the authoritative framework path API with the single-open metadata identity API.
            CheckIdentities(Directory.GetFiles(Path.GetDirectoryName(Core)!, "*.dll").Concat([first, second, forward]));
            var valid = File.ReadAllBytes(first);
            using var pe = new PEReader(new MemoryStream(valid));
            string Mutate(string name, Action<byte[]> change)
            {
                var bytes = valid.ToArray();
                change(bytes);
                var path = Path.Combine(directory.FullName, name + ".dll");
                File.WriteAllBytes(path, bytes);
                return path;
            }
            var directoryOffset = pe.PEHeaders.PEHeaderStartOffset
                + (pe.PEHeaders.PEHeader!.Magic == PEMagic.PE32Plus ? 112 : 96) + 14 * 8;
            var native = Mutate("Native", bytes => Array.Clear(bytes, directoryOffset, 8));
            var badHeader = Mutate("BadHeader", bytes => Array.Clear(bytes, 0, 2));
            var badIdentity = Mutate("BadIdentity", bytes => Array.Clear(bytes, pe.PEHeaders.MetadataStartOffset, 4));
            if (ManagedReferenceCatalog.Create([native], "native probe").Entries.Count != 0)
                throw new Exception("Native image became managed");
            foreach (var runtime in new[] { false, true })
            {
                var failed = CaptureCatalog(badHeader, runtime);
                if (runtime ? failed != null : failed?.Contains("corrupt/truncated PE") != true)
                    throw new Exception("Header corruption classification changed");
                if (CaptureCatalog(badIdentity, runtime)?.Contains("unreadable CLI metadata / assembly identity") != true)
                    throw new Exception("Identity corruption must remain fatal, including runtime sets");
                if (CaptureCatalog(module, runtime)?.Contains("unreadable CLI metadata / assembly identity") != true)
                    throw new Exception("A netmodule cannot stand in for an assembly reference");
            }
            var optionsPath = Path.Combine(directory.FullName, "options.json");
            const string optionsText = """
                {"outputFileName":"Example.dll","OutputTYPE":"Library","deterministic":true,
                 "noWin32Manifest":true,"win32Manifest":"manifest.xml","win32Resource":"input.res",
                 "applicationIcon":"icon.ico","nativeResource":"resolved.res","nativeResourceSdkAssembly":"sdk.dll",
                 "attributes":[{"type":"AssemblyVersion","value":"1.2.3.4","isLiteral":"false","typeName":"System.String"}]}
                """;
            File.WriteAllText(optionsPath, optionsText);
            var options = SdkAssemblyOptions.Read(optionsPath);
            var expectedOptions = JsonSerializer.Deserialize<SdkAssemblyOptions>(optionsText,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
            if (!JsonNode.DeepEquals(JsonNode.Parse(JsonSerializer.Serialize(expectedOptions)),
                JsonNode.Parse(JsonSerializer.Serialize(options, SdkAssemblyOptionsJsonContext.Default.SdkAssemblyOptions)))
                || options.Versions().Identity != new Version(1, 2, 3, 4))
                throw new Exception("Generated SDK option codec changed field/record/case semantics");
            Console.WriteLine("PASS scoped resolver: own/forwarded/chained definitions, nested/private/escaped/module types, core-only emitter types, exact owners and identity/corruption classifications");
        }
        finally { directory.Delete(recursive: true); }
    }

    public static void CheckIdentities(IEnumerable<string> paths)
    {
        var count = 0;
        foreach (var path in paths.Distinct())
        {
            var catalog = ManagedReferenceCatalog.Create([path], "identity probe");
            if (catalog.Entries.Count == 0) continue; // Windows runtime folders also contain native DLLs.
            var expected = AssemblyName.GetAssemblyName(path);
            if (catalog.Entries.Single().Identity.FullName != expected.FullName
                || !catalog.Entries.Single().Identity.GetPublicKey()!.SequenceEqual(expected.GetPublicKey()!))
                throw new Exception("Assembly identity changed: " + path);
            count++;
        }
        Console.WriteLine($"PASS assembly identities: {count} managed images match the framework path API");
    }

    public static void CheckMerge(string emitterPath)
    {
        var emitter = Assembly.LoadFrom(Path.GetFullPath(emitterPath));
        var merge = emitter.GetType("IlEmit", throwOnError: true)!
            .GetMethod("MergeByFileClass", BindingFlags.Static | BindingFlags.NonPublic)!;
        // Follow the emitter's signature to the shared declaration and its production codec.
        var parameters = merge.GetParameters();
        var declaration = parameters[0].ParameterType.GenericTypeArguments.Single();
        var codec = declaration.Assembly.GetType("DotKt.Cir.DeclarationJson", throwOnError: true)!;
        object Read(string json) => codec.GetMethod("Read")!.Invoke(null, [System.Text.Encoding.UTF8.GetBytes(json)])!;
        JsonNode Inspect(object value) => JsonNode.Parse((string)codec.GetMethod("Write")!.Invoke(null, [value, false])!)!;
        object Root(string file, string name, bool main = false) => Read($$$"""
            {"fileClass":"{{{file}}}",
             "methods":[{"name":"{{{name}}}","entryPoint":{{{(main ? "true" : "false")}}},"static":true,"override":false,"virtual":false,"params":[],"ret":{"t":"fqn","name":"void"},"body":[]}],
             "fields":[{"name":"{{{name}}}","type":{"t":"fqn","name":"System.Int32"}}],
             "properties":[{"name":"{{{name}}}","type":{"t":"fqn","name":"System.Int32"}}],
             "types":[{"name":"{{{name}}}","kind":"class"}],
             "assemblyAttrs":[{"attr":{"t":"fqn","name":"A"},"argTypes":[],"args":[]}]}
            """);
        var first = Root("Shared", "first");
        var other = Root("Other", "other");
        var synthetic = Root("", "Synthetic");
        var empty = Root("", "Empty");
        var continuation = Root("Shared", "second", true);
        var origins = (System.Collections.IDictionary)Activator.CreateInstance(parameters[1].ParameterType, ReferenceEqualityComparer.Instance)!;
        System.Collections.IList Merge(System.Collections.IDictionary? report, params object[] documents)
        {
            var list = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(declaration))!;
            foreach (var document in documents) list.Add(document);
            return (System.Collections.IList)merge.Invoke(null, [list, report])!;
        }
        var distinct = Merge(null, first, synthetic, empty, other);
        var original = new[] { first, synthetic, empty, other };
        for (var index = 0; index < original.Length; index++)
            if (!ReferenceEquals(distinct[index], original[index]))
                throw new Exception("Distinct CIR containers were copied/reordered");
        var combined = Merge(origins, first, synthetic, continuation, other, empty);
        if (origins.Count != 1 || origins[combined[0]!] is not System.Collections.IList sources ||
            sources.Count != 2 || !ReferenceEquals(sources[0], first) || !ReferenceEquals(sources[1], continuation))
            throw new Exception("Merged CIR facade lost its input declaration identities");
        var grouped = combined.Cast<object>().Select(Inspect).ToArray();
        if (combined.Count != 4 || !grouped[0]["methods"]![1]!["entryPoint"]!.GetValue<bool>()
            || grouped[1]["types"]![0]!["name"]!.GetValue<string>() != "Synthetic"
            || grouped[2]["fileClass"]!.GetValue<string>() != "Other"
            || grouped[3]["types"]![0]!["name"]!.GetValue<string>() != "Empty")
            throw new Exception("CIR grouping/order/synthetic independence changed");
        foreach (var key in new[] { "methods", "fields", "properties", "types", "assemblyAttrs" })
            if (grouped[0][key]!.AsArray().Count != 2)
                throw new Exception("CIR container merge dropped declarations: " + key);
        if (grouped[0]["methods"]![0]!["name"]!.GetValue<string>() != "first"
            || grouped[0]["methods"]![1]!["name"]!.GetValue<string>() != "second")
            throw new Exception("Merged CIR declaration order changed");
        Console.WriteLine("PASS CIR merge: distinct documents retained; shared file classes merge every declaration list in stable order");
    }

    static string? CaptureCatalog(string path, bool runtime)
    {
        try { ManagedReferenceCatalog.Create([path], "corruption probe", runtimeSelection: runtime); return null; }
        catch (ArgumentException error)
        {
            if (!error.Message.Contains(path, StringComparison.Ordinal))
                throw new Exception("Catalog error lost its reference path", error);
            return error.Message;
        }
    }

    static (Type? type, Type? error) Capture(Func<Type> action)
    {
        try { return (action(), null); }
        catch (Exception error) { return (null, error.GetType()); }
    }
}
