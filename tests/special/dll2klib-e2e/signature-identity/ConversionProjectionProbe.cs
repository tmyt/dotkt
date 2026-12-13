using System.Collections;
using System.IO.Compression;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

internal static class ConversionProjectionProbe
{
    public static void Run(Assembly tool, string evidence = null)
    {
        var root = Path.Combine(Path.GetTempPath(), "dotkt-conversion-projection-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "ConversionShapes.dll");
            var metadata = new MetadataBuilder();
            StringHandle S(string value) => metadata.GetOrAddString(value);
            BlobHandle B(params byte[] value) => metadata.GetOrAddBlob(value);
            metadata.AddModule(0, S("ConversionShapes"), metadata.GetOrAddGuid(Guid.NewGuid()), default, default);
            metadata.AddAssembly(S("ConversionShapes"), new Version(1, 0), default, default, 0, AssemblyHashAlgorithm.None);
            // Use the normal framework facade identity, not the generator
            // host's CoreLib definition universe, just as a C# producer does.
            var corePath = typeof(object).Assembly.Location;
            var runtimePath = Path.Combine(Path.GetDirectoryName(corePath)!, "System.Runtime.dll");
            var runtime = AssemblyName.GetAssemblyName(runtimePath);
            var framework = metadata.AddAssemblyReference(S(runtime.Name!), runtime.Version!, default,
                metadata.GetOrAddBlob(runtime.GetPublicKeyToken()!), 0, default);
            var objectType = metadata.AddTypeReference(framework, S("System"), S("Object"));
            var modifier = metadata.AddTypeReference(framework, S("System.Runtime.CompilerServices"), S("IsReadOnlyAttribute"));
            metadata.AddTypeDefinition(0, default, S("<Module>"), default,
                MetadataTokens.FieldDefinitionHandle(1), MetadataTokens.MethodDefinitionHandle(1));
            var type = metadata.AddTypeDefinition(TypeAttributes.Public | TypeAttributes.Sealed, S("Fixture"), S("Converted"), objectType,
                MetadataTokens.FieldDefinitionHandle(1), MetadataTokens.MethodDefinitionHandle(1));
            var objectConstructor = metadata.AddMemberReference(objectType, S(".ctor"), B(0x20, 0, 1));
            var il = new BlobBuilder();
            var bodies = new MethodBodyStreamEncoder(il);
            var constructor = new InstructionEncoder(new BlobBuilder());
            constructor.LoadArgument(0); constructor.Call(objectConstructor); constructor.OpCode(ILOpCode.Ret);
            metadata.AddMethodDefinition(MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName,
                MethodImplAttributes.IL, S(".ctor"), B(0x20, 0, 1), bodies.AddMethodBody(constructor, maxStack: 1), MetadataTokens.ParameterHandle(1));
            // Valid distinct native return signatures with the SAME ordinary
            // Kotlin target. No foreign compiler-owned attributes or fake IDs.
            foreach (var modified in new[] { false, true })
            {
                var signature = new BlobBuilder();
                signature.WriteByte(0); signature.WriteByte(1);
                if (modified) { signature.WriteByte(0x20); signature.WriteCompressedInteger(CodedIndex.TypeDefOrRef(modifier)); }
                signature.WriteByte(8); signature.WriteByte(0x12); signature.WriteCompressedInteger(CodedIndex.TypeDefOrRef(type));
                var body = new InstructionEncoder(new BlobBuilder());
                body.LoadConstantI4(modified ? 2 : 1); body.OpCode(ILOpCode.Ret);
                var parameter = metadata.AddParameter(ParameterAttributes.None, S("value"), 1);
                metadata.AddMethodDefinition(MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.SpecialName,
                    MethodImplAttributes.IL, S("op_Explicit"), metadata.GetOrAddBlob(signature),
                    bodies.AddMethodBody(body, maxStack: 1), parameter);
            }
            var image = new BlobBuilder();
            new ManagedPEBuilder(new PEHeaderBuilder(imageCharacteristics: Characteristics.ExecutableImage | Characteristics.Dll),
                new MetadataRootBuilder(metadata), il, flags: CorFlags.ILOnly).Serialize(image);
            File.WriteAllBytes(path, image.ToArray());
            var response = Path.Combine(root, "references.rsp");
            File.WriteAllLines(response, [path, runtimePath, corePath]);
            var output = Path.Combine(root, "klib");
            var main = tool.GetType("Program", true)!.GetMethod("Main", BindingFlags.Public | BindingFlags.Static)!;
            var task = (Task<int>)main.Invoke(null, [new[] { "--out", output, "--jobs", "1", "@" + response }])!;
            if (task.GetAwaiter().GetResult() != 0) throw new Exception("conversion metadata projection failed");

            using var zip = ZipFile.OpenRead(Path.Combine(output, "ConversionShapes.klib"));
            using var bytes = zip.GetEntry("default/linkdata/package_Fixture/0_Fixture.knm")!.Open();
            var parser = tool.GetType("DotKt.Klib.Metadata.PackageFragment", true)!.GetProperty("Parser")!.GetValue(null)!;
            var fragment = parser.GetType().GetMethod("ParseFrom", [typeof(Stream)])!.Invoke(parser, [bytes])!;
            static object Get(object value, string field) => value.GetType().GetProperty(field)!.GetValue(value)!;
            static object[] Items(object value, string field) => ((IEnumerable)Get(value, field)).Cast<object>().ToArray();
            var strings = Items(Get(fragment, "Strings"), "String").Cast<string>().ToArray();
            var functions = Items(Items(fragment, "Class").Single(), "Function");
            var names = functions.Select(function => strings[(int)Get(function, "Name")]).ToArray();
            if (functions.Length != 2 || names.Any(name => !name.StartsWith("op_ExplicitTo_", StringComparison.Ordinal)) ||
                names.Distinct().Count() != 2 || !Get(functions[0], "ReturnType").Equals(Get(functions[1], "ReturnType")))
                throw new Exception("return shapes collapsed or ambiguous friendly conversion was published");
            var keys = new List<string>();
            foreach (var function in functions)
            {
                if (Items(function, "ValueParameter").Length != 2)
                    throw new Exception("conversion lost its source or invariant target selector");
                var arguments = Items(function, "FunctionAnnotation").SelectMany(annotation => Items(annotation, "Argument")).ToArray();
                var key = arguments.Single(argument => strings[(int)Get(argument, "NameId")] == "methodKey");
                keys.Add(strings[(int)Get(Get(key, "Value"), "StringValue")]);
                var selector = arguments.Single(argument => strings[(int)Get(argument, "NameId")] == "conversionTarget");
                if ((long)Get(Get(selector, "Value"), "IntValue") != 1)
                    throw new Exception("conversion selector custody fact was lost");
            }
            if (keys.Distinct().Count() != 2) throw new Exception("return-only native declaration keys collapsed");
            if (evidence != null)
            {
                Directory.CreateDirectory(evidence);
                File.Copy(path, Path.Combine(evidence, "ConversionShapes.dll"));
                File.Copy(Path.Combine(output, "ConversionShapes.klib"), Path.Combine(evidence, "ConversionShapes.klib"));
            }
            Console.WriteLine("Conversion return-only shapes retain distinct exact names and selected keys: PASS");
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
