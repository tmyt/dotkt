using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class InheritedMemberOwnerBinding
{
    internal static void SourceProjectionSelfTest()
    {
        var text = new TypeNode.Fqn("kotlin.String");
        var variable = new TypeNode.Tv("type", 0);
        var sourceOwner = new TypeNode.Fqn("probe.Base", new TypeNode[] { variable });
        var receiverOwner = new TypeNode.Fqn("probe.Derived", new TypeNode[] { text });
        var expectedOwner = new TypeNode.Fqn(sourceOwner.Name, new TypeNode[] { text });
        BirLocal Receiver() => new() { Binding = new BirLocalBinding(), Sty = receiverOwner };
        var signature = new TypeNode[] { variable };
        var direct = new BirCallInstance { Target = BirInstanceTarget.Lowered(sourceOwner), Method = "read", Recv = Receiver(),
            Sig = signature, Ret = variable, Virtual = true, Args = Array.Empty<IBirExpression>() };
        var bound = new BirNewBoundDelegate { OwnerType = sourceOwner, CalleeOwner = receiverOwner, Method = "read", Recv = Receiver(),
            Sig = signature, Virtual = true };
        var native = new BirNativeInstance { Type = sourceOwner, Method = "read", Recv = Receiver(), Ret = variable, Dispatch = "virtual" };
        var property = new BirPropertyGet { Type = sourceOwner, Recv = Receiver(), Ret = variable, Member = "read" };
        var setter = new BirPropertySet { Type = sourceOwner, Recv = Receiver(), Member = "write" };
        var add = new BirEventAdd { Type = sourceOwner, Recv = Receiver(), Event = "changed" };
        var remove = new BirEventRemove { Type = sourceOwner, Recv = Receiver(), Event = "changed" };
        var clrDelegate = new BirBoundClrDelegate { ClrType = sourceOwner, Recv = Receiver(), Method = "read" };
        var fixedCall = direct with { ClrOwnerResolved = true };
        var unstamped = direct with { Recv = new BirCallStatic { Ret = receiverOwner } };
        var expressions = new IBirExpression[] { direct, bound, native, property, setter, add, remove, clrDelegate, fixedCall, unstamped };
        var bareThis = new BirCallInstance { Target = BirInstanceTarget.Lowered(new TypeNode.Fqn(sourceOwner.Name)), Method = "read",
            Recv = new BirThis(), Super = true, Virtual = true, Sig = signature, Ret = variable, Args = Array.Empty<IBirExpression>() };
        var derived = new BirClassDefinition { Name = receiverOwner.Name, Kind = "class", TypeParams = new[] { new BirTypeParameter { Name = "T" } },
            Base = sourceOwner, Methods = new[] { new BirFunctionDeclaration { Name = "use", Params = Array.Empty<BirParameter>(),
                Body = new IBirStatement[] { new BirExpressionStatement { Expr = bareThis } } } } };
        var consumer = new BirFileDeclaration { FileClass = "probe.Consumer", Methods = new[] { new BirFunctionDeclaration {
            Name = "calls", Params = Array.Empty<BirParameter>(),
            Body = expressions.Select(expression => (IBirStatement)new BirExpressionStatement { Expr = OptionalField<IBirExpression>.Of(expression) }).ToArray(),
        } } };
        var definitions = new BirFileDeclaration { FileClass = "probe.Definitions", Types = new IBirTypeDeclaration[] {
            new BirClassDefinition { Name = sourceOwner.Name, Kind = "class", TypeParams = new[] { new BirTypeParameter { Name = "T" } },
                Methods = Array.Empty<BirFunctionDeclaration>() }, derived,
        } };
        var references = ReferenceMetadataIndex.Build(Array.Empty<string>());
        ProjectOwners(new[] { consumer, definitions }, references, (_, _) => false);
        BirCallInstance ProjectPublic(TypeNode owner)
        {
            var edge = new BirOverride { Owner = owner, Member = "read", Kind = "method",
                DeclarationId = "read-id", SelectedPublicDeclaration = true };
            var call = direct with { Target = BirInstanceTarget.Inherited(receiverOwner, new[] { edge }) };
            var body = new BirFunctionDeclaration { Name = "use", Params = Array.Empty<BirParameter>(),
                Body = new IBirStatement[] { new BirExpressionStatement { Expr = call } } };
            ProjectOwners([consumer with { Methods = new[] { body } }, definitions], references, (_, _) => true);
            return call;
        }
        if (ProjectPublic(expectedOwner).DeclarationId.OrDefault() != "read-id")
            throw new InvalidOperationException("Lost a selected Kotlin ancestor");
        try
        {
            ProjectPublic(new TypeNode.Fqn("probe.Unrelated"));
            throw new InvalidOperationException("Accepted an unrelated selected Kotlin ancestor");
        }
        catch (InvalidOperationException error) when (error.Message.Contains("outside its receiver hierarchy")) { }
        if (direct.OwnerType.Value != expectedOwner || bound.OwnerType.Value != expectedOwner || bound.CalleeOwner.Value != expectedOwner
            || native.Type.Value != expectedOwner || property.Type.Value != expectedOwner || setter.Type.Value != expectedOwner
            || add.Type.Value != expectedOwner || remove.Type.Value != expectedOwner || clrDelegate.ClrType.Value != expectedOwner
            || fixedCall.OwnerType.Value != sourceOwner || unstamped.OwnerType.Value != sourceOwner
            || bareThis.OwnerType.Value != sourceOwner || !bareThis.Virtual.Value || direct.Ret.Value != variable
            || !ReferenceEquals(signature, direct.Sig.Value) || native.Ret.Value != variable || native.Dispatch.Value != "virtual")
            throw new InvalidOperationException("Source owner projection changed frame, descriptor, dispatch, result, or exact-owner ownership");

        var shape = new Dictionary<string, TypeShape>(StringComparer.Ordinal) {
            ["probe.Contract"] = new() { Name = "probe.Contract", Kind = "interface", TypeParamCount = 1 },
            ["probe.NativeDiamond"] = new() { Name = "probe.NativeDiamond", Interfaces = new[] {
                new TypeNode.Fqn("probe.Contract", new TypeNode[] { text }),
                new TypeNode.Fqn("probe.Contract", new TypeNode[] { new TypeNode.Fqn("kotlin.Int") }),
            } },
            ["probe.Inner"] = new() { Name = "probe.Inner", TypeParamCount = 2,
                Base = new TypeNode.Fqn("probe.Contract", new TypeNode[] { variable }) },
        };
        if (ProjectUseOwner(new TypeNode.Fqn("probe.Contract"), new TypeNode.Fqn("probe.NativeDiamond"), false, false, null,
                shape, references, true) != null
            || ProjectUseOwner(new TypeNode.Fqn("probe.Contract"), new TypeNode.Fqn("probe.Inner", new TypeNode[] { text, variable }),
                false, false, null, shape, references, true) != new TypeNode.Fqn("probe.Contract", new TypeNode[] { text }))
            throw new InvalidOperationException("Source owner projection guessed an ambiguous owner or permuted own-first source arguments");
        var fixedOwner = new TypeNode.Fqn("probe.Contract", [new TypeNode.Fqn("kotlin.Int")]);
        foreach (var sourceFrames in new[] { true, false })
            if (ProjectUseOwner(fixedOwner, new TypeNode.Fqn("probe.Inner", [text, variable]), false, false, null,
                    shape, references, sourceFrames) != null)
                throw new InvalidOperationException("Receiver replaced an already constructed declaring owner");
        var mixed = new TypeNode.Fqn("probe.Pair", [new TypeNode.Array(variable), text, variable]);
        var number = new TypeNode.Fqn("kotlin.Int");
        var array = new TypeNode.Array(number);
        if (!FitsSelectedFrame(mixed, mixed with { Args = [array, text, number] })
            || FitsSelectedFrame(mixed, mixed with { Args = [array, number, number] })
            || FitsSelectedFrame(mixed, mixed with { Args = [array, text, text] }))
            throw new InvalidOperationException("Inherited substitution changed a fixed or repeated argument");
        var nativeReceiver = new TypeNode.Fqn("probe.Receiver`2", [variable, text]) { Assembly = "Native" };
        var openAncestor = new TypeNode.Fqn("probe.Contract`1", [new TypeNode.Tv("type", 1)]) { Assembly = "Contract" };
        var ancestor = new BirOverride { Owner = openAncestor, Member = "unusedEdgeLabel", Kind = "method", NativeMethodKey = "exact" };
        var nativeUse = new BirCallInstance { Target = BirInstanceTarget.Inherited(nativeReceiver, new[] { ancestor, ancestor }), Method = "unusedCallLabel", Recv = Receiver(),
            Sig = signature };
        if (NativeAncestorWitnesses(nativeUse).Distinct().Single() != ("exact", (TypeNode)(openAncestor with { Args = [text] })))
            throw new InvalidOperationException("Inherited CLR method selection did not preserve its selected declaring frame");
        using (var core = ReferenceMetadataIndex.Build([typeof(object).Assembly.Location]))
        {
            var list = ReferenceMetadataIndex.ClrDefinitionType(typeof(List<>)) with { Args = [text] };
            var collection = ReferenceMetadataIndex.ClrDefinitionType(typeof(ICollection<>)) with { Args = [variable] };
            var valid = nativeUse with { Target = BirInstanceTarget.Inherited(list, new[] { ancestor with { Owner = collection } }) };
            if (!ApplySelectedNativeAncestor(valid, shape, core) || valid.NativeMethodKey.OrDefault() != "exact"
                || valid.OwnerType.OrDefault() != collection with { Args = [text] }
                || !ReferenceEquals(valid.Recv.Value, nativeUse.Recv.Value) || !ReferenceEquals(valid.Sig.Value, signature))
                throw new InvalidOperationException("An exact CLR ancestor did not preserve its constructed receiver operands");

            var unrelated = ReferenceMetadataIndex.ClrDefinitionType(typeof(IComparer<>)) with { Args = [variable] };
            var invalid = nativeUse with { Target = BirInstanceTarget.Inherited(list, new[] { ancestor with { Owner = unrelated } }) };
            var rejected = false;
            try { ApplySelectedNativeAncestor(invalid, shape, core); }
            catch (InvalidOperationException error) when (error.Message.Contains("outside its receiver hierarchy")) { rejected = true; }
            if (!rejected || invalid.NativeMethodKey.IsPresent)
                throw new InvalidOperationException("An unrelated native declaration acquired the receiver's dispatch slot");
        }
        var nested = new TypeNode.Fqn("probe.Pair`2", [new TypeNode.Tv("type", 1), variable]) { Assembly = "Pair" };
        var projected = ancestor with {
            Owner = nativeReceiver, Kind = "getter",
            ProjectedDeclaringOwner = SourceDeclarationType.Create(openAncestor with { Args = [nested] }),
        };
        var inherited = new BirOverride {
            Owner = nativeReceiver, Member = "read", Kind = "getter",
            InheritedTargets = new BirInheritedOverrideTarget[] {
                new() { Owner = nativeReceiver, NativeMethodKey = "exact",
                    ProjectedDeclaringOwner = projected.ProjectedDeclaringOwner },
                new() { Owner = nativeReceiver, NativeMethodKey = "exact",
                    ProjectedDeclaringOwner = SourceDeclarationType.Create(openAncestor) },
            },
        };
        var root = new BirFileDeclaration { FileClass = "Probe", Methods = new[] { new BirFunctionDeclaration {
            Name = "read", Overrides = new[] { projected, inherited },
        } } };
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer)) root.WriteJson(writer);
        foreach (var decoded in new[] {
            BirGraphJson.ReadFile(buffer.WrittenSpan.ToArray()), BirFileCodec.Decode(BirFileCodec.Encode(root)),
        })
        {
            CloseNativeOverrideOwners(decoded);
            var edges = decoded.Methods.Value.Single().Overrides.Value;
            var edge = edges[0];
            var expected = openAncestor with { Args = [nested with { Args = [text, variable] }] };
            if (edge.Owner.Value != expected || edge.NativeMethodKey.Value != "exact" || edge.ProjectedDeclaringOwner.IsPresent)
                throw new InvalidOperationException("Native property override lost its selected constructed declaring application");
            var reached = edges[1].InheritedTargets.Value;
            if (!reached.Select(target => target.Owner.Value).SequenceEqual(new[] { expected, openAncestor with { Args = [text] } })
                || reached.Any(target => target.NativeMethodKey.OrDefault() != "exact" || target.ProjectedDeclaringOwner.IsPresent))
                throw new InvalidOperationException("Inherited native override lineage lost a selected declaring application");
            CloseNativeOverrideOwners(decoded);
            if (edge.Owner.Value != expected || reached[0].Owner.Value != expected)
                throw new InvalidOperationException("An already-closed CLR override owner was substituted again");
        }
        ScopedInheritedOwnerSelfTest();
        Console.WriteLine("[source owner projection] self-test OK (flat module, unique hierarchy, own-first frames, exact slots, no late binding)");
    }

    static void ScopedInheritedOwnerSelfTest()
    {
        const string name = "Scoped.Contract`1";
        const string baseName = "Scoped.Base";
        const string genericBaseName = "Scoped.GenericBase`1";
        const string left = "InheritedOwnerLeft", right = "InheritedOwnerRight";
        const string facade = "InheritedOwnerFacade", forwardedName = "Scoped.Forwarded`1";
        var directory = Directory.CreateTempSubdirectory("dotkt-inherited-owner-");
        try
        {
            using var refs = ReferenceMetadataIndex.Build([typeof(object).Assembly.Location, Emit(left), Emit(right), Forwarder()]);
            var tv = new TypeNode.Tv("type", 0);
            var argument = new TypeNode.Fqn("System.String");
            var array = new TypeNode.Array(tv, Rank: 2, SzArray: false);
            var selected = new TypeNode.Fqn(name, [array]) { Assembly = right };
            var other = new TypeNode.Fqn(name, [array]) { Assembly = left };
            var receiver = new TypeNode.Fqn("Scoped.Consumer", [argument]);
            var inherited = new TypeNode.Fqn(typeof(IEnumerable<>).FullName) {
                Assembly = typeof(IEnumerable<>).Assembly.GetName().Name,
            };
            var shapes = new Dictionary<string, TypeShape>(StringComparer.Ordinal) {
                [receiver.Name] = new() { Name = receiver.Name, TypeParamCount = 1, Interfaces = [other, selected] },
            };
            foreach (var sourceFrames in new[] { true, false })
            {
                // An owner whose assembly scope was dropped names no TypeDef: it fails instead of choosing one.
                try
                {
                    ProjectUseOwner(new TypeNode.Fqn(name), receiver, false, false, null, shapes, refs, sourceFrames);
                    throw new InvalidOperationException("Inherited owner projection merged two distinct scoped TypeDefs");
                }
                catch (InvalidOperationException error) when (error.Message.Contains("dropped its assembly scope", StringComparison.Ordinal)) { }
                var projected = ProjectUseOwner(selected, receiver, false, false, null, shapes, refs, sourceFrames);
                if (projected?.Assembly != right
                    || projected.Args?.Single() is not TypeNode.Array { Rank: 2, SzArray: false } applied
                    || applied.Elem != argument)
                    throw new InvalidOperationException("Inherited owner projection lost the selected TypeDef or the rank of its array argument");
                // Walk real PE hierarchy rows too: the same intermediate name
                // closes the common inherited TypeDef over a different shape.
                foreach (var (scope, expected) in new (string, TypeNode)[] {
                    (left, new TypeNode.Array(argument, Rank: 2, SzArray: false)), (right, argument),
                })
                {
                    var intermediate = new TypeNode.Fqn(name, [argument]) { Assembly = scope };
                    var parent = ProjectUseOwner(inherited, intermediate, false, false, null, shapes, refs, sourceFrames);
                    if (parent?.Args?.Single() != expected || refs.DefinitionOf(parent) != refs.DefinitionOf(inherited))
                        throw new InvalidOperationException($"Inherited owner projection borrowed a TypeSpec from a namesake instead of {scope}");
                }
            }
            var baseType = new TypeNode.Fqn(baseName) { Assembly = right };
            var derived = new TypeNode.Fqn("Scoped.Derived");
            var readKey = refs.NativeMethodKeyOf(refs.ResolveSelectedType(baseType).GetMethod("Read"));
            var call = new BirCallInstance { Target = BirInstanceTarget.Native(baseType, readKey), Method = "Read", Recv = new BirLocal { Binding = new BirLocalBinding(), Sty = derived },
                Virtual = true, Args = Array.Empty<IBirExpression>(), Sig = Array.Empty<TypeNode>(),
                Ret = new TypeNode.Fqn("System.Int32") };
            var direct = call with { Target = call.Target.WithOwnerType(baseType) };
            var unselected = call with { Target = BirInstanceTarget.Lowered(new TypeNode.Fqn(baseName)), Method = "ReadUnique" };
            var genericOwner = new TypeNode.Fqn(genericBaseName, [argument]) { Assembly = right };
            var genericArgument = new TypeNode.Tv("method", 0);
            var generic = new BirCallInstance { Target = BirInstanceTarget.Native(genericOwner, refs.NativeMethodKeyOf(refs.ResolveSelectedType(genericOwner).GetMethod("Pick"))), Method = "Pick",
                Recv = new BirLocal { Binding = new BirLocalBinding(), Sty = genericOwner },
                Args = new IBirExpression[] { new BirLocal { Binding = new BirLocalBinding() }, new BirLocal { Binding = new BirLocalBinding() } },
                Virtual = true,
                TypeArgs = new TypeNode[] { argument }, Sig = new TypeNode[] { argument, genericArgument }, Ret = genericArgument };
            var objectType = new TypeNode.Fqn("System.Object");
            var exactOwner = new TypeNode.Fqn(name, [objectType]) { Assembly = right };
            var selectedReference = BirMemberReference.FromPhysical(new MemberRefNode(MemberRefNode.Kinds.Method,
                right, exactOwner with { Assembly = null }, "Get", 0, tv, MemberRefNode.Instance, []));
            var exact = new BirNativeInstance { Type = exactOwner, Method = "Get", Dispatch = "callvirt", MemberRef = selectedReference,
                Recv = new BirLocal { Binding = new BirLocalBinding(), Sty = derived }, Ret = objectType };
            var root = new BirFileDeclaration { FileClass = "Scoped.Probe", Types = new IBirTypeDeclaration[] {
                new BirClassDefinition { Name = derived.Name, Kind = "class", Base = baseType, Methods = Array.Empty<BirFunctionDeclaration>(),
                    Interfaces = new TypeNode[] { new TypeNode.Fqn(name, [argument]) { Assembly = right } } },
            }, Methods = new[] { new BirFunctionDeclaration { Name = "test", Body = new IBirStatement[] {
                new BirExpressionStatement { Expr = call }, new BirExpressionStatement { Expr = direct },
                new BirExpressionStatement { Expr = generic }, new BirExpressionStatement { Expr = exact },
            } } } };
            ApplyAll([root], refs);
            ClrMemberResolution.ResolveReferencedStaticCalls(root, refs, null, null, _ => null, _ => { });
            ApplyAll([new BirFileDeclaration { Methods = new[] { new BirFunctionDeclaration { Name = "missing",
                Body = new IBirStatement[] { new BirExpressionStatement { Expr = unselected } } } } }], refs);
            var failures = new List<string>();
            if (call.OwnerType.Value != baseType || call.MemberRef.OrDefault()?.Assembly.OrDefault() != right
                || direct.MemberRef.OrDefault()?.Assembly.OrDefault() != right || !direct.Virtual.OrDefault() || !call.Virtual.OrDefault())
                failures.Add($"selected inherited method: owner={call.OwnerType.Value}, direct virtual={direct.Virtual.OrDefault()}, inherited virtual={call.Virtual.OrDefault()}");
            if (!generic.Virtual.OrDefault() || generic.MemberRef.OrDefault()?.Assembly.OrDefault() != right
                || generic.MemberRef.Value.GenericArity.Value != 1) failures.Add("constructed owner's virtual generic method");
            if (exact.Type.Value != exactOwner || exact.MemberRef.Value != selectedReference || exact.Ret.Value != objectType)
                failures.Add("rebound an exact covariant native parent application");
            if (unselected.MemberRef.IsPresent || unselected.LocalMethodDefinition != null)
                failures.Add("unselected owner borrowed a namesake's unique method");
            var local = new Dictionary<string, TypeShape>(StringComparer.Ordinal) {
                [name] = new() { Name = name, Kind = "class", TypeParamCount = 1 },
            };
            if (IsInterface(new TypeNode.Fqn(name, [argument]), local, refs)) failures.Add("reference interface reclassified a local class");
            var forwarded = new TypeNode.Fqn(forwardedName, [argument]) { Assembly = facade };
            shapes[receiver.Name].Interfaces = [forwarded, forwarded with { Assembly = left, Classifier = new("Scoped", [], "Forwarded") }];
            var byName = ProjectUseOwner(new TypeNode.Fqn(forwardedName) { Assembly = facade }, receiver, false, false, null, shapes, refs, sourceFrames: true);
            if (byName?.Args?.Single() != argument || refs.DefinitionOf(byName) != refs.DefinitionOf(forwarded))
                failures.Add("a facade and its defining TypeDef made one inherited application ambiguous");
            if (!refs.TryReferenceTypeShape(new TypeNode.Fqn("kotlin.String") { Assembly = right }, out _, out var kind,
                    out _, out _) || kind != "class") failures.Add("Kotlin alias blocked a scoped native CLR type");
            if (failures.Count != 0) throw new InvalidOperationException("Scoped inheritance: " + string.Join("; ", failures));

            string Emit(string scope)
            {
                var assembly = new PersistedAssemblyBuilder(new AssemblyName(scope), typeof(object).Assembly);
                var module = assembly.DefineDynamicModule(scope);
                var definition = module.DefineType(name,
                    TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract);
                var contractArgument = definition.DefineGenericParameters("T")[0];
                contractArgument.SetGenericParameterAttributes(GenericParameterAttributes.Covariant);
                definition.AddInterfaceImplementation(typeof(IEnumerable<>).MakeGenericType(
                    scope == left ? contractArgument.MakeArrayType(2) : contractArgument));
                definition.DefineMethod("Get", MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.Abstract,
                    contractArgument, Type.EmptyTypes);
                definition.CreateType();
                var parent = module.DefineType(baseName, TypeAttributes.Public);
                var method = parent.DefineMethod("Read", MethodAttributes.Public | (scope == right ? MethodAttributes.Virtual : 0),
                    typeof(int), Type.EmptyTypes);
                var body = method.GetILGenerator();
                body.Emit(OpCodes.Ldc_I4_0);
                body.Emit(OpCodes.Ret);
                if (scope == right)
                {
                    var unique = parent.DefineMethod("ReadUnique", MethodAttributes.Public | MethodAttributes.Virtual,
                        typeof(int), Type.EmptyTypes).GetILGenerator();
                    unique.Emit(OpCodes.Ldc_I4_0);
                    unique.Emit(OpCodes.Ret);
                }
                parent.CreateType();
                var genericParent = module.DefineType(genericBaseName, TypeAttributes.Public);
                var ownerSlot = genericParent.DefineGenericParameters("T")[0];
                var pick = genericParent.DefineMethod("Pick", MethodAttributes.Public | MethodAttributes.Virtual);
                var methodSlot = pick.DefineGenericParameters("U")[0];
                pick.SetReturnType(methodSlot);
                pick.SetParameters(ownerSlot, methodSlot);
                pick.GetILGenerator().Emit(OpCodes.Ldarg_2);
                pick.GetILGenerator().Emit(OpCodes.Ret);
                genericParent.CreateType();
                if (scope == left)
                {
                    var forwardTarget = module.DefineType(forwardedName, TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract);
                    forwardTarget.DefineGenericParameters("T");
                    forwardTarget.CreateType();
                }
                else module.DefineType("kotlin.String", TypeAttributes.Public).CreateType();
                var path = Path.Combine(directory.FullName, scope + ".dll");
                assembly.Save(path);
                return path;
            }

            string Forwarder()
            {
                var metadata = new MetadataBuilder();
                var file = facade + ".dll";
                metadata.AddModule(0, metadata.GetOrAddString(file), metadata.GetOrAddGuid(Guid.NewGuid()), default, default);
                metadata.AddAssembly(metadata.GetOrAddString(facade), new Version(0, 0, 0, 0), default, default, default, AssemblyHashAlgorithm.None);
                metadata.AddTypeDefinition(TypeAttributes.NotPublic, default, metadata.GetOrAddString("<Module>"),
                    default, MetadataTokens.FieldDefinitionHandle(1), MetadataTokens.MethodDefinitionHandle(1));
                var target = metadata.AddAssemblyReference(metadata.GetOrAddString(left), new Version(0, 0, 0, 0), default, default, default, default);
                metadata.AddExportedType(TypeAttributes.Public | (TypeAttributes)0x00200000,
                    metadata.GetOrAddString("Scoped"), metadata.GetOrAddString("Forwarded`1"), target, 0);
                var image = new BlobBuilder();
                new ManagedPEBuilder(new PEHeaderBuilder(imageCharacteristics: Characteristics.ExecutableImage | Characteristics.Dll),
                    new MetadataRootBuilder(metadata), new BlobBuilder()).Serialize(image);
                var path = Path.Combine(directory.FullName, file);
                File.WriteAllBytes(path, image.ToArray());
                return path;
            }
        }
        finally { directory.Delete(recursive: true); }
    }
}
