using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ClrMemberResolution
{
    static void ScopedMetadataIdentitySelfTest()
    {
        var folder = Path.Combine(Path.GetTempPath(), "dotkt-scoped-interfaces-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        // A referenced classifier reaches bir2cir scoped to its defining assembly.
        static TypeNode.Fqn Join(string name) => new(name) { Assembly = "ScopedJoin" };
        try
        {
            var a = Path.Combine(folder, "ScopedValueA.dll");
            var b = Path.Combine(folder, "ScopedValueB.dll");
            var join = Path.Combine(folder, "ScopedJoin.dll");
            File.WriteAllBytes(a, ScopedValueImage("ScopedValueA"));
            File.WriteAllBytes(b, ScopedValueImage("ScopedValueB"));
            File.WriteAllBytes(join, ScopedJoinImage());
            var core = typeof(object).Assembly.Location;
            var forwarder = Assembly.Load("System.Runtime").Location;
            ProjectedInterfaceTwinSelfTest(folder, core, forwarder);
            using var refs = ReferenceMetadataIndex.Build([core, forwarder, a, b, join]);
            var firstValue = new TypeNode.Fqn("N.Value") { Assembly = "ScopedValueA" };
            var secondValue = new TypeNode.Fqn("N.Value") { Assembly = "ScopedValueB" };
            var slot = refs.ResolveSelectedType(firstValue).GetField("Slot", BindingFlags.Public | BindingFlags.Static);
            var fieldUse = BirMemberReference.FromPhysical(ClrMemberReferences.MetadataDeclaration(refs, slot, firstValue));
            if (refs.ResolveSelectedField(fieldUse, isStatic: true)?.Module.Assembly.GetName().Name != "ScopedValueA"
                || refs.ResolveSelectedField(fieldUse with { Assembly = "ScopedValueB", DeclaringType = secondValue }, isStatic: true) != null)
                throw new InvalidOperationException("A field location was read from the wrong declaring TypeDef");
            TypeNode Callback(TypeNode element) => new TypeNode.Fqn("System.Func`1", [new TypeNode.Array(element)]);
            if (MethodImplComparisonType(Callback(firstValue), refs) == MethodImplComparisonType(Callback(secondValue), refs)
                || SameDelegate(Callback(firstValue), Callback(secondValue), refs))
                throw new InvalidOperationException("Physical slot comparison merged nested operands defined in different assemblies");
            if (!SameDelegate(new TypeNode.Fn(false, new TypeNode.Array(firstValue), [], Clr: "System.Func"),
                    Callback(firstValue), refs))
                throw new InvalidOperationException("Two spellings of the same bound delegate compared unequal");
            TypeNode Pointer(TypeNode parameter) => new TypeNode.FnPtr(0, 0, 1, MemberRefNode.Void, [parameter]);
            var nativeInt = new TypeNode.Fqn("System.IntPtr");
            PhysicalValueCoercion.ValidateNativePointerConversion(Pointer(nativeInt),
                Pointer(nativeInt with { Assembly = typeof(object).Assembly.GetName().Name }), refs);
            try
            {
                PhysicalValueCoercion.ValidateNativePointerConversion(Pointer(firstValue), Pointer(secondValue), refs);
                throw new Exception("Native pointer conversion confused two same-name TypeDefs");
            }
            catch (InvalidOperationException error) when (error.Message.Contains("its exact signature")) { }
            ReferenceMetadataIndex.MetadataInterfaceOwner[] Slots(string name) =>
                refs.MetadataInterfaceOwners(refs.ResolveRefTypeIn(name, "ScopedJoin"), [])
                    .Where(row => row.Definition.Name == "ISlot`1").ToArray();
            foreach (var name in new[] { "IDirect", "IJoin" })
            {
                var rows = Slots(name);
                if (rows.Length != 2 || rows[0].Owner == rows[1].Owner || rows[0].Equals(rows[1])
                    || rows.SelectMany(row => row.Signature.Origins).Select(leaf => leaf.Definition).Where(type => type?.FullName == "N.Value")
                        .Select(type => type.Assembly.GetName().Name).Distinct().Count() != 2)
                    throw new InvalidOperationException("Same-name nested TypeDefs collapsed before interface selection");
                var receiver = refs.ResolveRefTypeIn(name, "ScopedJoin");
                var openMethod = rows[0].Definition.GetMethod("Ping");
                foreach (var application in receiver.GetInterfaces().Where(face => ClrDeclarationMatching.SafeDef(face) == openMethod.DeclaringType))
                {
                    var selectedMethod = application.GetMethod("Ping");
                    var expected = ClrDeclarationMatching.RefTypeOf(refs, null, application.GetGenericArguments().Single(), scoped: true);
                    var reference = ClrMemberReferences.MemberRefOf(refs, null, selectedMethod, MemberRefNode.Kinds.Method, receiver, []);
                    if (reference.DeclaringType is not TypeNode.Fqn { Args: [var applied] } || applied != expected)
                        throw new InvalidOperationException("A reflected constructed MethodDef was linked to another application");
                }
                try
                {
                    ClrMemberReferences.MemberRefOf(refs, null, openMethod, MemberRefNode.Kinds.Method, receiver, []);
                    throw new Exception("Expected the open MethodDef to require its selected application");
                }
                catch (InvalidOperationException error) when (error.Message.Contains("multiple declaring applications")) { }
            }
            var hiddenA = Slots("IHideA").Single();
            if (Slots("IJoin").Count(row => row.Equals(hiddenA)) != 1)
                throw new InvalidOperationException("A redeclaration hid a different defining assembly's construction");
            foreach (var metadata in new[] { false, true })
            {
                var selected = Resolve("IOnlyA", metadata);
                if (selected.Owner.Value != hiddenA.Owner || selected.Member.Value != "Ping")
                    throw new InvalidOperationException("Final binding lost the selected owner's assembly");
            }
            if (!TryResolveAliasedInterfaceSlotByShape(null, refs, Join("IOnlyA"), "Ping", 0, [], null,
                    out var ordinary, out _, out _, out _) || ordinary != hiddenA.Owner)
                throw new InvalidOperationException("Ordinary unique selection lost its selected owner's assembly");
            foreach (var owner in new[] { "IDirect", "IJoin" })
            {
                try {
                    TryResolveAliasedInterfaceSlotByShape(null, refs, Join(owner), "Ping", 0, [], null,
                        out _, out _, out _, out _);
                    throw new Exception("Expected ordinary scoped ambiguity");
                } catch (InvalidOperationException error) when (error.Message.Contains("resolves to 2 declarations")) { }
            }
            if (Slots("IObjectDiamond").Length != 1)
                throw new InvalidOperationException("Primitive and forwarded nominal encodings of the same core type diverged");
            var inherited = refs.MetadataInterfaceRoot(refs.ResolveRefTypeIn("ScopedDerived", "ScopedJoin"), []);
            var parent = refs.MetadataBaseOwner(inherited);
            var directRaw = refs.MetadataInterfaceOwners(inherited).Single(row => row.Definition.Name == "IRaw`1");
            var baseRaw = refs.MetadataInterfaceOwners(parent).Single(row => row.Definition.Name == "IRaw`1");
            if (!directRaw.Equals(baseRaw))
                throw new InvalidOperationException("A constructed base lost its decoded argument's defining assembly");
            var raw = refs.CoreType("System.Collections.IEnumerable");
            var factory = raw.GetMethod("GetEnumerator");
            var factorySlot = refs.BindNativeInterfaceSlot(refs.ScopedTypeNode(raw), factory);
            if (factorySlot is not { } selectedFactory
                || refs.NativeInterfaceBaseTarget(Join("ScopedDerived"), selectedFactory) is not { } rawTarget
                || rawTarget.Method.DeclaringType != directRaw.Definition || rawTarget.Owner.Owner != directRaw.Owner)
                throw new InvalidOperationException("The same default cursor body through a constructed base became ambiguous");
            var inheritedReference = ClrMemberReferences.MemberRefOf(refs, null, rawTarget.Method,
                MemberRefNode.Kinds.Method, inherited.Definition, []);
            if (((TypeNode.Fqn)inheritedReference.DeclaringType).Args is not [TypeNode.Fqn { Name: "N.Value", Assembly: "ScopedValueA" }])
                throw new InvalidOperationException("The reflected inherited MemberRef lost the selected generic argument");
            var comparable = refs.PlatformDefinition("System.IComparable`1");
            var shorthand = refs.MetadataInterfaceOwners(comparable, [new TypeNode.Fqn("object")]).First();
            var explicitCore = refs.MetadataInterfaceOwners(comparable, [new TypeNode.Fqn("System.Object")]).First();
            if (!shorthand.Equals(explicitCore))
                throw new InvalidOperationException("A physical caller shorthand split the same core construction");
            var tv = new TypeNode.Tv("type", 0);
            TypeNode.Fqn[] separate = [new("ISlot`1", [new TypeNode.Array(tv)]) { Assembly = "ScopedJoin" },
                new("ISlot`1", [tv]) { Assembly = "ScopedJoin" }];
            foreach (var metadata in new[] { false, true })
            {
                var derived = new BirClassDefinition { Name = "GenericReimplementation", Base = new TypeNode.Fqn("System.Object"),
                    TypeParams = new[] { new BirTypeParameter { Name = "T" } },
                    Methods = separate.Select((face, i) => new BirFunctionDeclaration { Name = "body" + i,
                        ClrInterfaceImpls = new[] { SelectFixtureInterfaceSlot(refs, face, "Ping", []) } }).ToArray() };
                ResolveInterfaceSlots(null, [new BirFileDeclaration { Types = new IBirTypeDeclaration[] { derived } }], refs, metadataBuild: metadata);
                if (!derived.Interfaces.HasValue || !separate.All(face =>
                        derived.Interfaces.Value.Contains(face with { Assembly = "ScopedJoin" })))
                    throw new InvalidOperationException("An open declaration frame covered a different constructed interface");
            }
            var valueArg = new TypeNode.Fqn("System.Int32");
            void SameArgument(TypeNode left, TypeNode right)
            {
                if (!refs.MetadataInterfaceRoot(comparable, [left]).Equals(refs.MetadataInterfaceRoot(comparable, [right])))
                    throw new InvalidOperationException($"Equivalent CLR argument spellings split one construction: {left} and {right}");
            }
            SameArgument(new TypeNode.Nullable(valueArg), new TypeNode.Fqn("System.Nullable`1", [valueArg]));
            var function = new TypeNode.Fn(false, valueArg, [valueArg], Clr: "System.Func");
            var selectedDelegate = new TypeNode.Fqn("System.Func`2", [valueArg, valueArg]) {
                Assembly = typeof(object).Assembly.GetName().Name,
            };
            var fake = selectedDelegate with { Assembly = "ScopedValueA" };
            SameArgument(function, selectedDelegate);
            if (!SameDelegate(function, selectedDelegate, refs) || SameDelegate(function, fake, refs))
                throw new InvalidOperationException("Function slot comparison lost the canonical delegate's scope");
            var i4 = refs.PlatformDefinition("System.Int32");
            var canonicalCallback = refs.CanonicalDelegateDefinition("System.Func`2", wide: false).MakeGenericType(i4, i4);
            var shadowCallback = refs.ResolveRefTypeIn("System.Func`2", "ScopedValueA").MakeGenericType(i4, i4);
            if (!ClrDeclarationMatching.DeclaredSlotMatches(refs, function, canonicalCallback)
                || ClrDeclarationMatching.DeclaredSlotMatches(refs, function, shadowCallback))
                throw new InvalidOperationException("Exact slot matching selected a shape-identical delegate from the wrong assembly");
            if (PhysicalFunctionShape(refs, selectedDelegate) is not { Clr: "System.Func" }
                || PhysicalFunctionShape(refs, fake) != null
                || PhysicalFunctionShape(refs, fake, includeNominal: true) is not { Clr: null })
                throw new InvalidOperationException("Function shape classification discarded a nominal delegate's owner");
            SameArgument(new TypeNode.Fqn("System.Environment.SpecialFolder"), new TypeNode.Fqn("System.Environment+SpecialFolder"));
            var partial = refs.MetadataInterfaceOwners(refs.ResolveRefTypeIn("IPermuted`2", "ScopedJoin"), [valueArg])
                .Single(row => row.Definition.Name == "ISlot`1");
            if (partial.Owner.Args is not [TypeNode.Array { Elem: TypeNode.Tv { Scope: "type", I: 1 } }])
                throw new InvalidOperationException("A partial caller frame lost the open declaration parameter");
            using (var local = ReferenceMetadataIndex.Build([core, a]))
            {
                var generic = local.PlatformDefinition("System.IComparable`1");
                var external = local.MetadataInterfaceOwners(generic, [new TypeNode.Fqn("N.Value") { Assembly = "ScopedValueA" }]).First();
                local.SetLocalEmittedTypes(new HashSet<string> { "N.Value" });
                var authored = local.MetadataInterfaceOwners(generic, [new TypeNode.Fqn("N.Value")]).First();
                if (external.Equals(authored) || !authored.Signature.Origins.Contains(default))
                    throw new InvalidOperationException("A locally emitted caller type acquired a referenced namesake's definition");
            }
            var functions = Slots("IFunctions");
            if (functions.Length != 2 || functions[0].Equals(functions[1])
                || !functions.Select(row => ((TypeNode.FnPtr)((TypeNode.Array)row.Owner.Args.Single()).Elem).CallingConvention)
                    .Order().SequenceEqual(new[] { 0, 1 }))
                throw new InvalidOperationException("Scoped candidate identity lost exact function-pointer conventions");
            var first = Slots("IClosedA").Single();
            var second = Slots("IClosedB").Single();
            if (first.Equals(second) || first.Owner == second.Owner
                || first.Owner.Args is not [TypeNode.Array { Elem: TypeNode.Fqn { Name: "N.Value", Assembly: "ScopedValueA" } }]
                || second.Owner.Args is not [TypeNode.Array { Elem: TypeNode.Fqn { Name: "N.Value", Assembly: "ScopedValueB" } }])
                throw new InvalidOperationException("Correlated owner substitution lost a scoped nested argument");
            foreach (var metadata in new[] { false, true })
            {
                var derived = new BirClassDefinition { Name = "ScopedReimplementation",
                    Base = Join("ScopedCollisionBase"), Interfaces = new TypeNode[] { Join("IClosedA") },
                    Methods = new[] { new BirFunctionDeclaration { Name = "replacement", ClrInterfaceImpls = new[] {
                        SelectFixtureInterfaceSlot(refs, Join("IClosedB"), "Ping", []) } } } };
                var root = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { derived } };
                ResolveInterfaceSlots(null, [root], refs, metadataBuild: metadata);
                if (root.Types.Value is not [_, BirInterfaceDefinition bridge]
                    || !bridge.Interfaces.Value.SequenceEqual(new TypeNode[] { second.Owner })
                    || !derived.Interfaces.Value.SequenceEqual(new TypeNode[] {
                        Join("IClosedA"), new TypeNode.Fqn(bridge.Name.Value) }))
                    throw new InvalidOperationException("A different scoped argument covered the selected inherited interface slot");
            }
            var original = new TypeNode.Fqn("UnboundCaller", [new TypeNode.Tv("type", 0)]);
            var open = refs.MetadataInterfaceOwners(refs.ResolveRefTypeIn("IPermuted`2", "ScopedJoin"),
                [new TypeNode.Fqn("System.Int32"), original], openShape: true)
                .Single(row => row.Definition.Name == "ISlot`1");
            if (open.Owner.Args is not [TypeNode.Array { Elem: TypeNode.Tv { Scope: "type", I: 1 } }]
                || open.Signature.Identity is not TypeNode.Fqn { Args: [TypeNode.Array {
                    Elem: TypeNode.Fqn { Name: "UnboundCaller", Args: [TypeNode.Tv { Scope: "type", I: 0 }] } }] }
                || !open.Signature.Origins.Contains(default))
                throw new InvalidOperationException("Caller symbols were rebound or an unknown source acquired a defining assembly");
            using (var incomplete = ReferenceMetadataIndex.Build([core, forwarder, join]))
            {
                var edges = incomplete.MetadataInterfaceOwners(incomplete.ResolveRefTypeIn("IDirect", "ScopedJoin"), [])
                    .Where(row => row.Definition.Name == "ISlot`1").ToArray();
                if (edges.Length != 2 || edges[0].Equals(edges[1]) || edges.Any(edge =>
                    !edge.Signature.Origins.Any(origin => origin.Definition == null && origin.UnresolvedScope != null)))
                    throw new InvalidOperationException("Unread transitive argument definitions lost their declared assembly scopes");
            }
            // Same exact path remains deduplicated, but a different file with the
            // same assembly name remains a compile-reference conflict.
            using var duplicatePath = ReferenceMetadataIndex.Build([core, a, a]);
            var copy = Path.Combine(folder, "ValueCopy.dll"); File.Copy(a, copy);
            try { using var conflict = ReferenceMetadataIndex.Build([core, a, copy]); throw new Exception("Expected reference conflict"); }
            catch (ArgumentException error) when (error.Message.Contains("conflicting references")) { }

            BirMethodImpl Resolve(string owner, bool metadata)
            {
                var descriptor = SelectFixtureInterfaceSlot(refs, Join(owner), "Ping", []);
                var type = new BirClassDefinition { Name = "ScopedConsumer", Methods = new[] {
                    new BirFunctionDeclaration { Name = "body", ClrInterfaceImpls = new[] { descriptor } } } };
                ResolveInterfaceSlots(null, [new BirFileDeclaration { Types = new IBirTypeDeclaration[] { type } }], refs, metadataBuild: metadata);
                return descriptor;
            }
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    static void ProjectedInterfaceTwinSelfTest(string folder, string core, string forwarder)
    {
        const string compile = "DotKt.Private.Stdlib", shipped = "DotKt.Stdlib";
        const string parentName = "TwinParent`1", childName = "TwinChild`1", elementName = "TwinElement", baseName = "TwinBase";
        const TypeAttributes face = TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract;
        string Emit(string name)
        {
            var image = new PersistedAssemblyBuilder(new AssemblyName(name), typeof(object).Assembly);
            var module = image.DefineDynamicModule(name);
            var element = module.DefineType(elementName, TypeAttributes.Public).CreateType();
            var parent = module.DefineType(parentName, face);
            parent.DefineGenericParameters("T");
            parent.DefineMethod("Get", MethodAttributes.Public | MethodAttributes.Abstract | MethodAttributes.Virtual | MethodAttributes.NewSlot,
                element, Type.EmptyTypes);
            var child = module.DefineType(childName, face);
            child.AddInterfaceImplementation(parent.CreateType().MakeGenericType(child.DefineGenericParameters("T")[0]));
            var implementation = module.DefineType(baseName, TypeAttributes.Public | TypeAttributes.Abstract);
            implementation.AddInterfaceImplementation(child.CreateType().MakeGenericType(element));
            implementation.AddInterfaceImplementation(module.DefineType(SharedSyntheticSynthesis.CharSeq, face).CreateType());
            implementation.CreateType();
            var path = Path.Combine(folder, name + ".dll");
            image.Save(path);
            return path;
        }
        var compilePath = Emit(compile);
        var shippedPath = Emit(shipped);
        // This fixture emits the two images in lockstep without a Kotlin
        // producer. Supply its known row correspondence as part of the pair.
        using var compilePe = new PEReader(File.OpenRead(compilePath));
        using var shippedPe = new PEReader(File.OpenRead(shippedPath));
        var compileRows = compilePe.GetMetadataReader();
        int[] Rows(TableIndex table) => Enumerable.Range(0, compileRows.GetTableRowCount(table) + 1)
            .Select(rid => rid == 0 ? 0 : ((int)table << 24) | rid).ToArray();
        StdlibLinkMap.Write(StdlibLinkMap.PathFor(compilePath), compileRows, shippedPe.GetMetadataReader(),
            [Rows(TableIndex.TypeDef), Rows(TableIndex.MethodDef), Rows(TableIndex.Field)], [],
            new Dictionary<int, StdlibDefinitionKey>());
        const string facade = "SequenceFacade";
        var forwardedMetadata = ScopedMetadata(facade);
        var shippedReference = ScopedAssemblyReference(forwardedMetadata, AssemblyName.GetAssemblyName(shippedPath));
        forwardedMetadata.AddExportedType(TypeAttributes.Public | (TypeAttributes)0x00200000, default,
            forwardedMetadata.GetOrAddString(SharedSyntheticSynthesis.CharSeq), shippedReference, 0);
        var facadePath = Path.Combine(folder, facade + ".dll");
        File.WriteAllBytes(facadePath, ScopedImage(forwardedMetadata));
        using var refs = ReferenceMetadataIndex.Build([core, forwarder, compilePath, shippedPath, facadePath]);
        var sequence = refs.CharSequenceRepresentation;
        var analysisSequence = refs.FindSelectedType(sequence);
        var implementationType = refs.ResolveRefTypeIn(baseName, compile);
        if (sequence.Assembly != shipped
            || analysisSequence != refs.ResolveRefTypeIn(sequence.Name, compile)
            || !analysisSequence.IsAssignableFrom(implementationType)
            || !refs.SameNominalTypeDefinition(sequence, sequence with { Assembly = facade })
            || refs.PhysicalTypeForProof(sequence with { Assembly = facade })?.Assembly.GetName().Name != shipped
            || refs.ResolvePhysicalMemberOwner(sequence, shipped).Assembly.GetName().Name != shipped)
            throw new InvalidOperationException("A shipped CharSequence operand must use the compile reference for analysis");
        var runtimeParent = refs.ResolvePhysicalMemberOwner(new TypeNode.Fqn(parentName), shipped);
        var getter = runtimeParent.GetMethod("Get");
        var runtimeElement = new TypeNode.Fqn(elementName) { Assembly = shipped };
        var reference = ClrMemberReferences.MemberRefOf(refs, null, getter, MemberRefNode.Kinds.Method, runtimeParent, [runtimeElement]);
        if (!refs.IsSelectedMethodImplOperand(BirMemberReference.FromPhysical(reference), getter))
            throw new InvalidOperationException("A shipped MethodImpl operand did not match its own declaration");

        var compileChild = refs.ResolveRefTypeIn(childName, compile);
        var childView = refs.MetadataInterfaceRoot(compileChild, [runtimeElement with { Assembly = compile }]);
        var parentView = refs.MetadataInterfaceOwners(childView).Single(owner => owner.Definition.Name == parentName);
        var direct = new TypeNode.Fqn(childName, [runtimeElement]) { Assembly = shipped };
        var definitions = new Dictionary<(string, int), IBirTypeDeclaration>();
        var derived = new BirClassDefinition { Interfaces = new TypeNode[] { direct } };
        DeclareReimplementedInterfaces(derived, [(childView.Owner, compileChild, childView),
            (parentView.Owner, parentView.Definition, parentView)], definitions, refs, (_, _) =>
                throw new InvalidOperationException("An already-implemented interface needed an inherited edge"));
        if (!derived.Interfaces.Value.SequenceEqual(new TypeNode[] { direct }))
            throw new InvalidOperationException("An inherited interface was redeclared through the reference twin");

        var inherited = new BirClassDefinition { Base = new TypeNode.Fqn(baseName) { Assembly = shipped } };
        var edge = new TypeNode.Fqn("InheritedEdge");
        DeclareReimplementedInterfaces(inherited, [(parentView.Owner, parentView.Definition, parentView)], definitions, refs, (_, _) => edge);
        if (inherited.Interfaces.OrDefault() is not [TypeNode.Fqn inheritedEdge] || inheritedEdge != edge)
            throw new InvalidOperationException("A twin interface supplied by a base class was reintroduced directly");
    }

    static byte[] ScopedValueImage(string name)
    {
        var metadata = ScopedMetadata(name);
        var core = ScopedAssemblyReference(metadata, typeof(object).Assembly.GetName());
        var parent = metadata.AddTypeReference(core, metadata.GetOrAddString("System"), metadata.GetOrAddString("Object"));
        metadata.AddTypeDefinition(TypeAttributes.Public, metadata.GetOrAddString("N"), metadata.GetOrAddString("Value"), parent,
            MetadataTokens.FieldDefinitionHandle(1), MetadataTokens.MethodDefinitionHandle(1));
        if (name == "ScopedValueA")
        {
            metadata.AddFieldDefinition(FieldAttributes.Public | FieldAttributes.Static, metadata.GetOrAddString("Slot"),
                metadata.GetOrAddBlob(new byte[] { 0x06, 0x08 })); // FIELD, I4
            var multicast = metadata.AddTypeReference(core, metadata.GetOrAddString("System"), metadata.GetOrAddString("MulticastDelegate"));
            var shadow = metadata.AddTypeDefinition(TypeAttributes.Public | TypeAttributes.Sealed, metadata.GetOrAddString("System"),
                metadata.GetOrAddString("Func`2"), multicast,
                MetadataTokens.FieldDefinitionHandle(2), MetadataTokens.MethodDefinitionHandle(1));
            metadata.AddGenericParameter(shadow, GenericParameterAttributes.None, metadata.GetOrAddString("T"), 0);
            metadata.AddGenericParameter(shadow, GenericParameterAttributes.None, metadata.GetOrAddString("R"), 1);
            // Default instance Invoke(!0) : !1, with the same signature as the framework delegate.
            metadata.AddMethodDefinition(MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.NewSlot,
                MethodImplAttributes.Runtime | MethodImplAttributes.Managed, metadata.GetOrAddString("Invoke"),
                metadata.GetOrAddBlob(new byte[] { 0x20, 1, 0x13, 1, 0x13, 0 }), -1, MetadataTokens.ParameterHandle(1));
        }
        return ScopedImage(metadata);
    }

    static byte[] ScopedJoinImage()
    {
        var metadata = ScopedMetadata("ScopedJoin");
        StringHandle Text(string value) => metadata.GetOrAddString(value);
        var a = ScopedAssemblyReference(metadata, new AssemblyName("ScopedValueA, Version=1.0.0.0"));
        var b = ScopedAssemblyReference(metadata, new AssemblyName("ScopedValueB, Version=1.0.0.0"));
        var facade = ScopedAssemblyReference(metadata, Assembly.Load("System.Runtime").GetName());
        var left = metadata.AddTypeReference(a, Text("N"), Text("Value"));
        var right = metadata.AddTypeReference(b, Text("N"), Text("Value"));
        var forwarded = metadata.AddTypeReference(facade, Text("System"), Text("Object"));
        var core = ScopedAssemblyReference(metadata, typeof(object).Assembly.GetName());
        var objectType = metadata.AddTypeReference(core, Text("System"), Text("Object"));
        var enumerable = metadata.AddTypeReference(core, Text("System.Collections"), Text("IEnumerable"));
        var enumerator = metadata.AddTypeReference(core, Text("System.Collections"), Text("IEnumerator"));
        TypeDefinitionHandle Face(string name, int method = 4) => metadata.AddTypeDefinition(
            TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract, default, Text(name), default,
            MetadataTokens.FieldDefinitionHandle(1), MetadataTokens.MethodDefinitionHandle(method));
        void Ping() => metadata.AddMethodDefinition(MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.Abstract
            | MethodAttributes.NewSlot | MethodAttributes.HideBySig, MethodImplAttributes.IL, Text("Ping"),
            metadata.GetOrAddBlob(new byte[] { 0x20, 0, 1 }), -1, MetadataTokens.ParameterHandle(1));
        var slot = Face("ISlot`1", 1);
        metadata.AddGenericParameter(slot, GenericParameterAttributes.None, Text("T"), 0);
        Ping();
        metadata.AddMethodDefinition(MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.Abstract
            | MethodAttributes.NewSlot | MethodAttributes.HideBySig, MethodImplAttributes.IL, Text("Put"),
            metadata.GetOrAddBlob(new byte[] { 0x20, 1, 1, 0x13, 0 }), -1, MetadataTokens.ParameterHandle(1));
        var hide = Face("IHideA", 3); Ping();
        var direct = Face("IDirect"); var join = Face("IJoin"); var unique = Face("IOnlyA");
        var permuted = Face("IPermuted`2");
        metadata.AddGenericParameter(permuted, GenericParameterAttributes.None, Text("T"), 0);
        metadata.AddGenericParameter(permuted, GenericParameterAttributes.None, Text("U"), 1);
        var closedA = Face("IClosedA"); var closedB = Face("IClosedB"); var functions = Face("IFunctions");
        var primitive = Face("IObjectPrimitive"); var nominal = Face("IObjectNominal"); var diamond = Face("IObjectDiamond");
        var raw = Face("IRaw`1");
        metadata.AddGenericParameter(raw, GenericParameterAttributes.None, Text("T"), 0);
        var il = new BlobBuilder();
        var code = new BlobBuilder(); code.WriteByte(0x14); code.WriteByte(0x2a); // ldnull; ret
        var body = new MethodBodyStreamEncoder(il).AddMethodBody(new InstructionEncoder(code));
        var cursorSignature = new BlobBuilder(); cursorSignature.WriteByte(0x20); cursorSignature.WriteByte(0);
        cursorSignature.WriteByte(0x12); cursorSignature.WriteCompressedInteger(CodedIndex.TypeDefOrRef(enumerator));
        var cursorBlob = metadata.GetOrAddBlob(cursorSignature);
        var implementation = metadata.AddMethodDefinition(MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.NewSlot,
            MethodImplAttributes.IL, Text("GetEnumerator"), cursorBlob, body, MetadataTokens.ParameterHandle(1));
        var declaration = metadata.AddMemberReference(enumerable, Text("GetEnumerator"), cursorBlob);
        metadata.AddMethodImplementation(raw, implementation, declaration);
        TypeDefinitionHandle Class(string name, EntityHandle parent) => metadata.AddTypeDefinition(
            TypeAttributes.Public | TypeAttributes.Abstract, default, Text(name), parent,
            MetadataTokens.FieldDefinitionHandle(1), MetadataTokens.MethodDefinitionHandle(5));
        void Named(BlobBuilder blob, EntityHandle type) {
            blob.WriteByte((byte)SignatureTypeKind.Class); blob.WriteCompressedInteger(CodedIndex.TypeDefOrRef(type));
        }
        TypeSpecificationHandle Apply(EntityHandle head, params Action<BlobBuilder>[] arguments) {
            var blob = new BlobBuilder(); blob.WriteByte(0x15); Named(blob, head); blob.WriteCompressedInteger(arguments.Length);
            foreach (var argument in arguments) argument(blob);
            return metadata.AddTypeSpecification(metadata.GetOrAddBlob(blob));
        }
        var slotA = Apply(slot, blob => Named(blob, left)); var slotB = Apply(slot, blob => Named(blob, right));
        metadata.AddInterfaceImplementation(hide, slotA);
        metadata.AddInterfaceImplementation(direct, slotA); metadata.AddInterfaceImplementation(direct, slotB);
        metadata.AddInterfaceImplementation(join, hide); metadata.AddInterfaceImplementation(join, slotB);
        metadata.AddInterfaceImplementation(unique, slotA);
        metadata.AddInterfaceImplementation(permuted, Apply(slot, blob => { blob.WriteByte(0x1d); blob.WriteByte(0x13); blob.WriteCompressedInteger(1); }));
        metadata.AddInterfaceImplementation(closedA, Apply(permuted, blob => blob.WriteByte(8), blob => Named(blob, left)));
        metadata.AddInterfaceImplementation(closedB, Apply(permuted, blob => blob.WriteByte(8), blob => Named(blob, right)));
        foreach (var convention in new byte[] { 0, 1 })
            metadata.AddInterfaceImplementation(functions, Apply(slot, blob => {
                blob.WriteByte(0x1d); blob.WriteByte(0x1b); blob.WriteByte(convention); blob.WriteByte(1); blob.WriteByte(1); blob.WriteByte(8);
            }));
        metadata.AddInterfaceImplementation(primitive, Apply(slot, blob => blob.WriteByte(0x1c)));
        metadata.AddInterfaceImplementation(nominal, Apply(slot, blob => Named(blob, forwarded)));
        metadata.AddInterfaceImplementation(diamond, primitive); metadata.AddInterfaceImplementation(diamond, nominal);
        metadata.AddInterfaceImplementation(raw, enumerable);
        var baseType = Class("ScopedBase`1", objectType);
        metadata.AddGenericParameter(baseType, GenericParameterAttributes.None, Text("T"), 0);
        metadata.AddInterfaceImplementation(baseType, Apply(raw, blob => { blob.WriteByte(0x13); blob.WriteByte(0); }));
        var derived = Class("ScopedDerived", Apply(baseType, blob => Named(blob, left)));
        metadata.AddInterfaceImplementation(derived, Apply(raw, blob => Named(blob, left)));
        var collisionBase = Class("ScopedCollisionBase", objectType);
        metadata.AddInterfaceImplementation(collisionBase, closedB);
        return ScopedImage(metadata, il);
    }

    static MetadataBuilder ScopedMetadata(string name)
    {
        var metadata = new MetadataBuilder();
        metadata.AddModule(0, metadata.GetOrAddString(name + ".dll"), metadata.GetOrAddGuid(Guid.NewGuid()), default, default);
        metadata.AddAssembly(metadata.GetOrAddString(name), new Version(1, 0, 0, 0), default, default, default, AssemblyHashAlgorithm.None);
        metadata.AddTypeDefinition(TypeAttributes.NotPublic, default, metadata.GetOrAddString("<Module>"), default,
            MetadataTokens.FieldDefinitionHandle(1), MetadataTokens.MethodDefinitionHandle(1));
        return metadata;
    }

    static AssemblyReferenceHandle ScopedAssemblyReference(MetadataBuilder metadata, AssemblyName name) =>
        metadata.AddAssemblyReference(metadata.GetOrAddString(name.Name), name.Version, default,
            metadata.GetOrAddBlob(name.GetPublicKeyToken() ?? []), default, default);

    static byte[] ScopedImage(MetadataBuilder metadata, BlobBuilder il = null)
    {
        var image = new BlobBuilder();
        new ManagedPEBuilder(new PEHeaderBuilder(imageCharacteristics: Characteristics.ExecutableImage | Characteristics.Dll),
            new MetadataRootBuilder(metadata), il ?? new BlobBuilder(), flags: CorFlags.ILOnly).Serialize(image);
        return image.ToArray();
    }
}
