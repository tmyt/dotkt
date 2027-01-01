using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using DotKt.Bir;
using FrameRole = DotKt.Bir.NullableRepresentationFrame.Role;

// The carrier-compression producer is deliberately shared with this probe, but
// the ABI assertions apply to its decoded declarations, not its transport.
internal static class CarrierAbiDeltaInspector
{
    internal static void Verify(string path)
    {
        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        var md = MetadataAttributes.ReadImage(pe);
        var attributes = new MetadataAttributes(md);
        var module = md.GetGuid(md.GetModuleDefinition().Mvid);

        TypeDefinitionHandle Type(string name) => md.TypeDefinitions.Single(handle =>
            attributes.FirClassifier(handle) is { PackageName: "compression", OwnerPath.Length: 0 } classifier && classifier.Name == name);

        MethodDefinitionHandle[] Methods(TypeDefinitionHandle owner, string name)
        {
            var matches = md.GetTypeDefinition(owner).GetMethods().Where(handle =>
                md.StringComparer.Equals(md.GetMethodDefinition(handle).Name, name)).ToArray();
            Require(matches.Length > 0, $"fixture is missing {name}");
            return matches;
        }

        MemberMetadata? Delta(MethodDefinitionHandle handle)
        {
            var carriers = attributes.CarrierPayloads(handle, MemberMetadataCodec.AttributeName);
            if (carriers.Count == 0) return null;
            var payload = carriers.Single();
            var method = md.GetMethodDefinition(handle);
            var target = md.StringComparer.Equals(method.Name, ".ctor") ? MemberMetadataTarget.Constructor : MemberMetadataTarget.Method;
            return MemberMetadataCodec.Decode(payload, target, method.GetGenericParameters().Count,
                attributes.PhysicalMemberFrame(handle), module, MetadataTokens.GetToken(handle));
        }

        void NoSlotDeltas(MethodDefinitionHandle method)
        {
            var definition = md.GetMethodDefinition(method);
            Require(definition.GetParameters().All(parameter =>
                attributes.CarrierPayloads(parameter, SlotMetadataCodec.AttributeName).Count == 0),
                $"{md.GetString(definition.Name)} copied a slot already supplied by FIR or the CLI");
        }

        var container = Type("Container");
        Require(md.GetTypeDefinition(container).GetGenericParameters().Count == 1 &&
                attributes.PhysicalTypeFacts(container)?.Hierarchy == null &&
                attributes.TypeFacts(container)?.Hierarchy?.Variances?.GetValueOrDefault(0) == "out",
            "Container must recover its variance from FIR without a physical companion");
        var framed = Type("FramedContainer");
        Require(attributes.PhysicalTypeFacts(framed)?.Hierarchy is
                { Bounds: null, Variances: null, NullableFrame: { SourceArity: 1, PhysicalArity: 2 } } &&
                attributes.TypeFacts(framed)?.Hierarchy?.Variances?.GetValueOrDefault(0) == "out",
            "FramedContainer must keep its CLR frame without repeating the source hierarchy");
        var cell = Type("Cell");
        var dependent = Type("Dependent");
        Require(attributes.PhysicalTypeFacts(cell)?.Hierarchy?.Bounds == null &&
                attributes.TypeFacts(cell)?.Hierarchy?.Bounds?.GetValueOrDefault(0) is [TypeNode.Fqn { Name: "compression.LocalBound" }],
            "Cell must get its owner bound from FIR");
        Require(attributes.PhysicalTypeFacts(dependent)?.Hierarchy?.Bounds == null &&
                attributes.TypeFacts(dependent)?.Hierarchy?.Bounds?.GetValueOrDefault(1) is [TypeNode.Tv { Scope: "type", I: 0 }],
            "Dependent must get its dependent bound from FIR");
        _ = Type("Shared"); // The resource must select this TypeDef across the split Kotlin files.
        foreach (var handle in md.TypeDefinitions)
        {
            var delta = attributes.PhysicalTypeFacts(handle);
            Require(delta != new TypeMetadata(Role: KotlinTypeRole.Authored) &&
                    (attributes.FirClassifier(handle) == null || delta?.Role != KotlinTypeRole.Authored),
                "an authored class repeated its role in the physical delta");
        }

        var facade = md.TypeDefinitions.Single(handle => NativeSignatureReader.NominalLeaf(md, handle).Name == "compression.LibraryKt");
        var firLinks = attributes.ReadDeclarations().Parts.Where(part => part.PackageName == "compression")
            .SelectMany(part => new FirCallableTypes(part.Message).Links()).ToArray();
        MethodDefinitionHandle FirFunction(string name)
        {
            var link = firLinks.Single(link => link.Types.Name == name && link.Types.AccessorKind == null);
            var method = (MethodDefinitionHandle)MetadataTokens.EntityHandle(link.Operand);
            Require(md.GetMethodDefinition(method).GetDeclaringType() == facade, $"FIR linked {name} to the wrong owner");
            return method;
        }

        var plain = Type("Plain");
        var callback = Type("Callback");
        foreach (var method in new[] { ".ctor", "unchanged", "get_number", "get_label", "set_label", "get_saved", "set_saved" }
            .SelectMany(name => Methods(plain, name)).Concat(Methods(callback, ".ctor")))
            Require(Delta(method) == null, $"{md.GetString(md.GetMethodDefinition(method).Name)} has a redundant member delta");

        foreach (var method in new[] { "onlyBound", "mixedBounds", "schedule", "relay", "captured", "renamed", "PhysicalName", "versionOf" }
            .SelectMany(name => Methods(facade, name)).Concat(Methods(plain, "get_transform")).Concat(Methods(plain, "set_transform")))
        {
            Require(Delta(method) == null, $"{md.GetString(md.GetMethodDefinition(method).Name)} has a redundant member delta");
            NoSlotDeltas(method);
        }
        foreach (var method in new[] { "boundedIdentity", "checkedIdentity", "labelLength", "arrayIdentity" }
            .SelectMany(name => Methods(facade, name)).Concat(Methods(callback, ".ctor"))
            .Concat(Methods(plain, "unchanged")).Concat(Methods(plain, "get_label")).Concat(Methods(plain, "set_label")))
            NoSlotDeltas(method);

        foreach (var (name, index) in new[] { ("onlyBound", 0), ("mixedBounds", 1), ("checkedIdentity", 0) })
        {
            var method = FirFunction(name);
            Require(Delta(method)?.Bounds == null &&
                    attributes.Member(method)?.Bounds?.GetValueOrDefault(index) is [TypeNode.Fqn { Name: "compression.LocalBound" }],
                $"{name} must get its method bound from FIR");
        }

        // The callable linked from FIR owns the Kotlin bound. The public CLR
        // projection owns a distinct CLI signature, not a copy of the FIR link.
        var source = FirFunction("checkedIdentity");
        NoSlotDeltas(source);
        var projection = Methods(facade, "checkedIdentity").Single();
        var definition = md.GetMethodDefinition(projection);
        var signature = NativeSignatureReader.Declaration(md, projection);
        Require(projection != source && attributes.DeclarationIdentity(projection) == null && Delta(projection) == null &&
                (definition.Attributes & MethodAttributes.MemberAccessMask) == MethodAttributes.Public &&
                signature.GenericParameterCount == 1 &&
                signature.ParameterTypes is [TypeNode.Mod { Req: false, Of: TypeNode.Tv { Scope: "method", I: 0 } }, _] &&
                signature.ReturnType is TypeNode.Tv { Scope: "method", I: 0 } &&
                md.GetGenericParameter(definition.GetGenericParameters().Single()).GetConstraints()
                    .Select(handle => md.GetGenericParameterConstraint(handle).Type).SequenceEqual([Type("LocalBound")]),
            "checkedIdentity must expose a separate CLR projection with its CLI bound and no FIR delta");

        var arrayIdentity = FirFunction("arrayIdentity");
        foreach (var sequence in new[] { 0, 1 })
            Require(attributes.WithDirectSlot(null, arrayIdentity, sequence)?.Exact is
                    TypeNode.Array { Elem: TypeNode.Tv { Scope: "method", I: 0 } },
                "arrayIdentity must get its parameter and return array shapes from FIR");
        Require(attributes.WithDirectSlot(null, Methods(callback, ".ctor").Single(), 1)?.Exact is
                TypeNode.Fn { Params: [TypeNode.Fqn { Name: "kotlin.String" }], Ret: TypeNode.Fqn { Name: "kotlin.String" } },
            "Callback must get its constructor function slot from FIR");
        foreach (var method in md.MethodDefinitions)
            if (Delta(method)?.Callable is { } callable)
                Require(callable != new DeclarationIdentityMetadata(callable.Id), "empty callable delta");

        var lookup = FirFunction("lookup");
        Require(Delta(lookup)?.Callable?.Reified == null && attributes.DeclarationIdentity(lookup)?.Reified is [0],
            "lookup must get its reified declaration from FIR without copying it into the member delta");
        // The enum bound requires storage. A published reified parameter also
        // reserves its element and non-null roles independently of the body.
        Require(Delta(lookup)?.Callable?.NullableFrame is { SourceArity: 1 } frame &&
                frame.Companions.Select(slot => slot.Representation).ToHashSet()
                    .SetEquals([FrameRole.Storage, FrameRole.Element, FrameRole.NonNull]) &&
                attributes.PhysicalMemberFrame(lookup).MethodArity == frame.PhysicalArity,
            "lookup must publish the declaration-owned generic roles on its FIR-selected MethodDef");
        Console.WriteLine("PASS carrier ABI deltas select FIR facts without duplicating them");
    }

    private static void Require(bool condition, string reason)
    {
        if (!condition) throw new InvalidDataException(reason);
    }
}
