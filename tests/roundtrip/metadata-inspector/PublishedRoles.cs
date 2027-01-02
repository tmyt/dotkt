using System.Buffers.Binary;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;
using DotKt.Bir;
using Signatures = DotKt.Toolchain.RawSignatureTypeProvider<object>;

// Compare the roles carried by a published operation, not the body that
// implements it. Only images from one writer share FIR operand ordinals.
internal static class PublishedRoles
{
    internal enum Mode { SameWriter, IndependentWriters, InvocationPlans }

    [Flags]
    enum Rights
    {
        None = 0,
        AddressableField = 1,
        WritableField = 2,
        ConcreteMethod = 4,
        ClassOverride = 8,
        InterfaceImplementation = 16,
        Construct = 32,
    }

    enum ClassSlot { NotApplicable, Independent, Reuse }

    // The plan's vectors are ordered mappings. TypeNode equality preserves the
    // bound's scope and open binder without pinning its incidental FIR spelling.
    sealed record Contract(string Roles, string Invocation = "", MemberPlanFacet[]? Facets = null, TypeNode? Application = null,
        string? Binders = null, Rights MemberRights = Rights.None, ClassSlot Slot = ClassSlot.NotApplicable,
        bool? AllocatedSignature = null, string? FirDefinition = null)
    {
        public bool Matches(Contract other) => Binders == other.Binders && Roles == other.Roles && Invocation == other.Invocation && Application == other.Application
            && (Facets ?? []).SequenceEqual(other.Facets ?? [])
            && (AllocatedSignature == null || AllocatedSignature == other.AllocatedSignature)
            && FirDefinition == other.FirDefinition;

        public override string ToString() => (FirDefinition == null ? "" : $"{FirDefinition}; ")
            + (Binders == null ? "" : $"binders={Binders}; ")
            + Roles + (Application == null ? "" : $"; application={TypeNode.ToJson(Application)}")
            + (AllocatedSignature == null ? "" : $"; allocated={AllocatedSignature}")
            + (Invocation == "" ? "" :
            $"; invocation={Invocation}, facets=[{string.Join(", ", (Facets ?? []).Select(f =>
                $"{f.PrimaryIndex}:{TypeNode.ToJson(f.Bound)}:{f.NativeArgument}"))}]");
    }

    internal static void CompareFamilies(string lower, string higher, string targetProject)
    {
        using var platform = new ConsumerFrameworkReferences(targetProject);
        Compare(lower, higher, Mode.IndependentWriters, platform);
    }

    internal static void Compare(string baseline, string candidate, Mode mode) => Compare(baseline, candidate, mode, null);

    static void Compare(string baseline, string candidate, Mode mode, ConsumerFrameworkReferences? platform)
    {
        var expected = Read(baseline, mode, platform, out var stdlib);
        var actual = Read(candidate, mode, platform, out _);
        if (mode == Mode.InvocationPlans && expected.Count == 0)
            throw new InvalidOperationException($"{baseline}: no published invocation plans to compare");
        var differences = new List<string>();
        foreach (var (key, original) in expected)
        {
            if (!actual.TryGetValue(key, out var replacement))
            {
                differences.Add($"{key}: missing published entry");
                continue;
            }
            var lost = original.MemberRights & ~replacement.MemberRights;
            if (lost != Rights.None)
                differences.Add($"{key}: lost published rights [{lost}]");
            else if (original.Slot != replacement.Slot && (original.Slot == ClassSlot.Reuse || replacement.Slot == ClassSlot.Reuse))
                // A class slot may be reused by name/signature or reached via an
                // explicit override. Without replay, a different flag does not
                // prove that the old base and override calls still agree.
                differences.Add($"{key}: class slot reuse changed ({original.Slot} -> {replacement.Slot}); verify old base and override dispatch");
            else if (mode == Mode.IndependentWriters && original.Binders is { Length: > 0 } && replacement.Binders == null)
                // A binary forwarder need not introduce another callable in FIR.
                // Its matching MethodDef alone cannot prove the old binder map.
                differences.Add($"{key}: retained CLR entry lacks source binder evidence; verify old operand replay ({original} -> {replacement})");
            else if (!original.Matches(replacement))
                differences.Add($"{key}: {original} -> {replacement}");
        }
        // Only the shared Kotlin source links require equality in both directions.
        // Extra CLR entries in the implementation do not advertise Kotlin declarations.
        if (mode == Mode.SameWriter)
            foreach (var (key, entry) in actual)
                if (entry.FirDefinition != null && !expected.ContainsKey(key))
                    differences.Add($"{key}: extra implementation source link ({entry})");
        if (differences.Count != 0)
        {
            Console.Error.WriteLine($"{baseline} -> {candidate}:\n" + string.Join("\n", differences));
            Environment.ExitCode = 1;
            return;
        }
        var kind = mode == Mode.InvocationPlans ? "invocation"
            : stdlib ? "runtime signature and type" : "role";
        Console.WriteLine($"{Path.GetFileName(baseline)}: {expected.Count} published {kind} contracts matched");
    }

    static string Frame(NullableRepresentationFrame? frame, int arity) =>
        string.Join(",", Enumerable.Range(0, arity).Select(i => frame == null
            ? $"Ordinary:{i}" : $"{frame.PhysicalSlot(i).Representation}:{frame.PhysicalSlot(i).SourceIndex}"));

    static string Encode(string value) => Convert.ToBase64String(Encoding.UTF8.GetBytes(value));

    static string Signature(MethodSignature<string> signature) =>
        FormattableString.Invariant($"{signature.GenericParameterCount}:{signature.Header.RawValue}:{signature.RequiredParameterCount}:{Encode(signature.ReturnType)}:")
        + string.Join(",", signature.ParameterTypes.Select(Encode));

    static Dictionary<string, Contract> Read(string path, Mode mode, ConsumerFrameworkReferences? platform, out bool stdlib)
    {
        using var image = new PEReader(File.OpenRead(path));
        var md = MetadataAttributes.ReadImage(image);
        var facts = new MetadataAttributes(md);
        stdlib = facts.IsStandardLibrary;
        if (!facts.IsDotKtAssembly) throw new InvalidOperationException($"{path}: expected a DotKt assembly");
        var independent = mode == Mode.IndependentWriters;
        // Kotlin scope operands are not CLR TypeRefs. Bind a producer-relative
        // operand as the importer does. Adding a private dependency must not
        // change the published source scope.
        TypeNode? Bound(TypeNode? type) => type switch
        {
            TypeNode.Fqn f => f with {
                Assembly = f.DeclarationAssembly ??
                    (f.LocalDefinition == true || f.ProducerRelative == true ? facts.ClassifierAssembly : null),
                KotlinAssembly = null, LocalDefinition = null, ProducerRelative = null,
                Args = f.Args?.Select(node => Bound(node)!).ToArray(),
            },
            TypeNode.Projection p => p with { Of = Bound(p.Of)! },
            TypeNode.Nullable n => n with { Of = Bound(n.Of)! },
            TypeNode.Oblivious o => o with { Of = Bound(o.Of)! },
            TypeNode.Array a => a with { Elem = Bound(a.Elem)! },
            TypeNode.ByRef b => b with { Of = Bound(b.Of)! },
            TypeNode.Ptr p => p with { Of = Bound(p.Of)! },
            TypeNode.Mod m => m with { M = Bound(m.M)!, Of = Bound(m.Of)! },
            TypeNode.Fn f => f with { Ret = Bound(f.Ret)!, Recv = Bound(f.Recv),
                Params = f.Params.Select(node => Bound(node)!).ToArray(), Ctx = f.Ctx?.Select(node => Bound(node)!).ToArray() },
            TypeNode.FnPtr f => f with { Ret = Bound(f.Ret)!, Params = f.Params.Select(node => Bound(node)!).ToArray() },
            _ => type,
        };

        string Leaf(MetadataReader reader, EntityHandle handle)
        {
            var (scope, name) = platform?.Select(reader, handle) is { } definition
                ? Signatures.NominalLeaf(definition.Reader, definition.Handle)
                : Signatures.NominalLeaf(reader, handle);
            return $"{Encode(scope)}:{Encode(name)}";
        }

        var provider = new Signatures(Leaf);
        string Method(MethodDefinitionHandle handle)
        {
            var row = md.GetMethodDefinition(handle);
            var owner = row.GetDeclaringType();
            var methodName = md.GetString(row.Name);
            return $"[{Leaf(md, owner)}:{Encode(methodName)}:{Signature(row.DecodeSignature(provider, null!))}] {Signatures.NominalLeaf(md, owner).Name}.{methodName}";
        }

        // Links select a definition in THIS image, not a matching name in
        // the other one. Use a scoped signature only after following the link.
        string Definition(EntityHandle handle)
        {
            if (handle.Kind == HandleKind.TypeDefinition) return Leaf(md, handle);
            if (handle.Kind == HandleKind.MethodDefinition) return Method((MethodDefinitionHandle)handle);
            // A projected accessor can select storage directly, not a method.
            var field = md.GetFieldDefinition((FieldDefinitionHandle)handle);
            var kind = field.Attributes & FieldAttributes.Static;
            return $"field:{Leaf(md, field.GetDeclaringType())}:{kind}:{Encode(md.GetString(field.Name))}:{Encode(field.DecodeSignature(provider, null!))}";
        }

        var definitions = md.MethodDefinitions.ToDictionary(h => Signatures.DefinitionReference(md, h));
        var declared = new Lazy<Dictionary<string, MethodDefinitionHandle[]>>(() => facts.ReadIdentityTable()
            .GroupBy(entry => entry.Value.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Select(entry =>
                (MethodDefinitionHandle)MetadataTokens.EntityHandle(entry.Key)).ToArray(), StringComparer.Ordinal));

        MethodDefinitionHandle Resolve(string? identity)
        {
            if (identity == null) return default;
            if (definitions.TryGetValue(identity, out var row)) return row;
            return declared.Value.TryGetValue(identity, out var matches) && matches is [var selected] ? selected : default;
        }

        string PublishedDefinition(EntityHandle handle)
        {
            // Keep a linked public/protected definition's exact key. Private
            // implementation links can be reorganized without renaming the
            // published operation or changing its ordered ABI argument map.
            return handle.Kind switch
            {
                HandleKind.MethodDefinition when !PublishedMethod((MethodDefinitionHandle)handle) => "private method",
                HandleKind.FieldDefinition when !PublishedField((FieldDefinitionHandle)handle) => "private field",
                HandleKind.TypeDefinition when !Visible((TypeDefinitionHandle)handle) => "private type",
                _ => Definition(handle),
            };
        }

        string Source(DefinitionOperand source, MethodDefinitionHandle entry)
        {
            if (source.StdlibKey is { } key) return "stdlib:" + key.TokenText();
            if (source.MemberReference is { } reference)
            {
                var row = md.GetMemberReference((MemberReferenceHandle)MetadataTokens.EntityHandle(reference.Token));
                if (independent && row.Parent.Kind is not (HandleKind.TypeSpecification or HandleKind.TypeDefinition or HandleKind.TypeReference))
                    return Unresolved(entry, "lineage owner");
                var parent = row.Parent.Kind == HandleKind.TypeSpecification
                    ? md.GetTypeSpecification((TypeSpecificationHandle)row.Parent).DecodeSignature(provider, null!)
                    : Leaf(md, row.Parent);
                return $"external:{Encode(parent)}:{Encode(md.GetString(row.Name))}:{Signature(row.DecodeMethodSignature(provider, null!))}";
            }
            if (!independent) return Method(definitions[source.Identity!]);
            var target = Resolve(source.Identity);
            if (!target.IsNil) return PublishedDefinition(target);
            return Unresolved(entry, "lineage target");
        }

        string Unresolved(MethodDefinitionHandle entry, string role) =>
            throw new InvalidOperationException($"{path}: {Method(entry)}: {role} not bound in this image");
        string Association(MethodLink? link, MethodDefinitionHandle entry)
        {
            if (link == null) return "";
            var sources = link.Sources is { } lineage
                ? lineage.Select(source => Source(source, entry)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
                : Enumerable.Range(0, link.Rows.Length / sizeof(int))
                    .Select(i => MetadataTokens.EntityHandle(link.Row(i)))
                    .Select(handle => independent ? PublishedDefinition(handle) : Definition(handle));
            return $"{link.Role}:{string.Join(",", sources.Select(Encode))}";
        }

        // Match only the constraint edges the plan interprets as reference
        // storage inputs, not unrelated constraint ordering or private rows.
        string ReferenceStorage(MethodDefinitionHandle handle, MemberInvocationPlan.Method plan, int arity)
        {
            if (plan.ReferenceArguments.Length == 0) return "";
            var primary = plan.PrimaryArity(arity);
            var formals = md.GetMethodDefinition(handle).GetGenericParameters().Select(md.GetGenericParameter)
                .Where(p => p.Index < primary).ToArray();
            // Storage uppers are the final block of the invocation frame.
            var firstStorageUpper = arity - plan.ReferenceArguments.Length;
            return string.Join(",", plan.ReferenceArguments.Select((_, i) => formals.Single(formal =>
                formal.GetConstraints().Any(constraint => NativeSignatureReader.Type(md, md.GetGenericParameterConstraint(constraint).Type)
                    == new TypeNode.Tv("method", firstStorageUpper + i))).Index));
        }

        MemberPlanFacet[] Facets(MemberInvocationPlan plan) => independent
            ? plan.Facets.Select(facet => facet with { Bound = Bound(facet.Bound)! }).ToArray() : plan.Facets;

        Contract Invocation(string roles, MethodDefinitionHandle handle, int arity, MemberInvocationPlan? plan,
            TypeNode? application) => plan switch {
            null => new(roles, Application: application),
            MemberInvocationPlan.Factory factory => new(roles,
                $"factory primary={factory.Primary}, captured={factory.Captured}", Facets(factory), application),
            MemberInvocationPlan.Method method => new(roles,
                $"method addresses=[{Indices(method.Addresses)}], native=[{Indices(method.NativeArguments)}], " +
                $"related=[{Indices(method.RelatedArguments)}], reference=[{Indices(method.ReferenceArguments)}], " +
                $"locationUses=[{string.Join(",", method.LocationUses.Select(use => $"{use.Operand}:{use.Construction}=[{Indices(use.Parameters)}]"))}], " +
                $"storage=[{ReferenceStorage(handle, method, arity)}], " +
                $"representation={Representation(handle, method.RepresentationDeclaration)}", Facets(method), application),
            _ => throw new InvalidOperationException("Unknown projected invocation plan"),
        };

        string Representation(MethodDefinitionHandle entry, string? id)
        {
            if (!independent) return id == null ? "none" : definitions.TryGetValue(id, out var row) ? Method(row) : id;
            // The consumer borrows the selected declaration's nullable
            // frame, not the CLR name of the body furnishing that frame.
            var target = id != null ? Resolve(id)
                : facts.Member(entry)?.Link is { Role: MethodRole.ConstraintEntry } source
                    ? (MethodDefinitionHandle)MetadataTokens.EntityHandle(source.Row())
                    : entry;
            if (!target.IsNil)
            {
                var frame = facts.DeclarationIdentity(target)?.NullableFrame;
                return frame == null ? "ordinary" : Frame(frame, facts.PhysicalMemberFrame(target).MethodArity);
            }
            return Unresolved(entry, "representation frame");
        }

        string InnerFactory(MemberInnerFactory? factory, MethodDefinitionHandle entry)
        {
            if (factory == null) return "none";
            var map = Indices(factory.TypeArguments);
            if (!independent) return map;
            var target = Resolve(factory.Declaration);
            if (!target.IsNil) return $"{map}; inner={Encode(factory.Inner)}; constructor={PublishedDefinition(target)}";
            return $"{map}; {Unresolved(entry, "inner factory target")}";
        }

        string ManagedReference(ManagedReferenceTypeMetadata? reference)
        {
            if (!independent || reference == null) return "";
            var source = reference.Declaration is { } token
                ? PublishedDefinition(MetadataTokens.EntityHandle(token)) : "synthetic";
            return $"; reference owner={Encode(reference.Owner)}, slots=[{string.Join(",", reference.Slots)}], " +
                $"source={source}, slot={PublishedDefinition(MetadataTokens.EntityHandle(reference.SlotMethod))}, " +
                $"invoker={PublishedDefinition(MetadataTokens.EntityHandle(reference.InvokerMethod))}";
        }

        // A callback's receiver and context arguments may come from the
        // selected FIR shape, from its slot delta, or both. Compare what the
        // importer exposes, not the choice of encoding.
        static string Callback(SlotMetadata? slot)
        {
            var type = slot?.Surface;
            var fn = (type is TypeNode.Nullable n ? n.Of : type) as TypeNode.Fn;
            var receiver = fn?.Recv != null || slot?.ReceiverFunction == true;
            var contexts = fn?.Ctx?.Length is > 0 ? fn.Ctx.Length : slot?.ContextCount ?? 0;
            var suspend = fn?.Suspend == true;
            return receiver || contexts != 0 || suspend
                ? $"receiver={receiver},contexts={contexts},suspend={suspend}" : "";
        }

        var result = new Dictionary<string, Contract>(StringComparer.Ordinal);
        // Both images were linked from *one* FIR payload. Compare each
        // source position's selected target, never an ordinal in a PE table.
        var firSites = new Dictionary<EntityHandle, List<(string Site, string Role)>>();
        if (mode == Mode.SameWriter)
        {
            var site = 0;
            void Link(EntityHandle handle, string role)
            {
                if (!firSites.TryGetValue(handle, out var sites)) firSites.Add(handle, sites = []);
                sites.Add(($"FIR site {site++}", role));
            }
            foreach (var part in facts.ReadDeclarations().Parts)
            {
                var fir = new FirCallableTypes(part.Message);
                foreach (var (token, _) in fir.TypeLinks())
                {
                    var owner = (TypeDefinitionHandle)MetadataTokens.EntityHandle(token);
                    Link(owner, "type");
                    if (!facts.RichEnums.TryGetValue(owner, out var rich)) continue;
                    Link(rich.NameField, "enum name");
                    Link(rich.OrdinalField, "enum ordinal");
                    Link(rich.ValuesMethod, "enum values");
                    Link(rich.ValueOfMethod, "enum valueOf");
                    foreach (var entry in rich.Entries) Link(entry.Field, $"enum entry {entry.Name}");
                }
                // Native classes are replaced during import, not Kotlin type links.
                foreach (var item in part.Message.Class.SelectMany(c => c.CompilerPluginData))
                    if (part.Message.Strings.String[item.PluginId] == "dotkt.nativeType")
                    {
                        var target = MetadataTokens.EntityHandle(BinaryPrimitives.ReadInt32LittleEndian(item.Data.Span));
                        if (!target.IsNil) Link(target, "native type");
                    }
                foreach (var field in fir.FieldLinks()) Link(MetadataTokens.EntityHandle(field.Operand), "field");
                foreach (var call in fir.Links())
                    Link(MetadataTokens.EntityHandle(call.Operand), call.Types.AccessorKind ?? "callable");
            }
        }

        void Record(EntityHandle handle, string key, Contract contract, bool published)
        {
            if (published) result.Add(key, contract);
            if (!firSites.Remove(handle, out var sites)) return;
            // Kotlin visibility is carried by FIR, not by the target's CLR flags.
            // Compare the target's roles even when it has no public CLR entry.
            var definition = Definition(handle);
            foreach (var (site, role) in sites)
                result.Add(site, contract with { FirDefinition = $"{role} {definition}", MemberRights = Rights.None });
        }

        foreach (var owner in md.TypeDefinitions)
        {
            var visible = Visible(owner);
            if (!visible && mode != Mode.SameWriter) continue;
            var definition = md.GetTypeDefinition(owner);
            var isInterface = (definition.Attributes & TypeAttributes.Interface) != 0;
            var isSealed = (definition.Attributes & TypeAttributes.Sealed) != 0;
            if (mode != Mode.InvocationPlans)
            {
                var (_, name) = Signatures.NominalLeaf(md, owner);
                if (visible || firSites.ContainsKey(owner))
                {
                    var type = facts.TypeFacts(owner);
                    Record(owner, $"[{Leaf(md, owner)}] {name}", new(
                        $"type={type?.Role}, captured={type?.InnerCaptured}, binders={Frame(type?.Hierarchy?.NullableFrame, definition.GetGenericParameters().Count)}" +
                        ManagedReference(type?.ManagedReference),
                        Application: independent ? Bound(type?.Representation) : null), visible);
                }
                foreach (var field in definition.GetFields())
                {
                    var published = PublishedField(field);
                    var linked = firSites.ContainsKey(field);
                    if (!published && !linked) continue;
                    var row = md.GetFieldDefinition(field);
                    var attributes = row.Attributes;
                    // Literal values have no storage. Init-only fields retain
                    // readable storage but cannot be assigned by a caller.
                    var rights = Rights.None;
                    if (CanUse((attributes & FieldAttributes.FieldAccessMask) == FieldAttributes.Public, isSealed)
                        && (attributes & FieldAttributes.Literal) == 0)
                    {
                        rights |= Rights.AddressableField;
                        if ((attributes & FieldAttributes.InitOnly) == 0) rights |= Rights.WritableField;
                    }
                    Record(field, $"[{Definition(field)}] {name}.{md.GetString(row.Name)}",
                        new(independent || linked ? Callback(facts.Slot(field)) : "", MemberRights: rights), published);
                }
            }
            foreach (var handle in definition.GetMethods())
            {
                var row = md.GetMethodDefinition(handle);
                var published = PublishedMethod(handle);
                var linked = firSites.ContainsKey(handle);
                if (!published && !linked) continue;
                var member = facts.Member(handle);
                if (mode == Mode.InvocationPlans && member?.InvocationPlan == null) continue;
                var identity = facts.DeclarationIdentity(handle);
                var method = facts.PhysicalMemberFrame(handle);
                var binders = independent && method.MethodArity == 0 ? ""
                    : identity == null ? null : Frame(identity.NullableFrame, method.MethodArity);
                var slots = new DeclarationSlotRole[method.OperandCount];
                foreach (var parameter in row.GetParameters())
                {
                    var sequence = md.GetParameter(parameter).SequenceNumber;
                    if (sequence > 0) slots[sequence - 1] = facts.SlotRole(parameter);
                }
                var roles = $"slots={string.Join(",", slots)}; " +
                    $"reified={Indices(identity?.Reified)}; witnesses={Indices(identity?.NullableWitness)}; " +
                    $"reflected={Indices(identity?.ReflectedWitness)}; link={Association(member?.Link, handle)}; " +
                    $"inner map={InnerFactory(member?.InnerFactory, handle)}";
                if (independent || linked)
                {
                    var callbacks = Enumerable.Range(0, method.OperandCount + 1)
                        .Select(i => (i, role: Callback(facts.FixtureSlot(md, handle, i))))
                        .Where(item => item.role.Length != 0).Select(item => $"{item.i}:{item.role}");
                    roles += $"; callbacks={string.Join(";", callbacks)}";
                }
                var rights = Rights.None;
                var slot = ClassSlot.NotApplicable;
                if (mode != Mode.InvocationPlans)
                {
                    var attributes = row.Attributes;
                    var isStatic = (attributes & MethodAttributes.Static) != 0;
                    var isVirtual = (attributes & MethodAttributes.Virtual) != 0;
                    if ((attributes & MethodAttributes.Abstract) == 0
                        && CanUse((attributes & MethodAttributes.MemberAccessMask) == MethodAttributes.Public, isSealed))
                        rights |= Rights.ConcreteMethod;
                    // A base .ctor remains callable from a subclass even when
                    // abstracting the type takes newobj away from old clients.
                    if (!isStatic && (attributes & MethodAttributes.MemberAccessMask) == MethodAttributes.Public
                        && (definition.Attributes & TypeAttributes.Abstract) == 0 && md.StringComparer.Equals(row.Name, ".ctor"))
                        rights |= Rights.Construct;
                    if (isVirtual && (attributes & MethodAttributes.Final) == 0)
                    {
                        if (isInterface) rights |= Rights.InterfaceImplementation;
                        else if (!isStatic && !isSealed) rights |= Rights.ClassOverride;
                    }
                    // An independent instance method can acquire a new virtual
                    // slot without changing inherited dispatch. An override
                    // still reuses its class slot even if it cannot be overridden again.
                    if (!isInterface && !isStatic)
                        slot = isVirtual && (attributes & MethodAttributes.NewSlot) == 0 ? ClassSlot.Reuse : ClassSlot.Independent;
                }
                var extensible = (rights & (Rights.ClassOverride | Rights.InterfaceImplementation)) != 0;
                var extension = independent || linked ? member?.CompanionExtension : null;
                if (extension != null) roles += $"; extension={extension.Kind}";
                Record(handle, Method(handle), Invocation(roles, handle, method.MethodArity, member?.InvocationPlan, Bound(extension?.Receiver))
                    with { Binders = binders, MemberRights = rights, Slot = slot,
                        AllocatedSignature = extensible ? identity?.SignatureAllocated == true : null }, published);
            }
        }
        if (firSites.Count != 0)
            throw new InvalidOperationException($"{path}: unbound Kotlin declaration links at " +
                string.Join(", ", firSites.Values.SelectMany(sites => sites).Select(link => link.Site)));
        return result;

        static string Indices(int[]? values) => string.Join(",", values ?? []);
        static bool CanUse(bool isPublic, bool sealedOwner) => isPublic || !sealedOwner;
        bool PublishedMethod(MethodDefinitionHandle handle)
        {
            var row = md.GetMethodDefinition(handle);
            return (row.Attributes & MethodAttributes.MemberAccessMask) is
                MethodAttributes.Public or MethodAttributes.Family or MethodAttributes.FamORAssem
                && Visible(row.GetDeclaringType());
        }
        bool PublishedField(FieldDefinitionHandle handle)
        {
            var row = md.GetFieldDefinition(handle);
            return (row.Attributes & FieldAttributes.FieldAccessMask) is
                FieldAttributes.Public or FieldAttributes.Family or FieldAttributes.FamORAssem
                && Visible(row.GetDeclaringType());
        }
        bool Visible(TypeDefinitionHandle handle)
        {
            var row = md.GetTypeDefinition(handle);
            return (row.Attributes & TypeAttributes.VisibilityMask) switch
            {
                TypeAttributes.Public => true,
                TypeAttributes.NestedPublic or TypeAttributes.NestedFamily or TypeAttributes.NestedFamORAssem =>
                    Visible(row.GetDeclaringType()),
                _ => false,
            };
        }
    }
}
