using System.Collections.Immutable;
using System.IO.Compression;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using DotKt.Bir;
using DotKt.Klib.Metadata;

const string Ns = "roundtrip.dispatchsurface.";
const string EnumRuntimeApi = "DotKt.Runtime.CompilerServices.KotlinEnumRuntimeApiAttribute";
const string BasicEnumAttribute = "DotKt.Runtime.CompilerServices.KotlinBasicEnumAttribute";
// Kotlin 2.4 metadata Flags.IS_STATIC_FUNCTION.
const int IsStaticFunctionFlag = 1 << 18;
const int IsOperatorFunctionFlag = 1 << 8;
const int IsInfixFunctionFlag = 1 << 9;
// A hoisted companion carrier's reserved separator keeps compiler companion types disjoint from ordinary source
// names. Star-projection existential association is metadata-authoritative and does not depend on this spelling.
const string HoistedMarker = "$companion$";

if (args is ["--check-api-differences", var report, var previousImage, var newImage])
{
    ApiDifferences.Check(report, previousImage, newImage);
    return;
}

if (args is [var comparison, var baseline, var candidate] && (comparison switch
    {
        "--compare-roles" => PublishedRoles.Mode.SameWriter,
        "--compare-published-roles" => PublishedRoles.Mode.IndependentWriters,
        "--compare-invocation-plans" => PublishedRoles.Mode.InvocationPlans,
        _ => (PublishedRoles.Mode?)null,
    }) is { } mode)
{
    PublishedRoles.Compare(baseline, candidate, mode);
    return;
}

if (args is ["--compare-family-roles", var lower, var higher, var targetProject])
{
    PublishedRoles.CompareFamilies(lower, higher, targetProject);
    return;
}

if (args is ["--compare-layouts", var layoutCurrent, .. var layoutPrevious])
{
    PublishedLayouts.Compare(layoutCurrent, layoutPrevious);
    return;
}

if (args is ["--compare-family-layouts", var layoutTarget, var layoutHigher, .. var layoutLower])
{
    PublishedLayouts.Compare(layoutHigher, layoutLower, layoutTarget);
    return;
}

if (args is ["--stdlib-portable-roots", var frontend, var privateStdlib, var runtimeStdlib, var compileInputs, var rootsOutput, .. var oldRoots])
{
    StdlibPortableRoots.Check(frontend, privateStdlib, runtimeStdlib, compileInputs, rootsOutput, oldRoots);
    return;
}

if (args is ["--attribute-aliases", var aliasKlib, var expectedAliases])
{
    DeclarationAnnotationInspector.VerifyAttributeAliases(aliasKlib, expectedAliases);
    return;
}

if (args is ["--carrier-abi-deltas", var carrierImage])
{
    CarrierAbiDeltaInspector.Verify(carrierImage);
    return;
}

// Check an imported BIR operand against a known, unique method in the actual fixture PE.
if (args is ["--fixture-method", var fixtureImage, var typeName, var methodName])
{
    using var image = new PEReader(File.OpenRead(fixtureImage));
    var metadata = MetadataAttributes.ReadImage(image);
    var owner = metadata.TypeDefinitions.Select(metadata.GetTypeDefinition)
        .Single(t => metadata.GetString(t.Namespace) + "." + metadata.GetString(t.Name) == typeName);
    var row = owner.GetMethods().Single(h => metadata.StringComparer.Equals(metadata.GetMethodDefinition(h).Name, methodName));
    Console.WriteLine($"{metadata.GetGuid(metadata.GetModuleDefinition().Mvid):N}:{MetadataTokens.GetToken(row):X8}");
    return;
}

if (args is ["--fixture-member-ref", var memberImage, var memberOwner, var memberRefName])
{
    using var image = new PEReader(File.OpenRead(memberImage));
    var md = MetadataAttributes.ReadImage(image);
    var owner = md.TypeDefinitions.Single(handle => DefinitionName(md, handle) == memberOwner);
    var method = md.GetTypeDefinition(owner).GetMethods()
        .Single(handle => md.StringComparer.Equals(md.GetMethodDefinition(handle).Name, memberRefName));
    var signature = NativeSignatureReader.Declaration(md, method, nominal: (scope, name) =>
        new TypeNode.Fqn(name) { Assembly = new AssemblyName(scope).Name });
    Require(signature.Header.CallingConvention == SignatureCallingConvention.Default, "expected a fixed-arity fixture method");
    var parameters = md.GetTypeDefinition(owner).GetGenericParameters()
        .Select(h => (TypeNode)new TypeNode.Tv("type", md.GetGenericParameter(h).Index)).ToArray();
    Console.WriteLine(new MemberRefNode(MemberRefNode.Kinds.Method, md.GetString(md.GetAssemblyDefinition().Name),
        new TypeNode.Fqn(memberOwner, parameters.Length == 0 ? null : parameters), memberRefName, signature.GenericParameterCount, signature.ReturnType,
        signature.Header.IsInstance ? MemberRefNode.Instance : MemberRefNode.Static, signature.ParameterTypes.ToArray()).ToJson());
    return;
}

// Test fixtures use unique owner/method pairs. Read the joined contract, including
// FIR-backed bounds and slots that cannot be decoded from a CIR attribute alone.
if (args is ["--fixture-contracts", var contractsImage, .. var owners])
{
    using var image = new PEReader(File.OpenRead(contractsImage));
    var md = MetadataAttributes.ReadImage(image);
    var attributes = new MetadataAttributes(md);
    var records = new JsonObject();
    foreach (var handle in md.TypeDefinitions)
    {
        var owner = StripArities(DefinitionName(md, handle));
        if (!owners.Contains(owner)) continue;
        var methods = new JsonObject();
        records.Add(owner, methods);
        foreach (var group in md.GetTypeDefinition(handle).GetMethods()
            .GroupBy(h => md.GetString(md.GetMethodDefinition(h).Name)).Where(g => g.Count() == 1))
        {
            var method = group.Single();
            var facts = new JsonObject();
            if (attributes.DeclarationIdentity(method)?.Signature is { } signature)
                facts["sourceParameters"] = new JsonArray(signature.Parameters
                    .Select(type => JsonNode.Parse(TypeNode.ToJson(type))).ToArray());
            if (attributes.Member(method)?.Bounds is { } bounds)
                facts["bounds"] = BoundRows(bounds);
            if (attributes.Member(method)?.SuspendResult is { } logical)
                facts["suspendResult"] = JsonNode.Parse(TypeNode.ToJson(logical.Resolve(attributes.DeclarationIdentity(method))));
            if (attributes.FixtureSlot(md, method, 0)?.Exact is { } result)
                facts["ret"] = JsonNode.Parse(TypeNode.ToJson(result));
            var parameters = new JsonObject();
            foreach (var parameter in md.GetMethodDefinition(method).GetParameters())
            {
                var sequence = md.GetParameter(parameter).SequenceNumber;
                if (sequence != 0 && attributes.Slot(parameter)?.Exact is { } exact)
                    parameters[sequence.ToString()] = JsonNode.Parse(TypeNode.ToJson(exact));
            }
            if (parameters.Count != 0) facts["parameters"] = parameters;
            methods.Add(group.Key, facts);
        }
    }
    Console.WriteLine(records);
    return;
}

// Inspect the joined contract: raw CIR can select a FIR signature without copying it.
if (args is ["--fixture-signatures", var signaturesImage])
{
    using var image = new PEReader(File.OpenRead(signaturesImage));
    var attributes = new MetadataAttributes(MetadataAttributes.ReadImage(image));
    Console.WriteLine(JsonSerializer.Serialize(attributes.ReadIdentityTable().Values
        .Where(x => x.Signature != null).ToDictionary(x => x.Id, x => x.Signature!.Parameters.Length)));
    return;
}

// The fixture labels stand for the MethodDefs selected by the frontend.
// Resolve them in the test harness, never in the compiler under test.
if (args is ["--bind-intrinsic-fixture", var library, var template, var destination])
{
    var bytes = File.ReadAllBytes(library);
    using var image = new PEReader(new MemoryStream(bytes));
    var metadata = image.GetMetadataReader();
    var mvid = metadata.GetGuid(metadata.GetModuleDefinition().Mvid);
    var input = JsonNode.Parse(File.ReadAllText(template))!;
    var keys = new Dictionary<string, string>();
    var entries = new BlobBuilder();
    foreach (var handle in metadata.MethodDefinitions)
    foreach (var attributeHandle in metadata.GetMethodDefinition(handle).GetCustomAttributes())
    {
        var attr = metadata.GetCustomAttribute(attributeHandle);
        if (attr.Constructor.Kind != HandleKind.MemberReference) continue;
        var parent = metadata.GetMemberReference((MemberReferenceHandle)attr.Constructor).Parent;
        if (parent.Kind != HandleKind.TypeReference ||
            metadata.GetString(metadata.GetTypeReference((TypeReferenceHandle)parent).Name) != "DescriptionAttribute") continue;
        var blob = metadata.GetBlobReader(attr.Value);
        blob.ReadUInt16();
        keys.Add(blob.ReadSerializedString()!, $"{mvid:N}:{MetadataTokens.GetToken(handle):X8}");
        entries.WriteInt32(MetadataTokens.GetToken(handle));
    }
    var resource = metadata.GetManifestResource(metadata.ManifestResources.Single());
    Require(image.PEHeaders.TryGetDirectoryOffset(image.PEHeaders.CorHeader!.ResourcesDirectory, out var start),
        "missing fixture resource directory");
    var offset = start + (int)resource.Offset;
    var payload = BirCarrier.EncodeMetadata(entries, (ref MessagePack.MessagePackWriter writer, BlobBuilder rows) => {
        writer.WriteArrayHeader(2);
        writer.WriteArrayHeader(2);
        writer.Write(MetadataAttributes.DefaultV1FirDialect);
        writer.Write(Array.Empty<byte>());
        writer.Write(rows.ToArray());
    });
    var slot = bytes.AsSpan(offset, sizeof(int));
    Require(System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(slot) >= payload.Length + 1,
        "not enough space for the intrinsic fixture envelope");
    System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(slot, payload.Length + 1);
    bytes[offset + 4] = 0;
    payload.CopyTo(bytes, offset + 5);
    File.WriteAllBytes(library, bytes);
    void Bind(JsonNode? node)
    {
        if (node is JsonArray array) foreach (var item in array) Bind(item);
        if (node is not JsonObject obj) return;
        if (obj["declarationId"] is JsonValue id && keys.TryGetValue(id.ToString(), out var row)) obj["declarationId"] = row;
        foreach (var property in obj) Bind(property.Value);
    }
    Bind(input);
    File.WriteAllText(destination, input.ToJsonString());
    return;
}

if (args is ["--klib-function-roles", var rolesDll, var rolesKlib, var inheritedKlib])
{
    using var pe = new PEReader(File.OpenRead(rolesDll));
    var md = MetadataAttributes.ReadImage(pe);
    var attributes = new MetadataAttributes(md);
    // Read independently: a prior direct lookup would prime the slot cache.
    var importedSlots = new MetadataAttributes(md).ReadSlotTable();
    SlotMetadata? Slot(string name, int sequence)
    {
        // Inspect the MethodDef linked by FIR, not a .NET adapter with the public name.
        var link = attributes.ReadDeclarations().Parts.SelectMany(p => new FirCallableTypes(p.Message).Links())
            .Single(l => l.Types.Name == name);
        var method = (MethodDefinitionHandle)MetadataTokens.EntityHandle(link.Operand);
        var direct = attributes.FixtureSlot(md, method, sequence);
        var row = md.GetMethodDefinition(method).GetParameters().SingleOrDefault(h => md.GetParameter(h).SequenceNumber == sequence);
        var key = row.IsNil ? MetadataTokens.GetToken(method) : MetadataTokens.GetToken(row);
        Require(importedSlots.GetValueOrDefault(key)?.ContextCount == direct?.ContextCount,
            $"the reference binder and KLIB projector disagree on {name} slot {sequence}");
        return direct;
    }
    void CheckRows(SlotMetadata? facts, int contexts) =>
        Require(facts is { Exact: not null, ReceiverFunction: false } && facts.ContextCount == contexts,
            "the CLR slot lost its exact type or retained a redundant role");
    CheckRows(Slot("echoReceiver", 1), contexts: 0);
    CheckRows(Slot("echoReceiver", 0), contexts: 0);
    CheckRows(Slot("makeCtxFn", 0), contexts: 1);
    Require(Slot("makeSuspendCtxFn", 0) is { ContextCount: 1 },
        "the Task bridge return slot lost the logical Kotlin result's context count");
    CheckRows(attributes.Slot(md.FieldDefinitions.Single(field => md.GetString(md.GetFieldDefinition(field).Name) == "fieldReceiver")), contexts: 0);

    static PackageFragment[] Fragments(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        return archive.Entries.Where(entry => entry.FullName.EndsWith(".knm", StringComparison.Ordinal))
            .Select(entry => { using var stream = entry.Open(); return KlibFixture.Read(stream); })
            .ToArray();
    }
    var fragments = Fragments(rolesKlib);
    Check("applyPanel", f => f.ValueParameter.Single().Type, receiver: true, contexts: 0);
    Check("echoReceiver", f => f.ValueParameter.Single().Type, receiver: true, contexts: 0);
    Check("echoReceiver", f => f.ReturnType, receiver: true, contexts: 0);
    Check("makeCtxFn", f => f.ReturnType, receiver: true, contexts: 1);
    Check("makeSuspendCtxFn", f => f.ReturnType, receiver: false, contexts: 1);
    Check("evaluatePlain", f => f.ValueParameter.Single().Type, receiver: false, contexts: 1);
    Check("evaluateRecv", f => f.ValueParameter.Single().Type, receiver: true, contexts: 1);
    var inheritedFragment = Fragments(inheritedKlib).Single(f =>
        f.Class.Any(c => QualifiedName(f, c.FqName) == "mpp.app.InheritedReceiverDefault"));
    var receiver = Class(inheritedFragment, "mpp.app.InheritedReceiverDefault");
    var parent = receiver.Supertype.Single(t => t.HasClassName &&
        QualifiedName(inheritedFragment, t.ClassName) == "mpp.app.HiddenReceiverDefault");
    var inherited = Class(inheritedFragment, QualifiedName(inheritedFragment, parent.ClassName)).Function
        .Single(fn => String(inheritedFragment, fn.Name) == "bounceReceiver");
    CheckRoles(inheritedFragment, inherited.ValueParameter.Single().Type, receiver: true, contexts: 1,
        position: "InheritedReceiverDefault.bounceReceiver parameter");
    CheckRoles(inheritedFragment, inherited.ReturnType, receiver: true, contexts: 1,
        position: "InheritedReceiverDefault.bounceReceiver return");
    var (panelFragment, preset) = fragments
        .SelectMany(f => f.Class.Where(c => QualifiedName(f, c.FqName) == "roundtrip.receiverfunctions.PanelBuilder")
            .SelectMany(c => c.Property).Select(p => (Fragment: f, Property: p)))
        .Single(row => String(row.Fragment, row.Property.Name) == "preset");
    CheckRoles(panelFragment, preset.ReturnType, receiver: true, contexts: 0, position: "PanelBuilder.preset");
    Console.WriteLine("Function type roles roundtrip once at each checked Kotlin type position: OK");
    return;

    void Check(string name, Func<Function, DotKt.Klib.Metadata.Type> select, bool receiver, int contexts)
    {
        var (fragment, function) = fragments.Where(f => f.Package != null)
            .SelectMany(f => f.Package.Function.Select(fn => (Fragment: f, Function: fn)))
            .Single(row => String(row.Fragment, row.Function.Name) == name);
        CheckRoles(fragment, select(function), receiver, contexts, name);
    }

    static void CheckRoles(PackageFragment fragment, DotKt.Klib.Metadata.Type type, bool receiver, int contexts, string position)
    {
        var receivers = type.TypeAnnotation.Count(a => QualifiedName(fragment, a.Id) == "kotlin.ExtensionFunctionType");
        Require(receivers == (receiver ? 1 : 0), $"{position}: unexpected extension-receiver annotation count {receivers}");
        var contextRows = type.TypeAnnotation.Where(a => QualifiedName(fragment, a.Id) == "kotlin.ContextFunctionTypeParams").ToArray();
        Require(contextRows.Length == (contexts == 0 ? 0 : 1), $"{position}: unexpected context annotation count {contextRows.Length}");
        if (contexts == 0) return;
        var argument = contextRows[0].Argument.Single();
        Require(String(fragment, argument.NameId) == "count" && argument.Value.IntValue == contexts,
            $"{position}: wrong function context count");
    }
}

if (args.Length == 2 && args[0] == "--data-consumer-accessors")
{
    DataIdentityMetadataInspector.VerifyConsumerAccessors(args[1]);
    Console.WriteLine("generated copy defaults retain exact public/private getter access: OK");
    return;
}

if (args is ["--value-storage-identity", var storageDll])
{
    using var pe = new PEReader(File.OpenRead(storageDll));
    var md = MetadataAttributes.ReadImage(pe);
    var attributes = new MetadataAttributes(md);
    var owner = md.TypeDefinitions.Single(handle =>
        md.StringComparer.Equals(md.GetTypeDefinition(handle).Namespace, "roundtrip.valueclass")
        && md.StringComparer.Equals(md.GetTypeDefinition(handle).Name, "Token"));
    var storage = attributes.TypeFacts(owner)?.ValueStorage
        ?? throw new InvalidOperationException("Value-class TypeDef did not publish its underlying storage");
    Require(storage.Property == "raw" && storage.GetterToken != null, "unexpected source property or storage role");
    _ = attributes.SelectedValueField(owner, storage);
    var constrained = md.TypeDefinitions.Single(h =>
        md.StringComparer.Equals(md.GetTypeDefinition(h).Namespace, "roundtrip.valueclass") &&
        md.GetString(md.GetTypeDefinition(h).Name).StartsWith("ConstrainedToken`", StringComparison.Ordinal));
    var selected = attributes.SelectedValueField(constrained, attributes.TypeFacts(constrained)!.ValueStorage!);
    Require((md.GetFieldDefinition(selected).Attributes & FieldAttributes.FieldAccessMask) == FieldAttributes.Private &&
        attributes.Has(selected, "System.Runtime.CompilerServices.CompilerGeneratedAttribute", requireTrust: false) &&
        !attributes.Has(selected, CompilerCarrierCatalog.DotKtAbi),
        "Private value storage must preserve its FieldDef, not repeat the FIR property type");
    var decoy = md.GetTypeDefinition(owner).GetProperties().Single(handle =>
        md.StringComparer.Equals(md.GetPropertyDefinition(handle).Name, "computed"));
    var decoyGetter = md.GetPropertyDefinition(decoy).GetAccessors().Getter;
    try
    {
        _ = attributes.SelectedValueField(owner, storage with { GetterToken = MetadataTokens.GetToken(decoyGetter) });
        throw new InvalidOperationException("The reader accepted an unrelated getter from the same value class");
    }
    catch (InvalidDataException error) when (error.Message.Contains("does not belong to the underlying Kotlin property"))
    {
        Console.WriteLine("value-class storage rejected an unrelated getter on the same TypeDef");
    }
    return;
}

if (args.Length == 2 && args[0] == "--data-markers-only")
{
    DataIdentityMetadataInspector.VerifyMarkers(args[1], runtimeMode: true);
    Console.WriteLine("runtime source data markers and ordinary controls: OK");
    return;
}

if (args.Length == 3 && args[0] is "--data-identity" or "--native-data-identity")
{
    DataIdentityMetadataInspector.Verify(args[1], args[2], native: args[0] == "--native-data-identity");
    Console.WriteLine("source data identity and ordinary/native controls: OK");
    return;
}

if (args.Length == 2 && args[0] == "--dsl-marker-values")
{
    const string pkg = "roundtrip.annotationproperties.";
    using var archive = ZipFile.OpenRead(args[1]);
    var fragment = archive.Entries.Where(entry => entry.FullName.EndsWith(".knm", StringComparison.Ordinal))
        .Select(entry => { using var stream = entry.Open(); return KlibFixture.Read(stream); })
        .Single(f => f.Class.Any(c => QualifiedName(f, c.FqName) == pkg + "OuterLayout"));
    var sourceOnly = fragment.Class.Single(c => QualifiedName(fragment, c.FqName) == pkg + "SourceOnlyLayout");
    var retention = sourceOnly.ClassAnnotation.Single(a => QualifiedName(fragment, a.Id) == "kotlin.annotation.Retention");
    Require(String(fragment, retention.Argument.Single().Value.EnumValueId) == "SOURCE",
        "the next compiler would treat the SOURCE-retained marker as runtime-retained");
    foreach (var (type, expected) in new[] { ("OuterLayout", "outer"), ("InnerLayout", "inner") })
    {
        var scope = fragment.Class.Single(c => QualifiedName(fragment, c.FqName) == pkg + type);
        Require(!scope.ClassAnnotation.Any(a => a.Id == sourceOnly.FqName), $"SOURCE-retained marker leaked on {type}");
        var marker = scope.ClassAnnotation.Single(a => QualifiedName(fragment, a.Id) == pkg + "ScopeTags.LayoutScope");
        var label = marker.Argument.Single(a => String(fragment, a.NameId) == "label").Value.Annotation;
        Require(QualifiedName(fragment, label.Id) == pkg + "ImportedLabel" &&
            String(fragment, label.Argument.Single(a => String(fragment, a.NameId) == "value").Value.StringValue) == expected,
            $"nested marker argument was not preserved on {type}");
    }
    return;
}

if (args.Length == 5 && args[0] == "--declaration-annotations")
{
    DeclarationAnnotationInspector.Verify(args[1], args[2], args[3], args[4]);
    return;
}

if (args is ["--linked-reference-annotations", var linkedDll, var linkedKlib])
{
    DeclarationAnnotationInspector.VerifyLinkedReferences(linkedDll, linkedKlib);
    return;
}

if (args is ["--modified-annotation-constructor", var modifiedDll, var modifiedKlib])
{
    DeclarationAnnotationInspector.VerifyModifiedConstructor(modifiedDll, modifiedKlib);
    Console.WriteLine("Exact custom-modified attribute constructor roundtrip: OK");
    return;
}

if (args is ["--class-only-carriers", var implementation, var reference])
{
    VerifyClassOnlyCarriers(implementation);
    VerifyClassOnlyCarriers(reference);
    return;
}

static void VerifyClassOnlyCarriers(string assembly)
{
    using var pe = new PEReader(File.OpenRead(assembly));
    var metadata = MetadataAttributes.ReadImage(pe);
    var applications = new HashSet<TypeDefinitionHandle>();
    foreach (var handle in metadata.CustomAttributes)
    {
        var constructor = metadata.GetCustomAttribute(handle).Constructor;
        if (constructor.Kind == HandleKind.MethodDefinition)
            applications.Add(metadata.GetMethodDefinition((MethodDefinitionHandle)constructor).GetDeclaringType());
    }
    var compilerNamespace = "DotKt.Runtime.CompilerServices";
    var carriers = metadata.TypeDefinitions.Where(handle =>
        metadata.StringComparer.Equals(metadata.GetTypeDefinition(handle).Namespace, compilerNamespace)).ToArray();
    Require(carriers.Length != 0 && carriers.All(applications.Contains),
        "class-only assembly must contain only the compiler attributes that it applies");
    var attributes = new MetadataAttributes(metadata);
    Require(metadata.TypeDefinitions.All(handle => attributes.TypeFacts(handle)?.Role != KotlinTypeRole.FileFacade),
        "a class-only assembly must not have a type with the file-facade role");
    Console.WriteLine($"{assembly}: {carriers.Length} used compiler attribute definitions, no facade marker");
}

if (args.Length == 2 && args[0] is "--constructor-kinds" or "--native-constructor-kinds")
{
    VerifyConstructorKinds(args[1], native: args[0] == "--native-constructor-kinds");
    Console.WriteLine("exact source/native constructor kinds and annotation exception: OK");
    return;
}

if (args is ["--decode-metadata-lines"])
{
    while (Console.ReadLine() is { } line)
    {
        var fields = JsonSerializer.Deserialize<string[]>(line)!;
        var content = Convert.FromBase64String(fields[0]);
        var decoded = fields.Length == 3
            ? MemberMetadataCodec.Decode(content, bool.Parse(fields[2])
                ? MemberMetadataTarget.Constructor : MemberMetadataTarget.Method,
                int.Parse(fields[1], System.Globalization.CultureInfo.InvariantCulture)).Callable is { } callable
                ? IdentityForInspection(callable) : null
            : BirCarrier.DecodeMetadata(content);
        Console.WriteLine(decoded?.ToJsonString() ?? "null");
    }
    return;
}

if (args is ["--decode-member-carriers"])
{
    using var input = JsonDocument.Parse(Console.In.ReadToEnd());
    var output = new JsonArray();
    foreach (var request in input.RootElement.EnumerateArray())
    {
        var name = request[1].GetString()!;
        var arity = request[2].GetInt32();
        var constructor = name == ".ctor";
        var frame = request[3];
        var member = MemberMetadataCodec.Decode(request[0].GetBytesFromBase64(),
            constructor ? MemberMetadataTarget.Constructor : MemberMetadataTarget.Method, arity,
            new(arity, frame[0].GetInt32(), frame[1].GetInt32(), frame[2].GetBoolean()));
        var identity = member.Callable;
        var record = new JsonObject { ["flags"] = (int)member.Flags };
        if (member.Visibility is { } visibility) record["visibility"] = visibility;
        if (member.Link is { Role: MethodRole.Projection } projection)
            record["projection"] = $"{Guid.Empty:N}:{projection.Row():X8}";
        if (member.Link is { Role: MethodRole.Continuation or MethodRole.ConstraintEntry } generated)
            record["generatedFrom"] = new JsonObject {
                ["role"] = generated.Role.ToString(),
                ["source"] = $"{Guid.Empty:N}:{generated.Row():X8}",
            };
        if (member.Origin is { } origin)
        {
            // This inspects unlinked CIR, not a DLL with its FIR declaration index.
            // Report the operand; do not resolve a FIR name from a callable delta.
            var link = new JsonObject();
            if (origin.NameFrom is { } from) link["nameFrom"] = from.ToString();
            if (origin.Name is { } spelling) link["name"] = spelling;
            if (origin.SourceDeclaration is { } source) link["sourceDeclaration"] = source;
            record["origin"] = link;
        }
        if (member.Bounds is { } bounds) record["bounds"] = BoundRows(bounds);
        if (member.SuspendResult is MemberSuspendResult.SourceReturn && identity is { Projection: not FirProjection.None })
            record["sourceReturn"] = true;
        else if (member.SuspendResult?.Resolve(identity) is { } result)
            record["suspendResult"] = JsonNode.Parse(TypeNode.ToJson(result));
        if (member.Accessor is { } accessor)
        {
            var delta = new JsonObject();
            if (accessor.Name is { } sourceName) delta["name"] = sourceName;
            if (accessor.Kind is { } role) delta["kind"] = role;
            if (accessor.Association is { } association) delta["association"] = association;
            if (accessor.SourceAssociation is { } sourceAssociation) delta["sourceAssociation"] = sourceAssociation;
            if (accessor.EventAdderId is { } eventAdderId) delta["eventAdderId"] = eventAdderId;
            if (accessor.Inherited) delta["inherited"] = true;
            record["accessor"] = delta;
        }
        output.Add(record);
    }
    Console.WriteLine(output.ToJsonString());
    return;
}

static JsonObject IdentityForInspection(DeclarationIdentityMetadata identity)
{
    var result = new JsonObject { ["id"] = identity.Id };
    if (identity.DistinctName is { } name) result["name"] = name;
    if (identity.SignatureAllocated) result["signatureAllocation"] = true;
    if (identity.ConstructorPrimary is bool primary) result["constructorPrimary"] = primary;
    if (identity.Signature is { } signature)
        result["signature"] = new JsonObject {
            ["params"] = new JsonArray(signature.Parameters.Select(TypeJson).ToArray()),
            ["ret"] = TypeJson(signature.ReturnType),
        };
    if (identity.Reified is { } reified) result["reified"] = Indices(reified);
    if (identity.NullableWitness is { } witness) result["nullableWitness"] = Indices(witness);
    if (identity.ReflectedWitness is { } reflected) result["reflectedWitness"] = Indices(reflected);
    if (identity.NullableFrame is { } frame) result["nullableFrame"] = frame.ToJson();
    return result;

    static JsonArray Indices(int[] values) => new(values.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());
    static JsonNode? TypeJson(TypeNode node)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream)) TypeNode.WriteJson(writer, node);
        return JsonNode.Parse(stream.ToArray());
    }
}

if (args.Length == 1 && args[0] == "--decode-type-carriers")
{
    using var input = JsonDocument.Parse(Console.In.ReadToEnd());
    using var output = new Utf8JsonWriter(Console.OpenStandardOutput());
    output.WriteStartArray();
    foreach (var request in input.RootElement.EnumerateArray())
    {
        var value = TypeMetadataCodec.Decode(request[0].GetBytesFromBase64(), request[1].GetInt32());
        output.WriteStartObject();
        if (value.Representation is { } representation)
        {
            output.WritePropertyName("representation");
            TypeNode.WriteJson(output, representation);
        }
        if (value.Hierarchy?.NullableFrame is { } frame)
        {
            output.WritePropertyName("nullableFrame");
            frame.WriteJson(output);
        }
        if (value.Statics is { } statics)
        {
            output.WriteStartObject("statics");
            output.WriteString("owner", statics.Owner);
            output.WriteEndObject();
        }
        output.WriteEndObject();
    }
    output.WriteEndArray();
    output.Flush();
    return;
}

if (args is ["--decode-slot-carriers"])
{
    using var input = JsonDocument.Parse(Console.In.ReadToEnd());
    using var output = new Utf8JsonWriter(Console.OpenStandardOutput());
    var keys = input.RootElement.GetProperty("keys");
    var fir = new Dictionary<string, FirMethodTypes>();
    var fields = new Dictionary<string, TypeNode>();
    string Definition(int operand) => keys.GetProperty($"{Guid.Empty:N}:{operand:X8}").GetString()!;
    foreach (var module in input.RootElement.GetProperty("modules").EnumerateArray())
    {
        var fragment = MetadataAttributes.DecodeDeclarations([0, ..module.GetBytesFromBase64()]);
        foreach (var link in fragment.Links)
            fir.Add(Definition(link.Operand), link.Types);
        foreach (var (token, field) in fragment.Fields)
            if (field.Type != null) fields.Add(Definition(token), field.Type);
    }
    output.WriteStartArray();
    foreach (var request in input.RootElement.GetProperty("slots").EnumerateArray())
    {
        TypeNode Physical() => SlotMetadata.CliType(TypeNode.Parse(request[3].GetRawText()))!;
        var value = request[1].GetString() == "Field"
            ? MemberMetadataCodec.Decode(request[0].GetBytesFromBase64(),
                MemberMetadataTarget.Field, firProperty: request[2].GetString() is { } id
                    ? fields.GetValueOrDefault(id) : null, physicalField: Physical).FieldSlot ?? new SlotMetadata()
            : SlotMetadataCodec.Decode(request[0].GetBytesFromBase64(),
            Enum.Parse<SlotMetadataTarget>(request[1].GetString()!), occurrence =>
            {
                if (request[2].ValueKind == JsonValueKind.Null) throw new FormatException("missing slot's declaring signature");
                var method = request[2];
                var member = method[0].ValueKind == JsonValueKind.Null ? null :
                    MemberMetadataCodec.Decode(method[0].GetBytesFromBase64(),
                        MemberMetadataTarget.Method, method[1].GetInt32());
                var identity = member?.Callable;
                FirMethodTypes Source() => fir[method[4].GetString()!];
                if (identity is { Projection: not FirProjection.None })
                    identity = identity with { Signature = Source().Resolve(identity) };
                return occurrence.InFir ? occurrence.In(Source()) : occurrence.In(identity!.Signature!);
            }, Physical);
        output.WriteStartObject();
        WriteType("exact", value.Exact);
        WriteType("suspendFunction", value.SuspendFunction);
        WriteType("erased", value.Erased);
        output.WriteEndObject();

        void WriteType(string role, TypeNode? type)
        {
            if (type is null) return;
            output.WritePropertyName(role);
            TypeNode.WriteJson(output, type);
        }
    }
    output.WriteEndArray();
    output.Flush();
    return;
}

if (args is ["--decode-carrier", var carrierContent])
{
    using var json = DecodeCarrierContent(Convert.FromBase64String(carrierContent));
    Console.WriteLine(json.RootElement.GetRawText());
    return;
}

if (args.Length == 2 && args[0] == "--external-awaiters")
{
    ExternalAwaitMetadataInspector.Verify(args[1]);
    Console.WriteLine("external awaiters preserve suspend/result frames without inventing ConfigureAwait: OK");
    return;
}

if (args.Length == 6 && args[0] == "--representation-types")
{
    RepresentationTypeMetadataInspector.Verify(args[1], args[2], args[3], args[4], args[5]);
    Console.WriteLine("representation source associations in reference/runtime PE, projected KLIB and consumer BIR: OK");
    return;
}

if (args.Length == 5 && args[0] == "--unsigned-array-identities")
{
    VerifyUnsignedArrayIdentities(args[1], args[2], args[3], args[4]);
    Console.WriteLine("unsigned array source identities, selected calls and carrier members: OK");
    return;
}

if (args.Length == 4 && args[0] == "--number-representation")
{
    NumberMetadataInspector.Verify(args[1], args[2], args[3]);
    Console.WriteLine("Number reference bindings, physical slots and source KLIB bounds: OK");
    return;
}

if (args.Length == 2 && args[0] == "--projected-array-attributes")
{
    ProjectedArrayAttributeInspector.Verify(args[1]);
    Console.WriteLine("native attribute array declarations/blobs and open Kotlin array slots: OK");
    return;
}

if ((args.Length == 3 || args.Length == 4 && args[3] == "--with-joined-return")
    && args[0] == "--projected-collection-returns")
{
    ProjectedCollectionReturnInspector.Verify(args[1], args[2], withJoinedReturn: args.Length == 4);
    Console.WriteLine("opaque collection slots, exact native declarations and source KLIB projection: OK");
    if (args.Length == 4) Console.WriteLine("joined return exact source and carrier associations: OK");
    return;
}

if (args.Length == 6 && args[0] == "--imported-enum-literals")
{
    ImportedEnumLiteralInspector.Verify(args[1], args[2], args[3], args[4], args[5]);
    Console.WriteLine("native enum literal PE / KLIB / Kotlin BIR / physical CIR / consumer Param constants: OK");
    return;
}

if (args is ["--foreign-carrier", var foreignDll])
{
    using var foreign = new PEReader(File.OpenRead(foreignDll));
    var fm = MetadataAttributes.ReadImage(foreign);
    var edge = fm.TypeDefinitions.SelectMany(t => fm.GetTypeDefinition(t).GetInterfaceImplementations()).Single();
    Require(new MetadataAttributes(fm).CarrierPayloads(edge, TypeMetadataCodec.AttributeName).Count == 0,
        "foreign attribute mistaken for a local compiler carrier");
    return;
}

if (args.Length is 3 or 4 && args[0] == "--overload-priority")
{
    OverloadPriorityInspector.Verify(args[1], args[2]);
    if (args.Length == 4) OverloadPriorityInspector.VerifyReference(args[3]);
    Console.WriteLine("source function priority in PE and KLIB: OK");
    return;
}

if (args.Length == 3 && args[0] == "--charsequence-supertypes")
{
    CharSequenceSupertypeInspector.Verify(args[1], args[2]);
    Console.WriteLine("Kotlin supertype classifier identities in saved PE and KLIB: OK");
    return;
}

if (args.Length == 3 && args[0] == "--type-declaration-visibility")
{
    TypeVisibilityMetadataInspector.Verify(args[1], args[2]);
    Console.WriteLine("source-internal KLIB types and public inline CLR ABI: OK");
    return;
}

if (args.Length == 3 && args[0] == "--callable-declaration-visibility")
{
    CallableVisibilityMetadataInspector.Verify(args[1], args[2]);
    Console.WriteLine("source-internal callable KLIB declarations and public inline CLR ABI: OK");
    return;
}

if (args is ["--native-callable-access", var nativeAccessImpl, var nativeAccessRef, var nativeAccessKlib])
{
    CallableVisibilityMetadataInspector.VerifyNativeAccess(nativeAccessImpl, nativeAccessRef, nativeAccessKlib);
    Console.WriteLine("Callable visibility metadata contains only CLR deltas: OK");
    return;
}

if (args.Length == 3 && args[0] == "--reference-callable-visibility")
{
    CallableVisibilityMetadataInspector.VerifyReference(args[1], args[2]);
    Console.WriteLine("body-stripped callable signatures, constraints, visibility and inline metadata: OK");
    return;
}

if (args.Length == 4 && args[0] == "--referenced-override-accessibility")
{
    CallableVisibilityMetadataInspector.VerifyReferencedOverride(args[1], args[2], args[3]);
    Console.WriteLine("source-internal override of exact referenced public CLR slot: OK");
    return;
}

if (args.Length == 2 && args[0] == "--inherited-callable-visibility")
{
    CallableVisibilityMetadataInspector.VerifyInherited(args[1]);
    Console.WriteLine("inherited callable declaration visibility and hidden interface slots: OK");
    return;
}

if (args.Length is 3 or 4 && args[0] == "--typealias-declarations")
{
    TypeAliasMetadataInspector.Verify(args[1], args[2], args.Length == 4 ? args[3] : null);
    Console.WriteLine("assembly typealias carriers and standard KLIB declarations: OK");
    return;
}

if (args.Length == 2 && args[0] == "--klib-nonnull-bounds")
{
    VerifyNonNullBounds(args[1]);
    Console.WriteLine("KLIB non-null and nullable top bounds: OK");
    return;
}

if (args.Length == 2 && args[0] == "--nested-type-carriers")
{
    VerifyNestedTypeCarriers(args[1]);
    Console.WriteLine("reexported nested source types: OK");
    return;
}

if (args.Length == 3 && args[0] == "--throwable-source-identity")
{
    VerifyThrowableSourceIdentity(args[1], args[2]);
    Console.WriteLine("Kotlin alias source identity and exact CLR exception signature: OK");
    return;
}

if (args.Length == 3 && args[0] == "--continuation-source-supertypes")
{
    VerifyContinuationSourceSupertypes(args[1], args[2]);
    Console.WriteLine("Continuation source inheritance, member types and bounds: OK");
    return;
}

if (args.Length == 3 && args[0] == "--suspend-inline-declarations")
{
    VerifySourceSlotBindings(args[1]);
    VerifySuspendInlineDeclarations(args[1], args[2]);
    Console.WriteLine("suspend inline source carrier and KLIB declaration flags: OK");
    return;
}

if (args.Length >= 4 && args[0] == "--volatile-consumer")
{
    foreach (var method in args.Skip(3)) VerifyVolatileMethod(args[1], args[2], method);
    Console.WriteLine("volatile field access IL: OK");
    return;
}

if (args.Length == 2 && args[0] == "--klib-explicit-field-slots")
{
    VerifyExplicitFieldSlots(args[1]);
    Console.WriteLine("KLIB visible fields and hidden interface slots: OK");
    return;
}

if (args.Length == 2 && args[0] == "--klib-inner-source-parameters")
{
    VerifyInnerSourceParameters(args[1]);
    Console.WriteLine("KLIB inner source parameter metadata: OK");
    return;
}

if (args.Length == 2 && args[0] == "--klib-completed-native-accessors")
{
    VerifyCompletedNativeAccessors(args[1]);
    Console.WriteLine("KLIB concrete accessors retain their Kotlin modality and selected CLR slots: OK");
    return;
}

if (args.Length == 4 && args[0] == "--klib-class-properties")
{
    VerifyKlibClassProperties(args[1], args[2], args[3].Split(',', StringSplitOptions.RemoveEmptyEntries));
    Console.WriteLine("KLIB class property surface: OK");
    return;
}

if (args is ["--klib-event-properties", var eventDll, var eventKlib, var eventOwner, var eventProperties])
{
    VerifyKlibEventProperties(eventDll, eventKlib, eventOwner, eventProperties.Split(','));
    Console.WriteLine("KLIB event property surface and accessor selections: OK");
    return;
}

if (args.Length == 6 && args[0] == "--klib-inherited-event")
{
    VerifyKlibInheritedEvent(args[1], args[2], args[3], args[4], args[5]);
    Console.WriteLine("KLIB inherited event retains the selected declaring Event row: OK");
    return;
}

if (args.Length == 4 && args[0] == "--klib-class-functions")
{
    VerifyKlibClassFunctions(args[1], args[2], args[3].Split(',', StringSplitOptions.RemoveEmptyEntries));
    Console.WriteLine("KLIB class function surface: OK");
    return;
}

if (args.Length == 4 && args[0] == "--klib-class-supertypes")
{
    VerifyKlibClassSupertypes(args[1], args[2], args[3].Split(',', StringSplitOptions.RemoveEmptyEntries));
    Console.WriteLine("KLIB class supertype surface: OK");
    return;
}

if (args is ["--closed-kotlin-slots", var closedSlotKlib])
{
    using var archive = ZipFile.OpenRead(closedSlotKlib);
    var (fragment, declaration) = archive.Entries.Where(e => e.FullName.EndsWith(".knm", StringComparison.Ordinal))
        .Select(e => { using var stream = e.Open(); return KlibFixture.Read(stream); })
        .SelectMany(f => f.Class.Select(c => (Fragment: f, Class: c)))
        .Single(row => QualifiedName(row.Fragment, row.Class.FqName) == "slotcontract.foreign.Explicit");
    Require(declaration.TypeParameter.Count == 0, "explicit implementation must not declare the interface's type variable");
    var bounce = declaration.Function.Single(f => String(fragment, f.Name) == "bounce");
    var callback = declaration.Property.Single(p => String(fragment, p.Name) == "callback");
    foreach (var slot in new[] { bounce.ValueParameter.Single().Type, bounce.ReturnType, callback.ReturnType })
    {
        var continuation = slot.Argument.FirstOrDefault()?.Type;
        Require(slot.HasClassName && QualifiedName(fragment, slot.ClassName) == "kotlin.Function1" &&
            continuation is { HasClassName: true } && QualifiedName(fragment, continuation.ClassName) == "kotlin.coroutines.Continuation" &&
            continuation.Argument.Count == 1 && IsString(continuation.Argument[0].Type),
            "hidden explicit slot must carry the closed suspend callback type, not an unbound interface variable");
    }
    var echo = declaration.Function.Single(f => String(fragment, f.Name) == "echo");
    Require(IsString(echo.ValueParameter.Single().Type) && IsString(echo.ReturnType), "explicit echo did not preserve the closed type");
    Console.WriteLine("Inherited Kotlin slots are closed in the selected interface frame: OK");
    return;

    bool IsString(DotKt.Klib.Metadata.Type type) => type is { HasClassName: true } &&
        QualifiedName(fragment, type.ClassName) == "kotlin.String";
}

if (args.Length == 6 && args[0] == "--klib-class-function-nullability")
{
    VerifyKlibClassFunctionNullability(
        args[1], args[2], args[3], bool.Parse(args[4]), bool.Parse(args[5]));
    Console.WriteLine("KLIB class function nullability: OK");
    return;
}

if (args is ["--klib-interface-nrt", var nrtKlib])
{
    using var archive = ZipFile.OpenRead(nrtKlib);
    var classes = archive.Entries.Where(e => e.FullName.EndsWith(".knm", StringComparison.Ordinal))
        .Select(e => { using var stream = e.Open(); return KlibFixture.Read(stream); })
        .SelectMany(f => f.Class.Select(c => (Fragment: f, Class: c)))
        .ToDictionary(row => QualifiedName(row.Fragment, row.Class.FqName), StringComparer.Ordinal);
    foreach (var (owner, method, index) in new[] {
        ("ValueReader", "Read", 0), ("KeyedLeaf", "Key", 1), ("TagAttribute", "Tag", 0),
    })
    {
        var (fragment, declaration) = classes["NrtOverrides." + owner];
        var parameter = declaration.Function.Single(f => String(fragment, f.Name) == method).ValueParameter[index].Type;
        Require(!parameter.Nullable && parameter.FlexibleUpperBound is null,
            $"{owner}.{method} must keep its rigid parameter");
    }

    var (legacyFragment, legacy) = classes["NrtOverrides.LegacyComparer"];
    var legacyCompare = legacy.Function.Single(f => String(legacyFragment, f.Name) == "Compare" &&
        QualifiedName(legacyFragment, f.ValueParameter[0].Type.ClassName) == "kotlin.Any");
    Require(legacyCompare.ValueParameter.All(p => !p.Type.Nullable && p.Type.FlexibleUpperBound is null),
        "the elided non-generic collection interface must not weaken its CLR implementation");

    var (mixedFragment, mixed) = classes["NrtOverrides.MixedInterfaceWrapper"];
    var reads = mixed.Function.Where(f => String(mixedFragment, f.Name) == "Read")
        .Select(f => f.ValueParameter.Single().Type).ToArray();
    var stringArrays = reads.Where(type => QualifiedName(mixedFragment, type.Argument.Single().Type.ClassName) == "kotlin.String")
        .ToArray();
    Require(stringArrays.Length == 2 && stringArrays.Count(type => type.Nullable) == 1 &&
        stringArrays.All(type => type.FlexibleUpperBound is null), "the explicit and separate String[] slots must not be flexed");
    Require(reads.Length == 3 && reads.Count(type => type.FlexibleUpperBound is not null) == 1,
        "only the implicit array slot should be flexed");
    var (bodyFragment, body) = classes["NrtOverrides.UnrelatedDescription"];
    var bodyParameter = body.Function.Single(f => String(bodyFragment, f.Name) == "Describe").ValueParameter[0].Type;
    Require(bodyParameter.Nullable && bodyParameter.FlexibleUpperBound is null,
        "introducing an interface must not weaken the unrelated base declaration");
    foreach (var (owner, method, iface) in new[] {
        ("JoinsDescription", "Describe", "IDescription"), ("JoinsLookup", "Lookup", "IInheritedLookup"),
        ("JoinsGenericLookup", "Search", "IInheritedGenericLookup`1"),
        ("JoinsConflictingNestedLookup", "Find", "INestedLookup`1"),
        ("JoinsIndexLookup", "get", "IIndexLookup"), ("JoinsIndexLookup", "set", "IIndexLookup"),
    })
    {
        var (fragment, declaration) = classes["NrtOverrides." + owner];
        var completion = declaration.Function.Single(f => String(fragment, f.Name) == method);
        var deprecated = completion.FunctionAnnotation.Single(a => QualifiedName(fragment, a.Id) == "kotlin.Deprecated");
        var external = completion.FunctionAnnotation.Single(a => QualifiedName(fragment, a.Id) == "kotlin.clr.ClrExternal");
        var target = TypeNode.Parse(String(fragment, external.Argument.Single(a => String(fragment, a.NameId) == "memberOwner").Value.StringValue));
        Require(deprecated.Argument.Any(a => String(fragment, a.NameId) == "level" && String(fragment, a.Value.EnumValueId) == "HIDDEN") &&
            target is TypeNode.Fqn { Assembly: "InteropProducerNrt" } selected && selected.Name == "NrtOverrides." + iface &&
            (owner != "JoinsGenericLookup" || selected.Args is [TypeNode.Fqn { Name: "System.String" }]),
            $"{owner} must publish only a hidden completion bound to its selected applied interface");
        if (owner == "JoinsIndexLookup")
        {
            var memberName = external.Argument.Single(a => String(fragment, a.NameId) == "memberName");
            Require((completion.Flags & (1 << 8)) != 0 &&
                String(fragment, memberName.Value.StringValue) == method + "_Item",
                $"{method} must remain an operator bound to the selected CLR accessor");
        }
        else if (owner == "JoinsConflictingNestedLookup")
        {
            var arguments = completion.ValueParameter.Single().Type.Argument;
            Require(arguments.Count == 3 && !arguments[0].Type.Nullable &&
                !arguments[0].Type.Argument.Single().Type.Nullable &&
                !arguments[1].Type.Nullable && arguments[2].Type.Nullable &&
                arguments.All(a => a.Type.FlexibleUpperBound is null),
                "substitution must not consume the declaring parameter's NRT bytes on added generic nodes");
            Require(target is TypeNode.Fqn
                { Args: [TypeNode.Fqn { Name: "NrtOverrides.Invariant`1", Args: [TypeNode.Fqn { Name: "System.String" }] }] },
                "the completion must retain the nested constructed interface owner");
        }
    }
    var (hiddenFragment, hidden) = classes["NrtOverrides.JoinsHiddenDescription"];
    var hiddenOwners = hidden.Function.Where(f => String(hiddenFragment, f.Name) == "Describe").Select(f =>
    {
        Require(f.FunctionAnnotation.Any(a => QualifiedName(hiddenFragment, a.Id) == "kotlin.Deprecated" &&
            a.Argument.Any(a => String(hiddenFragment, a.NameId) == "level" &&
                String(hiddenFragment, a.Value.EnumValueId) == "HIDDEN")), "a competing default must not leak onto the class");
        var binding = f.FunctionAnnotation.Single(a => QualifiedName(hiddenFragment, a.Id) == "kotlin.clr.ClrExternal");
        return ((TypeNode.Fqn)TypeNode.Parse(String(hiddenFragment,
            binding.Argument.Single(a => String(hiddenFragment, a.NameId) == "memberOwner").Value.StringValue))).Name;
    }).Order(StringComparer.Ordinal).ToArray();
    Require(hiddenOwners is ["NrtOverrides.IAlternateDescription", "NrtOverrides.IDescription"],
        "matching Kotlin signatures must keep both exact selected interface slots");
    foreach (var (owner, method) in new[] {
        ("JoinsCompatibleDescription", "Describe"), ("JoinsReconciledDescription", "Describe"),
        ("JoinsCompatibleNestedLookup", "Find"), ("JoinsAbstractDescription", "Describe"), ("JoinsAmbiguousLookup", "Search"),
    })
    {
        var (fragment, declaration) = classes["NrtOverrides." + owner];
        Require(declaration.Function.All(f => String(fragment, f.Name) != method),
            $"{owner} must not acquire a completion without a unique concrete body and a conflicting projected parameter");
    }
    Console.WriteLine("KLIB reconciles only eligible CLR slots and reference occurrences: OK");
    return;
}

if (args is ["--native-final-reimplementation", var nrtConsumer])
{
    using var pe = new PEReader(File.OpenRead(nrtConsumer));
    var md = pe.GetMetadataReader();
    foreach (var (implementationType, interfaceName, final) in new (string, string?, bool?)[]
    {
        ("ReimplementJoinedLookup", "IInheritedLookup", false),
        ("FinalReimplementedLookup", "IInheritedLookup", true),
        ("NullableReimplementedLookup`2", "ILookupWithContext`1", false),
        ("OverrideReimplementedLookup", null, null),
    })
    {
        var type = md.GetTypeDefinition(md.TypeDefinitions.Single(h =>
            md.StringComparer.Equals(md.GetTypeDefinition(h).Name, implementationType)));
        var bodyHandle = type.GetMethods().Single(h => md.StringComparer.Equals(md.GetMethodDefinition(h).Name, "Lookup"));
        var flags = md.GetMethodDefinition(bodyHandle).Attributes;
        Require(flags.HasFlag(MethodAttributes.Virtual) && flags.HasFlag(MethodAttributes.NewSlot) == (interfaceName != null) &&
            (final == null || flags.HasFlag(MethodAttributes.Final) == final), $"{implementationType}.Lookup has incorrect slot flags: {flags}");
        var implementations = type.GetMethodImplementations().Select(md.GetMethodImplementation)
            .Where(row => row.MethodBody == bodyHandle).ToArray();
        Require(implementations.Length == (interfaceName == null ? 0 : 1),
            $"{implementationType}.Lookup must not override a class MethodDef explicitly");
        if (interfaceName == null) continue;
        var member = md.GetMemberReference((MemberReferenceHandle)implementations.Single().MethodDeclaration);
        var owner = member.Parent;
        if (owner.Kind == HandleKind.TypeSpecification)
        {
            var applied = md.GetBlobReader(md.GetTypeSpecification((TypeSpecificationHandle)owner).Signature);
            Require(applied.ReadSignatureTypeCode() == SignatureTypeCode.GenericTypeInstance &&
                applied.ReadSignatureTypeCode() == SignatureTypeCode.TypeHandle, "expected the selected constructed interface");
            owner = applied.ReadTypeHandle();
            Require(applied.ReadCompressedInteger() == 1 && applied.ReadSignatureTypeCode() == SignatureTypeCode.GenericTypeParameter &&
                applied.ReadCompressedInteger() == 1 && applied.RemainingBytes == 0, "the MethodImpl must use the nullable companion slot");
        }
        else Require(implementationType != "NullableReimplementedLookup`2", "the selected nullable interface owner must be constructed");
        var face = md.GetTypeReference((TypeReferenceHandle)owner);
        var scope = md.GetAssemblyReference((AssemblyReferenceHandle)face.ResolutionScope);
        var signature = md.GetBlobReader(member.Signature);
        Require(md.StringComparer.Equals(scope.Name, "InteropProducerNrt") &&
            md.StringComparer.Equals(face.Namespace, "NrtOverrides") && md.StringComparer.Equals(face.Name, interfaceName) &&
            md.StringComparer.Equals(member.Name, "Lookup") && signature.ReadSignatureHeader() is { IsInstance: true, IsGeneric: false } &&
            signature.ReadCompressedInteger() == 1 && signature.ReadSignatureTypeCode() == SignatureTypeCode.String &&
            signature.ReadSignatureTypeCode() == SignatureTypeCode.String && signature.RemainingBytes == 0,
            $"{implementationType}.Lookup must implement the exact selected interface MethodDef");
    }
    Console.WriteLine("Native final class reimplementation flags and MethodImpls: OK");
    return;
}

if (args.Length == 4 && args[0] == "--klib-package-properties")
{
    VerifyKlibPackageProperties(args[1], args[2], args[3].Split(',', StringSplitOptions.RemoveEmptyEntries));
    Console.WriteLine("KLIB package property surface: OK");
    return;
}

if (args.Length == 4 && args[0] == "--klib-package-nullable-method-bound")
{
    VerifyKlibPackageNullableMethodBound(args[1], args[2], args[3]);
    Console.WriteLine("KLIB package nullable method bound: OK");
    return;
}

if (args.Length == 4 && args[0] == "--klib-class-declared-override-nullable-method-bound")
{
    VerifyKlibClassDeclaredOverrideNullableMethodBound(args[1], args[2], args[3]);
    Console.WriteLine("KLIB class declared-override nullable method bound: OK");
    return;
}

if (args.Length == 5 && args[0] == "--klib-csharp-extension-shape")
{
    VerifyKlibCSharpExtensionShape(args[1], args[2], args[3], args[4]);
    Console.WriteLine("KLIB C# extension/static surface: OK");
    return;
}

if (args.Length == 5 && args[0] == "--klib-flags-enum")
{
    VerifyKlibFlagsEnum(args[1], args[2]);
    VerifyFlagsIrBoundary(args[3], args[4]);
    Console.WriteLine("KLIB CLR [Flags] surface + BIR/CIR boundary: OK");
    return;
}

if (args.Length == 3 && args[0] == "--klib-no-flags-enum")
{
    VerifyKlibNoFlagsEnum(args[1], args[2]);
    Console.WriteLine("KLIB same-FQN lookalike has no CLR [Flags] surface: OK");
    return;
}

if (args.Length == 3 && args[0] == "--default-witness-contract")
{
    VerifyDefaultWitnessContract(args[1], args[2]);
    Console.WriteLine("published reified positions and private default evidence: OK");
    return;
}

if (args.Length == 4 && args[0] == "--reified-witness-contract")
{
    VerifyReifiedWitnessContract(args[1], args[2], args[3]);
    Console.WriteLine("semantic reified and nullable-witness ABI are independent: OK");
    return;
}

if (args is ["--source-variance", var varianceImpl, var varianceRef, var varianceKlib])
{
    VerifySourceVariance(varianceImpl, varianceRef, varianceKlib);
    Console.WriteLine("Kotlin variance metadata contains only CLR deltas: OK");
    return;
}

if (args.Length != 7)
    throw new ArgumentException(
        "usage:\n" +
        "  CompanionMetadataInspector <producer.dll> <producer.klib> <companion.bir.json> <companion.cir.json> <ownership.bir.json> <ownership.cir.json> <consumer.dll>\n" +
        "  CompanionMetadataInspector --volatile-consumer <consumer.dll> <type> <method>...\n" +
        "  CompanionMetadataInspector --klib-inner-source-parameters <file.klib>\n" +
        "  CompanionMetadataInspector --klib-class-properties <file.klib> <class> <property[,property...]>\n" +
        "  CompanionMetadataInspector --klib-event-properties <file.dll> <file.klib> <class> <property[,property...]>\n" +
        "  CompanionMetadataInspector --klib-inherited-event <file.klib> <class> <property> <declaring.dll> <declaring-class>\n" +
        "  CompanionMetadataInspector --klib-completed-native-accessors <file.klib>\n" +
        "  CompanionMetadataInspector --continuation-source-supertypes <producer.dll> <producer.klib>\n" +
        "  CompanionMetadataInspector --suspend-inline-declarations <producer.dll> <producer.klib>\n" +
        "  CompanionMetadataInspector --klib-class-functions <file.klib> <class> <function[,function...]>\n" +
        "  CompanionMetadataInspector --klib-class-supertypes <file.klib> <class> <supertype[,supertype...]>\n" +
        "  CompanionMetadataInspector --klib-class-function-nullability <file.klib> <class> <function> <return-nullable> <parameter-nullable>\n" +
        "  CompanionMetadataInspector --klib-interface-nrt <file.klib>\n" +
        "  CompanionMetadataInspector --native-final-reimplementation <file.dll>\n" +
        "  CompanionMetadataInspector --klib-package-properties <file.klib> <package> <property[,property...]>\n" +
        "  CompanionMetadataInspector --klib-package-nullable-method-bound <file.klib> <package> <function>\n" +
        "  CompanionMetadataInspector --klib-class-declared-override-nullable-method-bound <file.klib> <class> <function>\n" +
        "  CompanionMetadataInspector --klib-csharp-extension-shape <file.klib> <package> <class> <function>\n" +
        "  CompanionMetadataInspector --klib-flags-enum <file.klib> <class> <file.bir.json> <file.cir.json>\n" +
        "  CompanionMetadataInspector --imported-enum-literals <producer.dll> <file.klib> <file.bir.json> <file.cir.json> <consumer.dll>\n" +
        "  CompanionMetadataInspector --klib-no-flags-enum <file.klib> <class>\n" +
        "  CompanionMetadataInspector --reified-witness-contract <producer.dll> <producer.klib> <package>\n" +
        "  CompanionMetadataInspector --default-witness-contract <producer.dll> <consumer.dll>");

VerifyLayerBoundary(args[2], args[3]);
VerifyOwnershipLayerBoundary(args[4], args[5]);
VerifyDll(args[0]);
VerifyOwnershipDll(args[0]);
VerifyCovariantPropertyBridge(args[0]);
VerifyExtensionMemberDeltas(args[0]);
VerifyReverseEnumeratorBridge(args[0]);
VerifyUnsafeAccessorDll(args[6], args[0]);
VerifyKlib(args[1]);
Console.WriteLine("companion + nested ownership semantic BIR / physical CIR / DLL / KLIB linkage: OK");

static void VerifySourceVariance(string implementation, string reference, string klib)
{
    const string package = "roundtrip.mapvariance";
    var declarations = new[] {
        ("CovariantSource", "T", 0, GenericParameterAttributes.Covariant, TypeParameter.Types.Variance.Out),
        ("ContravariantSink", "T", 0, GenericParameterAttributes.Contravariant, TypeParameter.Types.Variance.In),
        ("MixedProjectedMap", "V", 1, GenericParameterAttributes.None, TypeParameter.Types.Variance.Out),
        ("MixedProjectedMap", "T", 2, GenericParameterAttributes.Contravariant, TypeParameter.Types.Variance.In),
        ("CovariantTextMap", "V", 0, GenericParameterAttributes.None, TypeParameter.Types.Variance.Out),
        ("FramedSource", "T", 0, GenericParameterAttributes.Covariant, TypeParameter.Types.Variance.Out),
    };
    foreach (var path in new[] { implementation, reference })
    {
        using var pe = new PEReader(File.OpenRead(path));
        var md = MetadataAttributes.ReadImage(pe);
        var facts = new MetadataAttributes(md);
        foreach (var (name, parameter, id, flags, variance) in declarations)
        {
            var owner = md.TypeDefinitions.Single(handle => {
                var type = md.GetTypeDefinition(handle);
                return md.StringComparer.Equals(type.Namespace, package) &&
                    md.GetString(type.Name).StartsWith(name + "`", StringComparison.Ordinal);
            });
            var gp = md.GetTypeDefinition(owner).GetGenericParameters().Select(md.GetGenericParameter)
                .Single(value => md.StringComparer.Equals(value.Name, parameter));
            Require((gp.Attributes & GenericParameterAttributes.VarianceMask) == flags,
                $"{path}: {name}.{parameter} changed CLR variance");
            var type = facts.PhysicalTypeFacts(owner);
            var joined = facts.TypeFacts(owner);
            Require(joined?.Role == KotlinTypeRole.Authored &&
                joined.Hierarchy?.Variances?.GetValueOrDefault(id) == (variance == TypeParameter.Types.Variance.Out ? "out" : "in"),
                $"{path}: lost FIR variance for {name}.{parameter}");
            Require(type?.Hierarchy?.Variances == null, $"{path}: duplicate variance for {name}.{parameter}");
            if (name is "CovariantSource" or "ContravariantSink")
                Require(type?.Hierarchy == null, $"{path}: {name} retained redundant hierarchy");
            if (name == "FramedSource")
            {
                Require(type?.Hierarchy?.NullableFrame != null &&
                    md.GetTypeDefinition(owner).GetGenericParameters().Count > 1 &&
                    gp.GetCustomAttributes().Select(md.GetCustomAttribute)
                        .Count(attribute => AttributeName(md, attribute) == package + ".VarianceSlot") == 1,
                    $"{path}: source frame or actual generic-parameter attribute is missing");
            }
        }
    }

    using var archive = ZipFile.OpenRead(klib);
    var fragment = archive.Entries.Where(entry => entry.FullName.EndsWith(".knm", StringComparison.Ordinal))
        .Select(entry => { using var stream = entry.Open(); return KlibFixture.Read(stream); })
        .Single(value => value.FqName == package);
    foreach (var (name, parameter, id, _, variance) in declarations)
    {
        var source = Class(fragment, package + "." + name).TypeParameter.Single(value => value.Id == id);
        Require(String(fragment, source.Name) == parameter && source.Variance == variance,
            $"KLIB lost source variance for {name}.{parameter}");
        if (name == "FramedSource")
        {
            var annotation = source.TypeParameterAnnotation.Single();
            Require(QualifiedName(fragment, annotation.Id) == package + ".VarianceSlot" &&
                annotation.Argument.Single().Value.IntValue == 7, "KLIB lost the framed generic-parameter annotation");
        }
    }
}

static void VerifyDefaultWitnessContract(string producerPath, string consumerPath)
{
    static void Check(string path, string facade, Dictionary<string, string[]> expected, params string[] projected)
    {
        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        var md = MetadataAttributes.ReadImage(pe);
        var type = md.TypeDefinitions.Single(handle => DefinitionName(md, handle) == facade);
        var metadata = new MetadataAttributes(md);
        var methods = md.GetTypeDefinition(type).GetMethods();
        foreach (var (name, parameters) in expected)
        {
            var handle = methods.Single(candidate => md.StringComparer.Equals(md.GetMethodDefinition(candidate).Name, name));
            if (projected.Contains(name))
            {
                CheckParameters(handle, name, parameters[..^1]);
                handle = methods.Single(candidate => metadata.DeclarationIdentity(candidate)?.DistinctName == name);
            }
            CheckParameters(handle, name, parameters);
        }

        void CheckParameters(MethodDefinitionHandle handle, string name, string[] parameters)
        {
            var actual = md.GetMethodDefinition(handle).GetParameters()
                .Select(parameter => md.GetParameter(parameter))
                .Where(parameter => parameter.SequenceNumber > 0)
                .OrderBy(parameter => parameter.SequenceNumber)
                .Select(parameter => md.GetString(parameter.Name)).ToArray();
            Require(actual.SequenceEqual(parameters),
                $"{facade}.{name} parameter contract [{string.Join(", ", actual)}] != [{string.Join(", ", parameters)}]");
        }
    }
    Check(producerPath, "roundtrip.defaultwitness.DefaultWitnessDemandKt", new()
    {
        ["matchesDefault"] = new[] { "item", "block", "dotkt$nullableWitness$0" },
        ["ordinaryDefault"] = new[] { "item", "block", "dotkt$nullableWitness$0" },
        ["nullDefault"] = new[] { "block", "dotkt$nullableWitness$0" },
    }, "ordinaryDefault", "nullDefault");
    Check(consumerPath, "roundtriptests.defaultwitness.DefaultWitnessDemandTestsKt", new()
    {
        ["ordinaryForward"] = new[] { "item", "dotkt$nullableWitness$0" },
        ["transitiveForward"] = new[] { "item", "dotkt$nullableWitness$0" },
        ["secondForward"] = new[] { "item", "dotkt$nullableWitness$1" },
        ["explicitForward"] = new[] { "item", "dotkt$nullableWitness$0" },
        ["nullForward"] = new[] { "dotkt$nullableWitness$0" },
        ["inlineMixedForward"] = new[] { "dotkt$nullableWitness$0" },
        ["inlineExplicitForward"] = new[] { "dotkt$nullableWitness$0" },
        ["inlineExtensionForward"] = new[] { "item", "dotkt$nullableWitness$0" },
        ["inlineLiftedForward"] = new[] { "dotkt$nullableWitness$0" },
        ["localInlineForward"] = new[] { "dotkt$nullableWitness$0" },
    });
}

static void VerifyReifiedWitnessContract(string dllPath, string klibPath, string packageName)
{
    using (var stream = File.OpenRead(dllPath))
    using (var pe = new PEReader(stream))
    {
        var md = MetadataAttributes.ReadImage(pe);
        var facade = md.TypeDefinitions.Single(handle =>
            DefinitionName(md, handle) == packageName + ".ReifiedNullabilityKt");
        var metadata = new MetadataAttributes(md);
        var methods = md.GetTypeDefinition(facade).GetMethods();
        // Only the selected Kotlin row is linked to the source declaration.
        MethodDefinitionHandle Method(string name) => methods.Single(handle =>
            metadata.DeclarationIdentity(handle)?.DistinctName == name);
        int ParameterCount(string name)
        {
            int Count(MethodDefinitionHandle handle) => md.GetMethodDefinition(handle).GetParameters()
                .Count(parameter => md.GetParameter(parameter).SequenceNumber > 0);
            var kotlin = Method(name);
            var clr = methods.Single(handle => md.StringComparer.Equals(md.GetMethodDefinition(handle).Name, name));
            Require(Count(clr) + 1 == Count(kotlin), $"{name} must not expose a CLR witness argument");
            return Count(kotlin);
        }
        Require(ParameterCount("matches") == 2,
            "matches<T>(value) must carry one semantic value plus one nullable witness");
        Require(ParameterCount("forwarded") == 2,
            "transitive nullable-witness demand did not reach forwarded<T>");
        Require(ParameterCount("classifierName") == 1,
            "classifierName<T>() must receive the Kotlin classifier independently of CLR storage");
        var unused = metadata.DeclarationIdentity(Method("unusedReified"));
        Require(ParameterCount("unusedReified") == 1 && unused is { NullableWitness: [0], ReflectedWitness: [0] },
            "an unused published reified parameter must keep its witness for replacement bodies");
    }

    using var archive = ZipFile.OpenRead(klibPath);
    var fragments = archive.Entries
        .Where(entry => entry.FullName.EndsWith(".knm", StringComparison.Ordinal))
        .Select(entry =>
        {
            using var stream = entry.Open();
            return KlibFixture.Read(stream);
        })
        .Where(fragment => fragment.FqName == packageName)
        .ToArray();
    Require(fragments.Length == 1,
        $"expected one package fragment '{packageName}', found {fragments.Length}");
    var fragment = fragments[0];
    foreach (var name in new[] { "matches", "forwarded", "classifierName", "unusedReified" })
    {
        var function = fragment.Package.Function.Single(candidate => String(fragment, candidate.Name) == name);
        Require(function.TypeParameter.Count == 1 && function.TypeParameter[0].Reified,
            $"{name}<T> lost its semantic reified marker in DLL-to-KLIB projection");
        Require(function.ValueParameter.Count == (name is "matches" or "forwarded" ? 1 : 0),
            $"{name}<T> leaked its physical witness into KLIB");
    }
}

static void VerifyKlibClassSupertypes(string path, string className, IReadOnlyList<string> expectedNames)
{
    using var archive = ZipFile.OpenRead(path);
    foreach (var entry in archive.Entries.Where(entry =>
                 entry.FullName.EndsWith(".knm", StringComparison.Ordinal)))
    {
        using var stream = entry.Open();
        var fragment = KlibFixture.Read(stream);
        var declaration = fragment.Class.SingleOrDefault(candidate =>
            QualifiedName(fragment, candidate.FqName) == className);
        if (declaration is null) continue;
        var actual = declaration.Supertype
            .Where(type => type.HasClassName)
            .Select(type => QualifiedName(fragment, type.ClassName))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        var expected = expectedNames.OrderBy(name => name, StringComparer.Ordinal).ToArray();
        if (!actual.SequenceEqual(expected, StringComparer.Ordinal))
            throw new InvalidDataException(
                $"{className} supertype surface [{string.Join(", ", actual)}] != [{string.Join(", ", expected)}]");
        return;
    }
    throw new InvalidDataException($"KLIB class '{className}' not found");
}

static void VerifyUnsignedArrayIdentities(string referencePath, string runtimePath, string birPath, string queryBirPath)
{
    using var referenceStream = File.OpenRead(referencePath);
    using var referencePe = new PEReader(referenceStream);
    var reference = MetadataAttributes.ReadImage(referencePe);
    var referenceAttributes = new MetadataAttributes(reference);
    var sourceIds = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
    var queryMethods = new[] { "contains", "containsAll", "isEmpty" };
    var sourceQueryIds = new Dictionary<(string Owner, string Method), string>();
    var carrierMembers = new Dictionary<MethodDefinitionHandle, TypeDefinitionHandle>();
    foreach (var owner in new[] { "kotlin.UByteArray", "kotlin.UShortArray", "kotlin.UIntArray", "kotlin.ULongArray" })
    {
        var type = reference.TypeDefinitions.Single(handle => DefinitionName(reference, handle) == owner);
        var definition = reference.GetTypeDefinition(type);
        var sizeProperty = definition.GetProperties()
            .Single(handle => reference.GetString(reference.GetPropertyDefinition(handle).Name) == "size");
        var sizeGetter = reference.GetPropertyDefinition(sizeProperty).GetAccessors().Getter;
        Require(!sizeGetter.IsNil, $"{owner}.size must retain its getter declaration");
        // CLR indexer accessors are projections, not additional Kotlin declarations.
        bool IsKotlinCallable(MethodDefinitionHandle method) =>
            referenceAttributes.Has(method, CompilerCarrierCatalog.StdlibCallable);
        foreach (var property in definition.GetProperties().Select(reference.GetPropertyDefinition))
        {
            var signature = reference.GetBlobReader(property.Signature);
            if (signature.ReadSignatureHeader().Kind != SignatureKind.Property || signature.ReadCompressedInteger() == 0)
                continue;
            var accessors = property.GetAccessors();
            Require(new[] { accessors.Getter, accessors.Setter }.Where(method => !method.IsNil)
                .All(method => !IsKotlinCallable(method) && referenceAttributes.DeclarationIdentity(method) is null),
                $"{owner} published a CLR indexer accessor as a Kotlin declaration");
        }
        var methods = definition.GetMethods().Where(handle => IsKotlinCallable(handle) &&
            (reference.GetMethodDefinition(handle).Attributes & MethodAttributes.RTSpecialName) == 0).ToArray();
        Require(methods.Length == 11, $"{owner} must expose all eleven Kotlin member declarations");
        Require(queryMethods.All(name => methods.Any(method => reference.GetString(reference.GetMethodDefinition(method).Name) == name)),
            $"{owner} lost an unsigned-array query member declaration");
        var identities = new HashSet<string>(StringComparer.Ordinal);
        foreach (var method in methods)
        {
            var identity = referenceAttributes.DeclarationIdentity(method)?.Id;
            Require(!string.IsNullOrEmpty(identity) && identities.Add(identity), $"{owner} has a missing or duplicate identity");
            var methodName = reference.GetString(reference.GetMethodDefinition(method).Name);
            if (queryMethods.Contains(methodName, StringComparer.Ordinal)) sourceQueryIds.Add((owner, methodName), identity!);
            if (method == sizeGetter || methodName is "get" or "set" or "iterator" or "contains" or "containsAll" or "isEmpty")
                carrierMembers.Add(method, type);
        }
        sourceIds.Add(owner, identities);
    }
    Require(sourceIds.Values.SelectMany(ids => ids).Distinct(StringComparer.Ordinal).Count() == 44,
        "unsigned array declaration identities conflate different source classifiers");

    using var runtimeStream = File.OpenRead(runtimePath);
    using var runtimePe = new PEReader(runtimeStream);
    var runtime = MetadataAttributes.ReadImage(runtimePe);
    var links = StdlibLinkMap.Load(StdlibLinkMap.PathFor(referencePath), reference, runtime);
    var shipped = new HashSet<int>();
    foreach (var (method, owner) in carrierMembers)
    {
        var token = links.Lookup(MetadataTokens.GetToken(method));
        Require(token != 0 && shipped.Add(token), "unsigned array member must have a distinct runtime link");
        var target = runtime.GetMethodDefinition((MethodDefinitionHandle)MetadataTokens.EntityHandle(token));
        Require((target.Attributes & MethodAttributes.Static) == 0 &&
            MetadataTokens.GetToken(target.GetDeclaringType()) == links.Lookup(MetadataTokens.GetToken(owner)),
            $"{DefinitionName(reference, owner)} member must stay on its selected runtime carrier");
    }
    Require(shipped.Count == 28, "missing unsigned array carrier members");

    var bir = JsonNode.Parse(File.ReadAllText(birPath))!;
    var selectedOwners = new HashSet<string>(StringComparer.Ordinal);
    foreach (var call in DescendantObjects(bir))
    {
        if (call["k"]?.GetValue<string>() != "callInstance"
            || call["target"]!["ownerType"] is not JsonObject owner || owner["t"]?.GetValue<string>() != "fqn"
            || owner["name"]?.GetValue<string>() is not string name || !sourceIds.TryGetValue(name, out var identities)) continue;
        var identity = call["target"]!["declarationId"]?.GetValue<string>();
        Require(identity != null && identities.Contains(identity), $"{name} call lost or changed its selected source declaration");
        if (call["method"]?.GetValue<string>() == "iterator") selectedOwners.Add(name);
    }
    Require(selectedOwners.SetEquals(sourceIds.Keys), "fixture must exercise selected iterator calls for all four unsigned arrays");

    var selectedQueries = new HashSet<(string Owner, string Method)>();
    foreach (var call in DescendantObjects(JsonNode.Parse(File.ReadAllText(queryBirPath))!))
    {
        if (call["k"]?.GetValue<string>() != "callInstance"
            || call["target"]!["ownerType"]?["name"]?.GetValue<string>() is not string owner
            || call["method"]?.GetValue<string>() is not string method
            || !sourceQueryIds.TryGetValue((owner, method), out var expectedId)) continue;
        Require(call["target"]!["declarationId"]?.GetValue<string>() == expectedId,
            $"{owner}.{method} call lost or changed its exact selected query declaration");
        selectedQueries.Add((owner, method));
    }
    Require(selectedQueries.SetEquals(sourceQueryIds.Keys),
        "fixture must exercise all three selected query members for all four unsigned arrays");
}

static void VerifySourceSlotBindings(string dllPath)
{
    using var dll = File.OpenRead(dllPath);
    using var pe = new PEReader(dll);
    var md = MetadataAttributes.ReadImage(pe);
    var attributes = new MetadataAttributes(md);
    MethodDefinitionHandle Method(string owner, string name, bool sourceCallable = false)
    {
        var type = md.TypeDefinitions.Single(h => StripArities(DefinitionName(md, h)) == owner);
        return md.GetTypeDefinition(type).GetMethods().Single(h => sourceCallable
            ? attributes.DeclarationIdentity(h)?.DistinctName == name
            : md.GetString(md.GetMethodDefinition(h).Name) == name);
    }
    const string nested = "roundtrip.constrainedbound.JointOuter+Inner";
    const string nativeOwner = "roundtrip.inheritedowner.InheritedGenericOwnerKt";
    // The CLR facade can own the ordinary spelling without owning the FIR frame.
    var extension = Method(nativeOwner, "useNativeOwner", sourceCallable: true);
    var binding = attributes.CarrierPayloads(extension, MemberMetadataCodec.AttributeName).Single();
    var delta = MemberMetadataCodec.Decode(binding, MemberMetadataTarget.Method,
        md.GetMethodDefinition(extension).GetGenericParameters().Count, attributes.PhysicalMemberFrame(extension));
    Require(delta.Bounds == null && delta.Callable is { NullableFrame.SourceArity: 1, SignatureOverrides: null } &&
            attributes.Member(extension)?.Bounds?[0] is [TypeNode.Fqn { Assembly: "RoundtripPropertySlot" }],
        "native extension must retain the storage frame without repeating its FIR argument or bound");
    foreach (var method in new[] { Method(nativeOwner, "nativeOwner"), Method(nativeOwner, "passNativeOwner") })
    {
        var definition = md.GetMethodDefinition(method);
        Require(definition.GetParameters().All(p =>
                attributes.CarrierPayloads(p, SlotMetadataCodec.AttributeName).Count == 0),
            $"{md.GetString(definition.Name)} duplicated the external generic signature");
        Require(attributes.WithDirectSlot(null, method, 0)?.Exact is TypeNode.Fqn {
            Name: "InheritedGenericOwners.GenericBridge`1", Assembly: "RoundtripPropertySlot",
            Args: [TypeNode.Fqn { Name: "InheritedGenericOwners.IntBridge", Assembly: "RoundtripPropertySlot" }] },
            "the FIR return lost its external classifier or argument");
    }
    var ctor = Method("roundtrip.innerdefaults.GenericInnerDefaultOuter+Middle+Leaf", ".ctor");
    // Sequence 1 is the enclosing instance. The following two parameters
    // need an erased role but already have types in the FIR constructor.
    Require(attributes.PhysicalMemberFrame(ctor).OperandCount == 3, "inner constructor lost its physical frame");
    var arguments = md.GetMethodDefinition(ctor).GetParameters().ToDictionary(p => md.GetParameter(p).SequenceNumber);
    foreach (var sequence in new[] { 2, 3 })
    {
        var parameter = arguments[sequence];
        var expected = new TypeNode.Tv("type", sequence - 2);
        var payload = attributes.CarrierPayloads(parameter, SlotMetadataCodec.AttributeName).Single();
        var referenced = false;
        _ = SlotMetadataCodec.Decode(payload, SlotMetadataTarget.Parameter, occurrence =>
        {
            Require(occurrence.InFir && occurrence.ParameterIndex == sequence - 2, "enclosing instance shifted the selected FIR parameter");
            referenced = true;
            return expected;
        });
        Require(referenced && attributes.Slot(parameter)?.Erased == expected,
            "erased constructor argument must share its FIR type after the enclosing instance");
    }
    foreach (var (name, index) in new[] { ("outerValue", 0), ("get_item", 1) })
    {
        var method = Method(nested, name);
        var resultSlot = attributes.WithDirectSlot(null, method, 0);
        Require(resultSlot?.Exact is TypeNode.Tv { Scope: "type" } variable && variable.I == index &&
                md.GetMethodDefinition(method).GetParameters().All(p => md.GetParameter(p).SequenceNumber != 0 ||
                    attributes.CarrierPayloads(p, SlotMetadataCodec.AttributeName).Count == 0),
            $"{nested}.{name} must use its FIR binder in the complete captured frame without a return delta");
    }
    const string projected = "roundtrip.inheritedsuspend.Produced";
    var members = attributes.ReadMemberTable();
    var add = Method("roundtrip.nullablefunctionevent.NullableFunctionEvent", "add_Changed");
    var projectedAdd = members.Single(pair => pair.Value.Link is { Role: MethodRole.Projection } edge &&
        edge.Row() == MetadataTokens.GetToken(add));
    Require(attributes.DeclarationIdentity(MetadataTokens.EntityHandle(projectedAdd.Key))?.DistinctName == "add_Changed" &&
            attributes.DeclarationIdentity(add) == null,
        "the projection must retain the adder name without exposing the adder as a Kotlin declaration");
    var hot = Method("roundtrip.inheritedsuspend.Body", "fetchSuspend");
    var moved = Method("roundtrip.companionstatics.Box$dotkt_statics", "suspendedMake");
    foreach (var method in new[] { hot, moved })
    {
        var resolved = attributes.Member(method);
        Require(resolved?.Flags.HasFlag(MemberFlags.Suspend) == true &&
                resolved.SuspendResult is MemberSuspendResult.Literal literal &&
                (method == hot ? literal.Type is TypeNode.Tv { Scope: "type", I: 0 } : literal.Type is TypeNode.Fqn { Name: "kotlin.Int" }),
            "the selected FIR declaration must supply the logical result of the Task entry");
        foreach (var payload in attributes.CarrierPayloads(method, MemberMetadataCodec.AttributeName))
        {
            var raw = MemberMetadataCodec.Decode(payload, MemberMetadataTarget.Method,
                md.GetMethodDefinition(method).GetGenericParameters().Count, attributes.PhysicalMemberFrame(method));
            Require(!raw.Flags.HasFlag(MemberFlags.Suspend) && raw.SuspendResult == null,
                "a Task entry must not repeat its selected FIR suspend flag or logical result");
        }
    }
    foreach (var role in new[] { MethodRole.Projection, MethodRole.Continuation })
    {
        var token = members.Single(pair => pair.Value.Link is { } edge &&
            edge.Role == role && edge.Row() == MetadataTokens.GetToken(hot)).Key;
        Require(attributes.DeclarationIdentity(MetadataTokens.EntityHandle(token))?.DistinctName == "read",
            $"{role} must keep read as its logical name, not fetchSuspend");
    }
    var projectedOwner = md.TypeDefinitions.Single(handle => DefinitionName(md, handle) == projected + "$star");
    var projectedHot = MetadataTokens.GetToken(Method(projected, "fetchSuspend"));
    var projectedRow = md.GetTypeDefinition(projectedOwner).GetMethods().Single(handle =>
        members.TryGetValue(MetadataTokens.GetToken(handle), out var member) &&
        member.Link is { Role: MethodRole.Projection } edge && edge.Row() == projectedHot);
    var slot = attributes.Member(projectedRow);
    Require(slot?.Callable?.DistinctName == "read" && attributes.DeclarationIdentity(projectedRow)?.DistinctName == "read",
        "the inherited physical helper has no FIR name; the projection must retain its distinct logical name");
    const string inherited = "roundtrip.suspendunitslot.InheritedUnitBody";
    var bridge = attributes.Member(Method(inherited, "dotkt$ovslot$read$0"));
    Require(bridge?.Origin?.SourceDeclaration == attributes.MethodReference(Method(inherited, "read")),
        "inherited suspend override bridge lost its implementation MethodDef");
}

static void VerifySuspendInlineDeclarations(string dllPath, string path)
{
    const string package = "roundtrip.suspendinlineactions";
    const string inlineAttribute = "DotKt.Runtime.CompilerServices.KotlinBodyAttribute";
    using var dll = File.OpenRead(dllPath);
    using var pe = new PEReader(dll);
    var md = MetadataAttributes.ReadImage(pe);
    foreach (var (owner, name, parameterCount) in new[] {
        ("SuspendInlineActionsKt", "withGuard", 3), ("MemberActions", "guardedAction", 1),
    })
    {
        var type = md.TypeDefinitions.Single(handle => DefinitionName(md, handle) == package + "." + owner);
        var methods = md.GetTypeDefinition(type).GetMethods();
        var hot = methods.Single(handle => md.GetString(md.GetMethodDefinition(handle).Name) == name);
        var cold = methods.Single(handle => md.GetString(md.GetMethodDefinition(handle).Name) == name + "$dotkt_suspend");
        Require(HasMethodAttribute(md, hot, inlineAttribute), $"{owner}.{name} lost its inline carrier");
        Require(!HasMethodAttribute(md, cold, inlineAttribute), $"{owner}.{name} cold entry became a second inline declaration");
        using var payload = DecodeCarrierDocument(md, md.GetMethodDefinition(hot).GetCustomAttributes(), inlineAttribute);
        Require(System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(
            payload.RootElement.GetProperty("declarationId").GetBytesFromBase64()) == MetadataTokens.GetToken(hot), $"{owner}.{name} inline source identity changed");
        Require(payload.RootElement.GetProperty("params").GetArrayLength() == parameterCount &&
            payload.RootElement.GetProperty("ret").GetProperty("t").GetString() == "tv" &&
            payload.RootElement.GetProperty("body").GetArrayLength() > 0,
            $"{owner}.{name} inline carrier is not the original generic Kotlin body");
        var action = payload.RootElement.GetProperty("params")[parameterCount - 1].GetProperty("type");
        Require(TypeNode.Read(action) is TypeNode.Fn {
            Suspend: false, Params.Length: 0, Ret: TypeNode.Tv { Scope: "method", I: 0 } },
            $"{owner}.{name} inline action is not the source non-suspend () -> T");
    }
    using var archive = ZipFile.OpenRead(path);
    var fragment = archive.Entries.Where(entry => entry.FullName.EndsWith(".knm", StringComparison.Ordinal))
        .Select(entry => { using var stream = entry.Open(); return KlibFixture.Read(stream); })
        .Single(item => item.FqName == package);
    var extension = fragment.Package.Function.Single(function => String(fragment, function.Name) == "withGuard");
    var member = Class(fragment, package + ".MemberActions").Function.Single(function => String(fragment, function.Name) == "guardedAction");
    foreach (var function in new[] { extension, member })
    {
        Require((function.Flags & (1 << 10)) != 0 && (function.Flags & (1 << 13)) != 0 &&
            function.TypeParameter.Count == 1 && function.ReturnType.HasTypeParameter,
            "suspend inline function lost its source flags or generic result in KLIB");
        var action = function.ValueParameter.Last().Type;
        Require(action.HasClassName && QualifiedName(fragment, action.ClassName) == "kotlin.Function0" &&
            action.Argument.Count == 1 && action.Argument[0].Type is { HasTypeParameter: true } result &&
            result.TypeParameter == function.TypeParameter.Single().Id,
            "suspend inline action must project as non-suspend Function0<T>");
    }
    Require(extension.ReceiverType is { HasClassName: true } receiver &&
        QualifiedName(fragment, receiver.ClassName) == package + ".ActionGuard" &&
        extension.ValueParameter.Count == 2 && (extension.ValueParameter[0].Flags & 2) != 0,
        "suspend inline extension lost its receiver or default owner argument");
}

static void VerifyContinuationSourceSupertypes(string dllPath, string path)
{
    using var dll = File.OpenRead(dllPath);
    using var pe = new PEReader(dll);
    var md = MetadataAttributes.ReadImage(pe);
    var facts = new MetadataAttributes(md);
    foreach (var (name, physicalArity) in new[] { ("NullableCompletionBody", 2), ("FrameCompletionBody", 3) })
    {
        var handle = md.TypeDefinitions.Single(handle => {
            var type = md.GetTypeDefinition(handle);
            return md.GetString(type.Namespace) == "roundtrip.continuationinheritance" &&
                md.GetString(type.Name) == name + "`" + physicalArity;
        });
        Require(md.GetTypeDefinition(handle).GetGenericParameters().Count == physicalArity,
            $"{name} did not exercise physical companion-frame expansion");
        var frame = facts.TypeFacts(handle)?.Hierarchy?.NullableFrame;
        Require(frame is { SourceArity: 1 } && frame.NullableIndices.SequenceEqual(new[] { 0 }) &&
            frame.StorageIndices.Count == 0 && frame.NullableStorageIndices.SequenceEqual(physicalArity == 2 ? [] : new[] { 0 }) &&
            frame.PhysicalOrder.SequenceEqual(Enumerable.Range(0, physicalArity)),
            $"{name} has no explicit nullable companion for source T");
    }
    using var archive = ZipFile.OpenRead(path);
    var fragments = archive.Entries.Where(entry => entry.FullName.EndsWith(".knm", StringComparison.Ordinal))
        .Select(entry => { using var stream = entry.Open(); return KlibFixture.Read(stream); })
        .ToArray();
    var fragment = fragments.Single(item => item.FqName == "roundtrip.continuationinheritance");
    foreach (var (name, nullable) in new[] {
        ("CompletionBody", false), ("NullableCompletionBody", true), ("FrameCompletionBody", false),
        ("CompletionOuter.Body", false),
    })
    {
        var declaration = Class(fragment, "roundtrip.continuationinheritance." + name);
        Require(declaration.TypeParameter.Count == 1, $"{name} leaked its physical generic frame");
        var sourceIndex = declaration.TypeParameter.Single().Id;
        var edge = declaration.Supertype.Single(type => type.HasClassName &&
            QualifiedName(fragment, type.ClassName) == "kotlin.coroutines.Continuation");
        var method = declaration.Function.Single(function => String(fragment, function.Name) == "resumeWith");
        Require((method.Flags & 0x30) != 0x20, $"{name}.resumeWith became abstract");
        var result = method.ValueParameter.Single().Type;
        Require(result.HasClassName && QualifiedName(fragment, result.ClassName) == "kotlin.Result",
            $"{name}.resumeWith lost Result's source classifier");
        foreach (var type in new[] { edge, result })
            Require(type.Argument.Count == 1 &&
                type.Argument[0].Type is { HasTypeParameter: true } argument &&
                argument.TypeParameter == sourceIndex && argument.Nullable == nullable,
                $"{name} has inconsistent source generic inheritance/member types");
    }
    var bound = Class(fragment, "roundtrip.continuationinheritance.CompletionBound")
        .TypeParameter.Single().UpperBound.Single();
    Require(bound.HasClassName && QualifiedName(fragment, bound.ClassName) == "kotlin.coroutines.Continuation" &&
        bound.Argument.Count == 1 && bound.Argument[0].Type is { HasClassName: true } element &&
        QualifiedName(fragment, element.ClassName) == "kotlin.String" && !element.Nullable,
        "Continuation<String> type-parameter bound was erased");
    var innerHandle = md.TypeDefinitions.Single(handle => {
        var type = md.GetTypeDefinition(handle);
        return md.GetString(type.Name) == "Body`1" && !type.GetDeclaringType().IsNil &&
            md.GetString(md.GetTypeDefinition(type.GetDeclaringType()).Name) == "CompletionOuter`3";
    });
    Require(md.GetTypeDefinition(innerHandle).GetGenericParameters().Count == 4,
        "inner Continuation fixture did not capture its enclosing companion");
    var innerFrame = facts.TypeFacts(innerHandle)?.Hierarchy?.NullableFrame;
    Require(innerFrame is { SourceArity: 2 } && innerFrame.NullableIndices.SequenceEqual(new[] { 0 }) &&
        innerFrame.StorageIndices.Count == 0 && innerFrame.NullableStorageIndices.SequenceEqual(new[] { 0 }) &&
        innerFrame.PhysicalOrder.SequenceEqual(new[] { 0, 2, 3, 1 }),
        "inner Continuation fixture did not exercise source/physical index permutation");
}

static void VerifyKlibClassFunctionNullability(
    string path,
    string className,
    string functionName,
    bool expectedReturnNullable,
    bool expectedParameterNullable)
{
    using var archive = ZipFile.OpenRead(path);
    foreach (var entry in archive.Entries.Where(entry =>
                 entry.FullName.EndsWith(".knm", StringComparison.Ordinal)))
    {
        using var stream = entry.Open();
        var fragment = KlibFixture.Read(stream);
        var declaration = fragment.Class.SingleOrDefault(candidate =>
            QualifiedName(fragment, candidate.FqName) == className);
        if (declaration is null) continue;
        var functions = declaration.Function.Where(candidate =>
            String(fragment, candidate.Name) == functionName).ToArray();
        Require(functions.Length == 1,
            $"expected one {className}.{functionName} function, found {functions.Length}");
        var function = functions[0];
        Require(function.ValueParameter.Count == 1,
            $"{className}.{functionName} must have one parameter");
        Require(function.ReturnType.Nullable == expectedReturnNullable &&
                function.ValueParameter[0].Type.Nullable == expectedParameterNullable,
            $"{className}.{functionName} nullability was return={function.ReturnType.Nullable}, " +
            $"parameter={function.ValueParameter[0].Type.Nullable}");
        return;
    }
    throw new InvalidDataException($"KLIB class '{className}' not found");
}

static void VerifyExplicitFieldSlots(string path)
{
    var expected = new Dictionary<string, (string Type, bool Nullable, bool Writable, bool Protected, bool Static)>
    {
        ["DirectField"] = ("kotlin.String", false, true, false, false),
        ["InheritedField"] = ("kotlin.String", false, true, false, false),
        ["SameTypeField"] = ("kotlin.Int", false, true, false, false),
        ["GenericField"] = ("", false, true, false, false),
        ["ReferenceField"] = ("", false, true, false, false),
        ["DefaultDirectField"] = ("kotlin.String", false, true, false, false),
        ["DefaultInheritedField"] = ("kotlin.String", false, true, false, false),
        ["IStaticDefaultValue"] = ("kotlin.String", false, true, false, true),
        ["NullableField"] = ("kotlin.String", true, true, false, false),
        ["ReadonlyField"] = ("kotlin.String", false, false, false, false),
        ["DirectReadonlyField"] = ("kotlin.String", false, false, false, false),
        ["ProtectedField"] = ("kotlin.String", false, true, true, false),
        ["StaticField"] = ("kotlin.String", false, true, false, true),
    };
    var seen = new HashSet<string>(StringComparer.Ordinal);
    using var archive = ZipFile.OpenRead(path);
    foreach (var entry in archive.Entries.Where(entry => entry.FullName.EndsWith(".knm", StringComparison.Ordinal)))
    {
        using var stream = entry.Open();
        var fragment = KlibFixture.Read(stream);
        foreach (var declaration in fragment.Class)
        {
            var name = QualifiedName(fragment, declaration.FqName);
            const string prefix = "ExplicitFieldSlots.";
            if (!name.StartsWith(prefix, StringComparison.Ordinal) || !expected.TryGetValue(name[prefix.Length..], out var contract)) continue;
            Require(seen.Add(name[prefix.Length..]), $"duplicate class {name}");
            var values = declaration.Property.Where(property => String(fragment, property.Name) == "Value").ToArray();
            Require(values.Length == 2, $"{name} must retain one visible field and one hidden slot");
            var field = values.Single(property => property.PropertyAnnotation.Any(annotation =>
                QualifiedName(fragment, annotation.Id) == "kotlin.clr.ClrField"));
            var slot = values.Single(property => !ReferenceEquals(property, field));
            Require(!field.PropertyAnnotation.Any(annotation => QualifiedName(fragment, annotation.Id) == "kotlin.Deprecated"),
                $"{name} field must not inherit the hidden-slot annotation");
            Require(slot.PropertyAnnotation.Any(annotation => QualifiedName(fragment, annotation.Id) == "kotlin.Deprecated" &&
                annotation.Argument.Any(argument => String(fragment, argument.NameId) == "level" &&
                    QualifiedName(fragment, argument.Value.ClassId) == "kotlin.DeprecationLevel" &&
                    String(fragment, argument.Value.EnumValueId) == "HIDDEN")), $"{name} interface slot must stay hidden");
            Require(((field.Flags >> 6) & 3) == 0 && ((slot.Flags >> 6) & 3) == 0,
                $"{name} field and hidden slot must both be declarations");
            var expectedOpen = name[prefix.Length..] is "SameTypeField" or "ReferenceField";
            Require(((field.Flags >> 4) & 3) == (expectedOpen ? 1 : 0),
                $"{name} field source-level override modality changed");
            Require((field.SetterValueParameter is not null) == contract.Writable &&
                    ((field.Flags & (1 << 8)) != 0) == contract.Writable,
                $"{name} field mutability changed");
            Require((field.Flags & 0xE) == (contract.Protected ? 4 : 6) &&
                    ((field.Flags & (1 << 19)) != 0) == contract.Static,
                $"{name} field visibility or static declaration changed");
            if (contract.Type.Length != 0)
                Require(field.ReturnType.HasClassName && QualifiedName(fragment, field.ReturnType.ClassName) == contract.Type &&
                        field.ReturnType.Nullable == contract.Nullable, $"{name} field type/nullability changed");
            else
                Require(field.ReturnType.HasTypeParameter && field.ReturnType.TypeParameter == declaration.TypeParameter[0].Id,
                    $"{name} field must use A after the ExternalFieldBase<B,A> substitution");
        }
    }
    Require(seen.SetEquals(expected.Keys), "missing explicit-field-slot fixture declarations");
}

static void VerifyCompletedNativeAccessors(string path)
{
    using var archive = ZipFile.OpenRead(path);
    foreach (var entry in archive.Entries.Where(entry => entry.FullName.EndsWith(".knm", StringComparison.Ordinal)))
    {
        using var stream = entry.Open();
        var fragment = KlibFixture.Read(stream);
        var owner = fragment.Class.SingleOrDefault(type =>
            QualifiedName(fragment, type.FqName) == "NativeOverloadIdentity.CompletedProperty");
        if (owner is null) continue;
        var property = owner.Property.Single(item => String(fragment, item.Name) == "ItemValue");
        var expectedFlags = (property.Flags & 0x3e) | (1 << 6) | 1;
        Require((property.Flags & 0x30) != 0x20 && property.GetterFlags == expectedFlags && property.SetterFlags == expectedFlags,
            "selected explicit accessor records must preserve the concrete Kotlin visibility and modality");
        Require(HasSelectedMethod(property.PropertyGetterAnnotation) && HasSelectedMethod(property.PropertySetterAnnotation),
            "the concrete Kotlin view must retain its selected getter and setter MethodDefs");
        return;

        bool HasSelectedMethod(IEnumerable<Annotation> annotations) => annotations.Any(annotation =>
            QualifiedName(fragment, annotation.Id) == "kotlin.clr.ClrExternal" &&
            annotation.Argument.Any(argument => String(fragment, argument.NameId) == "methodKey"));
    }
    throw new InvalidDataException("missing CompletedProperty KLIB declaration");
}

static void VerifyKlibClassProperties(string path, string className, IReadOnlyList<string> expectedNames)
{
    using var archive = ZipFile.OpenRead(path);
    foreach (var entry in archive.Entries.Where(entry =>
                 entry.FullName.EndsWith(".knm", StringComparison.Ordinal)))
    {
        using var stream = entry.Open();
        var fragment = KlibFixture.Read(stream);
        var declaration = fragment.Class.SingleOrDefault(candidate =>
            QualifiedName(fragment, candidate.FqName) == className);
        if (declaration is null) continue;
        Require(declaration.Property.All(property => ((property.Flags >> 6) & 3) == 0),
            $"{className} has a non-declaration property in its projected surface");
        var actual = declaration.Property.Select(property => String(fragment, property.Name))
            .OrderBy(name => name, StringComparer.Ordinal).ToArray();
        var expected = expectedNames.OrderBy(name => name, StringComparer.Ordinal).ToArray();
        if (!actual.SequenceEqual(expected, StringComparer.Ordinal))
            throw new InvalidDataException(
                $"{className} property surface [{string.Join(", ", actual)}] != [{string.Join(", ", expected)}]");
        var functionCollisions = declaration.Function
            .Select(function => String(fragment, function.Name))
            .Where(expectedNames.Contains)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        if (functionCollisions.Length != 0)
            throw new InvalidDataException(
                $"{className} properties also leaked as functions [{string.Join(", ", functionCollisions)}]");
        return;
    }
    throw new InvalidDataException($"KLIB class '{className}' not found");
}

static void VerifyKlibEventProperties(string assembly, string klib, string className, IReadOnlyList<string> expectedNames)
{
    VerifyKlibClassProperties(klib, className, expectedNames);
    using var pe = new PEReader(File.OpenRead(assembly));
    var md = MetadataAttributes.ReadImage(pe);
    var type = md.TypeDefinitions.Select(md.GetTypeDefinition).Single(candidate =>
        md.GetString(candidate.Namespace) + "." + md.GetString(candidate.Name) == className);
    var methods = type.GetMethods().ToLookup(handle => md.GetString(md.GetMethodDefinition(handle).Name));
    using var archive = ZipFile.OpenRead(klib);
    var (fragment, declaration) = archive.Entries.Where(entry => entry.FullName.EndsWith(".knm", StringComparison.Ordinal))
        .Select(entry => { using var stream = entry.Open(); return KlibFixture.Read(stream); })
        .SelectMany(f => f.Class.Select(c => (Fragment: f, Declaration: c)))
        .Single(row => QualifiedName(row.Fragment, row.Declaration.FqName) == className);
    foreach (var property in declaration.Property)
    {
        var name = String(fragment, property.Name);
        var annotation = property.PropertyAnnotation.Single(item => QualifiedName(fragment, item.Id) == "kotlin.clr.ClrEventDeclaration");
        foreach (var role in new[] { "add", "remove", "raise" })
        {
            var expectedMethod = methods[role + "_" + name].Single();
            var expected = DotKt.Toolchain.RawSignatureTypeProvider<object>.EventAccessorReference(md, expectedMethod);
            var argument = annotation.Argument.Single(value => String(fragment, value.NameId) == role + "Key");
            Require(argument.Value.HasStringValue && String(fragment, argument.Value.StringValue) == expected,
                $"{className}.{name} did not retain its selected {role} accessor");
        }
    }
}

static void VerifyKlibInheritedEvent(string klib, string className, string name, string assembly, string owner)
{
    using var pe = new PEReader(File.OpenRead(assembly));
    var md = MetadataAttributes.ReadImage(pe);
    var accessors = md.TypeDefinitions.Select(md.GetTypeDefinition).Single(candidate =>
            md.GetString(candidate.Namespace) + "." + md.GetString(candidate.Name) == owner)
        .GetEvents().Select(md.GetEventDefinition).Single(row => md.GetString(row.Name) == name).GetAccessors();
    using var archive = ZipFile.OpenRead(klib);
    var (fragment, declaration) = archive.Entries.Where(entry => entry.FullName.EndsWith(".knm", StringComparison.Ordinal))
        .Select(entry => { using var stream = entry.Open(); return KlibFixture.Read(stream); })
        .SelectMany(f => f.Class.Select(c => (Fragment: f, Declaration: c)))
        .Single(row => QualifiedName(row.Fragment, row.Declaration.FqName) == className);
    var property = declaration.Property.Single(candidate => String(fragment, candidate.Name) == name);
    Require(property.CompilerPluginData.Any(item => String(fragment, item.PluginId) == "dotkt.method"),
        $"{className}.{name} did not publish its distinct ordinary getter declaration");
    var binding = property.PropertyAnnotation.Single(item => QualifiedName(fragment, item.Id) == "kotlin.clr.ClrEventDeclaration");
    foreach (var (role, row) in new[] { ("addKey", accessors.Adder), ("removeKey", accessors.Remover) })
    {
        var key = binding.Argument.Single(argument => String(fragment, argument.NameId) == role).Value;
        Require(key.HasStringValue && String(fragment, key.StringValue) == DotKt.Toolchain.RawSignatureTypeProvider<object>.MethodKey(md, row),
            $"{className}.{name} did not publish {owner}'s selected {role}");
    }
}

static void VerifyKlibClassFunctions(string path, string className, IReadOnlyList<string> expectedNames)
{
    using var archive = ZipFile.OpenRead(path);
    foreach (var entry in archive.Entries.Where(entry =>
                 entry.FullName.EndsWith(".knm", StringComparison.Ordinal)))
    {
        using var stream = entry.Open();
        var fragment = KlibFixture.Read(stream);
        var declaration = fragment.Class.SingleOrDefault(candidate =>
            QualifiedName(fragment, candidate.FqName) == className);
        if (declaration is null) continue;
        Require(declaration.Function.All(function => ((function.Flags >> 6) & 3) == 0),
            $"{className} has a non-declaration function in its projected surface");
        var actual = declaration.Function.Select(function => String(fragment, function.Name))
            .OrderBy(name => name, StringComparer.Ordinal).ToArray();
        var nonFinalStatics = declaration.Function
            .Where(function => (function.Flags & IsStaticFunctionFlag) != 0 && (function.Flags & (3 << 4)) != 0)
            .Select(function => String(fragment, function.Name))
            .OrderBy(name => name, StringComparer.Ordinal).ToArray();
        if (nonFinalStatics.Length != 0)
            throw new InvalidDataException(
                $"{className} static functions are not final [{string.Join(", ", nonFinalStatics)}]");
        var expected = expectedNames.OrderBy(name => name, StringComparer.Ordinal).ToArray();
        if (!actual.SequenceEqual(expected, StringComparer.Ordinal))
            throw new InvalidDataException(
                $"{className} function surface [{string.Join(", ", actual)}] != [{string.Join(", ", expected)}]");
        return;
    }
    throw new InvalidDataException($"KLIB class '{className}' not found");
}

static void VerifyKlibFlagsEnum(string path, string className)
{
    using var archive = ZipFile.OpenRead(path);
    foreach (var entry in archive.Entries.Where(entry =>
                 entry.FullName.EndsWith(".knm", StringComparison.Ordinal)))
    {
        using var stream = entry.Open();
        var fragment = KlibFixture.Read(stream);
        var declaration = fragment.Class.SingleOrDefault(candidate =>
            QualifiedName(fragment, candidate.FqName) == className);
        if (declaration is null) continue;

        var expected = new Dictionary<string, (string Role, bool Infix, bool Operator, bool BooleanReturn)>
        {
            ["or"] = ("or", true, false, false),
            ["and"] = ("and", true, false, false),
            ["xor"] = ("xor", true, false, false),
            ["inv"] = ("inv", false, false, false),
            ["contains"] = ("contains", false, true, true),
        };
        var actual = declaration.Function
            .Where(function => expected.ContainsKey(String(fragment, function.Name)))
            .ToArray();
        Require(actual.Length == expected.Count,
            $"{className} must carry exactly one declaration for each CLR [Flags] operation");
        foreach (var function in actual)
        {
            var name = String(fragment, function.Name);
            var shape = expected[name];
            Require(((function.Flags & IsInfixFunctionFlag) != 0) == shape.Infix,
                $"{className}.{name} has the wrong infix modifier");
            Require(((function.Flags & IsOperatorFunctionFlag) != 0) == shape.Operator,
                $"{className}.{name} has the wrong operator modifier");
            Require(function.ValueParameter.Count == (name == "inv" ? 0 : 1),
                $"{className}.{name} has the wrong parameter count");
            foreach (var parameter in function.ValueParameter)
                Require(parameter.Type.HasClassName &&
                        QualifiedName(fragment, parameter.Type.ClassName) == className,
                    $"{className}.{name} parameter is not the exact enum type");
            var expectedReturn = shape.BooleanReturn ? "kotlin.Boolean" : className;
            Require(function.ReturnType.HasClassName &&
                    QualifiedName(fragment, function.ReturnType.ClassName) == expectedReturn,
                $"{className}.{name} return type is not {expectedReturn}");
            var carrier = function.FunctionAnnotation.SingleOrDefault(annotation =>
                QualifiedName(fragment, annotation.Id) == "kotlin.clr.ClrFlagsOperation");
            Require(carrier is not null && carrier.Argument.Count == 1,
                $"{className}.{name} lost its ClrFlagsOperation carrier");
            var role = carrier!.Argument[0];
            Require(String(fragment, role.NameId) == "role" &&
                    role.Value.Type == Annotation.Types.Argument.Types.Value.Types.Type.String &&
                    String(fragment, role.Value.StringValue) == shape.Role,
                $"{className}.{name} carries the wrong ClrFlagsOperation role");
        }
        return;
    }
    throw new InvalidDataException($"KLIB class '{className}' not found");
}

static void VerifyKlibNoFlagsEnum(string path, string className)
{
    using var archive = ZipFile.OpenRead(path);
    foreach (var entry in archive.Entries.Where(entry =>
                 entry.FullName.EndsWith(".knm", StringComparison.Ordinal)))
    {
        using var stream = entry.Open();
        var fragment = KlibFixture.Read(stream);
        var declaration = fragment.Class.SingleOrDefault(candidate =>
            QualifiedName(fragment, candidate.FqName) == className);
        if (declaration is null) continue;
        var flagsNames = new HashSet<string>(["or", "and", "xor", "inv", "contains"], StringComparer.Ordinal);
        var leaked = declaration.Function
            .Select(function => String(fragment, function.Name))
            .Where(flagsNames.Contains)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        Require(leaked.Length == 0,
            $"{className} same-FQN lookalike unexpectedly projected CLR [Flags] operations [{string.Join(", ", leaked)}]");
        return;
    }
    throw new InvalidDataException($"KLIB class '{className}' not found");
}

static void VerifyFlagsIrBoundary(string birPath, string cirPath)
{
    var bir = JsonNode.Parse(File.ReadAllText(birPath))
        ?? throw new InvalidDataException("CLR [Flags] BIR is empty");
    var cir = JsonNode.Parse(File.ReadAllText(cirPath))
        ?? throw new InvalidDataException("CLR [Flags] CIR is empty");
    var roles = DescendantObjects(bir)
        .Where(node => node["k"]?.GetValue<string>() == "flagsOperation")
        .Select(node => node["op"]!.GetValue<string>())
        .ToHashSet(StringComparer.Ordinal);
    Require(roles.SetEquals(new[] { "or", "and", "xor", "inv", "contains" }),
        "BIR does not carry every exact CLR [Flags] operation role");
    Require(!DescendantObjects(cir).Any(node => node["k"]?.GetValue<string>() == "flagsOperation"),
        "Flags operation survived into CIR");
    Require(!DescendantObjects(cir).Any(node =>
            node["k"]?.GetValue<string>() is "callInstance" or "clrInstance" &&
            node["method"]?.GetValue<string>() is "or" or "and" or "xor" or "inv" or "contains"),
        "a fabricated CLR [Flags] method call survived into CIR");
    var representations = DescendantObjects(cir)
        .Where(node => node["k"]?.GetValue<string>() == "enumBits")
        .Select(node => (
            Enum: node["type"]?["name"]?.GetValue<string>() ?? "<missing>",
            Underlying: node["underlying"]?["name"]?.GetValue<string>() ?? "<missing>"))
        .ToHashSet();
    var expectedRepresentations = new[]
    {
        ("FlagsInterop.AccessFlags", "System.Int32"),
        ("FlagsInterop.SByteFlags", "System.SByte"),
        ("FlagsInterop.ByteFlags", "System.Byte"),
        ("FlagsInterop.Int16Flags", "System.Int16"),
        ("FlagsInterop.UInt16Flags", "System.UInt16"),
        ("FlagsInterop.Int32Flags", "System.Int32"),
        ("FlagsInterop.UInt32Flags", "System.UInt32"),
        ("FlagsInterop.Int64Flags", "System.Int64"),
        ("FlagsInterop.UInt64Flags", "System.UInt64"),
        ("FlagsInterop.GenericFlagsContainer`1+NestedFlags", "System.Int32"),
        ("System.Reflection.BindingFlags", "System.Int32"),
    }.ToHashSet();
    Require(representations.SetEquals(expectedRepresentations),
        "CIR enumBits does not preserve every tested CLR enum representation");
}

static IEnumerable<JsonObject> DescendantObjects(JsonNode node)
{
    if (node is JsonObject obj)
    {
        yield return obj;
        foreach (var value in obj.Select(pair => pair.Value).Where(value => value is not null))
            foreach (var descendant in DescendantObjects(value!))
                yield return descendant;
    }
    else if (node is JsonArray array)
        foreach (var value in array.Where(value => value is not null))
            foreach (var descendant in DescendantObjects(value!))
                yield return descendant;
}

static void VerifyNonNullBounds(string path)
{
    const string package = "roundtrip.nonnullbounds";
    using var archive = ZipFile.OpenRead(path);
    var fragment = archive.Entries.Where(entry => entry.FullName.EndsWith(".knm", StringComparison.Ordinal))
        .Select(entry => { using var stream = entry.Open(); return KlibFixture.Read(stream); })
        .Single(fragment => fragment.FqName == package);
    void Check(TypeParameter parameter, bool nullable, string context)
    {
        // KLIB omits the implicit Any? upper bound; an explicit non-null Any must not use that encoding.
        if (nullable && parameter.UpperBound.Count == 0) return;
        Require(parameter.UpperBound.Count == 1, context + " must have one Kotlin upper bound");
        var bound = parameter.UpperBound[0];
        Require(bound.HasClassName && QualifiedName(fragment, bound.ClassName) == "kotlin.Any"
            && bound.Nullable == nullable, context + " lost its source upper-bound nullability");
    }
    foreach (var name in new[] { "nonNull", "nullable", "unconstrained" })
        Check(fragment.Package.Function.Single(f => String(fragment, f.Name) == name).TypeParameter.Single(),
            name != "nonNull", name);
    foreach (var name in new[] { "NonNullBox", "NullableBox" })
        Check(Class(fragment, package + "." + name).TypeParameter.Single(), name == "NullableBox", name);
    foreach (var owner in new[] { "BoundSlot", "BoundBase" })
        foreach (var method in new[] { "read", "delayed" })
            Check(Class(fragment, package + "." + owner).Function
                .Single(f => String(fragment, f.Name) == method).TypeParameter.Single(), false, owner + "." + method);
}

static void VerifyKlibPackageProperties(string path, string packageName, IReadOnlyList<string> expectedNames)
{
    using var archive = ZipFile.OpenRead(path);
    var fragments = archive.Entries
        .Where(entry => entry.FullName.EndsWith(".knm", StringComparison.Ordinal))
        .Select(entry =>
        {
            using var stream = entry.Open();
            return KlibFixture.Read(stream);
        })
        .Where(fragment => fragment.FqName == packageName)
        .ToArray();
    if (fragments.Length != 1)
        throw new InvalidDataException(
            $"expected one package fragment '{packageName}', found {fragments.Length}");
    var fragment = fragments[0];
    var actual = fragment.Package.Property.Select(property => String(fragment, property.Name))
        .OrderBy(name => name, StringComparer.Ordinal).ToArray();
    var expected = expectedNames.OrderBy(name => name, StringComparer.Ordinal).ToArray();
    if (!actual.SequenceEqual(expected, StringComparer.Ordinal))
        throw new InvalidDataException(
            $"{packageName} property surface [{string.Join(", ", actual)}] != " +
            $"[{string.Join(", ", expected)}]");
    var functionCollisions = fragment.Package.Function
        .Select(function => String(fragment, function.Name))
        .Where(expectedNames.Contains)
        .OrderBy(name => name, StringComparer.Ordinal)
        .ToArray();
    if (functionCollisions.Length != 0)
        throw new InvalidDataException(
            $"{packageName} properties also leaked as functions [{string.Join(", ", functionCollisions)}]");
}

static void VerifyInnerSourceParameters(string path)
{
    const string ns = "roundtrip.innersourceparameters";
    using var archive = ZipFile.OpenRead(path);
    var fragments = archive.Entries.Where(entry => entry.FullName.EndsWith(".knm", StringComparison.Ordinal))
        .Select(entry => { using var stream = entry.Open(); return KlibFixture.Read(stream); })
        .Where(fragment => fragment.FqName == ns).ToArray();
    Require(fragments.Length == 1, "inner source parameter fixture package must be unique");
    var fragment = fragments[0];
    TypeParameter Parameter(string suffix, int id, TypeParameter.Types.Variance variance)
    {
        var declaration = fragment.Class.Single(type => QualifiedName(fragment, type.FqName) == ns + "." + suffix);
        Require(declaration.TypeParameter.Count == 1, suffix + " must own exactly one source parameter");
        var parameter = declaration.TypeParameter[0];
        Require(parameter.Id == id && parameter.Variance == variance,
            suffix + " source parameter index/variance must survive enclosing companion slots");
        return parameter;
    }
    Parameter("Owner.Covariant", 1, TypeParameter.Types.Variance.Out);
    Parameter("Owner.Contravariant", 1, TypeParameter.Types.Variance.In);
    Parameter("Owner.Middle.Leaf", 2, TypeParameter.Types.Variance.Out);
    var bounded = Parameter("Owner.Bounded", 1, TypeParameter.Types.Variance.Inv);
    Require(bounded.UpperBound.Count == 1, "inner B must retain exactly one source bound");
    var bound = bounded.UpperBound[0];
    Require(bound.HasClassName && QualifiedName(fragment, bound.ClassName) == ns + ".Node"
        && bound.Argument.Count == 1 && bound.Argument[0].Type is { } argument
        && argument.HasTypeParameter && argument.TypeParameter == bounded.Id,
        "inner B bound must be Node<B>, not an erased star or physical companion");
    foreach (var suffix in new[] { "Marked", "Projected", "Dependent" })
    {
        var declaration = fragment.Class.Single(type =>
            QualifiedName(fragment, type.FqName) == ns + ".Owner." + suffix);
        Require(declaration.TypeParameter.Count == 2, suffix + " must retain exactly B and C");
        var first = declaration.TypeParameter.Single(parameter => parameter.Id == 1);
        var second = declaration.TypeParameter.Single(parameter => parameter.Id == 2);
        Require(second.UpperBound.Count == 0, suffix + " must not move B's bound onto unconstrained C");
        Require(first.UpperBound.Count == 1, suffix + " B must retain its source bound");
        var constraint = first.UpperBound[0];
        Require(constraint.HasClassName && QualifiedName(fragment, constraint.ClassName) == ns + ".Marker"
            && constraint.Argument.Count == 1, suffix + " must retain Marker source identity");
        var arg = constraint.Argument[0];
        var argumentType = arg.Type
            ?? throw new InvalidDataException(suffix + " bound argument must not collapse to a star");
        if (suffix == "Marked")
            Require(argumentType.HasClassName && QualifiedName(fragment, argumentType.ClassName) == "kotlin.Int"
                && argumentType.Nullable, "Marked bound must retain Int?");
        else
        {
            Require(arg.Projection == DotKt.Klib.Metadata.Type.Types.Argument.Types.Projection.Out,
                suffix + " must retain its use-site out projection");
            Require(suffix == "Dependent"
                ? argumentType.HasTypeParameter && argumentType.TypeParameter == second.Id
                : argumentType.HasClassName && QualifiedName(fragment, argumentType.ClassName) == "kotlin.String",
                suffix + " bound must retain its source argument");
        }
    }
}

static void VerifyKlibPackageNullableMethodBound(string path, string packageName, string functionName)
{
    using var archive = ZipFile.OpenRead(path);
    var fragments = archive.Entries
        .Where(entry => entry.FullName.EndsWith(".knm", StringComparison.Ordinal))
        .Select(entry =>
        {
            using var stream = entry.Open();
            return KlibFixture.Read(stream);
        })
        .Where(fragment => fragment.FqName == packageName)
        .ToArray();
    Require(fragments.Length == 1,
        $"expected one package fragment '{packageName}', found {fragments.Length}");
    var fragment = fragments[0];
    var functions = fragment.Package.Function
        .Where(function => String(fragment, function.Name) == functionName)
        .ToArray();
    Require(functions.Length == 1,
        $"expected one package function '{packageName}.{functionName}', found {functions.Length}");
    var function = functions[0];
    Require(function.TypeParameter.Count == 2,
        $"{packageName}.{functionName} must have two type parameters");
    var owner = function.TypeParameter[0];
    var dependent = function.TypeParameter[1];
    Require(owner.Id != dependent.Id, $"{packageName}.{functionName} reused its first parameter ID");
    Require(owner.UpperBound.Count == 0,
        $"{packageName}.{functionName} T unexpectedly has an explicit upper bound");
    Require(dependent.UpperBound.Count == 1,
        $"{packageName}.{functionName} E must have exactly one upper bound");
    var bound = dependent.UpperBound[0];
    Require(bound.HasTypeParameter && bound.TypeParameter == owner.Id && bound.Nullable,
        $"{packageName}.{functionName} E bound must be nullable T");
}

static void VerifyKlibClassDeclaredOverrideNullableMethodBound(
    string path,
    string className,
    string functionName)
{
    using var archive = ZipFile.OpenRead(path);
    foreach (var fragment in archive.Entries
                 .Where(entry => entry.FullName.EndsWith(".knm", StringComparison.Ordinal))
                 .Select(entry =>
                 {
                     using var stream = entry.Open();
                     return KlibFixture.Read(stream);
                 }))
    {
        var declaration = fragment.Class.FirstOrDefault(candidate =>
            QualifiedName(fragment, candidate.FqName) == className);
        if (declaration is null) continue;
        var functions = declaration.Function.Where(function =>
                String(fragment, function.Name) == functionName)
            .ToArray();
        Require(functions.Length == 1,
            $"expected one authored override '{className}.{functionName}', found {functions.Length}");
        var function = functions[0];
        Require(((function.Flags >> 6) & 3) == 0,
            $"{className}.{functionName} authored override was projected as a fake override");
        Require(function.TypeParameter.Count == 1,
            $"{className}.{functionName} authored override must have one method type parameter");
        var dependent = function.TypeParameter[0];
        Require(dependent.UpperBound.Count == 1,
            $"{className}.{functionName} authored override must have exactly one upper bound");
        var bound = dependent.UpperBound[0];
        Require(bound.HasTypeParameter && bound.TypeParameter == 0 && bound.Nullable,
            $"{className}.{functionName} authored override bound must be nullable owner T");
        return;
    }
    throw new InvalidDataException($"class '{className}' not found in KLIB");
}

static void VerifyKlibCSharpExtensionShape(
    string path,
    string packageName,
    string className,
    string functionName)
{
    using var archive = ZipFile.OpenRead(path);
    var fragments = archive.Entries
        .Where(entry => entry.FullName.EndsWith(".knm", StringComparison.Ordinal))
        .Select(entry =>
        {
            using var stream = entry.Open();
            return KlibFixture.Read(stream);
        })
        .ToArray();
    var matchingFragments = fragments.Where(candidate => candidate.FqName == packageName).ToArray();
    Require(matchingFragments.Length == 1,
        $"expected one package fragment '{(packageName.Length == 0 ? "<root>" : packageName)}', " +
        $"found {matchingFragments.Length}; available packages: " +
        $"[{string.Join(", ", fragments.Select(candidate => candidate.FqName.Length == 0 ? "<root>" : candidate.FqName).OrderBy(name => name, StringComparer.Ordinal))}]");
    var fragment = matchingFragments[0];
    var matchingClasses = fragment.Class
        .Where(candidate => QualifiedName(fragment, candidate.FqName) == className)
        .ToArray();
    Require(matchingClasses.Length == 1,
        $"expected one class '{className}' in package '{(packageName.Length == 0 ? "<root>" : packageName)}', " +
        $"found {matchingClasses.Length}; available classes: " +
        $"[{string.Join(", ", fragment.Class.Select(candidate => QualifiedName(fragment, candidate.FqName)).OrderBy(name => name, StringComparer.Ordinal))}]");
    var declaration = matchingClasses[0];
    // The fixture method is deliberately unique by source name. Both declarations were built with this fragment's
    // one NameTable, so protobuf Type equality below compares the same classifier-id universe.
    var members = declaration.Function.Where(candidate => String(fragment, candidate.Name) == functionName).ToArray();
    var extensions = fragment.Package.Function.Where(candidate => String(fragment, candidate.Name) == functionName).ToArray();
    Require(members.Length == 1 && extensions.Length == 1,
        $"expected one static and one extension view of '{functionName}', found {members.Length}/{extensions.Length}");
    var member = members[0];
    var extension = extensions[0];

    Require(member.ReceiverType is null && (member.Flags & IsStaticFunctionFlag) != 0,
        $"{className}.{functionName} must be an ordinary static member, not an extension declaration");
    Require(extension.ReceiverType is not null && (extension.Flags & IsStaticFunctionFlag) == 0,
        $"{packageName}.{functionName} must be the one namespace-scoped extension declaration");
    Require(member.ValueParameter.Count == extension.ValueParameter.Count + 1 &&
            member.ValueParameter[0].Type.Equals(extension.ReceiverType) &&
            member.ValueParameter.Skip(1).Select(parameter => parameter.Type)
                .SequenceEqual(extension.ValueParameter.Select(parameter => parameter.Type)),
        $"{className}.{functionName} static and extension views do not describe the same CLR signature");
    Require(!fragments.Any(candidate => candidate.FqName == className),
        $"synthetic container-named package '{className}' duplicates the extension declaration");
}

static void VerifyExtensionMemberDeltas(string producerPath)
{
    using var pe = new PEReader(File.OpenRead(producerPath));
    var md = MetadataAttributes.ReadImage(pe);
    var attributes = new MetadataAttributes(md);
    // Follow the source property to its actual getter, never the C# extension wrapper.
    var fragments = attributes.ReadDeclarations().Parts.Select(part => part.Message);
    foreach (var name in new[] { "later", "annotatedLateinitStorage" })
    {
        var getter = (from part in fragments
                      from property in part.Package.Property
                      where part.Strings.String[property.Name] == name
                      from link in property.CompilerPluginData
                      where part.Strings.String[link.PluginId] == "dotkt.binding"
                      select link.Data).Single();
        var token = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(getter.Span);
        var edge = attributes.Member((MethodDefinitionHandle)MetadataTokens.EntityHandle(token))?.LateinitState
            ?? throw new InvalidOperationException($"{name} has no state query");
        var query = md.GetMethodDefinition(UnsafeCarrierInspector.SelectStateQuery(edge));
        Require((query.Attributes & MethodAttributes.Static) != 0, $"{name} requires a static query");
    }
}

static void VerifyCovariantPropertyBridge(string producerPath)
{
    using var stream = File.OpenRead(producerPath);
    using var pe = new PEReader(stream);
    var md = MetadataAttributes.ReadImage(pe);
    var attributes = new MetadataAttributes(md);
    Verify("CovariantPropertyImplementation", "covariantValue");
    Verify("CovariantExtensionPropertyImplementation", "covariantExtensionValue");

    void Verify(string ownerName, string propertyName)
    {
        var ownerHandle = md.TypeDefinitions.Single(handle =>
            md.GetString(md.GetTypeDefinition(handle).Name) == ownerName);
        var owner = md.GetTypeDefinition(ownerHandle);
        var methodImplBodies = owner.GetMethodImplementations()
            .Select(handle => md.GetMethodImplementation(handle).MethodBody)
            .Where(handle => handle.Kind == HandleKind.MethodDefinition)
            .Select(handle => (MethodDefinitionHandle)handle)
            .ToArray();
        var getters = owner.GetProperties().Where(handle =>
                md.GetString(md.GetPropertyDefinition(handle).Name) == propertyName)
            .Select(handle => md.GetPropertyDefinition(handle).GetAccessors().Getter)
            .ToArray();
        var bridges = getters.Where(methodImplBodies.Contains).Distinct().ToArray();
        Require(bridges.Length == 1,
            $"covariant property '{ownerName}.{propertyName}' has no unique associated MethodImpl getter");
        var bridge = bridges.Single();
        var associated = getters.Count(getter => getter == bridge);
        Require(associated == 1,
            $"covariant property '{ownerName}.{propertyName}' MethodImpl bridge has no exact CLR Property/MethodSemantics association");
        var source = attributes.Member(bridge)?.Accessor?.SourceAssociation;
        Require(source is not null && owner.GetMethods().Any(method =>
                method != bridge && attributes.Member(method)?.Accessor is { Kind: "get" } accessor &&
                accessor.Association == source),
            $"covariant property '{ownerName}.{propertyName}' MethodImpl bridge lost its source accessor edge");
        Require(methodImplBodies.Contains(bridge),
            $"covariant property '{ownerName}.{propertyName}' MethodImpl is not wired to its associated bridge body; bodies: " +
            string.Join(", ", methodImplBodies.Select(handle =>
                md.GetString(md.GetMethodDefinition(handle).Name))));
    }
}

// The reverse enumerator bridge (#139/#400) is a physical ABI bir2cir states in CIR, so its shape is a metadata
// contract, not merely a behavioral one: a producer whose adapter went public, got duplicated, or lost a MethodImpl
// row would still enumerate correctly from Kotlin while breaking what the assembly promises .NET consumers.
static void VerifyReverseEnumeratorBridge(string producerPath)
{
    const string adapter = "dotkt$EnumeratorOverKotlinIterator`1";
    const string enumerableT = "System.Collections.Generic.IEnumerable`1";
    const string enumerable = "System.Collections.IEnumerable";
    const string enumeratorT = "System.Collections.Generic.IEnumerator`1";
    const string enumerator = "System.Collections.IEnumerator";
    const string disposable = "System.IDisposable";
    const string erasedEnumerator = "DotKt.Runtime.CompilerServices.KotlinErasedEnumerator";
    using var stream = File.OpenRead(producerPath);
    using var pe = new PEReader(stream);
    var md = MetadataAttributes.ReadImage(pe);

    // ONE module-private adapter. Its CLR identity appears in no signature, so the assembly must not export it, and
    // a second copy would mean the synthesis fired per file instead of per module.
    var adapters = md.TypeDefinitions
        .Where(handle => md.GetString(md.GetTypeDefinition(handle).Name) == adapter).ToArray();
    Require(adapters.Length == 1,
        $"expected exactly one '{adapter}' TypeDef in the producer assembly, found {adapters.Length}");
    var adapterDefinition = md.GetTypeDefinition(adapters[0]);
    Require((adapterDefinition.Attributes & TypeAttributes.VisibilityMask) == TypeAttributes.NotPublic,
        $"'{adapter}' must be assembly-private; it is {adapterDefinition.Attributes}");
    Require((adapterDefinition.Attributes & TypeAttributes.Sealed) != 0, $"'{adapter}' must be sealed");
    Require(HasAttribute(md, adapters[0], "System.Runtime.CompilerServices.CompilerGeneratedAttribute"),
        $"'{adapter}' must carry [CompilerGenerated] so dll2klib excludes it by attribute, not by name");
    Require(adapterDefinition.GetGenericParameters().Count == 1, $"'{adapter}' must have exactly one type parameter");
    var adapterFaces = adapterDefinition.GetInterfaceImplementations()
        .Select(handle => StripArities(TypeName(md, DeclarationOwner(md.GetInterfaceImplementation(handle).Interface))))
        .OrderBy(name => name, StringComparer.Ordinal).ToArray();
    Require(adapterFaces.SequenceEqual(new[]
        {
            StripArities(enumeratorT), StripArities(disposable), enumerator, erasedEnumerator,
        }.OrderBy(name => name, StringComparer.Ordinal), StringComparer.Ordinal),
        $"'{adapter}' interface set is [{string.Join(", ", adapterFaces)}]");
    RequireMethodImpls(adapters[0], adapter, new[]
    {
        (enumerator, "MoveNext"), (enumeratorT, "get_Current"), (enumerator, "get_Current"),
        (enumerator, "Reset"), (disposable, "Dispose"), (erasedEnumerator, "dotktCurrentValue"),
    });

    // The implementer's two halves. `TrackedBag` is the cross-module fixture; its `iterator()` is Kotlin's only
    // iteration member, so both CLR enumerable slots exist solely because bir2cir stated them.
    var bagHandle = md.TypeDefinitions.Single(handle =>
        StripArities(TypeName(md, handle)) == "roundtrip.collslots.TrackedBag");
    var bag = md.GetTypeDefinition(bagHandle);
    foreach (var name in new[] { "GetEnumerator", "dotkt$NonGenericGetEnumerator" })
        Require(bag.GetMethods().Any(handle => md.GetString(md.GetMethodDefinition(handle).Name) == name),
            $"'TrackedBag' is missing the synthesized '{name}'");
    RequireMethodImpls(bagHandle, "TrackedBag", new[]
    {
        (enumerableT, "GetEnumerator"), (enumerable, "GetEnumerator"),
    });

    void RequireMethodImpls(TypeDefinitionHandle handle, string owner, (string Owner, string Member)[] expected)
    {
        var rows = md.GetTypeDefinition(handle).GetMethodImplementations()
            .Select(md.GetMethodImplementation)
            .Select(row => row.MethodDeclaration.Kind == HandleKind.MemberReference
                ? (Owner: StripArities(TypeName(md,
                        DeclarationOwner(md.GetMemberReference((MemberReferenceHandle)row.MethodDeclaration).Parent))),
                    Member: md.GetString(md.GetMemberReference((MemberReferenceHandle)row.MethodDeclaration).Name))
                : (Owner: "", Member: ""))
            .ToArray();
        foreach (var (declaringOwner, member) in expected)
            Require(rows.Any(row => row.Owner == StripArities(declaringOwner) && row.Member == member),
                $"'{owner}' has no MethodImpl for {declaringOwner}::{member}; rows: " +
                string.Join(", ", rows.Select(row => row.Owner + "::" + row.Member)));
    }

    // A constructed generic interface — as an InterfaceImpl face or as a MethodImpl declaration's parent — is a
    // TypeSpec; the type it names is the TypeRef/TypeDef its signature blob opens with.
    EntityHandle DeclarationOwner(EntityHandle parent) => parent.Kind == HandleKind.TypeSpecification
        ? TypeSpecificationTarget(md, (TypeSpecificationHandle)parent)
        : parent;
}

// The TypeRef/TypeDef a TypeSpec's signature is built over. Reads the generic-instantiation head directly rather
// than decoding the whole signature: the assertion is about WHICH interface declares the slot, not its arguments.
static EntityHandle TypeSpecificationTarget(MetadataReader md, TypeSpecificationHandle handle)
{
    var blob = md.GetBlobReader(md.GetTypeSpecification(handle).Signature);
    while (blob.RemainingBytes > 0)
    {
        var code = blob.ReadCompressedInteger();
        if (code == (int)SignatureTypeCode.GenericTypeInstance) continue;
        if (code == 0x11 || code == 0x12) return blob.ReadTypeHandle();   // ELEMENT_TYPE_VALUETYPE / _CLASS
        break;
    }
    return default;
}

static void VerifyOwnershipLayerBoundary(string birPath, string cirPath)
{
    static JsonObject Root(string path) => JsonNode.Parse(File.ReadAllText(path)) as JsonObject
        ?? throw new InvalidDataException($"{path} is not a JSON object");
    static JsonArray Types(JsonObject root) => root["types"] as JsonArray
        ?? throw new InvalidDataException("compiler artifact has no types array");
    static string? Text(JsonNode? node) => (node as JsonValue)?.GetValue<string>();
    static IEnumerable<JsonObject> Objects(JsonNode? node)
    {
        if (node is JsonObject obj)
        {
            yield return obj;
            // A declaration-owned default emits its lexical declarations in the producer's evaluator.
            // A splice payload emits them only in the consuming executable graph.
            foreach (var (key, child) in obj)
            {
                if (key == "defaultBir" && child?["declarationOwned"]?.GetValue<bool>() != true) continue;
                foreach (var nested in Objects(child)) yield return nested;
            }
        }
        else if (node is JsonArray array)
            foreach (var child in array)
                foreach (var nested in Objects(child)) yield return nested;
    }

    var bir = Root(birPath);
    var cir = Root(cirPath);
    var birRichEnum = Types(bir).OfType<JsonObject>().Single(type =>
        Text(type["name"]) == "roundtrip.ownership.OwnedRichEnum");
    bool SelectsGeneratedApi(JsonObject map, string operation, int arity) =>
        Text(map[operation]) is { Length: > 0 } id &&
        birRichEnum["methods"] is JsonArray methods && methods.OfType<JsonObject>()
            .Count(method => Text(method["declarationId"]) == id) == 1 && methods.OfType<JsonObject>().Any(method =>
                Text(method["declarationId"]) == id && Text(method["name"]) == operation &&
                method["generated"]?.GetValue<bool>() == true && method["static"]?.GetValue<bool>() == true &&
                method["params"] is JsonArray parameters && parameters.Count == arity);
    bool SelectsField(JsonNode? link, string name) => Text(link) is { Length: > 0 } id &&
        birRichEnum["fields"]!.AsArray().OfType<JsonObject>().Single(f => Text(f["declarationId"]) == id)["name"]!.GetValue<string>() == name;
    Require(birRichEnum["enumRich"] is JsonValue richFlag && richFlag.GetValue<bool>() &&
            birRichEnum["richEnum"] is JsonObject richFact &&
            richFact["entries"] is JsonArray richEntries && richEntries.Count == 1 &&
            richEntries[0] is JsonObject richEntry && Text(richEntry["name"]) == "FIRST" &&
            SelectsField(richEntry["field"], "FIRST") && SelectsField(richFact["name"], "__name") &&
            SelectsField(richFact["ordinal"], "__ordinal") && SelectsGeneratedApi(richFact, "values", 0) &&
            SelectsGeneratedApi(richFact, "valueOf", 1),
        "kotc did not identify the rich-enum fields and generated API declarations");
    var birOwnedTypes = Types(bir).OfType<JsonObject>()
        .Where(t => Text(t["semanticOwner"]) is not null)
        .ToArray();
    Require(birOwnedTypes.Length >= 5, "ownership fixture has an incomplete semantic child set");

    var cirTypes = Types(cir).OfType<JsonObject>()
        .ToDictionary(t => Text(t["name"])!, StringComparer.Ordinal);
    var definitions = cirTypes.Values.Where(type => type["definitionKey"] != null)
        .ToDictionary(type => Text(type["definitionKey"])!, type => Text(type["name"])!);
    var staticOwners = new Dictionary<string, string>(StringComparer.Ordinal);
    foreach (var type in cirTypes.Values)
        foreach (var attribute in (type["attrs"] as JsonArray ?? []).OfType<JsonObject>())
            if (Text(attribute["attr"]?["name"]) == TypeMetadataCodec.AttributeName)
            {
                var arity = (type["typeParams"] as JsonArray)?.Count ?? 0;
                arity += (type["capturedTypeParams"] as JsonArray)?.Count ?? 0;
                var payload = TypeMetadataCodec.Decode(Convert.FromBase64String(Text(attribute["args"]?[0]?["bytes"])!), arity);
                if (payload.Statics != null)
                    staticOwners.Add(definitions[Text(attribute["args"]?[0]?["tokenKeys"]?[0])!], Text(type["name"])!);
            }
    Require(cirTypes.ContainsKey("roundtrip.ownership.OwnedRichEnum"), "CIR lost the rich-enum type");
    foreach (var semantic in birOwnedTypes)
    {
        var name = Text(semantic["name"])!;
        var owner = Text(semantic["semanticOwner"])!;
        Require(cirTypes.TryGetValue(name, out var physical), $"CIR lost semantic child {name}");
        var expectedOwner = semantic["generated"]?.GetValue<bool>() != true
            && semantic["mods"]?["inner"]?.GetValue<bool>() != true
            && staticOwners.TryGetValue(owner, out var carrier) ? carrier : owner;
        Require(Text(physical!["nestedIn"]) == expectedOwner,
            $"bir2cir did not nest {name} under its physical owner {expectedOwner}");
    }
    Require(cirTypes.Values.Count(t => Text(t["nestedIn"]) == "roundtrip.ownership.Owner" &&
            t["generated"] is JsonValue generated && generated.TryGetValue<bool>(out var isGenerated) && isGenerated) >= 3,
        "local/anonymous/closure synthesis did not preserve Owner as its physical owner");

    var birLocalDeclarations = Objects(bir)
        .Where(node => Text(node["k"]) == "localFun")
        .ToArray();
    Require(birLocalDeclarations.Length >= 5, "ownership fixture has no lexical local-function declarations");
    Require((bir["methods"] as JsonArray ?? []).OfType<JsonObject>()
            .All(method => !Text(method["name"])!.StartsWith("dotkt$local", StringComparison.Ordinal)),
        "kotc flattened a local function onto the file facade");
    var declarationIds = birLocalDeclarations.Select(local => Text(local["id"])!).ToArray();
    Require(declarationIds.Distinct(StringComparer.Ordinal).Count() == declarationIds.Length,
        "BIR local-function declaration ids are not unique within the file");
    Require(birLocalDeclarations.All(local => local["decl"] is JsonObject declaration
            && Text(declaration["sourceName"]) is not null
            && declaration["name"] is null && declaration["semanticOwner"] is null),
        "kotc chose a CLR method name or physical owner for a lexical local function");
    var localUses = Objects(bir)
        .Where(node => Text(node["k"]) is "callLocal" or "localFunRef")
        .ToArray();
    Require(localUses.Length >= birLocalDeclarations.Length
            && localUses.All(use => declarationIds.Contains(Text(use["id"]), StringComparer.Ordinal)),
        "BIR local-function reference is not linked to an explicit declaration id");

    var physicalLocalMethods = (cir["methods"] as JsonArray ?? []).OfType<JsonObject>()
        .Concat(cirTypes.Values.SelectMany(type =>
            (type["methods"] as JsonArray ?? []).OfType<JsonObject>()))
        .Where(method => Text(method["name"])?.StartsWith("dotkt$local", StringComparison.Ordinal) == true)
        .ToArray();
    var primaryLocalMethods = physicalLocalMethods
        .Where(method => !Text(method["name"])!.EndsWith("$dotkt_suspend", StringComparison.Ordinal))
        .ToArray();
    Require(primaryLocalMethods.Length == birLocalDeclarations.Length,
        "bir2cir did not materialize exactly one primary CLR MethodDef per lexical local function");

    static bool IsMethodSlot(JsonNode? node, int slot) => node is JsonObject type
        && Text(type["t"]) == "tv" && Text(type["scope"]) == "method"
        && type["i"] is JsonValue index && index.TryGetValue<int>(out var value) && value == slot;
    static bool IsOpaqueSlot(JsonNode? node) => Text(node?["t"]) == "fqn"
        && Text(node?["name"]) is "object" or "System.Object";
    static JsonObject SourceParameter(JsonObject parameter)
    {
        var attribute = parameter["attrs"]!.AsArray().OfType<JsonObject>().Single(attribute =>
            Text(attribute["attr"]?["name"]) == SlotMetadataCodec.AttributeName);
        var slot = SlotMetadataCodec.Decode(Convert.FromBase64String(Text(attribute["args"]?[0]?["bytes"])!),
            SlotMetadataTarget.Parameter);
        return JsonNode.Parse(TypeNode.ToJson(slot.Exact!))!.AsObject();
    }
    var sparseLocal = primaryLocalMethods.Single(method =>
        Objects(method).Any(node => Text(node["k"]) == "callStatic" && Text(node["method"]) == "selectSecond"));
    Require(Text(sparseLocal["name"])!.EndsWith("_read", StringComparison.Ordinal)
            && sparseLocal["typeParams"] is JsonArray typeParameters && typeParameters.Count == 2,
        "sparse local-function fixture did not materialize as the expected generic read method");
    Require(IsOpaqueSlot(sparseLocal["ret"])
            && sparseLocal["params"] is JsonArray sparseParams
            && sparseParams.OfType<JsonObject>().All(parameter => IsOpaqueSlot(parameter["type"])
                && IsMethodSlot(SourceParameter(parameter), 0)),
        "opaque local parameters lost the compacted source-generic frame");
    var selectSecondCall = Objects(sparseLocal)
        .Single(node => Text(node["k"]) == "callStatic" && Text(node["method"]) == "selectSecond");
    var selectedParameters = cir["methods"]!.AsArray().OfType<JsonObject>()
        .Single(method => Text(method["name"]) == "selectSecond")["params"]!.AsArray();
    static bool IsOpaqueParameter(JsonNode? node) => IsOpaqueSlot(node)
        || Text(node?["t"]) == "mod" && node?["req"]?.GetValue<bool>() == false
        && Text(node?["m"]?["name"])?.StartsWith("DotKt.Runtime.CompilerServices.$Signature$", StringComparison.Ordinal) == true
        && IsOpaqueSlot(node?["of"]);
    Require(selectSecondCall["sig"] is JsonArray calleeSignature
            && calleeSignature.Count == 2 && calleeSignature.All(IsOpaqueParameter)
            && selectedParameters.Count == 2
            && calleeSignature.Zip(selectedParameters, (type, p) => JsonNode.DeepEquals(type, p?["type"])).All(equal => equal)
            && selectSecondCall["typeArgs"] is JsonArray suppliedTypeArguments
            && suppliedTypeArguments.Count == 4 && IsMethodSlot(suppliedTypeArguments[1], 0)
            && IsMethodSlot(suppliedTypeArguments[3], 1)
            && Text(suppliedTypeArguments[0]?["name"]) == "kotlin.Unit"
            && Text(suppliedTypeArguments[2]?["name"]) == "kotlin.Unit",
        "local-method frame compaction rewrote the callee declaration frame or missed the supplied type argument");
}

static void VerifyOwnershipDll(string path)
{
    using var stream = File.OpenRead(path);
    // Keep the backing stream available because the volatile-prefix assertion below reads a method body as well as
    // metadata. A metadata-only prefetch intentionally makes PE section data unavailable.
    using var pe = new PEReader(stream);
    var md = MetadataAttributes.ReadImage(pe);
    var richEnumAttributeDefinition = md.TypeDefinitions.Single(h => DefinitionName(md, h) == EnumRuntimeApi);
    Require(HasAttribute(md, richEnumAttributeDefinition,
            "System.Runtime.CompilerServices.CompilerGeneratedAttribute"),
        "KotlinEnumRuntimeApiAttribute is not a compiler-generated trusted carrier definition");
    var richEnum = md.TypeDefinitions.Single(h =>
        StripArities(DefinitionName(md, h)) == "roundtrip.ownership.OwnedRichEnum");
    var richEnumDefinition = md.GetTypeDefinition(richEnum);
    var typeFacts = new MetadataAttributes(md);
    Require(typeFacts.PhysicalTypeFacts(richEnum)?.RichEnum == null &&
            typeFacts.RichEnums[richEnum].Entries is [{ Name: "FIRST" } entry] &&
            md.GetString(md.GetFieldDefinition(entry.Field).Name) == "FIRST",
        "FIR enum entry is missing its FieldDef edge or duplicated in ABI metadata");
    var apiAttribute = richEnumDefinition.GetCustomAttributes().Select(md.GetCustomAttribute)
        .Single(attribute => AttributeName(md, attribute) == EnumRuntimeApi);
    var apiArgs = md.GetBlobReader(apiAttribute.Value);
    Require(apiArgs.ReadUInt16() == 1 && apiArgs.ReadSerializedString() == "values" &&
            apiArgs.ReadSerializedString() == "valueOf" && apiArgs.ReadUInt16() == 0 && apiArgs.RemainingBytes == 0,
        "producer DLL lost the selected rich-enum CLR API");
    var richEntryField = richEnumDefinition.GetFields().Single(field =>
        md.GetString(md.GetFieldDefinition(field).Name) == "FIRST");
    Require((md.GetFieldDefinition(richEntryField).Attributes &
            (FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.InitOnly)) ==
            (FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.InitOnly),
        "rich-enum singleton entry is not a public static initonly physical field");
    foreach (var metadataFieldName in new[] { "__name", "__ordinal" })
    {
        var metadataField = richEnumDefinition.GetFields().Single(field =>
            md.GetString(md.GetFieldDefinition(field).Name) == metadataFieldName);
        var attributes = md.GetFieldDefinition(metadataField).Attributes;
        Require((attributes & (FieldAttributes.Public | FieldAttributes.InitOnly)) ==
                    (FieldAttributes.Public | FieldAttributes.InitOnly) &&
                (attributes & FieldAttributes.Static) == 0,
            $"rich-enum metadata field {metadataFieldName} is not public instance initonly");
    }
    foreach (var api in new[] { "values", "valueOf" })
    {
        var method = richEnumDefinition.GetMethods().Single(handle =>
            md.GetString(md.GetMethodDefinition(handle).Name) == api);
        Require(HasMethodAttribute(md, method, "System.Runtime.CompilerServices.CompilerGeneratedAttribute"),
            $"rich-enum physical API '{api}' is not marked compiler-generated");
    }
    var owner = md.TypeDefinitions.Single(h => StripArities(DefinitionName(md, h)) == "roundtrip.ownership.Owner");
    var ownerDef = md.GetTypeDefinition(owner);
    var ownerChildren = ownerDef.GetNestedTypes().ToArray();
    var staticOwner = md.TypeDefinitions.Single(h => typeFacts.TypeFacts(h)?.Statics?.Owner == "roundtrip.ownership.Owner");
    Require(md.GetTypeDefinition(staticOwner).GetGenericParameters().Count == 0,
        "generic Owner's static carrier captures an unrelated type parameter");
    var nested = md.GetTypeDefinition(staticOwner).GetNestedTypes().Single(h =>
        md.GetString(md.GetTypeDefinition(h).Name).Split('`')[0] == "Nested");
    Require(md.GetTypeDefinition(nested).GetGenericParameters().Count == 0,
        "ordinary Kotlin nested class captures the generic source owner's frame");
    Require(!ownerChildren.Any(h => md.GetString(md.GetTypeDefinition(h).Name).Split('`')[0] == "Nested"),
        "non-inner Nested remains physically enclosed by generic Owner");
    var inner = ownerChildren.Single(h => md.GetString(md.GetTypeDefinition(h).Name).Split('`')[0] == "Inner");
    Require(md.GetTypeDefinition(inner).GetGenericParameters().Count == 2,
        "inner class did not re-declare the generic owner's capture slot");

    var shadowOwner = md.TypeDefinitions.Single(h =>
        StripArities(DefinitionName(md, h)) == "roundtrip.ownership.ShadowOwner");
    var shadowEntry = md.GetTypeDefinition(shadowOwner).GetNestedTypes().Single(h =>
        md.GetString(md.GetTypeDefinition(h).Name).Split('`')[0] == "Entry");
    var shadowParameters = md.GetTypeDefinition(shadowEntry).GetGenericParameters()
        .Select(h => md.GetString(md.GetGenericParameter(h).Name))
        .ToArray();
    // The outer scalar needs no storage companion; Entry declares T and its own storage slot.
    Require(md.GetTypeDefinition(shadowOwner).GetGenericParameters().Count == 1 && shadowParameters.Length == 3 &&
            shadowParameters.Distinct(StringComparer.Ordinal).Count() == shadowParameters.Length,
        "shadowed inner type-parameter names collapsed distinct CLR generic slots");
    Require(shadowParameters[0].StartsWith("dotkt$outer", StringComparison.Ordinal),
        "captured outer generic slot does not use its compiler-owned physical name");
    Require(ownerChildren.Count(h => HasAttribute(md, h,
            "System.Runtime.CompilerServices.CompilerGeneratedAttribute")) >= 2,
        "local/anonymous/closure implementation types are not nested under Owner");

    var sparseSuspendOwner = md.TypeDefinitions.Single(h =>
        StripArities(DefinitionName(md, h)) == "roundtrip.ownership.SparseGenericSuspendOwner");
    var sparseSuspendSm = md.GetTypeDefinition(sparseSuspendOwner).GetNestedTypes().Single(h =>
        md.GetString(md.GetTypeDefinition(h).Name).Contains("$sm", StringComparison.Ordinal));
    var sparseSuspendParams = md.GetTypeDefinition(sparseSuspendSm).GetGenericParameters().ToArray();
    Require(sparseSuspendParams.Length == 2 &&
            sparseSuspendParams.Length == md.GetTypeDefinition(sparseSuspendOwner).GetGenericParameters().Count,
        "generic-owner suspend lambda did not capture the complete owner parameter prefix");
    var sparseCapturedBounds = md.GetGenericParameter(sparseSuspendParams[0]).GetConstraints()
        .Select(handle => TypeName(md, md.GetGenericParameterConstraint(handle).Type)).ToArray();
    Require(sparseCapturedBounds.SequenceEqual(new[] { "roundtrip.ownership.SparseCapturedBound" }),
        "generic-owner suspend lambda did not retain its exact captured owner constraint");

    var ownershipFacade = md.TypeDefinitions.Single(h =>
        StripArities(DefinitionName(md, h)) == "roundtrip.ownership.NestedOwnershipKt");
    var sparseMethodSm = md.GetTypeDefinition(ownershipFacade).GetNestedTypes().Single(h =>
        md.GetString(md.GetTypeDefinition(h).Name).Contains("sparseGenericSuspend", StringComparison.Ordinal));
    Require(md.GetTypeDefinition(sparseMethodSm).GetGenericParameters().Count == 2,
        "sparse generic-method suspend lambda did not compact its free method slot");
    foreach (var lexicalOwnerName in new[] {
                 "roundtrip.ownership.AccessorOwner",
                 "roundtrip.ownership.DefaultInterfaceOwner",
             })
    {
        var lexicalOwner = md.TypeDefinitions.Single(h =>
            StripArities(DefinitionName(md, h)) == lexicalOwnerName);
        Require(md.GetTypeDefinition(lexicalOwner).GetNestedTypes().Any(h => HasAttribute(md, h,
                "System.Runtime.CompilerServices.CompilerGeneratedAttribute")),
            $"accessor/default-interface synthesized type is not nested under {lexicalOwnerName}");
    }

    var valueGetter = ownerDef.GetMethods()
        .Select(h => md.GetMethodDefinition(h))
        .Single(x => md.GetString(x.Name) == "get_value");
    Require((valueGetter.Attributes & MethodAttributes.MemberAccessMask) == MethodAttributes.Private,
        "nested private access still widened Owner.get_value");

    var privateDefaultOwner = md.TypeDefinitions.Single(h =>
        StripArities(DefinitionName(md, h)) == "roundtrip.nc.PrivateDefaultOwner");
    var privateDefaultMethods = md.GetTypeDefinition(privateDefaultOwner).GetMethods()
        .Select(h => md.GetMethodDefinition(h))
        .ToArray();
    var secretGetter = privateDefaultMethods.Single(method => md.GetString(method.Name) == "get_secret");
    Require((secretGetter.Attributes & MethodAttributes.MemberAccessMask) == MethodAttributes.Private,
        "default carrier widened PrivateDefaultOwner.get_secret");
    Require(!privateDefaultMethods.Any(method =>
            md.GetString(method.Name).StartsWith("dotkt$access$", StringComparison.Ordinal)),
        "producer still exposes a compatibility access bridge for a private default");

    var nonconstFacade = md.TypeDefinitions.Single(h => DefinitionName(md, h) == "roundtrip.nc.NonconstKt");
    var topLevelPrivate = md.GetTypeDefinition(nonconstFacade).GetMethods().Select(md.GetMethodDefinition)
        .Single(method => md.GetString(method.Name) == "privateFromNestedGenericCaller");
    Require((topLevelPrivate.Attributes & MethodAttributes.MemberAccessMask) == MethodAttributes.Private,
        "top-level file-private function is still widened to assembly visibility");
    var capturedCaller = md.TypeDefinitions.Single(h =>
        StripArities(DefinitionName(md, h)) == "roundtrip.nc.CapturedGenericNestedAccessorCaller+Entry");
    var capturedAccessor = md.GetTypeDefinition(capturedCaller).GetMethods().Select(md.GetMethodDefinition)
        .Single(method => md.GetString(method.Name).Contains("$privateFromNestedGenericCaller", StringComparison.Ordinal));
    Require((capturedAccessor.Attributes & MethodAttributes.MemberAccessMask) == MethodAttributes.Private &&
            (capturedAccessor.Attributes & MethodAttributes.Static) != 0 && capturedAccessor.RelativeVirtualAddress == 0,
        "captured-owner caller did not receive a private static extern UnsafeAccessor");
    var capturedCallerType = md.GetTypeDefinition(capturedCaller);
    var capturedOuterArity = md.GetTypeDefinition(capturedCallerType.GetDeclaringType()).GetGenericParameters().Count;
    // Entry has no declared binders; its accessor is hosted in the exact outer
    // frame, without the operands that belong to the private callback body.
    Require(capturedOuterArity == 1 && capturedCallerType.GetGenericParameters().Count == capturedOuterArity,
        "captured-owner UnsafeAccessor host lost its enclosing generic frame");

    var facade = md.TypeDefinitions.Single(h => DefinitionName(md, h) == "roundtrip.ownership.NestedOwnershipKt");
    Require(md.GetTypeDefinition(facade).GetNestedTypes().Any(),
        "top-level local class is not nested under its file facade");
}

static void VerifyUnsafeAccessorDll(string path, string producerPath)
{
    using var stream = File.OpenRead(path);
    using var pe = new PEReader(stream);
    var md = MetadataAttributes.ReadImage(pe);
    var accessors = md.TypeDefinitions.SelectMany(typeHandle => md.GetTypeDefinition(typeHandle).GetMethods()
        .Select(methodHandle => (TypeHandle: typeHandle, Handle: methodHandle,
            Definition: md.GetMethodDefinition(methodHandle))))
        .Where(pair => pair.Definition.GetCustomAttributes().Select(md.GetCustomAttribute)
            .Any(attribute => AttributeName(md, attribute) ==
                "System.Runtime.CompilerServices.UnsafeAccessorAttribute"))
        .ToArray();
    Require(accessors.Length != 0, "consumer did not synthesize private-member UnsafeAccessors");
    foreach (var (_, _, accessor) in accessors)
    {
        Require((accessor.Attributes & MethodAttributes.MemberAccessMask) == MethodAttributes.Private,
            "UnsafeAccessor declaration is not private");
        Require((accessor.Attributes & MethodAttributes.Static) != 0 && accessor.RelativeVirtualAddress == 0,
            "UnsafeAccessor declaration is not static extern/bodyless");
        var attributes = accessor.GetCustomAttributes().Select(md.GetCustomAttribute)
            .Select(attribute => AttributeName(md, attribute)).ToHashSet(StringComparer.Ordinal);
        Require(attributes.Contains("System.Runtime.CompilerServices.UnsafeAccessorAttribute"),
            "caller-side extern is missing UnsafeAccessorAttribute");
        Require(attributes.Contains("System.Runtime.CompilerServices.CompilerGeneratedAttribute"),
            "caller-side UnsafeAccessor is missing CompilerGeneratedAttribute");
    }

    var companionTests = md.TypeDefinitions.Single(handle =>
        DefinitionName(md, handle).EndsWith("CompanionStaticRoundtripTests", StringComparison.Ordinal));
    var externalVolatileAccess = md.GetTypeDefinition(companionTests).GetMethods().Single(handle =>
        md.GetString(md.GetMethodDefinition(handle).Name) == "companionBlockStorageStaysOneLogicalMemberOnAGenericOwner");
    var externalVolatileIl = pe.GetMethodBody(md.GetMethodDefinition(externalVolatileAccess).RelativeVirtualAddress)
        .GetILBytes() ?? Array.Empty<byte>();
    Require(ContainsMethodCall(md, externalVolatileIl, "roundtrip.companionstatics.Counter", "get_volatileLater") &&
            ContainsMethodCall(md, externalVolatileIl, "roundtrip.companionstatics.Counter", "set_volatileLater"),
        "consumer lateinit access must call the producer's typed volatile property accessors");

    // Declaration-owned defaults need no consumer-side access to their
    // private helpers. The independent lateinit carrier must still work.
    UnsafeCarrierInspector.Verify(producerPath);
    using var producerStream = File.OpenRead(producerPath);
    using var producerPe = new PEReader(producerStream);
    var producerMd = MetadataAttributes.ReadImage(producerPe);
    var producerAttributes = new MetadataAttributes(producerMd);
    Require(!accessors.Any(pair => md.GetString(pair.Definition.Name).Contains("$identity", StringComparison.Ordinal)),
        "source-associated generic method should not acquire a second caller-side accessor");
    const string nonconstantOwner = "roundtrip.nc.NonconstKt";
    const string privateDefault = "privateTopLevelDefaultValue";
    var facade = producerMd.TypeDefinitions.Single(handle => DefinitionName(producerMd, handle) == nonconstantOwner);
    var privateValue = producerMd.GetTypeDefinition(facade).GetMethods().Select(producerMd.GetMethodDefinition)
        .Single(method => producerMd.GetString(method.Name) == privateDefault);
    Require((privateValue.Attributes & MethodAttributes.MemberAccessMask) == MethodAttributes.Private,
        "publisher widened the top-level private default target");
    var evaluator = producerMd.GetTypeDefinition(facade).GetMethods().Single(handle =>
    {
        var method = producerMd.GetMethodDefinition(handle);
        return method.RelativeVirtualAddress != 0 &&
            HasMethodAttribute(producerMd, handle, "System.Runtime.CompilerServices.CompilerGeneratedAttribute") &&
            ContainsMethodCall(producerMd, producerPe.GetMethodBody(method.RelativeVirtualAddress).GetILBytes()!, nonconstantOwner, privateDefault);
    });
    var evaluatorName = producerMd.GetString(producerMd.GetMethodDefinition(evaluator).Name);
    Require(md.MethodDefinitions.Select(md.GetMethodDefinition).Any(method => method.RelativeVirtualAddress != 0 &&
        ContainsMethodCall(md, pe.GetMethodBody(method.RelativeVirtualAddress).GetILBytes()!, nonconstantOwner, evaluatorName)),
        "consumer did not call the publisher's selected evaluator");
    Require(!accessors.Any(pair => md.GetString(pair.Definition.Name).Contains("$secretValue", StringComparison.Ordinal)),
        "source-associated callable should not acquire a second caller-side accessor");

    var holderMethods = md.TypeDefinitions
        .Where(handle => DefinitionName(md, handle).StartsWith("dotkt$unsafe$holder$", StringComparison.Ordinal))
        .Select(handle => md.GetTypeDefinition(handle).GetMethods().ToArray())
        .ToArray();
    // Follow the selected getter's explicit state edge, not the query helper's generated spelling.
    var lateinitOwner = producerMd.TypeDefinitions.Single(handle =>
        StripArities(DefinitionName(producerMd, handle)) == "roundtrip.lateinitstorage.LateinitBox");
    var lateinitGetter = producerMd.GetPropertyDefinition(producerMd.GetTypeDefinition(lateinitOwner).GetProperties()
        .Single(handle => producerMd.GetString(producerMd.GetPropertyDefinition(handle).Name) == "value"))
        .GetAccessors().Getter;
    var state = producerAttributes.Member(lateinitGetter)?.LateinitState
        ?? throw new InvalidOperationException("lateinit getter has no state edge");
    var stateDefinition = producerMd.GetMethodDefinition(UnsafeCarrierInspector.SelectStateQuery(state));
    var stateOwner = StripArities(DefinitionName(producerMd, stateDefinition.GetDeclaringType()));
    var stateMethod = producerMd.GetString(stateDefinition.Name);
    var stateAccessors = accessors.Where(pair =>
    {
        var attribute = pair.Definition.GetCustomAttributes().Select(md.GetCustomAttribute).Single(attribute =>
            AttributeName(md, attribute) == "System.Runtime.CompilerServices.UnsafeAccessorAttribute");
        var blob = md.GetBlobReader(attribute.Value);
        if (blob.ReadUInt16() != 1 || blob.ReadInt32() != 1 || blob.ReadUInt16() != 1 ||
            blob.ReadByte() != 0x54 || blob.ReadByte() != 0x0e || blob.ReadSerializedString() != "Name" ||
            blob.ReadSerializedString() != stateMethod || blob.RemainingBytes != 0) return false;
        var signature = md.GetBlobReader(pair.Definition.Signature);
        var header = signature.ReadSignatureHeader();
        if (header.IsGeneric) signature.ReadCompressedInteger();
        return signature.ReadCompressedInteger() == 1 &&
            signature.ReadSignatureTypeCode() == SignatureTypeCode.Boolean &&
            signature.ReadSignatureTypeCode() == SignatureTypeCode.GenericTypeInstance &&
            signature.ReadSignatureTypeCode() == SignatureTypeCode.TypeHandle &&
            StripArities(TypeName(md, signature.ReadTypeHandle())) == stateOwner;
    }).ToArray();
    Require(stateAccessors.Length == 0,
        "metadata-selected carrier state query should not acquire a second caller-side accessor");
    foreach (var name in new[] {
        "roundtrip.innermemberdefaults.GenericMemberDefaultOuter+Middle",
        "roundtrip.innermemberdefaults.GenericMemberDefaultOuter+Middle+Leaf",
    })
    {
        var owner = producerMd.TypeDefinitions.Single(handle => StripArities(DefinitionName(producerMd, handle)) == name);
        var capture = producerMd.GetTypeDefinition(owner).GetFields().Select(producerMd.GetFieldDefinition)
            .Single(field => producerMd.GetString(field.Name) == "__outer");
        Require((capture.Attributes & FieldAttributes.FieldAccessMask) == FieldAttributes.Private,
            $"inner member-default fixture widened its lexical capture on {name}");
    }
    // A projected crossing can add another pair in the same holder. Check
    // the actual wrapper -> private extern calls, not their generated names.
    Require(holderMethods.Length > 0 && holderMethods.All(methods =>
    {
        var externs = methods.Where(handle => HasMethodAttribute(md, handle,
            "System.Runtime.CompilerServices.UnsafeAccessorAttribute")).ToArray();
        var entries = methods.Where(h => (md.GetMethodDefinition(h).Attributes & MethodAttributes.SpecialName) == 0)
            .Except(externs).ToArray();
        if (externs.Length == 0 || entries.Length != externs.Length) return false;
        var pending = externs.ToHashSet();
        foreach (var h in entries)
        {
            var entry = md.GetMethodDefinition(h);
            if ((entry.Attributes & MethodAttributes.MemberAccessMask) != MethodAttributes.Assembly ||
                (entry.Attributes & MethodAttributes.Static) == 0 || entry.RelativeVirtualAddress == 0 ||
                !HasMethodAttribute(md, h, "System.Runtime.CompilerServices.CompilerGeneratedAttribute")) return false;
            var calls = ReadInstructions(pe.GetMethodBody(entry.RelativeVirtualAddress).GetILBytes()!)
                .Where(i => i.Op == OpCodes.Call).ToArray();
            if (calls.Length != 1) return false;
            var target = System.Reflection.Metadata.Ecma335.MetadataTokens.EntityHandle(calls[0].Token);
            if (target.Kind == HandleKind.MethodSpecification)
                target = md.GetMethodSpecification((MethodSpecificationHandle)target).Method;
            if (target.Kind == HandleKind.MemberReference)
            {
                var member = md.GetMemberReference((MemberReferenceHandle)target);
                var owner = member.Parent.Kind == HandleKind.TypeSpecification
                    ? TypeSpecificationTarget(md, (TypeSpecificationHandle)member.Parent) : member.Parent;
                if (owner != entry.GetDeclaringType()) return false;
                target = externs.SingleOrDefault(e => md.StringComparer.Equals(md.GetMethodDefinition(e).Name, md.GetString(member.Name)));
            }
            if (target.Kind != HandleKind.MethodDefinition || !pending.Remove((MethodDefinitionHandle)target)) return false;
        }
        return pending.Count == 0;
    }), "generic UnsafeAccessor holder must pair its private extern with one compiler-generated internal wrapper");
}

static void VerifyLayerBoundary(string birPath, string cirPath)
{
    static JsonObject Root(string path) => JsonNode.Parse(File.ReadAllText(path)) as JsonObject
        ?? throw new InvalidDataException($"{path} is not a JSON object");
    static JsonArray Types(JsonObject root) => root["types"] as JsonArray
        ?? throw new InvalidDataException("compiler artifact has no types array");
    static string? Text(JsonNode? node) => (node as JsonValue)?.GetValue<string>();
    static bool Flag(JsonObject node, string name) =>
        node[name] is JsonValue value && value.TryGetValue<bool>(out var result) && result;
    static JsonObject Type(JsonArray types, string name) =>
        types.OfType<JsonObject>().Single(t => Text(t["name"]) == name);
    // A CLR TypeDef's arity counts the slots it captured from an enclosing generic type as well as its own.
    static int PhysicalTypeParamCount(JsonObject type) =>
        ((type["capturedTypeParams"] as JsonArray)?.Count ?? 0) +
        ((type["typeParams"] as JsonArray)?.Count ?? 0);
    static string PhysicalMetadataName(JsonArray types, string name)
    {
        var type = Type(types, name);
        if (Text(type["nestedIn"]) is not string parent) return name;
        return PhysicalMetadataName(types, parent) + "+" + name[(name.LastIndexOf('.') + 1)..];
    }

    var bir = Root(birPath);
    var birTypes = Types(bir);
    var semantic = birTypes.OfType<JsonObject>()
        .Where(t => t["kotlinCompanion"] is JsonObject)
        .ToArray();
    Require(semantic.Length == 19, $"expected 19 semantic companion declarations in producer BIR, found {semantic.Length}");
    foreach (var companion in semantic)
    {
        var name = Text(companion["name"]);
        Require(name?.Contains(".<companion:", StringComparison.Ordinal) == true,
            $"association-bearing BIR declaration is not semantic: {name}");
        Require(!Flag(companion["mods"] as JsonObject ?? new JsonObject(), "object"),
            $"semantic companion was pre-shaped as a CLR object: {name}");
        Require(!(companion["fields"] as JsonArray ?? []).OfType<JsonObject>()
                .Any(f => Text(f["name"]) == "$INSTANCE"),
            $"semantic companion already contains its physical singleton slot: {name}");
    }

    var cir = Root(cirPath);
    var cirTypes = Types(cir);
    static bool IsCompanionPlaceholder(JsonNode? name) => Text(name)?.Contains("<companion:", StringComparison.Ordinal) == true;
    // Only physical names must be lowered. Opaque definition keys can still contain the source spelling.
    Require(!cirTypes.OfType<JsonObject>().Any(type => IsCompanionPlaceholder(type["name"]) || IsCompanionPlaceholder(type["nestedIn"])) &&
            !DescendantObjects(cir).Any(node => Text(node["t"]) == "fqn" && IsCompanionPlaceholder(node["name"])),
        "semantic companion placeholder survived in a CIR type name");

    foreach (var semanticCompanion in semantic)
    {
        var fact = (JsonObject)semanticCompanion["kotlinCompanion"]!;
        var semanticName = Text(semanticCompanion["name"])!;
        var declarationOwner = semanticName[..semanticName.LastIndexOf(".<companion:", StringComparison.Ordinal)];
        var sourceName = Text(fact["name"])!;
        var owner = Type(cirTypes, declarationOwner);
        // The carrier of a GENERIC owner is hoisted beside it, because a nested TypeDef would redeclare the owner's
        // slots and hold one singleton per closed instantiation. A non-generic owner keeps CLR nesting.
        var ownerPhysicalArity = PhysicalTypeParamCount(owner);
        var hoisted = ownerPhysicalArity > 0;
        var physicalName = hoisted
            ? PhysicalMetadataName(cirTypes, declarationOwner).Replace('+', '$') + HoistedMarker + sourceName
            : declarationOwner + ".$" + sourceName;
        var carrier = Type(cirTypes, physicalName);
        Require(Text(carrier["nestedIn"]) == (hoisted ? null : declarationOwner),
            $"carrier has the wrong CLR ownership for its owner's genericity: {physicalName}");
        Require(PhysicalTypeParamCount(carrier) == 0,
            $"carrier declares generic parameters: {physicalName}");
        Require(Text(carrier["vis"]) == "public" && Flag(carrier, "generated") &&
                Flag(carrier["mods"] as JsonObject ?? new JsonObject(), "object"),
            $"carrier is not a public generated object TypeDef: {physicalName}");
        Require((carrier["fields"] as JsonArray ?? []).OfType<JsonObject>()
                .Count(f => Text(f["name"]) == "$INSTANCE" && Flag(f, "static")) == 1,
            $"carrier has no unique physical $INSTANCE: {physicalName}");

        if (Text(owner["kind"]) != "enum")
        {
            var accessor = (owner["fields"] as JsonArray ?? []).OfType<JsonObject>()
                .Single(f => Text(f["name"]) == sourceName);
            Require(Flag(accessor, "static") && Text(accessor["vis"]) == Text(fact["visibility"]),
                $"source-name accessor lost companion visibility: {declarationOwner}.{sourceName}");
            Require(accessor["init"]?.ToJsonString().Contains("\"name\":\"$INSTANCE\"", StringComparison.Ordinal) == true,
                $"source-name accessor does not load the carrier singleton: {declarationOwner}.{sourceName}");
        }
    }
}

static void VerifyDll(string path)
{
    // The volatile-prefix assertion below needs PE section data as well as metadata.
    using var pe = new PEReader(ImmutableArray.Create(File.ReadAllBytes(path)));
    var md = MetadataAttributes.ReadImage(pe);
    var typeFacts = new MetadataAttributes(md);
    Require(typeFacts.DefinesTrustedCarrier(TypeMetadataCodec.AttributeName),
        "KotlinDotKtAbiAttribute is not a compiler-generated trusted carrier definition");
    var basicEnumCarrierDefinition = md.TypeDefinitions.Single(h => DefinitionName(md, h) == BasicEnumAttribute);
    Require(HasAttribute(md, basicEnumCarrierDefinition,
            "System.Runtime.CompilerServices.CompilerGeneratedAttribute"),
        "KotlinBasicEnumAttribute is not a compiler-generated trusted carrier definition");

    var explicitEnum = md.TypeDefinitions.Single(h =>
        DefinitionName(md, h) == "roundtrip.clrenum.OrderedCode");
    var explicitEnumDefinition = md.GetTypeDefinition(explicitEnum);
    Require(TypeName(md, explicitEnumDefinition.BaseType) == "System.Enum",
        "explicit Kotlin enum is not physically based on System.Enum");
    var marker = explicitEnumDefinition.GetCustomAttributes().Select(md.GetCustomAttribute)
        .Single(attribute => AttributeName(md, attribute) == BasicEnumAttribute);
    var link = md.GetBlobReader(marker.Value);
    Require(link.ReadUInt16() == 1, "enum box holder link has an invalid prolog");
    var holderName = link.ReadSerializedString();
    var holder = md.GetTypeDefinition(md.TypeDefinitions.Single(h => DefinitionName(md, h) == holderName));
    var boxes = holder.GetFields().Select(md.GetFieldDefinition).ToArray();
    const FieldAttributes boxFlags = FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.InitOnly;
    Require(link.ReadUInt16() == 0 && link.RemainingBytes == 0 && boxes.Length == 3 &&
        boxes.All(f => (f.Attributes & boxFlags) == boxFlags && md.GetBlobBytes(f.Signature) is [0x06, 0x1c]),
        "the enum link must select one readonly object field per entry outside the enum");
    var explicitFields = explicitEnumDefinition.GetFields()
        .ToDictionary(handle => md.GetString(md.GetFieldDefinition(handle).Name), StringComparer.Ordinal);
    Require(md.GetBlobBytes(md.GetFieldDefinition(explicitFields["value__"]).Signature)
            .SequenceEqual(new byte[] { 0x06, 0x08 }),
        "explicit Kotlin enum value__ is not int32-backed");
    foreach (var (name, expected, ordinal) in new[] { ("FIRST", 10, 0), ("NEGATIVE", -4, 1), ("ZERO", 0, 2) })
    {
        var field = md.GetFieldDefinition(explicitFields[name]);
        var constant = md.GetConstant(field.GetDefaultValue());
        var value = md.GetBlobReader(constant.Value).ReadInt32();
        Require(constant.TypeCode == ConstantTypeCode.Int32 && value == expected,
            $"explicit Kotlin enum field {name} has physical constant {value}");
        var order = field.GetCustomAttributes().Select(md.GetCustomAttribute)
            .Single(attribute => AttributeName(md, attribute) ==
                "DotKt.Runtime.CompilerServices.KotlinBasicEnumOrdinalAttribute");
        var blob = md.GetBlobReader(order.Value);
        Require(blob.ReadUInt16() == 1 && blob.ReadInt32() == ordinal && blob.ReadUInt16() == 0 && blob.RemainingBytes == 0,
            $"explicit Kotlin enum field {name} lost its source ordinal {ordinal}");
    }

    var carriers = typeFacts.CompanionAssociations.Select(pair => (
        Handle: pair.Key, DeclaringOwner: pair.Value.Owner, pair.Value.Facts.Owner, pair.Value.Facts.Name,
        PhysicalOwner: StripArities(DefinitionName(md, pair.Value.Owner)),
        Sidecar: md.GetTypeDefinition(pair.Value.Owner).GetGenericParameters().Count > 0)).ToArray();
    Require(carriers.Length >= 17, "producer DLL has no complete companion carrier set");
    Require(carriers.Any(c => c.Sidecar) && carriers.Any(c => !c.Sidecar),
        "producer DLL does not witness both companion carrier shapes");

    // Same-name context properties have distinct accessor signatures. Their Property rows must preserve the exact
    // MethodSemantics association; a name-only ilemit link silently points both rows at the last MethodDef.
    var companionFacade = md.TypeDefinitions.Single(h =>
        DefinitionName(md, h) == "roundtrip.companionstatics.CompanionStaticsKt");
    var contextStateRows = md.GetTypeDefinition(companionFacade).GetProperties()
        .Where(h => md.GetString(md.GetPropertyDefinition(h).Name) == "contextState")
        .Select(h => md.GetPropertyDefinition(h).GetAccessors())
        .ToArray();
    Require(contextStateRows.Length == 2 &&
            contextStateRows.All(row => !row.Getter.IsNil) &&
            contextStateRows.Select(row => row.Getter).Distinct().Count() == 2 &&
            contextStateRows.Count(row => !row.Setter.IsNil) == 1,
        "same-name context Property rows lost their exact accessor MethodSemantics association");

    var ownerTypeVariableProperties = md.TypeDefinitions.Single(h =>
        DefinitionName(md, h) == "roundtrip.ctxparams.OwnerTypeVariableProperties`2");
    var ownerSlotGetters = md.GetTypeDefinition(ownerTypeVariableProperties).GetProperties()
        .Where(handle => md.GetString(md.GetPropertyDefinition(handle).Name) == "ownerSlot")
        .Select(handle => md.GetPropertyDefinition(handle).GetAccessors().Getter)
        .ToArray();
    Require(ownerSlotGetters.Length == 2 && ownerSlotGetters.All(handle => !handle.IsNil)
            && ownerSlotGetters.Distinct().Count() == 2,
        "owner-type-variable Property rows lost their exact !0/!1 accessor MethodSemantics association");
    // File facades are CLR TypeDefs too. A field-backed top-level property with one custom accessor must move its raw
    // storage away from the Property metadata name, just like the same declaration nested in a class.
    var memberExtensionFacade = md.TypeDefinitions.Single(h =>
        DefinitionName(md, h) == "roundtrip.memberextensionsurface.MemberExtensionSurfaceKt");
    var memberExtensionDefinition = md.GetTypeDefinition(memberExtensionFacade);
    var memberExtensionFields = memberExtensionDefinition.GetFields()
        .Select(h => md.GetString(md.GetFieldDefinition(h).Name)).ToHashSet(StringComparer.Ordinal);
    var memberExtensionProperties = memberExtensionDefinition.GetProperties()
        .Select(h => md.GetString(md.GetPropertyDefinition(h).Name)).ToHashSet(StringComparer.Ordinal);
    foreach (var propertyName in new[] { "topLevelCustomGetter", "topLevelCustomSetter" })
    {
        Require(memberExtensionProperties.Contains(propertyName),
            $"file-facade CLR Property '{propertyName}' is missing");
        Require(!memberExtensionFields.Contains(propertyName) &&
                memberExtensionFields.Contains($"<{propertyName}>k__BackingField"),
            $"file-facade CLR Property '{propertyName}' retained same-named backing storage");
    }
    foreach (var carrier in carriers)
    {
        var def = md.GetTypeDefinition(carrier.Handle);
        var parent = def.GetDeclaringType();
        if (carrier.Sidecar)
        {
            Require(parent.IsNil, $"hoisted carrier is nested: {DefinitionName(md, carrier.Handle)}");
            Require(DefinitionName(md, carrier.Handle) ==
                    StripArities(carrier.PhysicalOwner).Replace('+', '$') + HoistedMarker + carrier.Name,
                $"hoisted carrier physical name is not derived from its owner: {DefinitionName(md, carrier.Handle)}");
            Require((def.Attributes & TypeAttributes.VisibilityMask) == TypeAttributes.Public,
                $"hoisted carrier is not public: {DefinitionName(md, carrier.Handle)}");
        }
        else
        {
            Require(parent == carrier.DeclaringOwner,
                $"carrier parent does not match the exact owner link: {DefinitionName(md, carrier.Handle)}");
            Require(md.GetString(def.Name).Split('`')[0] == "$" + carrier.Name,
                $"carrier physical name is not reserved: {DefinitionName(md, carrier.Handle)}");
            Require((def.Attributes & TypeAttributes.VisibilityMask) == TypeAttributes.NestedPublic,
                $"physical carrier is not NestedPublic: {DefinitionName(md, carrier.Handle)}");
        }
        Require(HasAttribute(md, carrier.Handle, "System.Runtime.CompilerServices.CompilerGeneratedAttribute"),
            $"physical carrier is not compiler-generated: {DefinitionName(md, carrier.Handle)}");
        // Whatever its CLR owner, the carrier is one closed type: that is what makes its `$INSTANCE` one singleton.
        Require(def.GetGenericParameters().Count == 0,
            $"carrier declares generic parameters: {DefinitionName(md, carrier.Handle)}");
        Require(def.GetFields().Count(h => IsExactSelfTypedInstance(md, carrier.Handle, h)) == 1,
            $"carrier has no unique public static self-typed $INSTANCE: {DefinitionName(md, carrier.Handle)}");
    }

    var fileFacade = md.TypeDefinitions.Single(h =>
        DefinitionName(md, h) == "roundtrip.companionstatics.CompanionStaticsKt");
    var facadeFields = md.GetTypeDefinition(fileFacade).GetFields()
        .ToDictionary(h => md.GetString(md.GetFieldDefinition(h).Name), StringComparer.Ordinal);
    var privateTop = md.GetFieldDefinition(facadeFields["PRIVATE_TOP_TAG"]);
    Require((privateTop.Attributes & FieldAttributes.FieldAccessMask) == FieldAttributes.Private &&
            (privateTop.Attributes & (FieldAttributes.Static | FieldAttributes.Literal)) ==
            (FieldAttributes.Static | FieldAttributes.Literal),
        "private top-level const did not retain private CLR visibility");
    var internalTop = md.GetFieldDefinition(facadeFields["INTERNAL_TOP_TAG"]);
    Require((internalTop.Attributes & FieldAttributes.FieldAccessMask) == FieldAttributes.Assembly &&
            (internalTop.Attributes & (FieldAttributes.Static | FieldAttributes.Literal)) ==
            (FieldAttributes.Static | FieldAttributes.Literal),
        "internal top-level const did not retain assembly CLR visibility");

    var counter = md.TypeDefinitions.Single(h => DefinitionName(md, h) == "roundtrip.companionstatics.Counter");
    var propertyAttributes = new MetadataAttributes(md);
    var counterFields = md.GetTypeDefinition(counter).GetFields()
        .ToDictionary(h => md.GetString(md.GetFieldDefinition(h).Name), StringComparer.Ordinal);
    var tag = md.GetFieldDefinition(counterFields["TAG"]);
    Require((tag.Attributes & (FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal)) ==
            (FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal) &&
            !tag.GetDefaultValue().IsNil,
        "companion-block const is not a public CLR literal with a metadata constant");
    var later = md.GetFieldDefinition(counterFields["<later>k__BackingField"]);
    Require((later.Attributes & (FieldAttributes.FieldAccessMask | FieldAttributes.Static)) ==
            (FieldAttributes.Private | FieldAttributes.Static) &&
            md.GetBlobBytes(later.Signature).SequenceEqual(new byte[] { 0x06, 0x1c }),
        "companion-block lateinit must have private object storage");
    VerifyLateinitGetter(counter);

    var counterCompanionCarrier = carriers.Single(c =>
        c.Owner == "roundtrip.companionstatics.Counter" && c.Name == "Companion");
    var objectTagHandle = md.GetTypeDefinition(counterCompanionCarrier.Handle).GetFields().Single(h =>
        md.GetString(md.GetFieldDefinition(h).Name) == "OBJECT_TAG");
    var objectTag = md.GetFieldDefinition(objectTagHandle);
    Require((objectTag.Attributes & (FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal)) ==
            (FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal) &&
            !objectTag.GetDefaultValue().IsNil,
        "companion-object const is not a physical CLR literal with a metadata constant");

    var namedObject = md.TypeDefinitions.Single(h =>
        DefinitionName(md, h) == "roundtrip.companionstatics.NamedConstants");
    var namedConstantHandle = md.GetTypeDefinition(namedObject).GetFields().Single(h =>
        md.GetString(md.GetFieldDefinition(h).Name) == "NAME");
    var namedConstant = md.GetFieldDefinition(namedConstantHandle);
    Require((namedConstant.Attributes & (FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal)) ==
            (FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal) &&
            !namedConstant.GetDefaultValue().IsNil,
        "named-object const is not a physical CLR literal with a metadata constant");

    var box = md.TypeDefinitions.Single(h => typeFacts.TypeFacts(h)?.Statics?.Owner == "roundtrip.companionstatics.Box");
    var boxFields = md.GetTypeDefinition(box).GetFields()
        .ToDictionary(h => md.GetString(md.GetFieldDefinition(h).Name), StringComparer.Ordinal);
    var boxCode = md.GetFieldDefinition(boxFields["CODE"]);
    Require((boxCode.Attributes & (FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal)) ==
            (FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal) &&
            !boxCode.GetDefaultValue().IsNil,
        "generic-owner companion const is not a public CLR literal with a metadata constant");
    var boxLater = md.GetFieldDefinition(boxFields["<later>k__BackingField"]);
    Require((boxLater.Attributes & (FieldAttributes.FieldAccessMask | FieldAttributes.Static)) ==
            (FieldAttributes.Private | FieldAttributes.Static) &&
            md.GetBlobBytes(boxLater.Signature).SequenceEqual(new byte[] { 0x06, 0x1c }),
        "generic-owner companion lateinit must have private object storage");
    VerifyLateinitGetter(box);
    Require(md.GetTypeDefinition(box).GetGenericParameters().Count == 0,
        "generic-owner companion statics were not placed on one non-generic carrier");

    void VerifyLateinitGetter(TypeDefinitionHandle owner)
    {
        var getter = md.GetTypeDefinition(owner).GetProperties()
            .Select(md.GetPropertyDefinition).Single(property => md.GetString(property.Name) == "later")
            .GetAccessors().Getter;
        Require(propertyAttributes.Member(getter)?.LateinitState != null,
            "the selected getter lost its initialization-state query");
    }

    var boxOwner = md.TypeDefinitions.Single(h =>
        StripArities(DefinitionName(md, h)) == "roundtrip.companionstatics.Box");
    foreach (var methodName in new[] { "readPrivateVolatile", "writePrivateVolatile" })
    {
        var method = md.GetTypeDefinition(boxOwner).GetMethods().Single(h =>
            md.GetString(md.GetMethodDefinition(h).Name) == methodName);
        var methodIl = pe.GetMethodBody(md.GetMethodDefinition(method).RelativeVirtualAddress).GetILBytes()
            ?? Array.Empty<byte>();
        Require(ContainsVolatileFieldAccess(methodIl),
            $"UnsafeAccessor rewrite of private companion static omitted volatile. in {methodName}");
    }

    var volatileAccessors = md.GetPropertyDefinition(md.GetTypeDefinition(counter).GetProperties().Single(h =>
        md.GetString(md.GetPropertyDefinition(h).Name) == "volatileLater")).GetAccessors();
    foreach (var accessor in new[] { volatileAccessors.Getter, volatileAccessors.Setter })
    {
        Require(!accessor.IsNil, "volatile lateinit property lost a typed accessor");
        var il = pe.GetMethodBody(md.GetMethodDefinition(accessor).RelativeVirtualAddress).GetILBytes()
            ?? Array.Empty<byte>();
        Require(ContainsVolatileFieldAccess(il),
            "lateinit getter/setter storage access omitted the volatile. prefix");
    }

    var protectedCarrier = carriers.Single(c => c.Owner == Ns + "ProtectedCompanionHost");
    var protectedMethods = md.GetTypeDefinition(protectedCarrier.Handle).GetMethods()
        .Select(md.GetMethodDefinition)
        .Where(m => md.GetString(m.Name) is "marker" or "get_token")
        .ToArray();
    Require(protectedMethods.Length == 2 && protectedMethods.All(m =>
            (m.Attributes & MethodAttributes.MemberAccessMask) == MethodAttributes.Public),
        "source-public members of a protected companion were intersected to CLR Family");
    var privateMethods = md.GetTypeDefinition(protectedCarrier.Handle).GetMethods()
        .Select(md.GetMethodDefinition)
        .Where(m => md.GetString(m.Name) == "privateSecret")
        .ToArray();
    Require(privateMethods.Length == 1 && privateMethods.All(m =>
            (m.Attributes & MethodAttributes.MemberAccessMask) == MethodAttributes.Private),
        "private companion members lost their own visibility");
}

static void VerifyKlib(string path)
{
    using var archive = ZipFile.OpenRead(path);
    using (var input = archive.GetEntry("default/linkdata/package_roundtrip.utf16literals/0_utf16literals.knm")!.Open())
    {
        var literals = KlibFixture.Read(input);
        void StoredString(IEnumerable<DotKt.Klib.Metadata.Property> properties, string name, byte[] utf16LE)
        {
            var value = properties.Single(p => String(literals, p.Name) == name && p.CompileTimeValue != null).CompileTimeValue;
            Require(value.Type == DotKt.Klib.Metadata.Annotation.Types.Argument.Types.Value.Types.Type.String
                && value.HasStringValue && String(literals, value.StringValue) == Convert.ToBase64String(utf16LE)
                && literals.Strings.String[^1].Split(',').Contains(value.StringValue.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                name + " is not a STRING referencing its encoded UTF-16 row");
        }
        StoredString(literals.Package.Property, "LOW_TEXT", [0xff, 0xdf]);
        StoredString(Class(literals, "roundtrip.utf16literals.Utf16ConstantOwner.Companion").Property,
            "TEXT", [0x00, 0xd8, 0x00, 0x00, 0xff, 0xdf, 0x3d, 0xd8, 0x00, 0xde]);
    }
    var entry = archive.Entries.Single(e =>
        e.FullName.EndsWith("/package_roundtrip.dispatchsurface/0_dispatchsurface.knm", StringComparison.Ordinal));
    using var stream = entry.Open();
    var fragment = KlibFixture.Read(stream);

    var starEntry = archive.Entries.Single(e =>
        e.FullName.EndsWith("/package_starprojection/0_starprojection.knm", StringComparison.Ordinal));
    using var starStream = starEntry.Open();
    var star = KlibFixture.Read(starStream);
    VerifyTransitiveInnerBounds(star, "starprojection.ReferencedConstrainedInnerBase.TransitiveToken");
    VerifyTransitiveInnerBounds(star, "starprojection.ReferencedConstrainedInnerBase.TransitiveValueToken");
    VerifyDirectMultiInnerBounds(star,
        "starprojection.ReferencedConstrainedInnerBase.DirectMultiToken");
    VerifyTransitiveComparableInnerBounds(star,
        "starprojection.ReferencedConstrainedInnerBase.TransitiveComparableToken");
    VerifyTransitiveValueTypeInnerBounds(star,
        "starprojection.ReferencedConstrainedInnerBase.TransitiveValueTypeToken");

    VerifyCompanion(fragment, Ns + "NamedCompanionHost", "Key", ["marker", "suspendMarker", "id"]);
    VerifyCompanion(fragment, Ns + "DefaultCompanionHost", "Companion", ["marker"]);
    VerifyCompanion(fragment, Ns + "EnumCompanionHost", "Key", ["marker"]);
    VerifyCompanion(fragment, Ns + "ConstrainedGenericOwnerCompanionHost", "Companion", ["marker", "peek"]);
    VerifyCompanion(fragment, Ns + "NestedCompanionOwners.NestedInterface", "Companion", ["marker"]);
    VerifyCompanion(fragment, Ns + "NestedCompanionOwners.NestedEnum", "Companion", ["marker"]);
    VerifyCompanion(fragment, Ns + "ProtectedCompanionHost", "Shield", ["marker", "suspendMarker"], expectProtected: true);
    VerifyCompanion(fragment, Ns + "GenericSecretHost", "Companion", ["open", "peek", "suspendPeek"]);
    VerifyCompanion(fragment, Ns + "NestedGenericCompanionOwners.Inner", "Key", ["marker"]);
    VerifyCompanion(fragment, Ns + "StarProjectedCompanionHost", "dotkt_star", ["marker"]);
    VerifyCompanion(fragment, Ns + "LateinitGenericCompanionHost", "Companion", ["fill"]);
    VerifyCompanion(fragment, Ns + "ProviderDelegateCompanionHost", "Companion", ["bump", "updatePrivateProvider"]);
    Require(fragment.Package.Property.Count(p => String(fragment, p.Name) == "roundtripDelegatedCounter") == 1,
        "top-level delegated property did not round-trip as one package property");
    Require(fragment.Package.Property.Count(p => String(fragment, p.Name) == "roundtripNullableDelegated") == 1,
        "nullable top-level delegated property did not round-trip as one package property");

    var memberEntry = archive.Entries.Single(e =>
        e.FullName.EndsWith("/package_roundtrip.memberextensionsurface/0_memberextensionsurface.knm",
            StringComparison.Ordinal));
    using var memberStream = memberEntry.Open();
    var memberSurface = KlibFixture.Read(memberStream);
    var covariant = Class(memberSurface,
        "roundtrip.memberextensionsurface.CovariantPropertyImplementation");
    Require(covariant.Property.Count(p => String(memberSurface, p.Name) == "covariantValue") == 1,
        "covariant property bridge projected a duplicate property");
    Require(!covariant.Function.Any(f => String(memberSurface, f.Name) == "get_covariantValue"),
        "covariant property MethodImpl bridge projected as an explicit get_covariantValue function; functions: " +
        string.Join(", ", covariant.Function.Select(f => String(memberSurface, f.Name))));
    var covariantExtension = Class(memberSurface,
        "roundtrip.memberextensionsurface.CovariantExtensionPropertyImplementation");
    var covariantExtensionProperties = covariantExtension.Property.Where(p =>
        String(memberSurface, p.Name) == "covariantExtensionValue").ToArray();
    Require(covariantExtensionProperties.Length == 1 &&
            covariantExtensionProperties[0].ReceiverType is not null,
        "covariant extension-property bridge did not round-trip as exactly one receiver-bearing property");
    foreach (var propertyName in new[] { "topLevelCustomGetter", "topLevelCustomSetter", "topLevelComputed" })
        Require(memberSurface.Package.Property.Count(p =>
                String(memberSurface, p.Name) == propertyName) == 1,
            $"top-level property '{propertyName}' did not round-trip exactly once");
    var mixedTopLevel = memberSurface.Package.Property.Where(p =>
        String(memberSurface, p.Name) == "mixedRepresentationStatus").ToArray();
    Require(mixedTopLevel.Length == 2 && mixedTopLevel.Count(p => p.ReceiverType is null) == 1 &&
            mixedTopLevel.Count(p => p.ReceiverType is not null) == 1,
        "same-name top-level field and extension property did not round-trip as two distinct declarations");
    Require(!memberSurface.Package.Function.Any(f =>
            String(memberSurface, f.Name) is "get_topLevelCustomGetter" or "set_topLevelCustomSetter" or
                "get_topLevelComputed"),
        "receiverless property accessor leaked as a package function");
    var partialAccessorHolder = Class(memberSurface,
        "roundtrip.memberextensionsurface.PartialAccessorHolder");
    foreach (var propertyName in new[] { "customGetter", "customSetter", "computed" })
        Require(partialAccessorHolder.Property.Count(p =>
                String(memberSurface, p.Name) == propertyName) == 1,
            $"member property '{propertyName}' did not round-trip exactly once");
    var mixedHolder = Class(memberSurface,
        "roundtrip.memberextensionsurface.MixedRepresentationHolder");
    var mixedMembers = mixedHolder.Property.Where(p => String(memberSurface, p.Name) == "status").ToArray();
    Require(mixedMembers.Length == 2 && mixedMembers.Count(p => p.ReceiverType is null) == 1 &&
            mixedMembers.Count(p => p.ReceiverType is not null) == 1,
        "same-name member field and extension property did not round-trip as two distinct declarations");

    var extensionEntry = archive.Entries.Single(e =>
        e.FullName.EndsWith("/package_roundtrip.extpropref/0_extpropref.knm", StringComparison.Ordinal));
    using var extensionStream = extensionEntry.Open();
    var extensionSurface = KlibFixture.Read(extensionStream);
    foreach (var propertyName in new[] { "auditLast", "auditSingleton", "auditValue" })
        Require(extensionSurface.Package.Property.Count(p =>
                String(extensionSurface, p.Name) == propertyName) == 1,
            $"method-generic extension property '{propertyName}' did not round-trip exactly once");
    Require(!extensionSurface.Package.Function.Any(f =>
            String(extensionSurface, f.Name) is "get_auditLast" or "get_auditSingleton" or
                "get_auditValue" or "set_auditValue"),
        "method-generic property accessor carrier leaked an accessor function into KLIB");

    var staticsEntry = archive.Entries.Single(e =>
        e.FullName.EndsWith("/package_roundtrip.companionstatics/0_companionstatics.knm", StringComparison.Ordinal));
    using var staticsStream = staticsEntry.Open();
    var statics = KlibFixture.Read(staticsStream);
    var topTag = statics.Package.Property.Single(p => String(statics, p.Name) == "TOP_TAG");
    Require((topTag.Flags & ((1 << 11) | (1 << 13))) == ((1 << 11) | (1 << 13)) &&
            topTag.CompileTimeValue is not null,
        "top-level const lost KLIB IS_CONST/HAS_CONSTANT or its compile-time value");
    Require(!statics.Package.Property.Any(p => String(statics, p.Name) == "PRIVATE_TOP_TAG") &&
            (statics.Package.Property.Single(p => String(statics, p.Name) == "INTERNAL_TOP_TAG").Flags & 14) == 0,
        "top-level constants lost source visibility");
    var counter = Class(statics, "roundtrip.companionstatics.Counter");
    var tag = counter.Property.Single(p => String(statics, p.Name) == "TAG");
    Require((tag.Flags & ((1 << 11) | (1 << 13))) == ((1 << 11) | (1 << 13)) &&
            tag.CompileTimeValue is not null,
        "companion-block const lost KLIB IS_CONST/HAS_CONSTANT or its compile-time value");
    var later = counter.Property.Single(p => String(statics, p.Name) == "later");
    Require((later.Flags & (1 << 12)) != 0 &&
            !later.PropertyAnnotation.Any(a => QualifiedName(statics, a.Id) == "kotlin.clr.ClrField"),
        "companion-block lateinit must restore IS_LATEINIT on its accessor-routed property");
    var counterCompanion = Class(statics, "roundtrip.companionstatics.Counter.Companion");
    var objectTag = counterCompanion.Property.Single(p => String(statics, p.Name) == "OBJECT_TAG");
    Require((objectTag.Flags & ((1 << 11) | (1 << 13))) == ((1 << 11) | (1 << 13)) &&
            (objectTag.Flags & (1 << 19)) == 0 && objectTag.CompileTimeValue is not null,
        "companion-object const lost its semantic member shape or compile-time value");
    var namedObject = Class(statics, "roundtrip.companionstatics.NamedConstants");
    var namedConstant = namedObject.Property.Single(p => String(statics, p.Name) == "NAME");
    Require((namedConstant.Flags & ((1 << 11) | (1 << 13))) == ((1 << 11) | (1 << 13)) &&
            (namedConstant.Flags & (1 << 19)) == 0 && namedConstant.CompileTimeValue is not null,
        "named-object const lost its semantic member shape or compile-time value");
    var box = Class(statics, "roundtrip.companionstatics.Box");
    var boxCode = box.Property.Single(p => String(statics, p.Name) == "CODE");
    Require((boxCode.Flags & ((1 << 11) | (1 << 13))) == ((1 << 11) | (1 << 13)) &&
            boxCode.CompileTimeValue is not null,
        "generic-owner companion const lost KLIB IS_CONST/HAS_CONSTANT or its compile-time value");
    var boxLater = box.Property.Single(p => String(statics, p.Name) == "later");
    Require((boxLater.Flags & (1 << 12)) != 0 &&
            !boxLater.PropertyAnnotation.Any(a => QualifiedName(statics, a.Id) == "kotlin.clr.ClrField"),
        "generic-owner companion lateinit must restore IS_LATEINIT on its accessor-routed property");
    var marker = statics.Package.Property.Single(p =>
        String(statics, p.Name) == "marker" &&
        p.ReceiverType is null && p.CompanionExtensionReceiverType is { HasClassName: true } receiver &&
        QualifiedName(statics, receiver.ClassName) == "roundtrip.companionstatics.Tag");
    Require((marker.Flags & (1 << 8)) == 0 && marker.SetterValueParameter is null,
        "companion extension val round-tripped as a writable property");
    var genericValue = statics.Package.Function.Single(f =>
        String(statics, f.Name) == "genericValue" &&
        f.ReceiverType is null && f.CompanionExtensionReceiverType is { HasClassName: true } receiver &&
        QualifiedName(statics, receiver.ClassName) == "roundtrip.companionstatics.GenericTag");
    Require(genericValue.TypeParameter.Count == 0 && genericValue.CompanionExtensionReceiverType.Argument.Count == 0,
        "generic companion-extension wrapper parameters leaked into the Kotlin callable");
    var genericCounter = statics.Package.Property.Single(p =>
        String(statics, p.Name) == "genericCounter" &&
        p.ReceiverType is null && p.CompanionExtensionReceiverType is { HasClassName: true } receiver &&
        QualifiedName(statics, receiver.ClassName) == "roundtrip.companionstatics.GenericTag");
    Require(genericCounter.TypeParameter.Count == 0 && genericCounter.CompanionExtensionReceiverType.Argument.Count == 0 &&
            (genericCounter.Flags & (1 << 10)) != 0,
        "generic companion-extension property did not retain one bare receiver and its setter");
    var contextStates = statics.Package.Property.Where(p =>
        String(statics, p.Name) == "contextState" &&
        p.ReceiverType is null && p.CompanionExtensionReceiverType is { HasClassName: true } receiver &&
        QualifiedName(statics, receiver.ClassName) == "roundtrip.companionstatics.Tag").ToArray();
    Require(contextStates.Length == 2 && contextStates.All(p => p.ContextParameter.Count == 1),
        "context-overloaded companion properties did not round-trip as two declarations");
    var mutableContextState = contextStates.Single(p =>
        p.ContextParameter[0].Type is { HasClassName: true } context &&
        QualifiedName(statics, context.ClassName) == "roundtrip.companionstatics.MutableTagContext");
    var readOnlyContextState = contextStates.Single(p =>
        p.ContextParameter[0].Type is { HasClassName: true } context &&
        QualifiedName(statics, context.ClassName) == "roundtrip.companionstatics.ReadOnlyTagContext");
    Require((mutableContextState.Flags & (1 << 10)) != 0,
        "context-overloaded companion var lost its matching setter");
    Require((readOnlyContextState.Flags & (1 << 10)) == 0,
        "context-overloaded companion val acquired another overload's setter");

    // Both carrier spellings, and only those: a nested carrier is a `$`-prefixed segment, a hoisted one carries the
    // reserved marker. Other compiler-generated CLR types (a star-projection existential, say) are a different
    // subject and do reach Kotlin metadata today.
    Require(!fragment.Class.Any(c => QualifiedName(fragment, c.FqName).Split('.').Any(p =>
            p.StartsWith('$') || p.Contains(HoistedMarker, StringComparison.Ordinal))),
        "reserved physical companion carrier leaked into Kotlin metadata");
    Require(!statics.Class.Any(c => QualifiedName(statics, c.FqName)
            .Contains("$dotkt_statics", StringComparison.Ordinal)),
        "generic-static implementation carrier leaked into Kotlin metadata");
    Require(!fragment.Class.Any(c => QualifiedName(fragment, c.FqName).Contains("$sm", StringComparison.Ordinal)),
        "compiler-generated suspend state-machine type leaked into Kotlin metadata");
    Require(!fragment.Class.Any(c => QualifiedName(fragment, c.FqName) == Ns + "PrivateCompanionHost.Secret"),
        "private companion class leaked into public KLIB metadata");
    // FIR retains the owner's companion name even when a private declaration
    // is omitted from the header. An internal companion is visible to friends.
    Require(!fragment.Class.Any(c => QualifiedName(fragment, c.FqName) == Ns + "PrivateGenericCompanionHost.Hidden"),
        "private generic companion leaked into public KLIB metadata");
    var internalOwner = Class(fragment, Ns + "InternalGenericCompanionHost");
    Require(internalOwner.HasCompanionObjectName && String(fragment, internalOwner.CompanionObjectName) == "Restricted" &&
            (Class(fragment, Ns + "InternalGenericCompanionHost.Restricted").Flags & 14) == 0,
        "hoisted companion lost internal visibility");
    VerifyCompanion(fragment, Ns + "ProtectedGenericCompanionHost", "Shielded", ["marker"], expectProtected: true);
    foreach (var genericOwnerCompanion in new[] {
                 Ns + "ConstrainedGenericOwnerCompanionHost.Companion",
                 Ns + "GenericSecretHost.Companion",
                 Ns + "NestedGenericCompanionOwners.Inner.Key" })
        Require(Class(fragment, genericOwnerCompanion).TypeParameter.Count == 0,
            $"a generic owner's physical carrier parameters leaked onto the semantic companion: {genericOwnerCompanion}");

    var ownershipEntry = archive.Entries.Single(e =>
        e.FullName.EndsWith("/package_roundtrip.ownership/0_ownership.knm", StringComparison.Ordinal));
    using var ownershipStream = ownershipEntry.Open();
    var ownership = KlibFixture.Read(ownershipStream);
    var richEnum = Class(ownership, "roundtrip.ownership.OwnedRichEnum");
    Require(((richEnum.Flags >> 6) & 7) == 2 && ((richEnum.Flags >> 4) & 3) == 0 &&
            (richEnum.Flags & (1 << 15)) != 0,
        "rich enum did not round-trip as a final Kotlin enum with enum entries");
    Require(richEnum.Constructor.Count == 0,
        "rich enum exposed a physical constructor in Kotlin metadata");
    Require(richEnum.EnumEntry.Select(entry => String(ownership, entry.Name)).SequenceEqual(["FIRST"]),
        "rich enum did not project its carrier-declared entry exactly once");
    Require(!richEnum.Property.Any(property =>
            String(ownership, property.Name) is "FIRST" or "__name" or "__ordinal"),
        "rich-enum physical field leaked as a Kotlin property");
    Require(!richEnum.Function.Any(function =>
            String(ownership, function.Name) is "values" or "valueOf"),
        "rich-enum compiler APIs leaked as ordinary Kotlin functions");
    Require(richEnum.Supertype.Any(type => type.HasClassName &&
            QualifiedName(ownership, type.ClassName) == "kotlin.Enum"),
        "rich enum lost its kotlin.Enum self supertype");
    Require(richEnum.Supertype.Any(type => type.HasClassName &&
            QualifiedName(ownership, type.ClassName) == "roundtrip.ownership.OwnedRichEnumContract"),
        "rich enum lost its source interface supertype");
    Require(!ownership.Class.Any(c =>
            QualifiedName(ownership, c.FqName).Split('.').Any(p =>
                p.StartsWith("dotkt$", StringComparison.Ordinal) ||
                p.StartsWith("<>", StringComparison.Ordinal))),
        "nested compiler-generated implementation type leaked into Kotlin metadata");
    Require(!ownership.Package.Function
            .Concat(ownership.Class.SelectMany(c => c.Function))
            .Any(function => String(ownership, function.Name).StartsWith("dotkt$local", StringComparison.Ordinal)),
        "compiler-generated local function leaked into Kotlin metadata");
    Require(!ownership.Class.SelectMany(c => c.Property)
            .Any(property => String(ownership, property.Name) == "__outer"),
        "compiler-generated enclosing-instance field leaked into Kotlin metadata");
    var protectedNested = Class(ownership, "roundtrip.ownership.ProtectedNestedOwner.HiddenNested");
    Require((protectedNested.Flags & 0xE) == 4,
        "protected nested CLR type was projected as a public Kotlin classifier");
    var shadowOwner = Class(ownership, "roundtrip.ownership.ShadowOwner");
    Require(shadowOwner.TypeParameter.Count == 1,
        "generic owner type parameter was dropped from the projected KLIB");
    Require(shadowOwner.TypeParameter[0].UpperBound.Count == 1,
        "generic owner constraint was duplicated while restoring its projected KLIB bound");
    var shadowBound = shadowOwner.TypeParameter[0].UpperBound[0];
    Require(shadowBound is not null && shadowBound.HasClassName &&
            QualifiedName(ownership, shadowBound.ClassName) == "kotlin.Comparable" &&
            shadowBound.Argument.Count == 1 && shadowBound.Argument[0].Type.HasTypeParameter &&
            shadowBound.Argument[0].Type.TypeParameter == shadowOwner.TypeParameter[0].Id,
        "generic owner constraint lost its Comparable<T> identity in the projected KLIB");
}

static void VerifyTransitiveInnerBounds(PackageFragment fragment, string className)
{
    var declaration = Class(fragment, className);
    Require(declaration.TypeParameter.Count == 2,
        $"{className} must retain its two own type parameters");
    var e = declaration.TypeParameter.Single(parameter => String(fragment, parameter.Name) == "E");
    var f = declaration.TypeParameter.Single(parameter => String(fragment, parameter.Name) == "F");
    Require(e.UpperBound.Count == 1 && e.UpperBound[0].HasTypeParameter &&
            e.UpperBound[0].TypeParameter == 0,
        $"{className}.E lost its enclosing T bound in projected KLIB metadata");
    Require(f.UpperBound.Count == 1 && f.UpperBound[0].HasClassName &&
            QualifiedName(fragment, f.UpperBound[0].ClassName) == "kotlin.collections.List" &&
            f.UpperBound[0].Argument.Count == 1 &&
            f.UpperBound[0].Argument[0].Type is { HasTypeParameter: true } argument &&
            argument.TypeParameter == e.Id,
        $"{className}.F lost its List<E> bound in projected KLIB metadata");
}

static void VerifyDirectMultiInnerBounds(PackageFragment fragment, string className)
{
    var declaration = Class(fragment, className);
    Require(declaration.TypeParameter.Count == 1,
        $"{className} must retain its own type parameter");
    var e = declaration.TypeParameter.Single(parameter => String(fragment, parameter.Name) == "E");
    Require(e.UpperBound.Count == 2 &&
            HasClassifierBound(fragment, e, "kotlin.collections.List", 0) &&
            HasClassifierBound(fragment, e, "starprojection.ReferencedConstraintMarker"),
        $"{className}.E lost its complete List<T> + marker bounds in projected KLIB metadata");
}

static void VerifyTransitiveComparableInnerBounds(PackageFragment fragment, string className)
{
    var declaration = Class(fragment, className);
    Require(declaration.TypeParameter.Count == 2,
        $"{className} must retain its two own type parameters");
    var e = declaration.TypeParameter.Single(parameter => String(fragment, parameter.Name) == "E");
    var f = declaration.TypeParameter.Single(parameter => String(fragment, parameter.Name) == "F");
    Require(e.UpperBound.Count == 1 && e.UpperBound[0].HasTypeParameter &&
            e.UpperBound[0].TypeParameter == 0,
        $"{className}.E lost its enclosing T bound in projected KLIB metadata");
    Require(f.UpperBound.Count == 2 &&
            HasClassifierBound(fragment, f, "starprojection.ReferencedConstraintDependent", e.Id) &&
            HasClassifierBound(fragment, f, "kotlin.Comparable", f.Id),
        $"{className}.F lost its dependent + self bounds in projected KLIB metadata");
}

static void VerifyTransitiveValueTypeInnerBounds(PackageFragment fragment, string className)
{
    var declaration = Class(fragment, className);
    Require(declaration.TypeParameter.Count == 2,
        $"{className} must retain its two own type parameters");
    var e = declaration.TypeParameter.Single(parameter => String(fragment, parameter.Name) == "E");
    var f = declaration.TypeParameter.Single(parameter => String(fragment, parameter.Name) == "F");
    Require(e.UpperBound.Count == 1 && e.UpperBound[0].HasTypeParameter &&
            e.UpperBound[0].TypeParameter == 0,
        $"{className}.E lost its enclosing T bound in projected KLIB metadata");
    Require(f.UpperBound.Count == 1 &&
            HasClassifierBound(fragment, f, "kotlin.Comparable", e.Id),
        $"{className}.F lost its Comparable<E> bound in projected KLIB metadata");
}

static bool HasClassifierBound(
    PackageFragment fragment,
    DotKt.Klib.Metadata.TypeParameter parameter,
    string classifier,
    int? argumentTypeParameter = null) =>
    parameter.UpperBound.Any(bound =>
        bound.HasClassName && QualifiedName(fragment, bound.ClassName) == classifier &&
        (argumentTypeParameter == null
            ? bound.Argument.Count == 0
            : bound.Argument.Count == 1 &&
              bound.Argument[0].Type is { HasTypeParameter: true } argument &&
              argument.TypeParameter == argumentTypeParameter.Value));

static void VerifyCompanion(
    PackageFragment fragment,
    string ownerName,
    string sourceName,
    IReadOnlyList<string> expectedFunctions,
    bool expectProtected = false)
{
    var owner = Class(fragment, ownerName);
    Require(owner.HasCompanionObjectName && String(fragment, owner.CompanionObjectName) == sourceName,
        $"{ownerName} has no companion_object_name '{sourceName}'");
    Require(owner.NestedClassName.Select(i => String(fragment, i)).Contains(sourceName),
        $"{ownerName} has no nested-class link for '{sourceName}'");
    var companion = Class(fragment, ownerName + "." + sourceName);
    foreach (var function in expectedFunctions)
        Require(companion.Function.Any(f => String(fragment, f.Name) == function),
            $"{ownerName}.{sourceName} lost function '{function}'");
    var expectedVisibility = expectProtected ? 4 : 6;
    Require((companion.Flags & 0xE) == expectedVisibility,
        $"{ownerName}.{sourceName} lost Kotlin visibility");
    foreach (var function in expectedFunctions)
        Require(companion.Function.Any(f => String(fragment, f.Name) == function &&
                (f.Flags & 0xE) == 6),
            $"{ownerName}.{sourceName}.{function} lost Kotlin visibility");
    Require(!companion.Property.Any(p => String(fragment, p.Name) == "$INSTANCE"),
        $"{ownerName}.{sourceName} leaked the physical singleton slot");
}

static void VerifyConstructorKinds(string path, bool native)
{
    using var archive = ZipFile.OpenRead(path);
    var fragments = archive.Entries.Where(entry => entry.FullName.EndsWith(".knm", StringComparison.Ordinal))
        .Select(entry => { using var stream = entry.Open(); return KlibFixture.Read(stream); }).ToArray();
    DotKt.Klib.Metadata.Class Find(string name) => fragments.SelectMany(fragment => fragment.Class
        .Where(type => QualifiedName(fragment, type.FqName) == name)).Single();
    static bool Secondary(Constructor constructor) => (constructor.Flags & (1 << 4)) != 0;
    if (native)
    {
        var ordinary = Find("ConstructorKindInterop.NativeConstructorKinds").Constructor;
        Require(ordinary.Count == 2 && ordinary.All(Secondary),
            "ordinary native overloads acquired a fabricated primary constructor: " + string.Join(",", ordinary.Select(row => row.Flags)));
        var annotation = Find("ConstructorKindInterop.NativeConstructorKindAttribute").Constructor;
        Require(annotation.Count == 1 && !Secondary(annotation.Single()), "CLR annotation constructor projection changed");
        return;
    }
    var primary = Find("roundtrip.constructorkinds.PrimaryAndSecondary").Constructor;
    Require(primary.Count == 2 && primary.Count(row => !Secondary(row)) == 1,
        "source primary/secondary constructor classification was not retained");
    var sourceFragment = fragments.Single(fragment => fragment.Class.Any(type =>
        QualifiedName(fragment, type.FqName) == "roundtrip.constructorkinds.PrimaryAndSecondary"));
    var sourcePrimary = primary.Single(row => !Secondary(row));
    Require(sourcePrimary.ValueParameter.Count == 1 &&
        QualifiedName(sourceFragment, sourcePrimary.ValueParameter[0].Type.ClassName) == "kotlin.Int"
        && (sourcePrimary.ValueParameter[0].Flags & 2) != 0,
        "primary classification was reassigned to a sibling overload or lost its default argument");
    var secondaries = Find("roundtrip.constructorkinds.OnlySecondary").Constructor;
    Require(secondaries.Count == 2 && secondaries.All(Secondary), "secondary-only source class acquired a primary constructor");
    var inner = Find("roundtrip.constructorkinds.GenericConstructorOuter.Inner").Constructor;
    Require(inner.Count == 2 && inner.All(Secondary), "generic inner constructor delegation changed source kind");
    Require(!Secondary(Find("roundtrip.constructorkinds.ConstructorKindAnnotation").Constructor.Single()),
        "Kotlin annotation lost its primary constructor model");
}

static DotKt.Klib.Metadata.Class Class(PackageFragment fragment, string fqName) =>
    fragment.Class.Single(c => QualifiedName(fragment, c.FqName) == fqName);

static string QualifiedName(PackageFragment fragment, int id)
{
    var parts = new Stack<string>();
    while (id >= 0)
    {
        var item = fragment.QualifiedNames.QualifiedName[id];
        parts.Push(String(fragment, item.ShortName));
        id = item.ParentQualifiedName;
    }
    return string.Join('.', parts);
}

static string String(PackageFragment fragment, int id) => fragment.Strings.String[id];

static bool IsExactSelfTypedInstance(
    MetadataReader md,
    TypeDefinitionHandle carrierHandle,
    FieldDefinitionHandle fieldHandle)
{
    var field = md.GetFieldDefinition(fieldHandle);
    if (md.GetString(field.Name) != "$INSTANCE" ||
        (field.Attributes & FieldAttributes.Static) == 0 ||
        (field.Attributes & FieldAttributes.FieldAccessMask) != FieldAttributes.Public)
        return false;
    return true;
}

static bool HasAttribute(MetadataReader md, TypeDefinitionHandle handle, string name) =>
    md.GetTypeDefinition(handle).GetCustomAttributes()
        .Select(md.GetCustomAttribute)
        .Any(attribute => AttributeName(md, attribute) == name);

static bool HasMethodAttribute(MetadataReader md, MethodDefinitionHandle handle, string name) =>
    md.GetMethodDefinition(handle).GetCustomAttributes()
        .Select(md.GetCustomAttribute)
        .Any(attribute => AttributeName(md, attribute) == name);

static bool ContainsVolatileFieldAccess(byte[] il)
{
    var volatilePrefix = false;
    foreach (var (op, _) in ReadInstructions(il))
    {
        if (volatilePrefix &&
            (op == OpCodes.Ldfld || op == OpCodes.Ldsfld || op == OpCodes.Stfld || op == OpCodes.Stsfld ||
             op == OpCodes.Ldobj || op == OpCodes.Stobj))
            return true;
        volatilePrefix = op == OpCodes.Volatile;
    }
    return false;
}

static bool ContainsMethodCall(MetadataReader md, byte[] il, string owner, string name)
{
    foreach (var (op, token) in ReadInstructions(il))
    {
        if (op != OpCodes.Call && op != OpCodes.Callvirt) continue;
        var handle = System.Reflection.Metadata.Ecma335.MetadataTokens.EntityHandle(token);
        if (handle.Kind == HandleKind.MethodSpecification)
            handle = md.GetMethodSpecification((MethodSpecificationHandle)handle).Method;
        if (handle.Kind == HandleKind.MethodDefinition)
        {
            var method = md.GetMethodDefinition((MethodDefinitionHandle)handle);
            if (md.GetString(method.Name) == name && DefinitionName(md, method.GetDeclaringType()) == owner)
                return true;
            continue;
        }
        if (handle.Kind != HandleKind.MemberReference) continue;
        var member = md.GetMemberReference((MemberReferenceHandle)handle);
        if (md.GetString(member.Name) == name && TypeName(md, member.Parent) == owner) return true;
    }
    return false;
}

static IEnumerable<(OpCode Op, int Token)> ReadInstructions(byte[] il)
{
    var opCodes = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(field => field.FieldType == typeof(OpCode))
        .Select(field => (OpCode)field.GetValue(null)!)
        .ToDictionary(op => unchecked((ushort)op.Value));
    for (var offset = 0; offset < il.Length;)
    {
        var first = il[offset++];
        var key = first == 0xfe && offset < il.Length
            ? (ushort)(0xfe00 | il[offset++])
            : first;
        if (!opCodes.TryGetValue(key, out var op))
            throw new InvalidDataException("invalid IL opcode in metadata control");

        var operandSize = op.OperandType switch {
            OperandType.InlineNone => 0,
            OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
            OperandType.InlineVar => 2,
            OperandType.InlineBrTarget or OperandType.InlineField or OperandType.InlineI or
                OperandType.InlineMethod or OperandType.InlineSig or OperandType.InlineString or
                OperandType.InlineTok or OperandType.InlineType or OperandType.ShortInlineR => 4,
            OperandType.InlineI8 or OperandType.InlineR => 8,
            OperandType.InlineSwitch when offset + 4 <= il.Length =>
                4 + checked(BitConverter.ToInt32(il, offset) * 4),
            _ => -1,
        };
        if (operandSize < 0 || offset + operandSize > il.Length)
            throw new InvalidDataException("invalid IL operand in metadata control");
        yield return (op, op.OperandType == OperandType.InlineMethod ? BitConverter.ToInt32(il, offset) : 0);
        offset += operandSize;
    }
}

static void VerifyVolatileMethod(string path, string typeSuffix, string methodName)
{
    using var stream = File.OpenRead(path);
    using var pe = new PEReader(stream);
    var md = MetadataAttributes.ReadImage(pe);
    var type = md.TypeDefinitions.Single(handle =>
        DefinitionName(md, handle).EndsWith(typeSuffix, StringComparison.Ordinal));
    var method = md.GetTypeDefinition(type).GetMethods().Single(handle =>
        md.GetString(md.GetMethodDefinition(handle).Name) == methodName);
    var il = pe.GetMethodBody(md.GetMethodDefinition(method).RelativeVirtualAddress).GetILBytes()
        ?? Array.Empty<byte>();
    Require(ContainsVolatileFieldAccess(il),
        $"{DefinitionName(md, type)}.{methodName} omitted volatile. on a CLR field access");
}

static void VerifyThrowableSourceIdentity(string dllPath, string klibPath)
{
    using (var pe = new PEReader(File.OpenRead(dllPath)))
    {
        var md = MetadataAttributes.ReadImage(pe);
        var method = md.MethodDefinitions.Select(md.GetMethodDefinition)
            .Single(method => md.GetString(method.Name) == "acceptThrowable");
        var signature = md.GetBlobReader(method.Signature);
        Require(!signature.ReadSignatureHeader().IsGeneric && signature.ReadCompressedInteger() == 1,
            "acceptThrowable does not have its original single-parameter CLR signature");
        Require(signature.ReadSignatureTypeCode() == SignatureTypeCode.String,
            "acceptThrowable does not return CLR string");
        Require(signature.ReadSignatureTypeCode() == SignatureTypeCode.TypeHandle &&
                TypeName(md, signature.ReadTypeHandle()) == "System.Exception" && signature.RemainingBytes == 0,
            "acceptThrowable no longer takes exactly CLR System.Exception");
        var parameter = method.GetParameters().Single(handle => md.GetParameter(handle).SequenceNumber == 1);
        Require(new MetadataAttributes(md).Slot(parameter)?.Exact is TypeNode.Fqn { Name: "kotlin.Throwable" },
            "acceptThrowable parameter carrier lost its Kotlin classifier");
    }

    using var archive = ZipFile.OpenRead(klibPath);
    var fragments = archive.Entries.Where(entry => entry.FullName.EndsWith(".knm", StringComparison.Ordinal))
        .Select(entry =>
        {
            using var stream = entry.Open();
            return KlibFixture.Read(stream);
        }).Where(fragment => QualifiedName(fragment, fragment.Package.PackageFqName) == "roundtrip.throwablesource")
        .ToArray();
    Require(fragments.Length == 1, "missing or duplicate Throwable source package");
    var fragment = fragments[0];
    foreach (var (name, classifier, nullable) in new[]
    {
        ("acceptThrowable", "kotlin.Throwable", false),
        ("echoException", "kotlin.Exception", false),
        ("echoRuntimeException", "kotlin.RuntimeException", false),
        ("echoIllegalStateException", "kotlin.IllegalStateException", false),
        ("echoNullableThrowable", "kotlin.Throwable", true),
    })
    {
        var function = fragment.Package.Function.Single(function => String(fragment, function.Name) == name);
        var type = function.ValueParameter.Single().Type;
        Require(type.HasClassName && QualifiedName(fragment, type.ClassName) == classifier && type.Nullable == nullable,
            $"{name} projected parameter lost {classifier} or its nullability");
        if (name != "acceptThrowable")
            Require(function.ReturnType.HasClassName &&
                    QualifiedName(fragment, function.ReturnType.ClassName) == classifier &&
                    function.ReturnType.Nullable == nullable,
                $"{name} projected result lost {classifier} or its nullability");
    }
    var holder = Class(fragment, "roundtrip.throwablesource.ErrorHolder");
    var constructor = holder.Constructor.Single();
    var property = holder.Property.Single(property => String(fragment, property.Name) == "error");
    var member = holder.Function.Single(function => String(fragment, function.Name) == "accept");
    foreach (var type in new[] { constructor.ValueParameter.Single().Type, property.ReturnType,
                 member.ValueParameter.Single().Type })
        Require(type.HasClassName && QualifiedName(fragment, type.ClassName) == "kotlin.Throwable" && !type.Nullable,
            "constructor, property or member parameter lost its Kotlin Throwable identity");
    var native = fragment.Package.Function.Single(function => String(fragment, function.Name) == "echoNativeBuilder");
    foreach (var type in new[] { native.ValueParameter.Single().Type, native.ReturnType })
        Require(type.HasClassName && QualifiedName(fragment, type.ClassName) ==
                "System.Collections.Immutable.ImmutableArray1.Builder" && type.Argument.Count == 1 &&
                type.Argument[0].Type.HasClassName &&
                QualifiedName(fragment, type.Argument[0].Type.ClassName) == "kotlin.Throwable",
            "native nested alias slot lost its arity-projected classifier or Kotlin type argument");
}

static JsonDocument DecodeCarrierDocument(
    MetadataReader md, CustomAttributeHandleCollection handles, string attributeName) =>
    DecodeCarrierContent(CarrierPayload(md, handles, attributeName));

static byte[] CarrierPayload(
    MetadataReader md, CustomAttributeHandleCollection handles, string attributeName)
{
    var attributes = handles
        .Select(md.GetCustomAttribute)
        .Where(attribute => AttributeName(md, attribute) == attributeName)
        .ToArray();
    Require(attributes.Length == 1, $"expected one [{attributeName}] carrier, found {attributes.Length}");
    var blob = md.GetBlobReader(attributes[0].Value);
    Require(blob.ReadUInt16() == 1, $"invalid [{attributeName}] prolog");
    if (attributeName == CompilerCarrierCatalog.Body) Require(blob.ReadInt32() == -1, "expected whole-body carrier");
    var length = blob.ReadInt32();
    Require(length >= 0 && length <= blob.RemainingBytes - 2, $"invalid [{attributeName}] payload length");
    var payload = blob.ReadBytes(length);
    Require(blob.ReadUInt16() == 0 && blob.RemainingBytes == 0,
        $"unexpected named arguments in [{attributeName}]");
    return BirCarrier.Unframe(payload);
}

// Test-only inspection dump; production carrier readers use owning typed codecs.
static JsonDocument DecodeCarrierContent(byte[] payload) =>
    JsonDocument.Parse(MessagePack.MessagePackSerializer.ConvertToJson(payload));

static void VerifyNestedTypeCarriers(string path)
{
    using var stream = File.OpenRead(path);
    using var pe = new PEReader(stream);
    var md = MetadataAttributes.ReadImage(pe);
    foreach (var (name, classifier, arguments) in new[]
    {
        ("forwardedNestedMetadataItem", "nestedmetadata.Outer+Item", new[] { "kotlin.String", "*" }),
        ("forwardedNestedMetadataLeaf", "nestedmetadata.Nest+Middle+Leaf", new[] { "kotlin.Int", "kotlin.String", "*" }),
    })
    {
        var method = md.MethodDefinitions.Select(md.GetMethodDefinition)
            .Single(method => md.GetString(method.Name) == name);
        var parameter = method.GetParameters().Single(handle => md.GetParameter(handle).SequenceNumber == 1);
        var source = new MetadataAttributes(md).Slot(parameter)?.Exact
            ?? throw new InvalidDataException($"{name}: no exact Kotlin parameter type");
        using var document = JsonDocument.Parse(TypeNode.ToJson(source));
        var type = document.RootElement;
        Require(type.GetProperty("t").GetString() == "fqn" &&
            StripArities(type.GetProperty("name").GetString()!) == classifier,
            $"{name}: nested classifier ownership was not preserved");
        var actual = type.GetProperty("args").EnumerateArray().Select(argument =>
            argument.GetProperty("t").GetString() == "star" ? "*" : argument.GetProperty("name").GetString());
        Require(actual.SequenceEqual(arguments), $"{name}: Kotlin own-first type argument order was not preserved");
    }
}

static string AttributeName(MetadataReader md, CustomAttribute attribute)
{
    var ctor = attribute.Constructor;
    return ctor.Kind switch
    {
        HandleKind.MemberReference => TypeName(md, md.GetMemberReference((MemberReferenceHandle)ctor).Parent),
        HandleKind.MethodDefinition => DefinitionName(md,
            md.GetMethodDefinition((MethodDefinitionHandle)ctor).GetDeclaringType()),
        _ => "",
    };
}

static string TypeName(MetadataReader md, EntityHandle handle) => handle.Kind switch
{
    HandleKind.TypeDefinition => DefinitionName(md, (TypeDefinitionHandle)handle),
    HandleKind.TypeReference => ReferenceName(md, (TypeReferenceHandle)handle),
    _ => "",
};

static JsonObject BoundRows(IReadOnlyDictionary<int, TypeNode[]> bounds)
{
    var rows = new JsonObject();
    foreach (var (index, types) in bounds)
        rows[index.ToString(System.Globalization.CultureInfo.InvariantCulture)] =
            new JsonArray(types.Select(type => JsonNode.Parse(TypeNode.ToJson(type))).ToArray());
    return rows;
}

static string DefinitionName(MetadataReader md, TypeDefinitionHandle handle)
{
    var definition = md.GetTypeDefinition(handle);
    var parent = definition.GetDeclaringType();
    return parent.IsNil
        ? Join(md.GetString(definition.Namespace), md.GetString(definition.Name))
        : DefinitionName(md, parent) + "+" + md.GetString(definition.Name);
}

static string ReferenceName(MetadataReader md, TypeReferenceHandle handle)
{
    var reference = md.GetTypeReference(handle);
    return reference.ResolutionScope.Kind == HandleKind.TypeReference
        ? ReferenceName(md, (TypeReferenceHandle)reference.ResolutionScope) + "+" + md.GetString(reference.Name)
        : Join(md.GetString(reference.Namespace), md.GetString(reference.Name));
}

static string Join(string ns, string name) => string.IsNullOrEmpty(ns) ? name : ns + "." + name;

static string StripArities(string metadataName) => string.Join('+', metadataName.Split('+').Select(part =>
    part.Contains('`') ? part[..part.IndexOf('`')] : part));

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidDataException(message);
}

internal static class FixtureSlots
{
    internal static SlotMetadata? FixtureSlot(this MetadataAttributes attributes, MetadataReader md,
        MethodDefinitionHandle method, int sequence)
    {
        var slot = md.GetMethodDefinition(method).GetParameters()
            .SingleOrDefault(h => md.GetParameter(h).SequenceNumber == sequence);
        // A MethodDef can supply a direct FIR return without a Param row.
        return slot.IsNil && sequence == 0 ? attributes.WithDirectSlot(null, method, 0) : attributes.Slot(slot);
    }
}
