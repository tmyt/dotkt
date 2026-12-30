using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using DotKt.Bir;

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
            return MemberMetadataCodec.Decode(payload.Codec, payload.Content, target, method.GetGenericParameters().Count,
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
        Require(attributes.PhysicalTypeFacts(container)?.Hierarchy is
                { Bounds: null, Variances: null, NullableFrame: { SourceArity: 1, PhysicalArity: 2 } } &&
                attributes.TypeFacts(container)?.Hierarchy?.Variances?.GetValueOrDefault(0) == "out",
            "Container must keep its CLR frame without repeating the source hierarchy");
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
            var method = Methods(facade, name).Single();
            Require(Delta(method)?.Bounds == null &&
                    attributes.Member(method)?.Bounds?.GetValueOrDefault(index) is [TypeNode.Fqn { Name: "compression.LocalBound" }],
                $"{name} must get its method bound from FIR");
        }
        var arrayIdentity = Methods(facade, "arrayIdentity").Single();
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

        var lookup = Methods(facade, "lookup").Single();
        Require(Delta(lookup)?.Callable is { Reified: null, NullableFrame: { SourceArity: 1, PhysicalArity: 2 } } &&
                attributes.DeclarationIdentity(lookup)?.Reified is [0] && attributes.PhysicalMemberFrame(lookup).MethodArity == 2,
            "lookup must keep the physical representation frame and get its reified declaration from FIR");
        Console.WriteLine("PASS carrier ABI deltas select FIR facts without duplicating them");
    }

    private static void Require(bool condition, string reason)
    {
        if (!condition) throw new InvalidDataException(reason);
    }
}
