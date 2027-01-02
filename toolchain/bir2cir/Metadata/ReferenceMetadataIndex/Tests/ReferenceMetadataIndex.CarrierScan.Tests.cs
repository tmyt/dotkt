using static ReferenceMetadataReader;
using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Toolchain;
using MessagePack;

sealed partial class ReferenceMetadataIndex
{
    static void GenerateTestMap(string reference, string runtime)
    {
        StdlibLinkMap.Generate(reference, runtime);
    }

    // Synthetic PE fixtures have no source fragments. Publish their selected
    // MethodDefs in the ordinary module's explicit supplemental entry list.
    static BlobBuilder AddKotlinEntries(MetadataBuilder metadata, params int[] methods)
    {
        var content = BirCarrier.EncodeMetadata(methods, (ref MessagePackWriter writer, int[] entries) => {
            writer.WriteArrayHeader(2);
            writer.WriteArrayHeader(2);
            writer.Write(MetadataAttributes.DefaultV1FirDialect);
            writer.Write(Array.Empty<byte>()); // empty KLIB header
            var tokens = new BlobBuilder();
            foreach (var method in entries) tokens.WriteInt32(method);
            writer.Write(tokens.ToArray());
        });
        var blob = new BlobBuilder();
        blob.WriteInt32(content.Length + 1);
        blob.WriteByte(0);
        blob.WriteBytes(content);
        metadata.AddManifestResource(ManifestResourceAttributes.Private,
            metadata.GetOrAddString(CompilerResources.KotlinMetadata), default, 0);
        return blob;
    }

    // Exercise the actual Build -> per-type scan -> carrier reader -> outer scan
    // boundaries. A direct decoder test cannot detect permissive scan catches.
    internal static void CarrierScanSelfTest()
    {
        ScopedMethodImplRows();
        ScopedNativeDefaultAccessorRows();
        AssemblyProfileAdmission();
        FirMetadataDialectAdmission();
        var semantic = new TypeNode.Nullable(new TypeNode.Fqn("kotlin.String"));
        var content = SlotMetadataCodec.Encode(new(Exact: semantic), SlotMetadataTarget.Return);
        void Scan(byte[] bytes, bool marked, bool generated, bool reject)
        {
            var file = Path.Combine(Path.GetTempPath(), "dotkt-carrier-scan-" + Guid.NewGuid().ToString("N") + ".dll");
            try
            {
                File.WriteAllBytes(file, CarrierScanImage(Path.GetFileNameWithoutExtension(file), bytes, marked, generated));
                ReferenceMetadataIndex index;
                try { index = Build(new[] { typeof(object).Assembly.Location, file }); }
                catch (InvalidDataException error) when (reject && error.InnerException != null
                    && error.Message.StartsWith("malformed [KotlinDotKtAbi] slot payload:", StringComparison.Ordinal))
                {
                    return;
                }
                if (reject) throw new InvalidOperationException("Authenticated carrier failure became a warning or partial reference index");
                var metadata = index.Assemblies.Single(assembly => assembly.Path == file).DotKt;
                var method = metadata.MemberBindings.Single(method => method.Owner == "CarrierScanSubject" && method.Name == "Read");
                var trusted = marked && generated;
                if (metadata.Diagnostics.Count != 0 || (trusted
                        ? !TypeNodeDataEquality.Equal(method.KotlinReturnType, semantic)
                        : method.KotlinReturnType != null))
                    throw new InvalidOperationException("Complete carrier scan lost its current payload or trusted/foreign distinction");
                // The literal reader must use the selected FieldDef's own declaring-module
                // row even when the assembly is not DotKt-owned.
                var literalField = index.ResolveRefTypeIn("CarrierScanSubject", Path.GetFileNameWithoutExtension(file))
                    ?.GetField("Literal", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly)
                    ?? throw new InvalidOperationException("Carrier scan lost its literal FieldDef");
                if (index.ReadLiteralFieldValue(literalField) is not BirConstant literal
                    || (trusted ? !TypeNodeDataEquality.Equal(literal.Type.Value, semantic)
                        : literal.Type.Value != new TypeNode.Fqn("System.String"))
                    || literal.Value.Value is not BirLiteral.TextLiteral { Value: "literal" })
                    throw new InvalidOperationException("Physical field lookup accepted a foreign carrier or lost its CLR fallback");
                if (trusted)
                {
                    // Rebuild the same assembly with identical signatures and row numbers.
                    // Neither a field nor an event accessor may bind across those images.
                    using var other = new PEReader(ImmutableArray.CreateRange(CarrierScanImage(
                        Path.GetFileNameWithoutExtension(file), bytes, marked, generated)));
                    var read = literalField.DeclaringType.GetMethod("Read");
                    (bool Field, bool Accessor) Matches(MetadataReader image) =>
                        (index.MatchesNativeField(literalField, "@" + RawSignatureTypeProvider<object>.DefinitionReference(
                            image, MetadataTokens.EntityHandle(literalField.MetadataToken))),
                         index.MatchesNativeMethod(read, RawSignatureTypeProvider<object>.EventAccessorReference(
                            image, (MethodDefinitionHandle)MetadataTokens.Handle(read.MetadataToken))));
                    if (Matches(index._snapshot.Universe.ModuleMetadata(read.Module)) != (true, true)
                        || Matches(other.GetMetadataReader()) != (false, false))
                        throw new InvalidOperationException("Projected CLR rows did not respect the selected module");
                }
            }
            finally { File.Delete(file); }
        }
        Scan(content, true, true, false);
        Scan(new byte[] { 0xc1 }, true, true, true);
        // These exact-name lookalikes do not authenticate: an undecodable body
        // is irrelevant and must not acquire authority through error handling.
        Scan(new byte[] { 0xc1 }, false, true, false);
        Scan(new byte[] { 0xc1 }, true, false, false);
        foreach (var truncateOrdinal in new[] { false, true })
        {
            var file = Path.Combine(Path.GetTempPath(), "dotkt-enum-scan-" + Guid.NewGuid().ToString("N") + ".dll");
            try
            {
                File.WriteAllBytes(file, CarrierScanImage(Path.GetFileNameWithoutExtension(file),
                    content, true, true, truncateOrdinal));
                var index = Build(new[] { typeof(object).Assembly.Location, file });
                var selected = new TypeNode.Fqn("CarrierScanEnum") { KotlinAssembly = Path.GetFileNameWithoutExtension(file) };
                if (truncateOrdinal || !index.TryKotlinBasicEnum(selected, out var data)
                    || !data.Entries.Select(entry => (entry.Name, entry.PhysicalValue))
                        .SequenceEqual(new[] { ("First", "40"), ("Second", "-3") }))
                    throw new InvalidOperationException("Reference scan lost Kotlin enum order or swallowed a bad ordinal");
            }
            catch (InvalidDataException error) when (truncateOrdinal && error.InnerException is BadImageFormatException) { }
            finally { File.Delete(file); }
        }
        AssemblyAndFacadeMarkerIdentity(semantic);
        MemberMetadataReadback();
        ScopedLogicalSuspendResult();
        TypeMetadataReadback();
        ReflectedPhysicalTypeIdentity();
        SelectedPhysicalMemberIdentity();
        SelectedGeneratedStaticParameterIdentity();
        ScopedCarrierRelations();
        ScopedExistentialCarrierNormalization();
        ScopedVarianceFacts();
        ScopedSelectedMethodSignature();
        ScopedInheritedNativeMethodDef();
        UnreadableTrustedReference();
        MalformedTrustedTypeDefinition();
        Console.WriteLine("[slot metadata reference scan] self-test OK (complete failure boundary, cached provenance and foreign literal fields)");
    }

    static void ScopedVarianceFacts()
    {
        var directory = Directory.CreateTempSubdirectory("dotkt-scoped-variance-");
        const string owner = "VarianceScope.Source`1";
        string Emit(string name, GenericParameterAttributes variance, bool isInterface = true, bool byRefLike = false,
            string physicalName = owner, bool constrainedInterface = false)
        {
            var assembly = new PersistedAssemblyBuilder(new AssemblyName(name), typeof(object).Assembly);
            var module = assembly.DefineDynamicModule(name);
            var definition = module.DefineType(physicalName,
                TypeAttributes.Public | (isInterface ? TypeAttributes.Interface | TypeAttributes.Abstract : 0)
                    | (byRefLike ? TypeAttributes.Sealed : 0), byRefLike ? typeof(ValueType) : null);
            if (byRefLike)
                definition.SetCustomAttribute(new CustomAttributeBuilder(
                    typeof(System.Runtime.CompilerServices.IsByRefLikeAttribute).GetConstructor(Type.EmptyTypes), []));
            if (physicalName == owner) definition.DefineGenericParameters("T")[0].SetGenericParameterAttributes(variance);
            var defined = definition.CreateType();
            if (constrainedInterface)
            {
                var contract = module.DefineType("VarianceScope.RootContract`1",
                    TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract);
                var parameter = contract.DefineGenericParameters("T")[0];
                parameter.SetBaseTypeConstraint(defined);
                parameter.SetInterfaceConstraints(typeof(IDisposable));
                contract.CreateType();
                var dependent = module.DefineType("VarianceScope.Dependent`2",
                    TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract);
                var formals = dependent.DefineGenericParameters("Child", "Parent");
                formals[0].SetBaseTypeConstraint(formals[1]);
                dependent.CreateType();
                module.DefineType("System.ValueType", TypeAttributes.Public).CreateType();
                module.DefineType("System.Enum", TypeAttributes.Public).CreateType();
            }
            var path = Path.Combine(directory.FullName, name + ".dll");
            assembly.Save(path);
            return path;
        }

        try
        {
            var first = Emit("VarianceCovariant", GenericParameterAttributes.Covariant);
            var second = Emit("VarianceInvariant", GenericParameterAttributes.None);
            const string producer = "VarianceKotlin";
            var kotlinFile = Path.Combine(directory.FullName, producer + ".dll");
            var hierarchy = new TypeHierarchyMetadata(Variances: ImmutableSortedDictionary<int, string>.Empty.Add(0, "out"));
            File.WriteAllBytes(kotlinFile, CarrierScanImage(producer,
                TypeMetadataCodec.Encode(new(KotlinTypeRole.Authored, Hierarchy: hierarchy)), marked: true, generated: true,
                typeMetadata: new(), genericSubject: true, subjectNamespace: "VarianceScope", subjectName: "Source"));
            const string constrainedProducer = "VarianceConstrainedKotlin";
            var constrainedFile = Path.Combine(directory.FullName, constrainedProducer + ".dll");
            File.WriteAllBytes(constrainedFile, CarrierScanImage(constrainedProducer,
                TypeMetadataCodec.Encode(new(KotlinTypeRole.Authored)), marked: true, generated: true,
                typeMetadata: new(), genericSubject: true, subjectNamespace: "VarianceScope", subjectName: "Source",
                subjectClassConstraint: "Exception"));
            using var index = Build([typeof(object).Assembly.Location, first, second, kotlinFile]);
            CapturedGenericInvocation.ScopedFixedFactsSelfTest(index);
            var variable = new TypeNode.Tv("type", 0);
            var unscoped = new TypeNode.Fqn(owner, [variable]);
            var covariant = unscoped with { Assembly = "VarianceCovariant" };
            var invariant = unscoped with { Assembly = "VarianceInvariant" };
            var kotlin = unscoped with { KotlinAssembly = producer };
            var kotlinPhysical = unscoped with { Assembly = producer };
            var surface = Emit("DotKt.Private.Stdlib", GenericParameterAttributes.None);
            var runtime = Emit("DotKt.Stdlib", GenericParameterAttributes.Covariant);
            using (var twins = Build([typeof(object).Assembly.Location, surface, runtime]))
                if (twins.SourceOwnerParameters(unscoped with { Assembly = "DotKt.Stdlib" }).Rows.Single().Variance.OrDefault() != "out"
                    || twins.SourceOwnerParameters(unscoped with { Assembly = "DotKt.Private.Stdlib" }).Rows.Single().Variance.OrDefault() != null)
                    throw new InvalidOperationException("Selected CLR variance did not come from the named stdlib TypeDef");
            using (var privateOnly = Build([typeof(object).Assembly.Location, surface], metadataBuild: true))
            {
                var selected = unscoped with { KotlinAssembly = "DotKt.Stdlib" };
                var context = new BirTypeLowering.PhysicalTypeContext(privateOnly, refBuild: true);
                if (BirTypeLowering.LowerPhysicalType(selected, context, typeArg: false)
                    != unscoped with { Assembly = "DotKt.Private.Stdlib" })
                    throw new InvalidOperationException("Reference projection linked an absent runtime stdlib instead of the selected twin");
            }

            var declarations = new Dictionary<string, ClrVarianceFacts.Declaration> {
                [owner] = new("interface", 0, ["out"], [new(variable, -1)]),
                ["Relay"] = new("interface", 0, ["out"], [new(covariant, 1)]),
            };
            foreach (var reverse in new[] { false, true })
            {
                var analysis = new ClrTypeVariance.Analysis(declarations, index);
                var selected = new[] { (covariant, "out"), (invariant, (string)null) };
                foreach (var (scope, expected) in reverse ? selected.Reverse() : selected)
                    if (analysis.Get(scope, 1, 0) != expected)
                        throw new InvalidOperationException("Scoped variance facts shared an assembly-independent cache entry");
                if (analysis.Get(unscoped, 1, 0) != null || analysis.Get(new TypeNode.Fqn("Relay"), 1, 0) != "out")
                    throw new InvalidOperationException("Scoped variance inherited a local namesake's invalidation");
            }
            foreach (var order in new[] { new[] { first, second, kotlinFile }, new[] { kotlinFile, second, first } })
            {
                using var metadata = Build([typeof(object).Assembly.Location, .. order]);
                var applications = new[] { covariant, invariant, kotlin, kotlinPhysical };
                if (!applications.Select(application => metadata.SourceOwnerParameters(application).Rows.Single().Variance.OrDefault())
                    .SequenceEqual(new string[] { "out", null, "out", null }))
                    throw new InvalidOperationException("Generic parameter facts crossed selected owners or source and CLR views");
                var fields = applications.Select((application, i) => new BirFieldDeclaration { Name = $"value{i}",
                    Type = application with { Args = [new TypeNode.Projection("out", variable)] } }).ToArray();
                var root = new BirFileDeclaration { Types = new IBirTypeDeclaration[] {
                    new BirClassDefinition { Name = "VarianceScope.Consumer", Kind = "class", Fields = fields },
                    new BirInterfaceDefinition { Name = owner, Kind = "interface",
                        TypeParams = new BirTypeParameter[] { new() { Name = "T", Variance = "in" } } },
                } };
                FBoundStarProjectionErasure.NormalizeRedundantProjections([root], metadata);
                if (!fields.Select(field => ((TypeNode.Fqn)field.Type.Value).Args.Single() is TypeNode.Projection)
                    .SequenceEqual(new[] { false, true, false, true }))
                    throw new InvalidOperationException("Redundant projection normalization consulted a namesake or the wrong parameter view");

                var formal = invariant with { Args = [new TypeNode.Tv("method", 0)] };
                root.Methods = new[] { new BirFunctionDeclaration { Name = "caller", Body = applications.Take(2)
                    .Select(application => (IBirStatement)new BirExpressionStatement { Expr = new BirCallStatic {
                        Method = "selected", Sig = new TypeNode[] { formal }, TypeArgs = new TypeNode[] { variable },
                        Args = new IBirExpression[] { new BirConstant { Type = application with { Args = [new TypeNode.Star()] } } },
                    } }).ToArray() } };
                var captured = CapturedGenericInvocation.PreserveSourceFacts([root], metadata).Single().Methods.Value.Single();
                if (!captured.Body.Value.Cast<BirExpressionStatement>()
                    .Select(statement => ((BirCallStatic)statement.Expr.Value)._capturedGenericArgument.IsPresent)
                    .SequenceEqual(new[] { false, true }))
                    throw new InvalidOperationException("Generic capture matched an argument against a different declaration with the same name");
            }
            var classPath = Emit("VarianceClass", GenericParameterAttributes.None, isInterface: false);
            const string stackScope = "VarianceStack";
            var stackPath = Emit(stackScope, GenericParameterAttributes.None, isInterface: false, byRefLike: true);
            const string objectScope = "VarianceObjectNamesake";
            var objectPath = Emit(objectScope, GenericParameterAttributes.None, isInterface: false,
                physicalName: "System.Object", constrainedInterface: true);
            var @class = unscoped with { Assembly = "VarianceClass" };
            foreach (var order in new[] { new[] { first, classPath }, new[] { classPath, first } })
            {
                using var kinds = Build([typeof(object).Assembly.Location, .. order]);
                if (!kinds.IsClassType(@class) || kinds.IsInterfaceType(@class)
                    || !kinds.IsInterfaceType(covariant) || kinds.IsClassType(covariant))
                    throw new InvalidOperationException("Scoped kind facts shared an assembly-independent name entry");
                var aliases = new Dictionary<string, string>();
                var namesake = new BirFileDeclaration { Types = new IBirTypeDeclaration[] {
                    new BirInterfaceDefinition { Name = owner, Kind = "interface" },
                } };
                foreach (var roots in new BirFileDeclaration[][] { [], [namesake] })
                {
                    var policy = GenericRepresentationPolicy.CreateSource(roots, aliases, kinds);
                    if (!policy.HasJointStorageBounds([@class, covariant])
                        || policy.HasJointStorageBounds([covariant])
                        || !policy.UsesNativeSupertypeSlots(covariant) || policy.OwnsValueSlots(covariant)
                        || !policy.HasNativeMethodSignature(false, false, [covariant]))
                        throw new InvalidOperationException("Storage and slot facts disagreed with the selected type declarations");
                }
            }
            foreach (var paths in new[] { new[] { classPath, stackPath },
                new[] { kotlinFile, classPath, stackPath }, new[] { stackPath, classPath, kotlinFile } })
            {
                using var metadata = Build([typeof(object).Assembly.Location, .. paths, objectPath]);
                var objectNamesake = new TypeNode.Fqn("System.Object") { Assembly = objectScope };
                FBoundStarProjectionErasure.ScopedPhysicalProjectionSelfTest(metadata, @class,
                    unscoped with { Assembly = stackScope }, paths.Contains(kotlinFile) ? kotlin : null, objectNamesake);
                FBoundStarProjectionErasure.ScopedSynthesisBoundsSelfTest(metadata, objectNamesake);
                ProjectedCallableEntries.ScopedReferenceBoundsSelfTest(metadata, objectScope);
            }
            foreach (var order in new[] { new[] { kotlinFile, constrainedFile }, new[] { constrainedFile, kotlinFile } })
            {
                using var metadata = Build([typeof(object).Assembly.Location, .. order]);
                FBoundStarProjectionErasure.ScopedNativeProofSelfTest(metadata,
                    kotlin with { KotlinAssembly = constrainedProducer }, kotlin);
                StarProjectionBoundLowering.ScopedReferenceBoundSelfTest(metadata,
                    kotlin with { KotlinAssembly = constrainedProducer }, kotlin);
            }
            var privateBoundSurface = Path.Combine(directory.FullName, "private-bound-surface.dll");
            File.WriteAllBytes(privateBoundSurface, CarrierScanImage("DotKt.Private.Stdlib",
                TypeMetadataCodec.Encode(new(KotlinTypeRole.Authored)), marked: true, generated: true,
                typeMetadata: new(), genericSubject: true, subjectNamespace: "VarianceScope", subjectName: "Source",
                subjectClassConstraint: "Exception"));
            using (var referenceOnly = Build([typeof(object).Assembly.Location, kotlinFile, privateBoundSurface], metadataBuild: true))
                StarProjectionBoundLowering.ScopedReferenceBoundSelfTest(referenceOnly,
                    kotlin with { KotlinAssembly = "DotKt.Stdlib" }, kotlin);
            using var aliasIndex = Build([typeof(object).Assembly.Location, kotlinFile, classPath, constrainedFile, objectPath]);
            const string target = "System.Collections.Generic.List";
            var aliasProducer = aliasIndex.Assemblies.Single(assembly => assembly.Path == kotlinFile);
            aliasProducer.DotKt.AliasesByTypeDef[owner] = new(target);
            aliasIndex.ReindexFixtureReference(aliasProducer.Name);
            var aliasBound = kotlin with { Args = [new TypeNode.Star()] };
            var capturedAlias = kotlin with { Args = [ClrDefinitionType(typeof(string))] };
            aliasIndex._snapshot.DeclarationById.Add("opaque-alias", new MemberBinding("CapturedAlias", "apply", 1, null, false, true,
                KotlinParameterTypes: [capturedAlias]));
            var opaque = aliasIndex.CapturedParameterWitnesses("opaque-alias", [ClrDefinitionType(typeof(object))]).Single();
            var foreignObject = new TypeNode.Fqn("System.Object") { Assembly = objectScope };
            if (!opaque.StorageOnly || opaque.Construction is not TypeNode.Fqn { Args.Length: 1 }
                || aliasIndex.CapturedParameterWitnesses("opaque-alias", [foreignObject]).Single() != (foreignObject, false))
                throw new InvalidOperationException("Opaque parameter witness admitted a different Object TypeDef");
            var nativeBound = @class with { Args = aliasBound.Args };
            var nominalBound = aliasBound with { KotlinAssembly = constrainedProducer };
            var boundRows = new[] { aliasBound, nativeBound, nominalBound }
                .Select(bound => new BirTypeParameter { Constraints = new TypeNode[] { bound } }).ToArray();
            FBoundStarProjectionErasure.EraseProjectedAliasConstraintsSource(
                new BirFileDeclaration { Methods = new[] { new BirFunctionDeclaration { TypeParams = boundRows } } }, aliasIndex);
            if (boundRows[0].Constraints.Value.Single() != new TypeNode.Fqn("kotlin.Any")
                || boundRows[1].Constraints.Value.Single() != nativeBound
                || boundRows[2].Constraints.Value.Single() != nominalBound)
                throw new InvalidOperationException("Alias constraint erasure did not follow the selected TypeDef");
            var applicationType = kotlin with { Args = [ClrDefinitionType(typeof(string))] };
            var expectedList = aliasIndex.ResolveDeclaredAliasTarget(new ClrAliasBinding(target),
                new TypeNode.Fqn(target, [new TypeNode.Tv("type", 0)])).MakeGenericType(aliasIndex.PlatformDefinition("System.String"));
            foreach (var localTypes in new[] { new HashSet<string>(), new HashSet<string> { target, owner } })
            {
                aliasIndex.SetLocalEmittedTypes(localTypes);
                if (FBoundStarProjectionErasure.ResolveClosedReferenceType(applicationType, aliasIndex) != expectedList)
                    throw new InvalidOperationException("Selected alias assignability did not consume the bound CLR application");
                if (aliasIndex.ResolveForeignProjectionType(applicationType) != expectedList.GetGenericTypeDefinition())
                    throw new InvalidOperationException("Selected alias eligibility consulted the local spelling of its CLR target");
                if (!AliasVarianceRepresentation.RequiresErasure(applicationType, aliasIndex)
                    || !aliasIndex.CapturedParameterWitnesses("opaque-alias", [ClrDefinitionType(typeof(object))]).Single().StorageOnly)
                    throw new InvalidOperationException("Selected opaque alias consulted the local spelling of its CLR target");
            }
            // Without a scope the spelling names only declarations of other references, none of them compiler
            // vocabulary. Neither the aliased row nor "no alias" may be chosen for it: the producer dropped the scope.
            // (A local declaration of the spelling would name itself instead, so none is emitted here.)
            aliasIndex.SetLocalEmittedTypes(new HashSet<string>());
            var unscopedApplication = applicationType with { KotlinAssembly = null };
            try
            {
                aliasIndex.ResolveForeignProjectionType(unscopedApplication);
                throw new Exception("An unscoped namesake spelling selected one referenced alias row");
            }
            catch (InvalidOperationException error) when (error.Message.Contains("the producer dropped its assembly scope")) { }
            aliasIndex.SetLocalEmittedTypes(new HashSet<string> { target, owner });
            if (AliasVarianceRepresentation.RequiresErasureFromSource(unscopedApplication, aliasIndex, ["out"]))
                throw new InvalidOperationException("A local owner without a declared alias consulted a namesake reference frame");
        }
        finally { directory.Delete(recursive: true); }
    }

    static void ScopedInheritedNativeMethodDef()
    {
        var directory = Directory.CreateTempSubdirectory("dotkt-inherited-methoddef-scope-");
        const string owner = "InheritedMethodDefScope.Base", member = "Read";
        string Emit(string name, Type value)
        {
            var assembly = new PersistedAssemblyBuilder(new AssemblyName(name), typeof(object).Assembly);
            var definition = assembly.DefineDynamicModule(name).DefineType(owner, TypeAttributes.Public);
            var method = definition.DefineMethod(member, MethodAttributes.Public | MethodAttributes.Virtual |
                MethodAttributes.NewSlot, value, [value]);
            var il = method.GetILGenerator();
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ret);
            definition.CreateType();
            var path = Path.Combine(directory.FullName, name + ".dll");
            assembly.Save(path);
            return path;
        }
        try
        {
            const string first = "InheritedMethodDefFirst", second = "InheritedMethodDefSecond";
            var a = Emit(first, typeof(string));
            var b = Emit(second, typeof(int));
            foreach (string[] paths in new[] { new[] { a, b }, new[] { b, a } })
            {
                using var index = Build([typeof(object).Assembly.Location, .. paths]);
                var left = index.ResolveRefTypeIn(owner, first).GetMethod(member);
                var right = index.ResolveRefTypeIn(owner, second).GetMethod(member);
                if (left.MetadataToken != right.MetadataToken || left.Module.ModuleVersionId == right.Module.ModuleVersionId)
                    throw new InvalidOperationException("The scoped inherited MethodDef test did not arrange a token collision");
                foreach (var method in new[] { left, right })
                {
                    var reader = index._snapshot.Universe.ModuleMetadata(method.Module);
                    var key = RawSignatureTypeProvider<object>.MethodKey(reader,
                        (MethodDefinitionHandle)MetadataTokens.Handle(method.MetadataToken));
                    var scope = new TypeNode.Fqn(owner) { Assembly = method.DeclaringType.Assembly.GetName().Name };
                    if (!index.TrySelectedInheritedNativeDeclaration(scope, key, out var selected)
                        || selected.MethodDefinition?.MetadataToken != method.MetadataToken
                        || selected.MethodDefinition.Module != method.Module
                        || selected.PhysicalReturn is not TypeNode.Fqn result || result.Name != method.ReturnType.FullName
                        || selected.PhysicalParameters is not [TypeNode.Fqn parameter]
                        || parameter.Name != method.GetParameters()[0].ParameterType.FullName)
                        throw new InvalidOperationException("Inherited native MethodDef binding changed the selected module");
                }
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    static void ScopedCarrierRelations()
    {
        using var index = Build([typeof(object).Assembly.Location]);
        const string semantic = "CarrierProbe.Widget.<companion:Companion>";
        index._snapshot.CompanionPhysicalOwnerBySemanticType.Add("First", semantic, "CarrierProbe.Widget+$Companion");
        index._snapshot.CompanionPhysicalOwnerBySemanticType.Add("Second", semantic, "Different.Widget$Companion");
        static bool Fails(Func<bool> read, string reason)
        {
            try { read(); return false; }
            catch (InvalidOperationException error) when (error.Message.Contains(reason)) { return true; }
        }
        const string dropped = "the producer dropped its assembly scope";
        const string conflicting = "the consumer must carry the declaration's assembly";

        // Unscoped reads are compiler vocabulary only: an admitted assembly answers, two publishers fail,
        // a fact held only by another reference is a dropped scope, and a local declaration has no reference fact.
        var facts = new ScopedOwnerFacts<string>();
        facts.Add("Stdlib", "k", "stdlib");
        facts.Add("Platform", "k", "platform");
        facts.Add("Stdlib", "homonym", "Carrier");
        facts.Add("Platform", "homonym", "Carrier");
        if (!facts.TryGetValue("k", null, assembly => assembly == "Stdlib", out var producer, out var fact)
                || producer != "Stdlib" || fact != "stdlib"
            || !Fails(() => facts.TryGetValue("k", null, _ => true, out _, out _), conflicting)
            || !Fails(() => facts.TryGetValue("homonym", null, _ => true, out _, out _), conflicting)
            || !Fails(() => facts.TryGetValue("k", null, assembly => assembly == "Other", out _, out _), dropped)
            || facts.TryGetValue("k", null, null, out _, out _)
            || !facts.TryGetValue("k", "Platform", null, out _, out fact) || fact != "platform")
            throw new InvalidOperationException("An unscoped owner fact chose a reference instead of failing");

        var source = new TypeNode.Fqn(semantic);
        if (!Fails(() => index.TryCompanionPhysicalOwner(source, out _), dropped)
            || !index.TryCompanionPhysicalOwner(source with { KotlinAssembly = "First" }, out var first)
            || !index.TryCompanionPhysicalOwner(source with { KotlinAssembly = "Second" }, out var second)
            || first != new TypeNode.Fqn("CarrierProbe.Widget+$Companion") { KotlinAssembly = "First" }
            || second != new TypeNode.Fqn("Different.Widget$Companion") { KotlinAssembly = "Second" }
            || index.TryCompanionPhysicalOwner(source with { KotlinAssembly = "Unrelated" }, out _))
            throw new InvalidOperationException("A companion relation escaped its declaring assembly");

        const string unique = "CarrierProbe.Unique";
        const string uniqueSemantic = unique + ".<companion:Named>";
        const string physical = unique + "+$Named";
        const string staticCarrier = unique + "$dotkt_statics";
        var selected = new TypeNode.Fqn(physical) { KotlinAssembly = "First" };
        TypeNode.Fqn InFirst(string name) => new(name) { KotlinAssembly = "First" };
        index._snapshot.CompanionPhysicalOwnerBySemanticType.Add("First", uniqueSemantic, physical);
        index._snapshot.CompanionSemanticTypeByPhysicalOwner.Add("First", unique + ".$Named", uniqueSemantic);
        index._snapshot.CompanionCarrierByPhysicalOwner.Add("First", unique, physical);
        index._snapshot.GenericStaticCarrierBySemanticOwner.Add("First", unique, staticCarrier);
        if (!index.TryCompanionPhysicalOwner(InFirst(uniqueSemantic), out var direct) || direct != selected
            || !index.TryCompanionMetadataCarrier(InFirst(physical), out var projected) || projected != selected
            || !index.TryGenericStaticCarrier(InFirst(unique), out var statics)
            || statics != new TypeNode.Fqn(staticCarrier) { KotlinAssembly = "First" })
            throw new InvalidOperationException("A representation lookup discarded the selected metadata producer");
        // Even a unique row is not a vocabulary answer for an unscoped spelling of another reference's declaration,
        // until that reference is the compile stdlib.
        if (!Fails(() => index.TryCompanionPhysicalOwner(new TypeNode.Fqn(uniqueSemantic), out _), dropped)
            || !index.WithFixtureReference("First", new ReferenceDotKtMetadata()).AsFixtureCompileStdlib("First")
                .TryCompanionPhysicalOwner(new TypeNode.Fqn(uniqueSemantic), out var vocabulary)
            || vocabulary != selected)
            throw new InvalidOperationException("An unscoped companion spelling did not follow the vocabulary rule");
        index.AsFixtureCompileStdlib(null);

        index.SetLocalEmittedTypes(new HashSet<string> { unique, physical });
        if (index.TryCompanionMetadataCarrier(new TypeNode.Fqn(physical), out _)
            || !index.TryCompanionMetadataCarrier(selected, out var importedCarrier)
            || importedCarrier != selected)
            throw new InvalidOperationException("A local carrier changed the origin of a scoped companion or was replaced by an import");
    }

    static void ScopedSelectedMethodSignature()
    {
        var directory = Directory.CreateTempSubdirectory("dotkt-selected-signature-");
        string Emit(string name, bool addMethods)
        {
            var assembly = new PersistedAssemblyBuilder(new AssemblyName(name), typeof(object).Assembly);
            var module = assembly.DefineDynamicModule(name);
            var argument = module.DefineType("CarrierSignature.Argument", TypeAttributes.Public).CreateType();
            if (addMethods)
            {
                var owner = module.DefineType("CarrierSignature.Owner", TypeAttributes.Public);
                foreach (var parameter in new[] { argument.MakeArrayType(), typeof(string) })
                    owner.DefineMethod("Select", MethodAttributes.Public | MethodAttributes.Static, typeof(void), [parameter])
                        .GetILGenerator().Emit(OpCodes.Ret);
                foreach (var discriminator in new[] { typeof(Action<int>), typeof(Action<string>) })
                    owner.DefineMethod("Callback", MethodAttributes.Public | MethodAttributes.Static, CallingConventions.Standard,
                        typeof(void), null, null, [typeof(Func<object, object>)], null, [[discriminator]])
                        .GetILGenerator().Emit(OpCodes.Ret);
                var witnessed = owner.DefineMethod("WithWitness", MethodAttributes.Public | MethodAttributes.Static,
                    typeof(void), [typeof(string), typeof(ValueTuple<int, Type, Func<object, object>, object>)]);
                witnessed.DefineGenericParameters("T");
                witnessed.GetILGenerator().Emit(OpCodes.Ret);
                owner.CreateType();
            }
            var path = Path.Combine(directory.FullName, name + ".dll");
            assembly.Save(path);
            return path;
        }
        try
        {
            const string first = "CarrierSignatureFirst", second = "CarrierSignatureSecond";
            using var index = Build([typeof(object).Assembly.Location, Emit(first, true), Emit(second, false)]);
            var owner = index.ResolveRefTypeIn("CarrierSignature.Owner", first);
            var selected = owner.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .Single(method => method.GetParameters()[0].ParameterType.IsArray);
            TypeNode Parameter(string scope) => new TypeNode.Array(new TypeNode.Fqn("CarrierSignature.Argument") { Assembly = scope });
            const string id = "selected-signature";
            var binding = new MemberBinding(owner.FullName, selected.Name, 1, null, false, true,
                MetadataToken: selected.MetadataToken, DeclarationId: id, DeclarationSourceName: selected.Name,
                DeclarationSemanticParams: [Parameter(first)]) {
                DeclaringReference = new(first, owner.FullName, owner.Module.ModuleVersionId),
            };
            index._snapshot.DeclarationById.Add(id, binding);
            if (!index.TryDeclarationIdentityMethod(id, 0, true, 1, owner, out var arrayMethod, out _)
                || arrayMethod.MetadataToken != selected.MetadataToken
                || !TypeNodeDataEquality.Equal(index.EmittedMethodSignature(arrayMethod).Parameters[0], Parameter(first)))
                throw new InvalidOperationException("Selected MethodDef lost the array element's declaring assembly");

            var callbacks = owner.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .Where(method => method.Name == "Callback").ToArray();
            var callback = callbacks.Single(method => index.LinkMethodSignature(method, required: true).Parameters[0]
                is TypeNode.Mod { M: TypeNode.Fqn { Args: [TypeNode.Fqn { Name: "System.Int32" }] } });

            const string callbackId = "selected-callback";
            var callbackBinding = binding with { Name = callback.Name, DeclarationSourceName = callback.Name,
                MetadataToken = callback.MetadataToken, DeclarationId = callbackId,
                DeclarationSemanticParams = [new TypeNode.Fn(false, new TypeNode.Fqn("kotlin.Unit"), [new TypeNode.Fqn("kotlin.Int")])] };
            index._snapshot.DeclarationById.Add(callbackId, callbackBinding);

            var exact = index.LinkMethodSignature(callback, required: true).Parameters[0];
            var value = new TypeNode.Fn(false, new TypeNode.Fqn("System.Object"), [new TypeNode.Fqn("System.Object")]);
            if (!index.TryDeclarationIdentityMethod(callbackId, 0, true, 1, owner, out var linked, out _)
                || linked.MetadataToken != callback.MetadataToken
                || !TypeNodeDataEquality.Equal(index.EmittedMethodSignature(linked).Parameters[0], exact))
                throw new InvalidOperationException("Selected MethodDef lost its modified declaration signature");
            TypeNode ValueKey(TypeNode slot) => ClrMemberResolution.SelectedPhysicalSlotKey(
                slot, index, linkedDefinition: true, valueShape: true);
            var callbacksKey = ValueKey(new TypeNode.Nullable(new TypeNode.Array(value)));
            if (callbacksKey != ValueKey(new TypeNode.Array(SignatureValueTypes.Of(exact)))
                || callbacksKey == ValueKey(TypeNode.Array.General(value, 2)))
                throw new InvalidOperationException("Nullable callback arrays must retain their physical element type and rank");

            var witnessed = owner.GetMethod("WithWitness")!;
            const string witnessedId = "selected-nullable-witness";
            index._snapshot.DeclarationById.Add(witnessedId, binding with {
                Name = witnessed.Name, DeclarationSourceName = witnessed.Name, DeclarationId = witnessedId,
                MethodArity = 1, ParamCount = 2, MetadataToken = witnessed.MetadataToken,
                NullableWitnessTypeParameterIndices = [0], DeclarationSemanticParams = [new TypeNode.Fqn("kotlin.String")],
            });
            if (!index.TryDeclarationIdentityMethod(witnessedId, 1, true, 2, owner, out var complete, out _)
                || complete.MetadataToken != witnessed.MetadataToken
                || index.TryDeclarationIdentityMethod(witnessedId, 1, true, 1, owner, out _, out _))
                throw new InvalidOperationException("The selected MethodDef must receive its finalized nullable witness slot");
        }
        finally { directory.Delete(recursive: true); }
    }

    // A DotKt-authored reference whose type cannot be read has lost trusted linkage: the scan fails rather than
    // dropping the type's rows. A foreign reference only reports the skipped type.
    static void UnreadableTrustedReference()
    {
        var directory = Directory.CreateTempSubdirectory("dotkt-unreadable-reference-");
        try
        {
            var dependency = new PersistedAssemblyBuilder(new AssemblyName("UnreadableDependency"), typeof(object).Assembly);
            var missing = dependency.DefineDynamicModule("UnreadableDependency")
                .DefineType("Unreadable.Base", TypeAttributes.Public).CreateType();
            string Emit(string name, bool marked, bool missingInMethod = false)
            {
                var assembly = new PersistedAssemblyBuilder(new AssemblyName(name), typeof(object).Assembly);
                if (marked) StampAssemblyProfile(assembly);
                var module = assembly.DefineDynamicModule(name);
                var owner = module.DefineType("Unreadable.Derived", TypeAttributes.Public, missingInMethod ? typeof(object) : missing);
                var path = Path.Combine(directory.FullName, name + ".dll");
                if (missingInMethod)
                {
                    var methods = new List<MethodBuilder>();
                    foreach (var (methodName, parameters) in new[] { ("Missing", new[] { missing }), ("Available", Type.EmptyTypes) })
                    {
                        var method = owner.DefineMethod(methodName, MethodAttributes.Static | MethodAttributes.Public, typeof(void), parameters);
                        methods.Add(method);
                        method.GetILGenerator().Emit(OpCodes.Ret);
                    }
                    owner.CreateType();
                    var metadata = assembly.GenerateMetadata(out var codeStream, out var fields);
                    var resources = AddKotlinEntries(metadata, methods.Select(m => m.MetadataToken).ToArray());
                    var image = new BlobBuilder();
                    new ManagedPEBuilder(PEHeaderBuilder.CreateLibraryHeader(), new MetadataRootBuilder(metadata),
                        codeStream, mappedFieldData: fields, managedResources: resources).Serialize(image);
                    File.WriteAllBytes(path, image.ToArray());
                    return path;
                }
                owner.CreateType();
                assembly.Save(path);
                return path;
            }
            var foreign = Emit("UnreadableForeign", false);
            using (var index = Build([typeof(object).Assembly.Location, foreign]))
                if (index.Assemblies.Single(assembly => assembly.Path == foreign).DotKt.Diagnostics.Count == 0)
                    throw new InvalidOperationException("A foreign reference's unreadable type was skipped without a diagnostic");
            var trusted = Emit("UnreadableTrusted", true);
            using (var index = Build([typeof(object).Assembly.Location, trusted]))
            foreach (var query in new Func<TypeNode.Fqn, Type>[] { index.ResolveSelectedType, index.PhysicalTypeForProof })
                try
                {
                    query(new TypeNode.Fqn("Unreadable.Derived") { Assembly = "UnreadableTrusted" });
                    throw new InvalidOperationException("An explicitly selected but unavailable TypeDef was treated as absent or usable");
                }
                catch (InvalidDataException error) when (error.InnerException is FileNotFoundException
                    && error.Message.Contains("Selected TypeDef '[UnreadableTrusted]Unreadable.Derived'", StringComparison.Ordinal)) { }

            var methodReference = Emit("UnavailableMethod", true, missingInMethod: true);
            using var pe = new PEReader(File.OpenRead(methodReference));
            var md = pe.GetMetadataReader();
            var moduleId = md.GetGuid(md.GetModuleDefinition().Mvid);
            var methods = md.GetTypeDefinition(md.TypeDefinitions.Single(handle =>
                md.GetString(md.GetTypeDefinition(handle).Name) == "Derived")).GetMethods().ToDictionary(
                handle => md.GetString(md.GetMethodDefinition(handle).Name),
                handle => $"{moduleId:N}:{MetadataTokens.GetToken(handle):X8}");
            using (var index = Build([typeof(object).Assembly.Location, methodReference]))
            {
                if (!index.TryReadSourceMethod(methods["Available"], out var available) || available.Name != "Available")
                    throw new InvalidOperationException("An unrelated signature failure removed a readable MethodDef on the same TypeDef");
                var missingId = methods["Missing"];
                foreach (var query in new Action[] {
                    () => index.TryReadSourceMethod(missingId, out _),
                    () => index.InlineExpansionFrame(missingId),
                    () => index.InlineValueByDeclarationIdentity(missingId),
                })
                    try
                    {
                        query();
                        throw new InvalidOperationException("An explicitly selected but unavailable MethodDef was treated as absent");
                    }
                    catch (InvalidDataException error) when (error.InnerException is FileNotFoundException
                        && error.Message.Contains("Selected MethodDef 'UnavailableMethod!Unreadable.Derived:", StringComparison.Ordinal)) { }
            }
            var dependencyPath = Path.Combine(directory.FullName, "UnreadableDependency.dll");
            dependency.Save(dependencyPath);
            using var complete = Build([typeof(object).Assembly.Location, dependencyPath, methodReference]);
            if (!complete.TryReadSourceMethod(methods["Missing"], out var selected) || selected.Name != "Missing")
                throw new InvalidOperationException("An available compile dependency did not restore the exact selected MethodDef");
        }
        finally { directory.Delete(recursive: true); }
    }

    static void MalformedTrustedTypeDefinition()
    {
        var directory = Directory.CreateTempSubdirectory("dotkt-corrupt-typedef-");
        try
        {
            const string name = "CorruptTrustedTypeDef";
            var assembly = new PersistedAssemblyBuilder(new AssemblyName(name), typeof(object).Assembly);
            StampAssemblyProfile(assembly);
            assembly.DefineDynamicModule(name).DefineType("BadType", TypeAttributes.Public).CreateType();
            using var image = new MemoryStream();
            assembly.Save(image);
            var bytes = image.ToArray();
            using (var pe = new PEReader(new MemoryStream(bytes)))
            {
                var reader = pe.GetMetadataReader();
                if (reader.GetHeapSize(HeapIndex.String) >= ushort.MaxValue)
                    throw new InvalidOperationException("Fixture requires small string handles");
                var nameOffset = pe.PEHeaders.MetadataStartOffset + reader.GetTableMetadataOffset(TableIndex.TypeDef)
                    + reader.GetTableRowSize(TableIndex.TypeDef) + sizeof(uint);
                System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(nameOffset), ushort.MaxValue);
            }
            var path = Path.Combine(directory.FullName, name + ".dll");
            File.WriteAllBytes(path, bytes);
            try { Build([typeof(object).Assembly.Location, path]).Dispose(); }
            catch (InvalidDataException error) when (error.InnerException is BadImageFormatException
                && error.Message.Contains("Kotlin metadata", StringComparison.Ordinal)) { return; }
            throw new InvalidOperationException("A corrupt TypeDef in a trusted assembly was admitted");
        }
        finally { directory.Delete(recursive: true); }
    }

    sealed record MemberScanOptions(bool Private = false, bool Generic = false, bool Duplicate = false,
        bool WrongTarget = false, int NativePropertyRows = 0, bool SuspendProbe = false);
    sealed record TypeScanOptions(bool Duplicate = false, bool WrongTarget = false, bool ContractInterface = false,
        GenericParameterAttributes Variance = GenericParameterAttributes.None, bool WrongInvoker = false,
        bool Existential = false, string InvokerName = "RenamedInvoker");

    static void ScopedExistentialCarrierNormalization()
    {
        var directory = Directory.CreateTempSubdirectory("dotkt-scoped-existential-");
        try
        {
            const string name = "CarrierScope.Box`1";
            var files = new[] { "CarrierLeft", "CarrierRight", "DotKt.Stdlib" }.Select(assembly => {
                var path = Path.Combine(directory.FullName, assembly + ".dll");
                File.WriteAllBytes(path, CarrierScanImage(assembly,
                    TypeMetadataCodec.Encode(new(KotlinTypeRole.Authored)), marked: true, generated: true,
                    typeMetadata: new(Existential: true), genericSubject: true, subjectNamespace: "CarrierScope", subjectName: "Box"));
                return path;
            }).ToArray();
            foreach (var order in new[] { files, files.Reverse().ToArray() })
            {
                using var refs = Build([typeof(object).Assembly.Location, .. order]);
                var left = new TypeNode.Fqn(name, [new TypeNode.Fqn("kotlin.String")]) { KotlinAssembly = "CarrierLeft" };
                var right = left with { KotlinAssembly = "CarrierRight" };
                FBoundStarProjectionErasure.ScopedCarrierNormalizationSelfTest(refs, left, right,
                    left with { KotlinAssembly = null, Assembly = "DotKt.Stdlib" });
                var source = left with { Args = [new TypeNode.Tv("method", 0)] };
                var carrier = new TypeNode.Fqn("CarrierScope.Box$star") { Assembly = "CarrierLeft" };
                var foreignCarrier = carrier with { Assembly = "CarrierRight" };
                var captured = new MemberBinding(name, "apply", 1, null, false, true,
                    MethodArity: 1, KotlinParameterTypes: [source], NullableFrame: new(1, [])) {
                    DeclaringReference = DeclaringReference.Of(refs.ResolveSelectedType(left)),
                };
                refs._snapshot.DeclarationById["captured-box"] = captured;
                var correct = refs.CapturedParameterWitnesses("captured-box", [carrier]).Single();
                if (correct.StorageOnly || correct.Construction != source with { KotlinAssembly = null, Assembly = "CarrierLeft" }
                    || refs.CapturedParameterWitnesses("captured-box", [foreignCarrier]).Single() != (foreignCarrier, false))
                    throw new InvalidOperationException("Captured parameter witness admitted a carrier from the wrong assembly");
                refs._snapshot.DeclarationById["captured-box"] = captured with { KotlinParameterTypes = [source with { KotlinAssembly = null }] };
                if (refs.CapturedParameterWitnesses("captured-box", [carrier]).Single() != (carrier, false))
                    throw new InvalidOperationException("Captured parameter witness inferred the declaration from an unscoped name");
                var declaration = refs.Assemblies.Single(reference => reference.Name == "CarrierLeft");
                const string marker = "CarrierScope.Box";
                declaration.DotKt.ValueRepresentations[marker] = new(null, null, null, null, marker, SourceTypeDef: name);
                var captures = ValueRepresentationLowering.CreateSource([], refs, false,
                    new([], refs, false), ValueRepresentationLowering.CaptureSource([]),
                    new(refs.Vocabulary.Aliases, refs), new([], refs));
                var expected = left with { KotlinAssembly = null, Assembly = "CarrierLeft" };
                refs.SetLocalEmittedTypes(new HashSet<string> { marker, name });
                if (captures.CaptureConstruction(left) != expected || captures.CaptureConstruction(right) != null
                    || captures.CaptureConstruction(expected) != null)
                    throw new InvalidOperationException("Capture marker took its definition from a scoped namesake");
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    static void ScopedLogicalSuspendResult()
    {
        const string kotlin = "SuspendResultKotlin", native = "SuspendResultNative";
        const string subject = "CarrierScanSubject`1";
        var directory = Directory.CreateTempSubdirectory("dotkt-suspend-result-scope-");
        try
        {
            var payload = MemberMetadataCodec.Encode(new(MemberFlags.Suspend,
                SuspendResult: new MemberSuspendResult.Literal(new TypeNode.Fqn("kotlin.Int"))), MemberMetadataTarget.Method);
            var producer = Path.Combine(directory.FullName, kotlin + ".dll");
            var namesake = Path.Combine(directory.FullName, native + ".dll");
            File.WriteAllBytes(producer, CarrierScanImage(kotlin, payload,
                marked: true, generated: true, member: new(SuspendProbe: true)));
            File.WriteAllBytes(namesake, CarrierScanImage(native, payload,
                marked: false, generated: true, member: new(SuspendProbe: true)));
            foreach (var files in new[] { new[] { producer, namesake }, new[] { namesake, producer } })
            {
                using var index = Build([typeof(object).Assembly.Location, .. files]);
                Type Owner(string scope) => index.ResolveSelectedType(new TypeNode.Fqn(subject) { Assembly = scope });
                var producerOwner = Owner(kotlin);
                var namesakeOwner = Owner(native);
                var source = producerOwner.GetMethod("Read");
                var foreign = namesakeOwner.GetMethod("Read");
                var openOwner = producerOwner.MakeGenericType(namesakeOwner.GetGenericArguments());
                if (source.MetadataToken != foreign.MetadataToken || source.Module.ModuleVersionId == foreign.Module.ModuleVersionId
                    || !index.HasLogicalSuspendResult(source) || index.HasLogicalSuspendResult(foreign)
                    || !index.HasLogicalSuspendResult(openOwner.GetMethod("Read"))
                    || index.HasLogicalSuspendResult(producerOwner.GetMethod("Plain")))
                    throw new InvalidOperationException("Logical suspend result escaped its declaring MethodDef");
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    static void TypeMetadataReadback()
    {
        var file = Path.Combine(Path.GetTempPath(), "dotkt-type-metadata-" + Guid.NewGuid().ToString("N") + ".dll");
        var namesake = Path.ChangeExtension(file, ".namesake.dll");
        var expected = new TypeMetadata(KotlinTypeRole.Authored);
        try
        {
            Write(expected, new());
            using (var index = Build([typeof(object).Assembly.Location, file]))
            {
                var metadata = index.Assemblies.Single(assembly => assembly.Path == file).DotKt;
                if (!metadata.KotlinAbiTypeDefs.Contains("CarrierScanSubject") ||
                    metadata.InnerCapturedCount.ContainsKey("CarrierScanSubject"))
                    throw new InvalidOperationException("Trusted TypeDef role did not preserve the standalone authored type");
            }
            Reject(expected, new(Duplicate: true));
            Reject(expected, new(WrongTarget: true));
            Reject(expected with { InnerCaptured = 1 }, new());
            Reject(expected with { Hierarchy = new(NullableFrame: new(1, [0])) }, new());

            var contract = new TypeMetadata(KotlinTypeRole.Implementation,
                ManagedReference: new("SemanticOwner", 0x06000003, [3], 0x06000003, 0x06000002));
            var generatedInterface = new TypeScanOptions(ContractInterface: true);
            Write(contract, generatedInterface);
            Write(contract, generatedInterface with { InvokerName = "NamesakeInvoker" }, namesake);
            foreach (var files in new[] { new[] { namesake, file }, new[] { file, namesake } })
            {
                using var index = Build([typeof(object).Assembly.Location, .. files]);
                var metadata = index.Assemblies.Single(assembly => assembly.Path == file).DotKt;
                var relation = metadata.ManagedReferenceContracts["SemanticOwner"].Single();
                using var image = new PEReader(File.OpenRead(file));
                var reader = image.GetMetadataReader();
                var selectedAccess = $"{reader.GetGuid(reader.GetModuleDefinition().Mvid):N}:06000003";
                if (relation.Declaration != selectedAccess || !relation.Slots.SequenceEqual(new[] { 3 }))
                    throw new InvalidOperationException("Managed-reference view changed invocation identity or owner-relative slot");
                var scope = Path.GetFileNameWithoutExtension(file);
                var owner = new TypeNode.Fqn("SemanticOwner`4", [new TypeNode.Star(), new TypeNode.Star(), new TypeNode.Star(), new TypeNode.Fqn("System.String")]) {
                    Assembly = scope,
                };
                if (index.TryManagedReferenceContract(owner, 0, 1, "another-declaration", out _, out _, out _))
                    throw new InvalidOperationException("Managed-reference contract was selected for a declaration it does not record");
                if (!index.TryManagedReferenceContract(owner, 0, 1, selectedAccess, out var carrier, out var slot, out var methods) ||
                    carrier.Args?.Single() is not TypeNode.Tv { Scope: "type", I: 3 }
                    || slot.MetadataToken != methods.Slot || methods != relation.Methods)
                    throw new InvalidOperationException("Selected managed-reference contract did not bind its exact slot and owner argument");
                var imported = index.ImportManagedReferenceContract(carrier, slot, methods);
                if (imported.ImportedInvoker.Assembly.OrDefault() != scope || imported.ImportedSlot.Assembly.OrDefault() != scope
                    || imported.ImportedInvoker.Name.OrDefault() != "RenamedInvoker")
                    throw new InvalidOperationException("Imported reference methods escaped the selected producer");
            }
            Reject(contract, generatedInterface with { Variance = GenericParameterAttributes.Covariant });
            Reject(contract, generatedInterface with { WrongInvoker = true });
        }
        finally { File.Delete(file); File.Delete(namesake); }

        void Write(TypeMetadata value, TypeScanOptions options, string path = null) =>
            File.WriteAllBytes(path ?? file, CarrierScanImage(Path.GetFileNameWithoutExtension(path ?? file),
                TypeMetadataCodec.Encode(value), marked: true, generated: true, typeMetadata: options));

        void Reject(TypeMetadata value, TypeScanOptions options)
        {
            Write(value, options);
            RequireRejected(() => {
                using var pe = new PEReader(File.OpenRead(file));
                new MetadataAttributes(pe.GetMetadataReader()).ValidateTypeMetadata();
            });
            RequireRejected(() => { using var _ = Build([typeof(object).Assembly.Location, file]); });
        }

        static void RequireRejected(Action scan)
        {
            try { scan(); }
            catch (InvalidDataException error) when (error.Message.Contains("KotlinDotKtAbi", StringComparison.Ordinal)) { return; }
            throw new InvalidOperationException("Malformed current type metadata escaped PE admission");
        }
    }

    static void ReflectedPhysicalTypeIdentity()
    {
        var fixture = Directory.CreateTempSubdirectory("dotkt-physical-type-identity-");
        try
        {
            var native = Path.Combine(fixture.FullName, "MarkedNative.dll");
            var authored = Path.Combine(fixture.FullName, "SelectedKotlin.dll");
            var referenceTwin = Path.Combine(fixture.FullName, "DotKt.Private.Stdlib.dll");
            File.WriteAllBytes(native, CarrierScanImage("MarkedNative",
                SlotMetadataCodec.Encode(new(Exact: new TypeNode.Fqn("kotlin.String")), SlotMetadataTarget.Return),
                marked: true, generated: true, genericSubject: true));
            File.WriteAllBytes(authored, CarrierScanImage("SelectedKotlin",
                TypeMetadataCodec.Encode(new(KotlinTypeRole.Authored)), marked: true, generated: true,
                typeMetadata: new(), genericSubject: true));
            File.WriteAllBytes(referenceTwin, CarrierScanImage("DotKt.Private.Stdlib",
                TypeMetadataCodec.Encode(new(KotlinTypeRole.Authored)), marked: true, generated: true,
                typeMetadata: new(), subjectNamespace: "kotlin", subjectName: "Boolean"));
            using var index = Build([typeof(object).Assembly.Location, native, authored, referenceTwin]);
            const string peer = "CarrierScanSubject`1";
            var stringType = index.PlatformDefinition("System.String");
            var markedNative = index.ResolveRefTypeIn(peer, "MarkedNative").MakeGenericType(stringType);
            var kotlinPeer = index.ResolveRefTypeIn(peer, "SelectedKotlin").MakeGenericType(stringType);
            var nativeList = index.PlatformDefinition("System.Collections.Generic.List`1").MakeGenericType(kotlinPeer);
            var lowerNative = ClrDeclarationMatching.RefTypeOf(index, null, markedNative, scoped: true);
            var lowerList = ClrDeclarationMatching.RefTypeOf(index, null, nativeList, scoped: true);
            if (lowerNative is not TypeNode.Fqn { Name: peer, Assembly: "MarkedNative" }
                || lowerList is not TypeNode.Fqn { Args: [TypeNode.Fqn { Name: peer, Assembly: "SelectedKotlin" }] })
                throw new InvalidOperationException("Reflection reinterpreted a selected TypeDef using another assembly's Kotlin declaration");
            index.WithFixtureReference("unscoped-alias", new ReferenceDotKtMetadata()
                .Declare("CarrierScanSubject", alias: "System.Collections.Generic.List"));
            if (ClrDeclarationMatching.AliasResolve(index, markedNative) != markedNative
                || ClrDeclarationMatching.AliasResolve(index, nativeList) != nativeList)
                throw new InvalidOperationException("Reflected signature matching consulted the unscoped alias map");
            // The fixture publishes TypeDef provenance; supply the stdlib's binding
            // separately so this check isolates where that existing alias is applied.
            index._snapshot.AssembliesByName["DotKt.Private.Stdlib"].DotKt.AliasesByTypeDef["kotlin.Boolean"] = new("System.Boolean");
            var semanticBoolean = index.ResolveRefTypeIn("kotlin.Boolean", "DotKt.Private.Stdlib");
            var referenceDelegate = index.PlatformDefinition("System.Func`1").MakeGenericType(semanticBoolean);
            var loweredDelegate = (TypeNode.Fqn)ClrDeclarationMatching.RefTypeOf(index, null, referenceDelegate, scoped: true);
            var direct = ClrDeclarationMatching.RefTypeOf(index, null, semanticBoolean, scoped: true);
            if (loweredDelegate.Args is not [TypeNode.Fqn { Name: "System.Boolean", Assembly: null }]
                || ClrDeclarationMatching.AliasResolve(index, semanticBoolean) != index.PlatformDefinition("System.Boolean"))
                throw new InvalidOperationException($"A native head concealed a selected semantic reference-twin argument: direct={direct}, argument={loweredDelegate.Args.Single()}");

            var genericTwin = Path.Combine(fixture.CreateSubdirectory("generic").FullName, "DotKt.Private.Stdlib.dll");
            File.WriteAllBytes(genericTwin, CarrierScanImage("DotKt.Private.Stdlib",
                TypeMetadataCodec.Encode(new(KotlinTypeRole.Authored)), marked: true, generated: true,
                typeMetadata: new(), genericSubject: true, constructedSelfReturn: true));
            using (var output = File.Create(genericTwin + ".definitions"))
                DotKt.Cir.DefinitionRows.Write(output, genericTwin, []);
            using (var generic = Build([typeof(object).Assembly.Location, native, genericTwin, authored], runtimeStdlibBuild: true))
            {
                var metadata = generic._snapshot.AssembliesByName["DotKt.Private.Stdlib"].DotKt;
                metadata.AliasesByTypeDef[peer] = new("CarrierScanSubject", "SelectedKotlin");
                var source = generic.ResolveRefTypeIn(peer, "DotKt.Private.Stdlib");
                var target = generic.ResolveRefTypeIn(peer, "SelectedKotlin");
                var argument = generic.CoreType("System.String");
                if (ClrDeclarationMatching.RefTypeOf(generic, null, source, scoped: true)
                        is not TypeNode.Fqn { Name: peer, Assembly: "SelectedKotlin", Args: null }
                    || ClrDeclarationMatching.AliasResolve(generic, source) != target
                    || ClrDeclarationMatching.AliasResolve(generic, source.MakeGenericType(argument)) != target.MakeGenericType(argument)
                    || generic.AliasTypeKey(generic.TypeKeyOf(source).Value) != generic.TypeKeyOf(target))
                    throw new InvalidOperationException("Open and closed alias types must keep the selected provider in matchers and metadata lookups");

                metadata.AliasesByTypeDef[peer] = new("System.IComparable");
                var closed = source.MakeGenericType(generic.CoreType("System.Object"));
                if (ClrDeclarationMatching.AliasResolve(generic, closed) != generic.CoreType("System.IComparable")
                    || ClrDeclarationMatching.RefTypeOf(generic, null, closed) is not TypeNode.Fqn { Name: "System.IComparable", Args: null })
                    throw new InvalidOperationException("Both alias matchers must select the closed non-generic signature");

                metadata.AliasesByTypeDef[peer] = new("System.Object");
                if (generic.LinkMethodSignature(source.GetMethod("Read"), required: true).Return
                    is not TypeNode.Fqn { Name: "System.Object", Args: null })
                    throw new InvalidOperationException("A PE signature must project the constructed alias, not substitute its generic head alone");
            }

            var runtimeTwin = Path.Combine(fixture.FullName, "DotKt.Stdlib.dll");
            File.WriteAllBytes(runtimeTwin, CarrierScanImage("DotKt.Stdlib",
                TypeMetadataCodec.Encode(new(KotlinTypeRole.Authored)), marked: true, generated: true,
                typeMetadata: new(), subjectNamespace: "kotlin", subjectName: "Boolean"));
            // Neither PE has identity attributes. Only the classifier was paired by the producer.
            foreach (var image in new[] { referenceTwin, runtimeTwin })
            {
                using var pe = new PEReader(File.OpenRead(image), PEStreamOptions.PrefetchMetadata);
                var md = pe.GetMetadataReader();
                var row = md.TypeDefinitions.Single(h => md.GetString(md.GetTypeDefinition(h).Name) == "Boolean");
                using var output = File.Create(image + ".definitions");
                DotKt.Cir.DefinitionRows.Write(output, image, [(MetadataTokens.GetToken(row), "classifier")]);
            }
            StdlibLinkMap.Generate(referenceTwin, runtimeTwin);
            using var twins = Build([typeof(object).Assembly.Location, referenceTwin, runtimeTwin]);
            var declaration = twins.ResolveRefTypeIn("kotlin.Boolean", "DotKt.Private.Stdlib");
            if (twins.PhysicalOwnerOf(declaration)?.Assembly != twins._snapshot.Universe.PhysicalStdlib)
                throw new InvalidOperationException("A build-only classifier link required a distributed identity");
            try
            {
                twins.PhysicalTwinOf(declaration.GetMethod("Read"));
                throw new InvalidOperationException("A method without producer identity used the runtime twin's namesake");
            }
            catch (InvalidOperationException error) when (error.Message.Contains("has no shipped counterpart", StringComparison.Ordinal)) { }
        }
        finally { fixture.Delete(recursive: true); }
    }

    static void SelectedPhysicalMemberIdentity()
    {
        var directory = Directory.CreateTempSubdirectory("dotkt-field-declaration-twins-");
        try
        {
            const string identity = "selected-storage";
            string Emit(string assembly, string ownerName, string methodName,
                (string Name, string Identity)[] additionalTypes, params (string Name, byte Element, string Identity)[] fields)
            {
                var path = Path.Combine(directory.FullName, assembly + ".dll");
                CarrierScanImage(assembly, [],
                    marked: true, generated: true, subjectName: ownerName, fields: fields,
                    physicalMethod: (methodName, "selected-callable"), physicalType: "selected-type", additionalTypes: additionalTypes,
                    modifiedArrayReturn: assembly == "DotKt.Stdlib", physicalColdEntry: true, linkedPath: path);
                return path;
            }
            var reference = Emit("DotKt.Private.Stdlib", "CarrierScanSubject", "Read",
                [("ReferenceOnly", "reference-only")], ("Original", 0x08, identity), ("Unused", 0x08, "reference-storage"));
            var runtime = Emit("DotKt.Stdlib", "ShippedSubject", "ReadImplementation",
                [("CarrierScanSubject", "different-type"), ("ReferenceOnly", "runtime-namesake")],
                ("Original", 0x0d, "namesake-storage"), ("Shipped", 0x0e, identity));
            GenerateTestMap(reference, runtime);
            var initial = Path.Combine(directory.FullName, "OrdinaryTarget.dll");
            File.WriteAllBytes(initial, CarrierScanImage("OrdinaryTarget", [],
                marked: true, generated: true, subjectName: "OrdinarySubject", fields: []));
            using var index = Build([typeof(object).Assembly.Location, reference, runtime, initial]);
            var owner = index.ResolveRefTypeIn("CarrierScanSubject", "DotKt.Private.Stdlib");
            var referenceOnly = index.ResolveRefTypeIn("ReferenceOnly", "DotKt.Private.Stdlib");
            var members = StdlibLinkMap.LoadDefinitions(reference, owner.Module.ModuleVersionId).Keys;
            if (members.ContainsKey(owner.MetadataToken) || !members.ContainsKey(owner.GetField("Original").MetadataToken))
                throw new InvalidOperationException("Portable member operands must be separate from type twins");
            PortableExecutableOperand(directory, index, owner.GetMethod("ContinueRead"), runtime);
            var mapPath = StdlibLinkMap.PathFor(reference);
            var good = File.ReadAllBytes(mapPath);
            var from = index._snapshot.Universe.ModuleMetadata(owner.Module);
            var to = index._snapshot.Universe.ModuleMetadata(index._snapshot.Universe.PhysicalStdlib.ManifestModule);
            void RejectMap(int offset, int replacement)
            {
                var damaged = (byte[])good.Clone();
                System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(damaged.AsSpan(offset), replacement);
                var path = Path.Combine(directory.FullName, "invalid.links");
                File.WriteAllBytes(path, damaged);
                try { StdlibLinkMap.Load(path, from, to); }
                catch (InvalidDataException) { return; }
                throw new InvalidOperationException($"Accepted wrong stdlib map entry at offset {offset}");
            }
            RejectMap(0, ~BitConverter.ToInt32(good, 0));
            RejectMap(16, ~BitConverter.ToInt32(good, 16));
            RejectMap(32, 0);
            RejectMap(44 + 4, 0x06000001);
            RejectMap(44 + 4, 0x02ffffff);
            // Last two entries are the reference fields. Two valid RIDs may
            // not claim the same physical field for a projected accessor.
            var fieldsEnd = 44 + sizeof(int) * new[] { TableIndex.TypeDef, TableIndex.MethodDef, TableIndex.Field }
                .Sum(table => from.GetTableRowCount(table) + 1);
            RejectMap(fieldsEnd - 4, BitConverter.ToInt32(good, fieldsEnd - 8));
            if (index.PhysicalOwnerOf(owner) is not { FullName: "ShippedSubject" } || index.PhysicalOwnerOf(referenceOnly) != null)
                throw new InvalidOperationException("Selected TypeDef proof used a runtime namesake instead of its identity");
            var typeContext = new BirTypeLowering.PhysicalTypeContext(index);
            TypeNode Lower(string name) => BirTypeLowering.LowerPhysicalType(
                new TypeNode.Fqn(name) { KotlinAssembly = "DotKt.Private.Stdlib" }, typeContext, typeArg: false);
            if (Lower("CarrierScanSubject") is not TypeNode.Fqn { Name: "ShippedSubject", Assembly: "DotKt.Stdlib" }
                || index.LinkedSlotType(owner) != index.PhysicalOwnerOf(owner))
                throw new InvalidOperationException("A signature used the runtime namesake instead of its mapped TypeDef");
            try
            {
                Lower("ReferenceOnly");
                throw new InvalidOperationException("An unmapped TypeDef used the runtime namesake");
            }
            catch (InvalidOperationException error) when (error.Message.Contains("no shipped counterpart", StringComparison.Ordinal)) { }
            var selected = ClrMemberReferences.FieldRefOf(index, null, owner.GetField("Original"), owner, null);
            if (selected.Assembly != "DotKt.Stdlib" || selected.DeclaringType is not TypeNode.Fqn { Name: "ShippedSubject" }
                || selected.Name != "Shipped"
                || selected.ReturnType != new TypeNode.Fqn("System.String"))
                throw new InvalidOperationException("Field reference did not use the selected shipped FieldDef's name and signature");
            var sourceField = owner.GetField("Original");
            if (index.SourceDeclarationOf(index.PhysicalTwinOf(sourceField)) != sourceField)
                throw new InvalidOperationException("Published field association was not retained across the moved TypeDef and FieldDef");
            var shippedField = index.ResolveSelectedField(BirMemberReference.FromPhysical(selected), isStatic: true);
            if (shippedField?.DeclaringType?.FullName != "ShippedSubject" || shippedField.Module.Assembly.GetName().Name != "DotKt.Stdlib"
                || shippedField.Name != "Shipped" || shippedField.FieldType.FullName != "System.String")
                throw new InvalidOperationException("Selected field facts did not come from the shipped FieldDef");
            var method = ClrMemberReferences.MemberRefOf(index, null, owner.GetMethod("Read"),
                MemberRefNode.Kinds.Method, owner, null);
            if (method.Assembly != "DotKt.Stdlib" || method.DeclaringType is not TypeNode.Fqn { Name: "ShippedSubject" }
                || method.Name != "ReadImplementation"
                || method.ReturnType is not TypeNode.Array { Elem: TypeNode.Mod { Req: false } })
                throw new InvalidOperationException("Method reference did not use the selected shipped MethodDef, owner and exact signature");
            var linked = BirMemberReference.FromPhysical(method);
            var retained = new BirCallStatic {
                Target = BirStaticTarget.Kotlin(ReadMethodDefinitionId(owner.GetMethod("Read")), nativeMethodKey: index.NativeMethodKeyOf(index.PhysicalTwinOf(owner.GetMethod("Read")))).WithMemberRef(linked) };
            ClrMemberResolution.ResolveReferencedStaticCalls(retained, index, null, null);
            if (!ReferenceEquals(retained.MemberRef.Value, linked) || retained.DeclarationId.IsPresent || retained.NativeMethodKey.IsPresent)
                throw new InvalidOperationException("Linked shipped method lost its selected reference or retained competing selectors");
            var coldCall = new BirNativeStatic { Ret = new TypeNode.Fqn("System.Object") };
            ClrMemberResolution.LinkReferencedColdCall(null, index, coldCall, ClrDefinitionType(index.PhysicalOwnerOf(owner)),
                null, BirMemberReference.FromPhysical(method), [], [], instance: false, superCall: false);
            if (coldCall.MemberRef.Value.Assembly.Value != "DotKt.Stdlib"
                || coldCall.MemberRef.Value.DeclaringType.Value is not TypeNode.Fqn { Name: "ShippedSubject" }
                || coldCall.MemberRef.Value.Name.Value != "ContinueRead")
                throw new InvalidOperationException("The selected static cold entry did not stay in the shipped image");
            var selectedProvider = ClrDefinitionType(owner);
            var emittedProvider = ClrDefinitionType(index.PhysicalOwnerOf(owner));
            if (index.TrySelectGeneratedStatic(selectedProvider, "ReadImplementation", 0, [], out _, out _)
                || !index.TrySelectGeneratedStatic(emittedProvider, "ReadImplementation", 0, [], out var runtimeMethod, out _)
                || runtimeMethod != index.EmittedMethodOf(owner.GetMethod("Read")))
                throw new InvalidOperationException("Generated static selection exchanged an explicit provider for its twin");
            var slotDirectory = directory.CreateSubdirectory("virtual");
            string EmitSlot(string assembly, string name, bool shipped, string identity = "selected-override")
            {
                var path = Path.Combine(slotDirectory.FullName, assembly + ".dll");
                CarrierScanImage(assembly, [], marked: true,
                    generated: true, fields: [], physicalMethod: (name, identity),
                    modifiedArrayReturn: shipped, authoredVirtualMethod: true, sourceMethodName: "originalRead", linkedPath: path);
                return path;
            }
            var slotRef = EmitSlot("DotKt.Private.Stdlib", "Read", false);
            var slotRuntime = EmitSlot("DotKt.Stdlib", "ReadImplementation", true);
            GenerateTestMap(slotRef, slotRuntime);
            using (var slots = Build([typeof(object).Assembly.Location, slotRef, slotRuntime]))
            {
                var declaring = slots.ResolveRefTypeIn("CarrierScanSubject", "DotKt.Private.Stdlib");
                var target = ClrMemberReferences.MemberRefOf(slots, null, declaring.GetMethod("Read"),
                    MemberRefNode.Kinds.Method, declaring, null);
                var read = declaring.GetMethod("Read");
                var sourceId = $"{read.Module.ModuleVersionId:N}:{read.MetadataToken:X8}";
                var recipe = slots.CompilerRuntimeInstanceSlot("CarrierScanSubject", "originalRead", 0);
                var call = recipe.Call(new BirThis(), [], []);
                if (call.Method.Value != "originalRead" || call.DeclarationId.Value != sourceId
                    || call.OwnerType.Value != recipe.Owner || call.Prop.IsPresent)
                    throw new InvalidOperationException("Runtime call lost the selected source member across physical renaming");
                if (!slots.TryDeclarationSignatureSlot(sourceId, out var slot, requireOverridable: true)
                    || slot.Owner != declaring.FullName || slot.Reference != declaring.GetMethod("Read") || slot.Return != target.ReturnType
                    || slot.Return is not TypeNode.Array { Elem: TypeNode.Mod { Req: false } }
                    || recipe.Identity != sourceId || recipe.Reference != declaring.GetMethod("Read"))
                    throw new InvalidOperationException("Selected override signature disagrees with its emitted MethodDef");
            }
            // A hoisted alias has a physical row but no instance override.
            var helperPath = Path.Combine(slotDirectory.CreateSubdirectory("alias").FullName, "DotKt.Stdlib.dll");
            CarrierScanImage("DotKt.Stdlib", [],
                marked: true, generated: true, fields: [],
                physicalMethod: ("ReadHelper", AliasHelperHoist.DeclarationIdentity("selected-override")),
                additionalTypes: [("Receiver", "receiver")], physicalParameterType: "Receiver", linkedPath: helperPath);
            GenerateTestMap(slotRef, helperPath);
            using (var helpers = Build([typeof(object).Assembly.Location, slotRef, helperPath]))
            {
                var original = helpers.ResolveRefTypeIn("CarrierScanSubject", "DotKt.Private.Stdlib").GetMethod("Read");
                if (helpers.SelectedPhysicalAliasHelper(original).Name != "ReadHelper"
                    || helpers.PhysicalTwinOf(original, requireCounterpart: false) != null)
                    throw new InvalidOperationException("An explicit-receiver helper cannot fill an instance slot");
            }
            string EmitConstrainedSlot(string assembly, GenericParameterAttributes constraint)
            {
                var path = Path.Combine(slotDirectory.CreateSubdirectory("constraints").FullName, assembly + ".dll");
                CarrierScanImage(assembly, [],
                    marked: true, generated: true, fields: [], physicalMethod: ("Read", "selected-generic-slot"),
                    physicalType: "selected-constrained-interface", virtualInterfaceConstraint: constraint, linkedPath: path);
                return path;
            }
            var constrained = new[] { typeof(object).Assembly.Location,
                EmitConstrainedSlot("DotKt.Private.Stdlib", GenericParameterAttributes.None),
                EmitConstrainedSlot("DotKt.Stdlib", GenericParameterAttributes.ReferenceTypeConstraint) };
            GenerateTestMap(constrained[1], constrained[2]);
            foreach (var metadataBuild in new[] { false, true })
            {
                using var slots = Build(constrained, metadataBuild: metadataBuild);
                var declaring = slots.ResolveRefTypeIn("CarrierScanSubject", "DotKt.Private.Stdlib");
                var chosen = declaring.GetMethod("Read");
                var implementation = slots.EmittedMethodOf(chosen);
                var expectedImage = metadataBuild ? "DotKt.Private.Stdlib" : "DotKt.Stdlib";
                var expectedConstraint = metadataBuild ? GenericParameterAttributes.None : GenericParameterAttributes.ReferenceTypeConstraint;
                if (implementation.GetGenericArguments().Single().GenericParameterAttributes != expectedConstraint)
                    throw new InvalidOperationException("Interface constraint fixture did not select the requested image");
                var descriptor = new BirMethodImpl { Owner = ClrDefinitionType(declaring), Member = "Read", Arity = 1,
                    Params = Array.Empty<TypeNode>(), Ret = new TypeNode.Fqn("System.Object"), SelectedReferenceMethod = chosen,
                    TypeParams = implementation.GetGenericArguments().Select(slots.SelectedNativeTypeParameter).ToArray() };
                var implementer = new BirClassDefinition { Name = "Consumer", Kind = "class", Interfaces = new[] { descriptor.Owner.Value },
                    Methods = new[] { new BirFunctionDeclaration { Name = "Forward", ClrInterfaceImpls = new[] { descriptor } } } };
                ClrMemberResolution.ResolveInterfaceSlots(null, [new BirFileDeclaration { Types = new[] { implementer } }], slots, metadataBuild);
                if (descriptor.MemberRef.OrDefault()?.Assembly.OrDefault() != expectedImage)
                    throw new InvalidOperationException("Constrained interface slot did not link to the MethodDef supplying its constraint rows");
            }
            var chosenPath = EmitSlot("InheritedProvider", "ReadSelected", false, "inherited-provider");
            var otherSlotPath = EmitSlot("InheritedNamesake", "ReadNamesake", false, "inherited-namesake");
            foreach (var order in new[] { new[] { chosenPath, otherSlotPath }, new[] { otherSlotPath, chosenPath } })
            {
                using var slots = Build([typeof(object).Assembly.Location, .. order]);
                var declaringSlot = new TypeNode.Fqn("CarrierScanSubject") { KotlinAssembly = "InheritedProvider" };
                var otherOwner = declaringSlot with { KotlinAssembly = "InheritedNamesake" };
                var selectedSlot = slots.ResolveRefTypeIn(declaringSlot.Name, declaringSlot.KotlinAssembly).GetMethod("ReadSelected");
                var selectedKey = $"{selectedSlot.Module.ModuleVersionId:N}:{selectedSlot.MetadataToken:X8}";
                if (slots.SelectedSourceMemberName(selectedKey, declaringSlot.Name) != "originalRead")
                    throw new InvalidOperationException("Inherited slot has no selected Kotlin source declaration");
                if (!slots.TrySelectedSourceMethodDeclaration(declaringSlot, selectedKey, 0, [], [], [],
                        out var inheritedMethod)
                    || inheritedMethod.PhysicalMember != "ReadSelected"
                    || slots.TrySelectedSourceMethodDeclaration(otherOwner, selectedKey, 0, [], [], [], out _))
                    throw new InvalidOperationException("Inherited declaration identity was replaced by a method or owner spelling");
            }
            var unrelated = Emit("OtherProducer", "CarrierScanSubject", "ReadAlternate", []);
            using var scoped = Build([typeof(object).Assembly.Location, reference, runtime, unrelated]);
            TypeNode.Fqn scope = new("CarrierScanSubject");
            var alias = new ClrAliasBinding(scope.Name, "OtherProducer");
            var authored = scope with { Assembly = "DotKt.Private.Stdlib" };
            if (scoped.BindAliasTarget(scope, alias).Assembly != alias.Assembly
                || scoped.BindAliasTarget(authored, alias) != authored)
                throw new InvalidOperationException("A CLR alias replaced its declared provider or retargeted an already scoped reference");
            // Two other references define the target's metadata name. A provider that does not define it, or that
            // is not a compile reference, fails; neither namesake answers for it.
            var core = typeof(object).Assembly.GetName().Name;
            foreach (var (provider, reason) in new[] {
                (core, $"has no definition in {core}"),
                ("MissingProducer", "declared in MissingProducer, which is not a compile reference") })
                try
                {
                    scoped.ResolveDeclaredAliasTarget(alias with { Assembly = provider }, scope);
                    throw new Exception("A CLR alias target missing from its declared provider was selected elsewhere");
                }
                catch (InvalidOperationException error) when (error.Message.Contains(reason)) { }
            var physicalId = ReadMethodDefinitionId(owner.GetMethod("Read"));
            bool Selects(string assembly, string name)
            {
                var selected = scope with { Assembly = assembly };
                var key = ReadMethodDefinitionId(scoped.ResolveRefTypeIn(scope.Name, assembly).GetMethod(name));
                return scoped.HasPublishedMethodDefinition(selected, key)
                    && scoped.TryDeclarationIdentityMethod(key, 0, true, 0,
                        scoped.ResolveRefTypeIn(scope.Name, assembly), out var definition, out _)
                    && definition.Name == name && definition.Module.Assembly.GetName().Name == assembly;
            }
            if (scoped.TryDeclarationIdentity(physicalId, out _, out _, out _, out _)
                || scoped.HasPublishedMethodDefinition(scope, physicalId)
                || scoped.HasPublishedMethodDefinition(scope with { Assembly = "OtherProducer" }, physicalId)
                || !Selects("DotKt.Private.Stdlib", "Read") || !Selects("OtherProducer", "ReadAlternate"))
                throw new InvalidOperationException("Published MethodDef identity entered the source index or lost its exact declaring scope");
            try
            {
                ClrMemberReferences.FieldRefOf(index, null, owner.GetField("Literal"), owner, null);
                throw new InvalidOperationException("A field without producer identity used the runtime twin's namesake");
            }
            catch (InvalidOperationException error) when (error.Message.Contains("has no shipped counterpart", StringComparison.Ordinal)) { }

            using var consumer = Build([typeof(object).Assembly.Location, reference]);
            var selectedReference = consumer.ResolveRefTypeIn("CarrierScanSubject", "DotKt.Private.Stdlib").GetMethod("Read");
            try
            {
                consumer.PhysicalTwinOf(selectedReference);
                throw new InvalidOperationException("A consumer used a reference MethodDef when the runtime image was missing");
            }
            catch (InvalidOperationException error) when (error.Message.Contains("requires the shipped stdlib image", StringComparison.Ordinal)) { }
            var selectedType = new TypeNode.Fqn("CarrierScanSubject") { Assembly = "DotKt.Private.Stdlib" };
            try
            {
                consumer.PhysicalTypeForProof(selectedType);
                throw new InvalidOperationException("A consumer used a reference TypeDef when the runtime image was missing");
            }
            catch (InvalidOperationException error) when (error.Message.Contains("requires the shipped stdlib image", StringComparison.Ordinal)) { }
            using (var output = File.Create(reference + ".definitions"))
                DotKt.Cir.DefinitionRows.Write(output, reference, []);
            using var producer = Build([typeof(object).Assembly.Location, reference], runtimeStdlibBuild: true);
            if (producer.PhysicalTwinOf(producer.ResolveRefTypeIn("CarrierScanSubject", "DotKt.Private.Stdlib").GetMethod("Read")) != null
                || producer.PhysicalTypeForProof(selectedType) != null)
                throw new InvalidOperationException("The runtime build tried to bind against a shipped image");
            if (producer.TrySelectGeneratedStatic(new TypeNode.Fqn("CarrierScanSubject") { Assembly = "DotKt.Stdlib" },
                    "Read", 0, [], out _, out _))
                throw new InvalidOperationException("Generated static selection used the compile twin as a missing physical provider");

            var namesakePath = Path.Combine(directory.CreateSubdirectory("namesake").FullName, "DotKt.Stdlib.dll");
            CarrierScanImage("DotKt.Stdlib", [],
                marked: true, generated: true, subjectName: "ReferenceOnly", fields: [],
                physicalMethod: ("ReadNamesake", "namesake-callable"), physicalType: "runtime-namesake", linkedPath: namesakePath);
            GenerateTestMap(reference, namesakePath);
            using var namesake = Build([typeof(object).Assembly.Location, reference, namesakePath]);
            var referenceProvider = new TypeNode.Fqn("ReferenceOnly") { Assembly = "DotKt.Private.Stdlib" };
            if (namesake.FindSelectedType(referenceProvider) == null
                || namesake.TrySelectGeneratedStatic(referenceProvider, "ReadNamesake", 0, [], out _, out _))
                throw new InvalidOperationException("A member miss substituted an unrelated same-named TypeDef");
        }
        finally { directory.Delete(recursive: true); }
    }

    static void PortableExecutableOperand(DirectoryInfo directory, ReferenceMetadataIndex producer, MethodInfo original, string runtime)
    {
        var alternative = Path.Combine(directory.CreateSubdirectory("alternate").FullName, "DotKt.Private.Stdlib.dll");
        CarrierScanImage("DotKt.Private.Stdlib", [], marked: true, generated: true,
            fields: [], physicalMethod: ("Read", "selected-callable|cold"), linkedPath: alternative);
        GenerateTestMap(alternative, runtime);
        var ordinary = Path.Combine(Path.GetDirectoryName(alternative), "OrdinaryTarget.dll");
        File.WriteAllBytes(ordinary, CarrierScanImage("OrdinaryTarget", [],
            marked: true, generated: true, subjectName: "OrdinarySubject", fields: [], insertDecoy: true));
        var source = producer.ResolveRefTypeIn("OrdinarySubject", "OrdinaryTarget").GetMethod("Read");
        var middle = new PersistedAssemblyBuilder(new AssemblyName("Middle"), source.ReturnType.Assembly);
        var reference = middle.DefineDynamicModule("Middle").GetMethodMetadataToken(source);
        var image = Path.Combine(directory.FullName, "Middle.dll");
        middle.Save(image);
        using var snapshot = BuildSnapshot([typeof(object).Assembly.Location, alternative, runtime, ordinary, image]);
        using var consumer = snapshot.OpenModule();
        var selected = consumer.ResolveRefTypeIn("CarrierScanSubject", "DotKt.Private.Stdlib").GetMethod("Read");
        var before = ReadMethodDefinitionId(original);
        var after = ReadMethodDefinitionId(selected);
        // A transient read failure must not poison the next module's first portable operand.
        using (var interrupted = snapshot.OpenModule())
        using (File.Open(StdlibLinkMap.PathFor(alternative), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            try { interrupted.TrySelectedStdlibDefinitionKey(after, out _); }
            catch (IOException) { }
        }
        if (original.MetadataToken == selected.MetadataToken ||
            !producer.TrySelectedStdlibDefinitionKey(before, out var key) ||
            !consumer.TrySelectedStdlibDefinitionKey(after, out var selectedKey) || key != selectedKey)
            throw new InvalidOperationException("A portable definition key did not follow its exact compiler declaration");
        // V1 MethodDef tag (06), followed by UTF-8 "selected-callable|cold".
        if (key.TokenText() != "AF6062CDC5AB31C83FA04D3B4A554D154E04F15860839251E6BFE9918D2685F9")
            throw new InvalidOperationException("The portable stdlib member encoding changed");

        var type = new TypeNode.Fqn("kotlin.String");
        BirCallStatic Call(string id, string owner = "CarrierScanSubject") => new() {
            Target = BirStaticTarget.Kotlin(id, new TypeNode.Fqn(owner)), Args = Array.Empty<IBirExpression>(),
        };
        var foreign = ReadMethodDefinitionId(source);
        var moved = consumer.ResolveRefTypeIn("OrdinarySubject", "OrdinaryTarget");
        var replacement = ReadMethodDefinitionId(moved.GetMethod("Read", Type.EmptyTypes));
        if (source.MetadataToken != moved.GetMethods().Single(m => m.Name == "Read" && m.GetParameters().Length == 1).MetadataToken)
            throw new InvalidOperationException("The old row must now refer to the wrong overload");
        var publication = new DefinitionPublication(producer);
        var inline = new BirInlinePayload {
            Params = new[] { new BirParameter { Name = "value", Type = type, KotlinType = type,
                Attrs = new[] { DefaultBirCarrier.Create(0, new BirCallEvaluation {
                    Type = type,
                    Bindings = new[] { new BirCallBinding {
                        Id = "producer-plan", Type = type, Expr = Call(before), Phase = "arg", Kind = "value",
                    } },
                    Expr = new BirBindingReference { Id = "producer-plan", Sty = type },
                }) } } },
            Body = new IBirStatement[] {
                new BirReturn { Value = Call(before) }, new BirReturn { Value = Call("local-definition") },
                new BirReturn { Value = Call(foreign, "OrdinarySubject") }, new BirReturn {
                    Value = new BirConstant { Type = type, Value = new BirLiteral.TextLiteral(before) } },
            },
        };
        var inlineCarrier = ExecutableBirCodec.Carrier(ExecutableBirCodec.EncodeInline(inline));
        var adapterCarrier = ConstructorAdapterCarrier.Create(new BirConstructorAdapterPayload {
            Parameters = Array.Empty<BirLocalBinding>(), Signature = Array.Empty<TypeNode>(),
            Statements = Array.Empty<IBirStatement>(), Arguments = new IBirExpression[] { Call(before) },
            TerminalSignature = new TypeNode[] { type },
        });
        var definitions = new Dictionary<string, string> { ["local-definition"] = "local-row" };
        ExecutableBirCodec.LinkBodies(new BirFileDeclaration {
            Methods = new[] { new BirFunctionDeclaration { Attrs = new[] { inlineCarrier } } },
            Types = new IBirTypeDeclaration[] { new BirClassDefinition {
                Ctors = new[] { new BirConstructor { Attrs = new[] { adapterCarrier } } },
            } },
        }, definitions, publication);
        var carrier = ExecutableBirCodec.Content(inlineCarrier);
        var content = carrier.Bytes.Value;
        using var pe = new PEReader(File.OpenRead(image));
        var reader = pe.GetMetadataReader();
        var module = reader.GetGuid(reader.GetModuleDefinition().Mvid);
        if (foreign == replacement || publication.References.Single().MemberRef is not { Assembly: "OrdinaryTarget", Name: "Read" })
            throw new InvalidOperationException("An external declaration must publish a scoped member reference");
        void Patch(byte[] blob, int offset, string id) =>
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(blob.AsSpan(offset), id == foreign ? reference : 0x06000042);
        foreach (var (offset, id) in carrier.TokenOffsets.Value.Zip(carrier.TokenKeys.Value)) Patch(content, offset, id);
        var decoded = ExecutableBirCodec.ReadInline(content, module, consumer.DefinitionImports);
        if (decoded.Params.Value[0] is not { Type.Value: TypeNode.Fqn { Name: "kotlin.String" },
                Attrs.IsPresent: false, KotlinType.IsPresent: false,
                DefaultBir.Value: { Index.Value: 0, Body.Value: BirCallEvaluation {
                    Bindings.Value: [{ Id.Value: var ordinal, Expr.Value: BirCallStatic nested }],
                    Expr.Value: BirBindingReference read,
                } } }
            || nested.DeclarationId.Value != after || ordinal == "producer-plan" || read.Id.Value != ordinal)
            throw new InvalidOperationException("An inline formal must carry the selected default, not its compiler parameter or CLR attribute");
        OpaqueCarrierTypeBinding.BindImportedExecutablePayload(decoded, "OrdinaryProducer", module, consumer.DefinitionImports);
        var defaultPlan = (BirCallEvaluation)DefaultBirCarrier.Decode(decoded.Params.Value[0].Attrs.Value[0]);
        var @default = (BirCallStatic)defaultPlan.Bindings.Value[0].Expr.Value;
        var adapter = ConstructorAdapterCarrier.Import(
            ExecutableBirCodec.Content(adapterCarrier).Bytes.Value, "OrdinaryProducer", "portable adapter", module, consumer.DefinitionImports);
        if (@default.DeclarationId.Value != after || ((BirCallStatic)adapter.Arguments.Value[0]).DeclarationId.Value != after ||
            decoded.Body.Value[3] is not BirReturn {
                Value.Value: BirConstant { Value.Value: BirLiteral.TextLiteral { Value: var literal } } } || literal != before ||
            !decoded.Body.Value.Take(3).Cast<BirReturn>().Select(node => ((BirCallStatic)node.Value.Value).DeclarationId.Value)
                .SequenceEqual(new[] { after, $"{module:N}:06000042", replacement }))
            throw new InvalidOperationException("Executable import lost a local, foreign or portable definition or rebased a literal");

        foreach (var role in new[] { MethodRole.Inherited, MethodRole.InheritedProjection })
        {
            var operands = DefinitionPublication.PublicationOperands(definitions, publication);
            var payload = MemberMetadataCodec.Encode(new(Link: new(role, [],
                new[] { new DefinitionOperand(before), new DefinitionOperand("local-definition"), new DefinitionOperand(foreign) })),
                MemberMetadataTarget.Method, operands: operands);
            foreach (var (offset, id) in operands.Fixups) Patch(payload, offset, id);
            var link = MemberMetadataCodec.Decode(payload, MemberMetadataTarget.Method, module: module).Link!;
            if (link.Role != role || link.Sources![0].StdlibKey != key ||
                !link.Sources.Select(value => DefinitionImports.Resolve(value, consumer.DefinitionImports))
                    .SequenceEqual(new[] { after, $"{module:N}:06000042", replacement }) ||
                DefinitionImports.Resolve(link.Sources[0], producer.DefinitionImports) != before)
                throw new InvalidOperationException("Inherited lineage did not preserve independently resolvable definition operands");
        }

        // The same middle DLL must still expose its other method when the
        // consumer selects an incompatible dependency without the linked row.
        var lineage = DefinitionPublication.PublicationOperands(definitions, publication);
        var linked = MemberMetadataCodec.Encode(new(Link: new(MethodRole.Inherited, [], [new(foreign)])),
            MemberMetadataTarget.Method, operands: lineage);
        var published = Path.Combine(directory.FullName, "Published.dll");
        File.WriteAllBytes(published, CarrierScanImage("Published", linked,
            marked: true, generated: true, member: new(), insertDecoy: true, linkOffset: lineage.Fixups.Single().Offset));
        // Use a separate method with no foreign signature or lineage: only reading its inline body needs OrdinaryTarget.
        var inlineOnly = ExecutableBirCodec.Carrier(ExecutableBirCodec.EncodeInline(new BirInlinePayload {
            Body = new IBirStatement[] { new BirReturn { Value = Call(foreign, "OrdinarySubject") } },
        }));
        ExecutableBirCodec.LinkBodies(new BirFileDeclaration {
            Methods = new[] { new BirFunctionDeclaration { Attrs = new[] { inlineOnly } } },
        }, definitions, publication);
        var inlineBody = ExecutableBirCodec.Content(inlineOnly);
        var publishedInline = Path.Combine(directory.FullName, "PublishedInline.dll");
        File.WriteAllBytes(publishedInline, CarrierScanImage("PublishedInline", inlineBody.Bytes.Value,
            marked: true, generated: true, fields: [], linkOffset: inlineBody.TokenOffsets.Value.Single(), inlineBody: true));
        var changed = Path.Combine(directory.CreateSubdirectory("changed").FullName, "OrdinaryTarget.dll");
        File.WriteAllBytes(changed, CarrierScanImage("OrdinaryTarget", [],
            marked: true, generated: true, subjectName: "OrdinarySubject", fields: [], physicalMethod: ("Other", "other")));
        foreach (var dependency in new[] { ordinary, changed })
        {
            using var index = Build([typeof(object).Assembly.Location, dependency, published, publishedInline]);
            var methods = index.ResolveRefTypeIn("CarrierScanSubject", "Published").GetMethods().Where(m => m.Name == "Read");
            if (index.BindingOfMethodDef(methods.Single(m => m.GetParameters().Length == 1)) == null)
                throw new InvalidOperationException("An unrelated link failure removed a readable overload");
            try
            {
                if (index.BindingOfMethodDef(methods.Single(m => m.GetParameters().Length == 0)) == null || dependency == changed)
                    throw new InvalidOperationException("The selected method did not require its own published link");
            }
            catch (InvalidDataException error) when (dependency == changed && error.InnerException is UnavailablePublishedMemberException) { }

            var inlineId = ReadMethodDefinitionId(index.ResolveRefTypeIn("CarrierScanSubject", "PublishedInline").GetMethod("Read"));
            try
            {
                if (index.InlineValueByDeclarationIdentity(inlineId)?.Body.OrDefault() is not
                    [BirReturn { Value.Value: BirCallStatic call }] || call.DeclarationId.Value != replacement || dependency == changed)
                    throw new InvalidOperationException("The selected inline method did not require its own foreign operand");
            }
            catch (InvalidDataException error) when (dependency == changed &&
                error.InnerException is UnavailablePublishedMemberException &&
                error.Message.Contains("Selected MethodDef 'PublishedInline!CarrierScanSubject:", StringComparison.Ordinal)) { }
        }
    }

    static void SelectedGeneratedStaticParameterIdentity()
    {
        var folder = Directory.CreateTempSubdirectory("dotkt-generated-parameter-twins-");
        try
        {
            const string referenceAssembly = "DotKt.Private.Stdlib", shippedAssembly = "DotKt.Stdlib";
            string Write(string assembly, string parameter, params (string Name, string Identity)[] types)
            {
                var path = Path.Combine(folder.FullName, assembly + ".dll");
                CarrierScanImage(assembly, [],
                    marked: true, generated: true, fields: [], physicalType: "provider",
                    physicalMethod: ("Read", "read"), additionalTypes: types, physicalParameterType: parameter, linkedPath: path);
                return path;
            }
            var reference = Write(referenceAssembly, "OriginalArgument", ("OriginalArgument", "argument"));
            var shipped = Write(shippedAssembly, "MovedArgument",
                ("OriginalArgument", "unrelated"), ("MovedArgument", "argument"));
            GenerateTestMap(reference, shipped);
            using var index = Build([typeof(object).Assembly.Location, reference, shipped]);
            var provider = new TypeNode.Fqn("CarrierScanSubject") { Assembly = referenceAssembly };
            bool Select(string assembly, string argument, out MethodInfo method) =>
                index.TrySelectGeneratedStatic(provider, "Read", 0,
                    [new TypeNode.Fqn(argument) { Assembly = assembly }], out method, out _);
            if (Select(shippedAssembly, "OriginalArgument", out _))
                throw new InvalidOperationException("Generated static selection accepted the shipped namesake parameter");
            if (!Select(referenceAssembly, "OriginalArgument", out var selected)
                || !Select(shippedAssembly, "MovedArgument", out var physical) || selected != physical
                || index.EmittedMethodOf(selected).GetParameters()[0].ParameterType.FullName != "MovedArgument")
                throw new InvalidOperationException("Generated static selection lost the exact parameter across the twin");
        }
        finally { folder.Delete(recursive: true); }
    }

    static void MemberMetadataReadback()
    {
        const string declaration = "probe-read";
        var file = Path.Combine(Path.GetTempPath(), "dotkt-source-method-" + Guid.NewGuid().ToString("N") + ".dll");
        try
        {
            var rowName = new MemberOrigin(NameFrom: OriginNameSource.MethodDef);
            foreach (var origin in new[] { new MemberOrigin(declaration), rowName, null })
            {
                var payload = MemberMetadataCodec.Encode(new MemberMetadata(MemberFlags.FacadeOpen, Origin: origin), MemberMetadataTarget.Method);
                Write(payload, new());
                using var index = Build([typeof(object).Assembly.Location, file]);
                var method = index.Assemblies.Single(assembly => assembly.Path == file).DotKt.MemberBindings
                    .Single(member => member.Owner == "CarrierScanSubject" && member.Name == "Read");
                using var pe = new PEReader(File.OpenRead(file));
                var md = pe.GetMetadataReader();
                var handle = MetadataTokens.MethodDefinitionHandle(method.MetadataToken & 0xffffff);
                var expected = origin == rowName ? method.Name : null;
                if (method.SourceMethodName != expected || method.SourceMethodDeclaration != origin?.SourceDeclaration ||
                    new MetadataAttributes(md).KotlinSourceMethodName(handle) != expected)
                    throw new InvalidOperationException("Member origin confused an absent association, physical name or source declaration ID");
            }

            var good = MemberMetadataCodec.Encode(new MemberMetadata(Origin: rowName), MemberMetadataTarget.Method);
            Reject([0x81, 0x00, 0x04], new(Private: true)); // Suspend flag, no required M4.
            var escapedBound = MemberMetadataCodec.Encode(
                new MemberMetadata(Bounds: new Dictionary<int, TypeNode[]> { [0] = [new TypeNode.Tv("method", 1)] }),
                MemberMetadataTarget.Method, sourceArity: 2);
            Reject(escapedBound, new(Private: true, Generic: true)); // Row 0 exists; the referenced method variable 1 does not.
            Reject([0x81, 0x04, 0x00], new()); // Own return reference, no own signature.
            Reject(good, new(Duplicate: true));
            Reject(good, new(WrongTarget: true));

            var renamed = MemberMetadataCodec.Encode(new MemberMetadata(Accessor: new(Name: "source")),
                MemberMetadataTarget.Method);
            Write(renamed, new(NativePropertyRows: 1));
            using (var index = Build([typeof(object).Assembly.Location, file]))
            {
                var method = index.Assemblies.Single(assembly => assembly.Path == file).DotKt.MemberBindings
                    .Single(row => row.Owner == "CarrierScanSubject" && row.Name == "Read");
                using var pe = new PEReader(File.OpenRead(file));
                var attributes = new MetadataAttributes(pe.GetMetadataReader());
                var handle = MetadataTokens.MethodDefinitionHandle(method.MetadataToken & 0xffffff);
                if (attributes.Member(handle)?.Accessor != new MemberPropertyAccessor("source", "get")
                    || method is not { SourcePropertyName: "source", AssociatedPropertyName: "Physical", AccessorKind: "get",
                        PropertyAssociation: null })
                    throw new InvalidOperationException("Property delta did not use the unique native relationship");
            }
            Reject(renamed, new(Private: true));
            Reject(renamed, new(NativePropertyRows: 2)); // Two distinct rows, not one edge with the same spelling.
        }
        finally { File.Delete(file); }

        void Write(byte[] payload, MemberScanOptions options) =>
            File.WriteAllBytes(file, CarrierScanImage(Path.GetFileNameWithoutExtension(file),
                payload, marked: true, generated: true, member: options));

        void Reject(byte[] payload, MemberScanOptions options)
        {
            Write(payload, options);
            ExpectInvalid(() => {
                using var pe = new PEReader(File.OpenRead(file));
                new MetadataAttributes(pe.GetMetadataReader()).ValidateMembers();
            });
            ExpectInvalid(() => { using var _ = Build([typeof(object).Assembly.Location, file]); });
        }

        static void ExpectInvalid(Action scan)
        {
            try { scan(); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("Malformed current Kotlin member metadata escaped PE admission");
        }
    }

    static void StampAssemblyProfile(PersistedAssemblyBuilder assembly)
    {
        var ctor = typeof(AssemblyMetadataAttribute).GetConstructor([typeof(string), typeof(string)])!;
        assembly.SetCustomAttribute(new CustomAttributeBuilder(ctor, [AssemblyAbiProfile.OriginKey, AssemblyAbiProfile.OriginValue]));
        assembly.SetCustomAttribute(new CustomAttributeBuilder(ctor, [AssemblyAbiProfile.ProfileKey, AssemblyAbiProfile.V1]));
    }

    static void FirMetadataDialectAdmission()
    {
        static byte[] Module(string dialect, byte[] header) => [0, .. BirCarrier.EncodeMetadata(dialect, (ref MessagePackWriter writer, string version) => {
            writer.WriteArrayHeader(2);
            writer.WriteArrayHeader(2);
            writer.Write(version);
            writer.Write(header);
            writer.Write(Array.Empty<byte>());
        })];
        foreach (var dialect in new[] { "2.2.0", "2.3.0", "2.4.0", "2.5.0" })
            if (MetadataAttributes.DecodeDeclarations(Module(dialect, [])).Dialect != dialect)
                throw new InvalidOperationException($"The FIR reader changed producer dialect {dialect}");
        foreach (var dialect in new[] { "2.4.1", "2.6.0" })
        {
            // Unsupported dialects must be rejected before parsing the invalid protobuf header.
            try { MetadataAttributes.DecodeDeclarations(Module(dialect, [0])); }
            catch (InvalidDataException error) when (error.Message.Contains(dialect, StringComparison.Ordinal)) { continue; }
            throw new InvalidOperationException($"The FIR reader admitted unsupported producer dialect {dialect}");
        }
    }

    static void AssemblyProfileAdmission()
    {
        var fixture = Directory.CreateTempSubdirectory("dotkt-profile-");
        var payload = SlotMetadataCodec.Encode(new(Exact: new TypeNode.Fqn("kotlin.String")), SlotMetadataTarget.Return);
        try
        {
            var path = Path.Combine(fixture.FullName, "ProfileSubject.dll");
            foreach (var (provenance, profiles, accepted) in new (bool, string[], bool?)[]
            {
                (false, ["1"], false), // An ABI key alone does not grant provenance.
                (true, ["1"], true),
                (true, [], null),
                (true, ["2"], null),
                (true, ["1", "1"], null),
            })
            {
                File.WriteAllBytes(path, CarrierScanImage("ProfileSubject",
                    payload, marked: provenance, generated: true, profiles: profiles));
                using (var pe = new PEReader(File.OpenRead(path)))
                    Check(() => new MetadataAttributes(MetadataAttributes.ReadImage(pe)).IsDotKtAssembly);
                Check(() =>
                {
                    using var index = Build([typeof(object).Assembly.Location, path]);
                    return index.Assemblies.Single(assembly => assembly.Path == path).DotKt.MemberBindings
                        .Single(method => method.Name == "Read").KotlinReturnType != null;
                });

                void Check(Func<bool> admit)
                {
                    try { if (admit() == accepted) return; }
                    catch (InvalidDataException) when (accepted == null) { return; }
                    throw new InvalidOperationException("Kotlin assembly provenance/profile admission mismatch");
                }
            }

            // The runtime twin is absent from the ordinary reference scan, but
            // its profile still has to be admitted when linking or opening it physically.
            var reference = Path.Combine(fixture.FullName, "DotKt.Private.Stdlib.dll");
            var runtime = Path.Combine(fixture.FullName, "DotKt.Stdlib.dll");
            CarrierScanImage("DotKt.Private.Stdlib", payload, marked: true, generated: true,
                physicalType: "profile-subject", linkedPath: reference);
            CarrierScanImage("DotKt.Stdlib", payload, marked: true, generated: true,
                physicalType: "profile-subject", linkedPath: runtime, profiles: ["2"]);

            Reject(() => GenerateTestMap(reference, runtime));
            if (File.Exists(StdlibLinkMap.PathFor(reference)))
                throw new InvalidOperationException("Incompatible stdlib pair wrote a link map");
            using var pair = Build([typeof(object).Assembly.Location, reference, runtime]);
            Reject(() => _ = pair._snapshot.Universe.PhysicalStdlib, physical: true);

            static void Reject(Action read, bool physical = false)
            {
                try { read(); }
                catch (InvalidDataException) when (!physical) { return; }
                catch (InvalidOperationException error) when (physical && error.InnerException is InvalidDataException) { return; }
                throw new InvalidOperationException("A paired runtime with an unsupported Kotlin assembly profile was admitted");
            }
        }
        finally { fixture.Delete(recursive: true); }
    }

    static void AssemblyAndFacadeMarkerIdentity(TypeNode semantic)
    {
        var fixture = Directory.CreateTempSubdirectory("dotkt-provenance-");
        try
        {
            var foreign = Path.Combine(fixture.FullName, "netstandard.dll");
            var emitter = new PersistedAssemblyBuilder(new AssemblyName("netstandard") { Version = new(1, 0) }, typeof(object).Assembly);
            var module = emitter.DefineDynamicModule("netstandard");
            AttributeType("System.Reflection.AssemblyMetadataAttribute", [typeof(string), typeof(string)]);
            AttributeType(TypeMetadataCodec.AttributeName, [typeof(byte[])]);
            emitter.Save(foreign);
            void AttributeType(string name, Type[] parameters)
            {
                var type = module.DefineType(name, TypeAttributes.Public | TypeAttributes.Sealed, typeof(Attribute));
                var ctor = type.DefineConstructor(MethodAttributes.Public, CallingConventions.Standard, parameters);
                var il = ctor.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Call, typeof(Attribute).GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic, Type.EmptyTypes)!);
                il.Emit(OpCodes.Ret);
                type.CreateType();
            }
            var failures = new List<string>();
            foreach (var foreignMarker in new[] { false, true })
            {
                var stem = foreignMarker ? "ForeignMarker" : "ForeignFacade";
                var path = Path.Combine(fixture.FullName, stem + ".dll");
                File.WriteAllBytes(path, CarrierScanImage(stem,
                    SlotMetadataCodec.Encode(new(Exact: semantic), SlotMetadataTarget.Return), true, true,
                    foreignMarker: foreignMarker, foreignFacade: true));
                using var pe = new PEReader(File.OpenRead(path));
                var attrs = new MetadataAttributes(MetadataAttributes.ReadImage(pe));
                if (attrs.IsDotKtAssembly == foreignMarker)
                    failures.Add($"{stem}: PE assembly provenance");
                if (foreignMarker && attrs.ReadIdentityTable().Count != 0)
                    failures.Add($"{stem}: same-named resource acquired Kotlin authority");
                if (attrs.TypeFacts(MetadataTokens.TypeDefinitionHandle(3))?.Role == KotlinTypeRole.FileFacade)
                    failures.Add($"{stem}: external facade attribute");
                using var index = Build([typeof(object).Assembly.Location, foreign, path]);
                var facts = index.Assemblies.Single(assembly => assembly.Path == path).DotKt;
                var method = facts.MemberBindings.Single(method => method.Name == "Read");
                if ((method.KotlinReturnType == null) != foreignMarker) failures.Add($"{stem}: reference assembly provenance");
            }
            // Presence of a trusted local definition must not authorize a
            // namesake constructor from a different assembly.
            var mixed = Path.Combine(fixture.FullName, "ForeignAndLocalTypeMetadata.dll");
            var authored = new TypeMetadata(KotlinTypeRole.Authored);
            File.WriteAllBytes(mixed, CarrierScanImage(Path.GetFileNameWithoutExtension(mixed),
                TypeMetadataCodec.Encode(authored), marked: true, generated: true, foreignFacade: true, typeMetadata: new()));
            using (var pe = new PEReader(File.OpenRead(mixed)))
            {
                var attrs = new MetadataAttributes(pe.GetMetadataReader());
                attrs.ValidateTypeMetadata();
                if (attrs.TypeFacts(MetadataTokens.TypeDefinitionHandle(3)) != authored)
                    failures.Add("foreign and local application did not resolve to the exact local TypeDef carrier");
            }
            using (var index = Build([typeof(object).Assembly.Location, foreign, mixed]))
            {
                var facts = index.Assemblies.Single(assembly => assembly.Path == mixed).DotKt;
                if (!facts.KotlinAbiTypeDefs.Contains("CarrierScanSubject"))
                    failures.Add("foreign TypeDef constructor overrode local Kotlin ownership");
            }
            if (failures.Count != 0)
                throw new InvalidOperationException("Non-owning metadata acquired Kotlin authority: " + string.Join(", ", failures));
        }
        finally { fixture.Delete(recursive: true); }
    }

    static byte[] CarrierScanImage(string name, byte[] payload, bool marked, bool generated,
        bool? truncateOrdinal = null, bool foreignMarker = false, bool foreignFacade = false,
        MemberScanOptions member = null, TypeScanOptions typeMetadata = null, bool genericSubject = false,
        string subjectNamespace = null, string subjectName = "CarrierScanSubject",
        (string Name, byte Element, string Identity)[] fields = null,
        (string Name, string Identity)? physicalMethod = null, string physicalType = null,
        (string Name, string Identity)[] additionalTypes = null, bool modifiedArrayReturn = false,
        string subjectClassConstraint = null, bool authoredVirtualMethod = false, string sourceMethodName = null,
        string physicalParameterType = null, bool constructedSelfReturn = false,
        GenericParameterAttributes? virtualInterfaceConstraint = null, bool physicalColdEntry = false, string linkedPath = null,
        bool insertDecoy = false, int? linkOffset = null, string[] profiles = null, bool inlineBody = false)
    {
        var metadata = new MetadataBuilder();
        var il = new BlobBuilder();
        var bodies = new MethodBodyStreamEncoder(il);
        StringHandle Text(string value) => metadata.GetOrAddString(value);
        BlobHandle Signature(params byte[] bytes) => metadata.GetOrAddBlob(bytes);
        int Body(Action<InstructionEncoder> emit)
        {
            var encoder = new InstructionEncoder(new BlobBuilder());
            emit(encoder);
            return bodies.AddMethodBody(encoder, maxStack: 8, localVariablesSignature: default,
                attributes: MethodBodyAttributes.None);
        }
        metadata.AddModule(0, Text(name + ".dll"), metadata.GetOrAddGuid(Guid.NewGuid()), default, default);
        var assembly = metadata.AddAssembly(Text(name), new Version(1, 0), default, default, default, AssemblyHashAlgorithm.None);
        var coreName = typeof(object).Assembly.GetName();
        var core = metadata.AddAssemblyReference(Text(coreName.Name), coreName.Version, default,
            metadata.GetOrAddBlob(coreName.GetPublicKeyToken()), default, default);
        TypeReferenceHandle CoreType(string ns, string type) => metadata.AddTypeReference(core, Text(ns), Text(type));
        var objectType = CoreType("System", "Object");
        var attributeType = CoreType("System", "Attribute");
        var generatedType = CoreType("System.Runtime.CompilerServices", "CompilerGeneratedAttribute");
        var foreign = foreignMarker || foreignFacade
            ? metadata.AddAssemblyReference(Text("netstandard"), new Version(1, 0), default, default, default, default)
            : default;
        var markerType = metadata.AddTypeReference(foreignMarker ? foreign : core,
            Text("System.Reflection"), Text("AssemblyMetadataAttribute"));
        var attributeCtor = metadata.AddMemberReference(attributeType, Text(".ctor"), Signature(0x20, 0, 1));
        var generatedCtor = metadata.AddMemberReference(generatedType, Text(".ctor"), Signature(0x20, 0, 1));
        var markerCtor = metadata.AddMemberReference(markerType, Text(".ctor"), Signature(0x20, 2, 1, 0x0e, 0x0e));
        BlobHandle AttributeBody(Action<BlobBuilder> write)
        {
            var blob = new BlobBuilder(); blob.WriteUInt16(1); write(blob); blob.WriteUInt16(0);
            return metadata.GetOrAddBlob(blob);
        }
        var generatedBody = AttributeBody(_ => { });
        if (marked) metadata.AddCustomAttribute(assembly, markerCtor, AttributeBody(blob => {
            blob.WriteSerializedString(AssemblyAbiProfile.OriginKey); blob.WriteSerializedString(AssemblyAbiProfile.OriginValue);
        }));
        foreach (var profile in profiles ?? (marked ? [AssemblyAbiProfile.V1] : Array.Empty<string>()))
            metadata.AddCustomAttribute(assembly, markerCtor, AttributeBody(blob => {
                blob.WriteSerializedString(AssemblyAbiProfile.ProfileKey); blob.WriteSerializedString(profile);
            }));
        if (marked && name is "DotKt.Private.Stdlib" or "DotKt.Stdlib")
            metadata.AddCustomAttribute(assembly, markerCtor, AttributeBody(blob => {
                blob.WriteSerializedString("DotKt.LibraryKind"); blob.WriteSerializedString("stdlib");
            }));
        metadata.AddTypeDefinition(TypeAttributes.NotPublic, default, Text("<Module>"), default,
            MetadataTokens.FieldDefinitionHandle(1), MetadataTokens.MethodDefinitionHandle(1));
        const MethodAttributes ctorFlags = MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName;
        int AttributeConstructor() => Body(encoder => {
            encoder.LoadArgument(0); encoder.Call(attributeCtor); encoder.OpCode(ILOpCode.Ret);
        });
        // This assembly has no facade. Its provenance comes from AssemblyDef metadata.
        var carrier = metadata.AddTypeDefinition(TypeAttributes.Public | TypeAttributes.Sealed,
            Text("DotKt.Runtime.CompilerServices"), Text("KotlinDotKtAbiAttribute"), attributeType,
            MetadataTokens.FieldDefinitionHandle(1), MetadataTokens.MethodDefinitionHandle(1));
        var carrierCtor = metadata.AddMethodDefinition(ctorFlags, MethodImplAttributes.IL, Text(".ctor"),
            Signature(0x20, 1, 1, 0x1d, 0x05), AttributeConstructor(), MetadataTokens.ParameterHandle(1));
        metadata.AddParameter(ParameterAttributes.None, Text("content"), 1);
        if (generated) metadata.AddCustomAttribute(carrier, generatedCtor, generatedBody);
        var contractInterface = typeMetadata?.ContractInterface == true;
        var suspendProbe = member?.SuspendProbe == true;
        var virtualMethod = suspendProbe || authoredVirtualMethod || virtualInterfaceConstraint.HasValue;
        var interfaceSubject = contractInterface || virtualInterfaceConstraint.HasValue;
        var subject = metadata.AddTypeDefinition(TypeAttributes.Public | TypeAttributes.Abstract |
            (interfaceSubject ? TypeAttributes.Interface : virtualMethod ? 0 : TypeAttributes.Sealed),
            subjectNamespace == null ? default : Text(subjectNamespace),
            Text(contractInterface || suspendProbe || genericSubject ? subjectName + "`1" : subjectName), interfaceSubject ? default : objectType,
            MetadataTokens.FieldDefinitionHandle(1), MetadataTokens.MethodDefinitionHandle(2));
        if (suspendProbe || genericSubject)
        {
            var parameter = metadata.AddGenericParameter(subject, GenericParameterAttributes.None, Text("T"), 0);
            if (subjectClassConstraint != null)
                metadata.AddGenericParameterConstraint(parameter, CoreType("System", subjectClassConstraint));
        }
        if (contractInterface)
        {
            metadata.AddGenericParameter(subject, typeMetadata!.Variance, Text("T"), 0);
            metadata.AddCustomAttribute(subject, generatedCtor, generatedBody);
        }
        if (foreignFacade)
        {
            var facade = metadata.AddTypeReference(foreign, Text("DotKt.Runtime.CompilerServices"), Text("KotlinDotKtAbiAttribute"));
            var facadeCtor = metadata.AddMemberReference(facade, Text(".ctor"), Signature(0x20, 1, 1, 0x1d, 0x05));
            var facadePayload = TypeMetadataCodec.Encode(new(KotlinTypeRole.FileFacade));
            metadata.AddCustomAttribute(subject, facadeCtor, AttributeBody(blob => {
                blob.WriteInt32(facadePayload.Length + 1); blob.WriteByte(0); blob.WriteBytes(facadePayload);
            }));
        }
        var field = metadata.AddFieldDefinition(FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal | FieldAttributes.HasDefault,
            Text("Literal"), Signature(0x06, 0x0e));
        metadata.AddConstant(field, "literal");
        var rows = new List<(int Token, string Key)>();
        if (physicalType != null)
            rows.Add((MetadataTokens.GetToken(subject), physicalType));
        if (fields != null)
            foreach (var (fieldName, element, identity) in fields)
            {
                var definition = metadata.AddFieldDefinition(FieldAttributes.Public | FieldAttributes.Static,
                    Text(fieldName), Signature(0x06, element));
                rows.Add((MetadataTokens.GetToken(definition), identity));
            }
        BlobHandle ParameterizedRead()
        {
            var position = Array.FindIndex(additionalTypes, type => type.Name == physicalParameterType);
            if (position < 0 || typeMetadata != null || member != null || truncateOrdinal != null)
                throw new ArgumentException("Parameterized fixture requires its own additional TypeDef");
            var coded = checked((byte)((MetadataTokens.GetRowNumber(subject) + 1 + position) << 2));
            return Signature(0, 1, 0x1c, 0x12, coded);
        }
        if (insertDecoy)
            metadata.AddMethodDefinition(MethodAttributes.Public | MethodAttributes.Static, MethodImplAttributes.IL,
                Text("Read"), Signature(0, 1, 0x1c, 0x08), Body(encoder => {
                    encoder.OpCode(ILOpCode.Ldnull); encoder.OpCode(ILOpCode.Ret);
                }), MetadataTokens.ParameterHandle(2));
        if (physicalColdEntry && modifiedArrayReturn)
            metadata.AddMethodDefinition(MethodAttributes.Public | MethodAttributes.Static, MethodImplAttributes.IL,
                Text("Read"), Signature(0, 0, 0x1c), Body(encoder => {
                    encoder.OpCode(ILOpCode.Ldnull); encoder.OpCode(ILOpCode.Ret);
                }), MetadataTokens.ParameterHandle(2));
        var read = metadata.AddMethodDefinition(
            (member?.Private == true || typeMetadata?.WrongTarget == true ? MethodAttributes.Private : MethodAttributes.Public)
                | (virtualMethod ? MethodAttributes.Abstract | MethodAttributes.Virtual | MethodAttributes.NewSlot : MethodAttributes.Static), MethodImplAttributes.IL,
            Text(physicalMethod?.Name ?? (contractInterface ? typeMetadata!.InvokerName : "Read")), contractInterface
                ? typeMetadata!.WrongInvoker ? Signature(0, 2, 0x1c, 0x1c, 0x10, 0x08) : Signature(0, 2, 0x1c, 0x1c, 0x10, 0x13, 0)
                : modifiedArrayReturn ? Signature(virtualMethod ? (byte)0x20 : (byte)0, 0, 0x1d, 0x20,
                    checked((byte)((MetadataTokens.GetRowNumber(generatedType) << 2) | 1)), 0x0e)
                : physicalParameterType != null ? ParameterizedRead()
                : constructedSelfReturn ? Signature(0, 0, 0x15, 0x12,
                    checked((byte)(MetadataTokens.GetRowNumber(subject) << 2)), 1, 0x13, 0)
                : virtualInterfaceConstraint.HasValue ? Signature(0x30, 1, 0, 0x1c)
                : virtualMethod ? Signature(0x20, 0, 0x1c)
                : member?.Generic == true ? Signature(0x10, 1, 0, 0x1c) : Signature(0, 0, 0x1c), virtualMethod ? -1 : Body(encoder => {
                encoder.OpCode(ILOpCode.Ldnull); encoder.OpCode(ILOpCode.Ret);
            }), MetadataTokens.ParameterHandle(2));
        if (physicalMethod is { } methodIdentity)
        {
            rows.Add((MetadataTokens.GetToken(read), methodIdentity.Identity));
            if (authoredVirtualMethod)
            {
                var bytes = MemberMetadataCodec.Encode(new(Callable: new("", DistinctName: sourceMethodName)),
                    MemberMetadataTarget.Method);
                metadata.AddCustomAttribute(read, carrierCtor, AttributeBody(blob => {
                    blob.WriteInt32(bytes.Length + 1); blob.WriteByte(0); blob.WriteBytes(bytes);
                }));
            }
        }
        if (member?.Generic == true)
            metadata.AddGenericParameter(read, GenericParameterAttributes.None, Text("T"), 0);
        if (virtualInterfaceConstraint is { } constraint)
            metadata.AddGenericParameter(read, constraint, Text("T"), 0);
        var result = metadata.AddParameter(ParameterAttributes.None, default, 0);
        if (physicalParameterType != null)
            metadata.AddParameter(ParameterAttributes.None, Text("value"), 1);
        MethodDefinitionHandle continuation = default;
        if (physicalColdEntry)
        {
            continuation = metadata.AddMethodDefinition(MethodAttributes.Public | MethodAttributes.Static, MethodImplAttributes.IL,
                Text("ContinueRead"), Signature(0, 1, 0x1c, 0x1c), Body(encoder => {
                    encoder.OpCode(ILOpCode.Ldnull); encoder.OpCode(ILOpCode.Ret);
                }), MetadataTokens.ParameterHandle(3));
            metadata.AddParameter(ParameterAttributes.None, Text("completion"), 1);
            rows.Add((MetadataTokens.GetToken(continuation), physicalMethod.Value.Identity + "|cold"));
        }
        if (suspendProbe)
            metadata.AddMethodDefinition(MethodAttributes.Public | MethodAttributes.Abstract | MethodAttributes.Virtual | MethodAttributes.NewSlot,
                MethodImplAttributes.IL, Text("Plain"), Signature(0x20, 0, 0x1c), -1, MetadataTokens.ParameterHandle(3));
        if (contractInterface)
        {
            var slot = metadata.AddMethodDefinition(MethodAttributes.Public | MethodAttributes.Abstract | MethodAttributes.Virtual | MethodAttributes.NewSlot,
                MethodImplAttributes.IL, Text("ReadSlot"), Signature(0x20, 1, 0x1c, 0x10, 0x13, 0), -1, MetadataTokens.ParameterHandle(3));
            var owner = metadata.AddTypeDefinition(TypeAttributes.Public | TypeAttributes.Abstract,
                default, Text("SemanticOwner`4"), objectType, MetadataTokens.FieldDefinitionHandle(2), MetadataTokens.MethodDefinitionHandle(4));
            for (var i = 0; i < 4; i++) metadata.AddGenericParameter(owner, GenericParameterAttributes.None, Text("T" + i), i);
            metadata.AddInterfaceImplementation(owner, metadata.AddTypeSpecification(
                Signature(0x15, 0x12, checked((byte)(MetadataTokens.GetRowNumber(subject) << 2)), 1, 0x13, 3)));
            var origin = MemberMetadataCodec.Encode(new(Origin: new(Name: "Access")), MemberMetadataTarget.Method);
            metadata.AddCustomAttribute(slot, carrierCtor, AttributeBody(blob => {
                blob.WriteInt32(origin.Length + 1); blob.WriteByte(0); blob.WriteBytes(origin);
            }));
        }
        if (member?.NativePropertyRows is > 0)
        {
            for (var index = 0; index < member.NativePropertyRows; index++)
            {
                var property = metadata.AddProperty(PropertyAttributes.None, Text("Physical"), Signature(0x08, 0, 0x1c));
                if (index == 0) metadata.AddPropertyMap(subject, property);
                metadata.AddMethodSemantics(property, MethodSemanticsAttributes.Getter, read);
            }
        }
        if (linkOffset is int offset)
        {
            var scope = metadata.AddAssemblyReference(Text("OrdinaryTarget"), new Version(1, 0), default, default, default, default);
            var targetOwner = metadata.AddTypeReference(scope, default, Text("OrdinarySubject"));
            var targetMember = metadata.AddMemberReference(targetOwner, Text("Read"), Signature(0, 0, 0x1c));
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(offset), MetadataTokens.GetToken(targetMember));
        }
        var carried = AttributeBody(blob => {
            blob.WriteInt32(payload.Length + 1); blob.WriteByte(0); blob.WriteBytes(payload);
        });
        if (typeMetadata != null)
        {
            EntityHandle target = typeMetadata.WrongTarget ? assembly : subject;
            metadata.AddCustomAttribute(target, carrierCtor, carried);
            if (typeMetadata.Duplicate) metadata.AddCustomAttribute(target, carrierCtor, carried);
        }
        else if (member != null)
        {
            EntityHandle target = member.WrongTarget ? assembly : read;
            metadata.AddCustomAttribute(target, carrierCtor, carried);
            if (member.Duplicate) metadata.AddCustomAttribute(target, carrierCtor, carried);
        }
        else if (fields == null)
        {
            metadata.AddCustomAttribute(result, carrierCtor, carried);
            var fieldPayload = MemberMetadataCodec.Encode(new(FieldSlot: new(Exact:
                new TypeNode.Nullable(new TypeNode.Fqn("kotlin.String")))), MemberMetadataTarget.Field);
            metadata.AddCustomAttribute(field, carrierCtor, AttributeBody(blob => {
                blob.WriteInt32(fieldPayload.Length + 1); blob.WriteByte(0); blob.WriteBytes(fieldPayload);
            }));
        }
        if (typeMetadata?.Existential == true)
        {
            var source = new TypeNode.Fqn(subjectNamespace + "." + subjectName, [new TypeNode.Star()]);
            var bytes = TypeMetadataCodec.Encode(new(KotlinTypeRole.Implementation, Representation: source));
            var existential = metadata.AddTypeDefinition(TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract,
                Text(subjectNamespace), Text(subjectName + "$star"), default,
                MetadataTokens.FieldDefinitionHandle(metadata.GetRowCount(TableIndex.Field) + 1),
                MetadataTokens.MethodDefinitionHandle(metadata.GetRowCount(TableIndex.MethodDef) + 1));
            var identityType = metadata.AddTypeDefinition(TypeAttributes.Public | TypeAttributes.Sealed,
                Text("DotKt.Runtime.CompilerServices"), Text("KotlinClassifierIdentityAttribute"), attributeType,
                MetadataTokens.FieldDefinitionHandle(metadata.GetRowCount(TableIndex.Field) + 1),
                MetadataTokens.MethodDefinitionHandle(metadata.GetRowCount(TableIndex.MethodDef) + 1));
            metadata.AddCustomAttribute(identityType, generatedCtor, generatedBody);
            var systemType = checked((byte)((MetadataTokens.GetRowNumber(CoreType("System", "Type")) << 2) | 1));
            var identityCtor = metadata.AddMethodDefinition(ctorFlags, MethodImplAttributes.IL, Text(".ctor"),
                Signature(0x20, 4, 1, 0x12, systemType, 0x12, systemType, 0x0e, 0x02),
                AttributeConstructor(), MetadataTokens.ParameterHandle(metadata.GetRowCount(TableIndex.Param) + 1));
            metadata.AddCustomAttribute(existential, identityCtor, AttributeBody(blob => {
                blob.WriteSerializedString(source.Name + "$star");
                blob.WriteSerializedString(source.Name + "`1");
                blob.WriteSerializedString(source.Name);
                blob.WriteByte(0);
            }));
            metadata.AddCustomAttribute(existential, generatedCtor, generatedBody);
            metadata.AddCustomAttribute(existential, carrierCtor, AttributeBody(blob => {
                blob.WriteInt32(bytes.Length + 1); blob.WriteByte(0);
                blob.WriteBytes(bytes);
            }));
        }
        MethodDefinitionHandle MarkerAttribute(string name, int method, params byte[] signature)
        {
            var type = metadata.AddTypeDefinition(TypeAttributes.Public | TypeAttributes.Sealed,
                Text("DotKt.Runtime.CompilerServices"), Text(name), attributeType,
                MetadataTokens.FieldDefinitionHandle(2), MetadataTokens.MethodDefinitionHandle(method));
            metadata.AddCustomAttribute(type, generatedCtor, generatedBody);
            return metadata.AddMethodDefinition(ctorFlags, MethodImplAttributes.IL, Text(".ctor"),
                Signature(signature), AttributeConstructor(), MetadataTokens.ParameterHandle(3));
        }
        BlobBuilder resources = null;
        if (inlineBody)
        {
            var bodyCtor = MarkerAttribute("KotlinBodyAttribute", metadata.GetRowCount(TableIndex.MethodDef) + 1,
                0x20, 2, 1, 0x08, 0x1d, 0x05);
            metadata.AddCustomAttribute(read, bodyCtor, AttributeBody(blob => {
                blob.WriteInt32(ExecutableBirCodec.DeclarationBody);
                blob.WriteInt32(payload.Length + 1); blob.WriteByte(0); blob.WriteBytes(payload);
            }));
            resources = AddKotlinEntries(metadata, MetadataTokens.GetToken(read));
        }
        else if (authoredVirtualMethod && name == "DotKt.Private.Stdlib")
            metadata.AddCustomAttribute(read, MarkerAttribute("KotlinStdlibCallableAttribute", 3, 0x20, 0, 1), generatedBody);
        else if (foreignMarker || (authoredVirtualMethod && name != "DotKt.Stdlib"))
        {
            resources = AddKotlinEntries(metadata, MetadataTokens.GetToken(read));
        }
        if (truncateOrdinal is { } truncate)
        {
            var typeRef = checked((byte)((MetadataTokens.GetRowNumber(CoreType("System", "Type")) << 2) | 1));
            var enumMarker = MarkerAttribute("KotlinBasicEnumAttribute", 3, 0x20, 1, 1, 0x12, typeRef);
            var ordinal = MarkerAttribute("KotlinBasicEnumOrdinalAttribute", 4, 0x20, 1, 1, 0x08);
            var type = metadata.AddTypeDefinition(TypeAttributes.Public | TypeAttributes.Sealed, default,
                Text("CarrierScanEnum"), CoreType("System", "Enum"),
                MetadataTokens.FieldDefinitionHandle(2), MetadataTokens.MethodDefinitionHandle(5));
            metadata.AddCustomAttribute(type, enumMarker, AttributeBody(blob => blob.WriteSerializedString("CarrierScanBoxes")));
            metadata.AddFieldDefinition(FieldAttributes.Public | FieldAttributes.SpecialName | FieldAttributes.RTSpecialName,
                Text("value__"), Signature(0x06, 0x08));
            void Entry(string name, int position, int value, bool malformed)
            {
                var literal = metadata.AddFieldDefinition(FieldAttributes.Public | FieldAttributes.Static |
                    FieldAttributes.Literal | FieldAttributes.HasDefault,
                    Text(name), Signature(0x06, 0x11, checked((byte)(MetadataTokens.GetRowNumber(type) << 2))));
                metadata.AddConstant(literal, value);
                metadata.AddCustomAttribute(literal, ordinal,
                    malformed ? Signature(1, 0) : AttributeBody(blob => blob.WriteInt32(position)));
            }
            Entry("Second", 1, -3, truncate);
            Entry("First", 0, 40, false);
        }
        foreach (var (typeName, identity) in additionalTypes ?? [])
        {
            var definition = metadata.AddTypeDefinition(TypeAttributes.Public, default, Text(typeName), objectType,
                MetadataTokens.FieldDefinitionHandle(metadata.GetRowCount(TableIndex.Field) + 1),
                MetadataTokens.MethodDefinitionHandle(metadata.GetRowCount(TableIndex.MethodDef) + 1));
            rows.Add((MetadataTokens.GetToken(definition), identity));
        }
        if (physicalColdEntry)
        {
            var continuationLink = MemberMetadataCodec.Encode(new(Link: new(MethodRole.Continuation,
                BitConverter.GetBytes(MetadataTokens.GetToken(read)))), MemberMetadataTarget.Method);
            metadata.AddCustomAttribute(continuation, carrierCtor, AttributeBody(blob => {
                blob.WriteInt32(continuationLink.Length + 1); blob.WriteByte(0); blob.WriteBytes(continuationLink);
            }));
        }
        var image = new BlobBuilder();
        new ManagedPEBuilder(new PEHeaderBuilder(imageCharacteristics: Characteristics.ExecutableImage | Characteristics.Dll),
            new MetadataRootBuilder(metadata), il, managedResources: resources, flags: CorFlags.ILOnly).Serialize(image);
        var bytesOfImage = image.ToArray();
        if (linkedPath != null)
        {
            File.WriteAllBytes(linkedPath, bytesOfImage);
            using var output = File.Create(linkedPath + ".definitions");
            DotKt.Cir.DefinitionRows.Write(output, linkedPath, rows);
        }
        return bytesOfImage;
    }
}
