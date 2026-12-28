using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using DotKt.Bir;
using DotKt.Bir.Lowering;

static partial class ClrMemberResolution
{
    internal static void ReferenceUniverseIsolationSelfTest()
    {
        var first = ReferenceMetadataIndex.Build(new[] { typeof(object).Assembly.Location });
        var second = ReferenceMetadataIndex.Build(new[] { typeof(object).Assembly.Location });
        try
        {
            foreach (var references in new[] { first, second, first })
            {
                var integer = references.PlatformDefinition("System.Int32");
                var nullable = references.PlatformDefinition("System.Nullable`1").MakeGenericType(integer);
                if (!ClrDeclarationMatching.DeclaredSlotMatches(references, new TypeNode.Nullable(new TypeNode.Fqn("System.Int32")), nullable))
                    throw new InvalidOperationException("Native nullable selection retained another reference universe's Type handle");
                if (ClrDeclarationMatching.SystemArrayMlc(references) != references.PlatformDefinition("System.Array"))
                    throw new InvalidOperationException("Native array selection retained another reference universe's Type handle");
            }
        }
        finally
        {
            first.Dispose(); second.Dispose();
        }
        Console.WriteLine("[reference-universe native selection] self-test OK (interleaved nullable and array declaration identities)");
    }

    internal static void NativeSignatureLifetimeSelfTest()
    {
        var folder = Directory.CreateTempSubdirectory("dotkt-native-signatures-");
        var path = Path.Combine(folder.FullName, "NativeSignatureOwner.dll");
        try
        {
            File.WriteAllBytes(path, NativeSignatureImage());
            var coreSource = typeof(object).Assembly.Location;
            var core = Path.Combine(folder.FullName, Path.GetFileName(coreSource));
            File.Copy(coreSource, core);
            var inputs = new[] { core, path };
            using var first = ReferenceMetadataIndex.Build(inputs);
            using var snapshot = ReferenceMetadataIndex.BuildSnapshot(inputs);
            using var second = snapshot.OpenModule();
            var method = first.ResolveRefTypeIn("NativeSignatureSubject", AssemblyName.GetAssemblyName(path).Name).GetMethod("Pointer");
            var secondMethod = second.ResolveRefTypeIn("NativeSignatureSubject", AssemblyName.GetAssemblyName(path).Name).GetMethod("Pointer");
            var signature = first.NativeMethodSignature(method);
            var independent = second.NativeMethodSignature(secondMethod);
            var scanned = first.Assemblies.Single(assembly => assembly.Path == path)
                .DotKt.MemberBindings.Single(binding => binding.Name == "Pointer");
            if (signature == null || independent == null || ReferenceEquals(signature, independent)
                || signature.Return is not TypeNode.FnPtr { Params: [TypeNode.Fqn {
                    Name: "NativeSignatureSubject", Assembly: "NativeSignatureOwner" }] }
                || !ReferenceEquals(signature.Return, scanned.SignatureReturn)
                || !ReferenceEquals(signature.Return, first.DeclarationSignatureSlot(method.ReturnParameter))
                || !ReferenceEquals(signature.Return, DeclaredMethodReturn(null, first, method)))
                throw new InvalidOperationException("Scan and CLR binding must share their compilation's native decoder");
            var selected = method.DeclaringType.GetMethod("Read");
            var reference = BirMemberReference.FromPhysical(MemberRefOf(null, first, selected, "method",
                selected.DeclaringType, []));
            if (first.ResolveSelectedMethod(reference) != selected)
                throw new InvalidOperationException("An unrelated native overload changed the selected MethodDef");
            first.Dispose();
            if (!ReferenceEquals(independent, second.NativeMethodSignature(secondMethod)))
                throw new InvalidOperationException("Disposing one reference index changed another compilation's decoder");

            var localPointer = (TypeNode.FnPtr)independent.Return;
            localPointer.Params[0] = new TypeNode.Fqn("probe.Mutated");
            using var freshModule = snapshot.OpenModule();
            if (freshModule.NativeMethodSignature(secondMethod)?.Return is not TypeNode.FnPtr fresh
                || fresh != signature.Return || ReferenceEquals(fresh.Params, localPointer.Params))
                throw new InvalidOperationException("A nested native signature mutation escaped its module index");
            Console.WriteLine("[reference native signatures] self-test OK (shared scan/binding decoder and module isolation)");
        }
        finally { folder.Delete(recursive: true); }
    }

    // A real function-pointer MethodDef exercises the raw decoder rather than
    // reflection's ordinary type path. Existing native E2E tests cover the ABI.
    static byte[] NativeSignatureImage()
    {
        var metadata = new MetadataBuilder();
        StringHandle Text(string value) => metadata.GetOrAddString(value);
        metadata.AddModule(0, Text("native-signatures.dll"), metadata.GetOrAddGuid(Guid.NewGuid()), default, default);
        metadata.AddAssembly(Text("NativeSignatureOwner"), new Version(1, 0), default, default, default, AssemblyHashAlgorithm.None);
        var core = typeof(object).Assembly.GetName();
        var coreReference = metadata.AddAssemblyReference(Text(core.Name), core.Version, default,
            metadata.GetOrAddBlob(core.GetPublicKeyToken()), default, default);
        var objectType = metadata.AddTypeReference(coreReference, Text("System"), Text("Object"));
        metadata.AddTypeDefinition(TypeAttributes.NotPublic, default, Text("<Module>"), default,
            MetadataTokens.FieldDefinitionHandle(1), MetadataTokens.MethodDefinitionHandle(1));
        metadata.AddTypeDefinition(TypeAttributes.Public | TypeAttributes.Abstract, default, Text("NativeSignatureSubject"), objectType,
            MetadataTokens.FieldDefinitionHandle(1), MetadataTokens.MethodDefinitionHandle(1));
        metadata.AddMethodDefinition(MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.Abstract
            | MethodAttributes.NewSlot | MethodAttributes.HideBySig, MethodImplAttributes.IL, Text("Pointer"),
            metadata.GetOrAddBlob(new byte[] { 0x20, 0, 0x1b, 0, 1, 1, 0x12, 0x08 }), -1, MetadataTokens.ParameterHandle(1));
        // Read(int) alongside private Read(int[1...]) and Read(int[1...], int).
        metadata.AddMethodDefinition(MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.Abstract
            | MethodAttributes.NewSlot, MethodImplAttributes.IL, Text("Read"),
            metadata.GetOrAddBlob(new byte[] { 0x20, 1, 8, 8 }), -1, MetadataTokens.ParameterHandle(1));
        foreach (var count in new[] { 2, 1 })
        {
            var blob = new BlobBuilder();
            new BlobEncoder(blob).MethodSignature(isInstanceMethod: true).Parameters(count, r => r.Type().Int32(), p => {
                p.AddParameter().Type().Array(e => e.Int32(), shape => shape.Shape(1, [], [1]));
                if (count == 2) p.AddParameter().Type().Int32();
            });
            metadata.AddMethodDefinition(MethodAttributes.Private, MethodImplAttributes.Runtime, Text("Read"),
                metadata.GetOrAddBlob(blob), -1, MetadataTokens.ParameterHandle(1));
        }
        var image = new BlobBuilder();
        new ManagedPEBuilder(new PEHeaderBuilder(imageCharacteristics: Characteristics.ExecutableImage | Characteristics.Dll),
            new MetadataRootBuilder(metadata), new BlobBuilder(), flags: CorFlags.ILOnly).Serialize(image);
        return image.ToArray();
    }
}
