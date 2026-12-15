using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using System.Reflection;

static partial class ClrMemberResolution
{
    internal static void SelfTestTypedInterfaceSlots()
    {
        TypedIdenticalConstructedSlotsSelfTest();
        TypedInterfaceConstraintSelfTest();
        MetadataConstructedSlotsSelfTest();
        ScopedMetadataIdentitySelfTest();
        var text = new TypeNode.Fqn("System.String");
        var owner = new TypeNode.Fqn("Fixture.Interface", new TypeNode[] { new TypeNode.Fqn("System.Object"), text });
        var get = new BirFunctionDeclaration { Name = "get_Value", PropertyName = "Value", PropertyAccessor = "get",
            Params = Array.Empty<BirParameter>(), Ret = new TypeNode.Tv("type", 1) };
        var method = new BirFunctionDeclaration { Name = "Convert", TypeParams = new[] { new BirTypeParameter {
                Name = "T", Constraints = new TypeNode[] { new TypeNode.Tv("type", 1) } } },
            Params = new[] { new BirParameter { Name = "value", Type = new TypeNode.Tv("method", 0) } }, Ret = new TypeNode.Tv("type", 1) };
        var excludedBridge = (BirFunctionDeclaration)get.DeepClone();
        excludedBridge.PhysicalSlotBridge = true;
        var excludedStatic = (BirFunctionDeclaration)get.DeepClone();
        excludedStatic.Static = true;
        var iface = new BirInterfaceDefinition { Name = "Fixture.Interface", Kind = "interface",
            CapturedTypeParams = new[] { new BirTypeParameter { Name = "Outer" } }, TypeParams = new[] { new BirTypeParameter { Name = "Own" } },
            Methods = new[] { excludedBridge, excludedStatic, get, method } };
        var getter = new BirMethodImpl { Owner = owner, Member = "get_Value", Arity = 0, Params = Array.Empty<TypeNode>(), Ret = text };
        var generic = new BirMethodImpl { Owner = owner, Member = "Convert", Arity = 1,
            Params = new TypeNode[] { new TypeNode.Tv("method", 0) }, Ret = text,
            TypeParams = new[] { new BirTypeParameter { Name = "R", Constraints = new TypeNode[] { text } } } };
        var implementation = new BirFunctionDeclaration { Name = "implementation", Params = Array.Empty<BirParameter>(), Ret = text,
            ClrInterfaceImpls = new[] { getter, (BirMethodImpl)getter.DeepClone(), generic } };
        var cls = new BirClassDefinition { Name = "Fixture.Class", Kind = "class", Methods = new[] { implementation } };
        var first = new BirFileDeclaration { FileClass = "Implementation", Types = new IBirTypeDeclaration[] { cls } };
        var second = new BirFileDeclaration { FileClass = "Declaration", Types = new IBirTypeDeclaration[] { iface } };
        var roots = new[] { first, second };
        var refs = ReferenceMetadataIndex.Build(Array.Empty<string>());
        try {
            ResolveInterfaceSlots(null, roots, refs);
            throw new InvalidOperationException("An unbound local MethodImpl selected a declaration by shape");
        } catch (InvalidOperationException error) when (error.Message.Contains("has no selected MethodDef")) { }
        var selectedGet = RuntimeMethodDefinitions.IdentityOf(get);
        var selectedConvert = RuntimeMethodDefinitions.IdentityOf(method);
        foreach (var descriptor in implementation.ClrInterfaceImpls.Value)
            descriptor.LocalMethodDefinition = descriptor.Member.Value == "get_Value" ? selectedGet : selectedConvert;
        ResolveInterfaceSlots(null, roots, refs);
        if (!ReferenceEquals(cls.Methods.Value[0], implementation) || !ReferenceEquals(implementation.ClrInterfaceImpls.Value[0], getter)
            || implementation.ClrInterfaceImpls.Value.Length != 2 || getter.Member.Value != "get_Value" || getter.Ret.Value != text
            || !ReferenceEquals(implementation.ClrInterfaceImpls.Value[1], generic) || generic.Ret.Value != text
            || generic.Params.Value[0] != new TypeNode.Tv("method", 0)
            || getter.MemberRef.IsPresent || generic.MemberRef.IsPresent)
            throw new InvalidOperationException("Typed local interface slots lost exact physical names, generic frames, bridge exclusions or deduplication");
        var stable = first.DeepClone();
        ResolveInterfaceSlots(null, roots, refs);
        if (!first.StructurallyEquals(stable)) throw new InvalidOperationException("Final typed local interface resolution was not stable");

        using var native = ReferenceMetadataIndex.Build(new[] { typeof(object).Assembly.Location });
        var nativeOwner = CoreOwner(native, "System.Collections.Generic.IEnumerable`1", [text]);
        var enumerator = CoreOwner(native, "System.Collections.Generic.IEnumerator`1", [text]);
        var external = new BirMethodImpl { Owner = nativeOwner,
            Member = "GetEnumerator", Arity = 0, Params = Array.Empty<TypeNode>(),
            Ret = enumerator };
        var externalMethod = new BirFunctionDeclaration { Name = "GetEnumerator", ClrInterfaceImpls = new[] { external } };
        var externalClass = new BirClassDefinition { Name = "Fixture.External", Kind = "class", Methods = new[] { externalMethod } };
        var externalRoot = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { externalClass } };
        try {
            ResolveInterfaceSlots(null, new[] { externalRoot }, native);
            throw new InvalidOperationException("An unbound external MethodImpl selected a declaration by shape");
        } catch (InvalidOperationException error) when (error.Message.Contains("has no selected MethodDef")) { }
        external = CompilerCoreNullaryInterfaceSlot(native, nativeOwner, "GetEnumerator", enumerator);
        externalMethod.ClrInterfaceImpls = new[] { external, (BirMethodImpl)external.DeepClone() };
        var bareAction = new TypeNode.Fqn("System.Action", [text]);
        var exactAction = new TypeNode.Fqn("System.Action`1", [text]);
        if (!native.SameNativeDeclaration(bareAction, exactAction)
            || native.SameNativeDeclaration(new TypeNode.Fqn("System.Action"), exactAction)
            || native.SameNativeDeclaration(new TypeNode.Fqn("System.Action", [text, text]), exactAction))
            throw new InvalidOperationException("Native slot ownership lost the selected TypeDef or confused same-named declarations of different arities");
        ResolveInterfaceSlots(null, new[] { externalRoot }, native);
        var slot = external.MemberRef.Value;
        if (!ReferenceEquals(externalMethod.ClrInterfaceImpls.Value.Single(), external)
            || slot.Name.Value != "GetEnumerator" || !slot.ParameterTypes.HasValue || slot.ParameterTypes.Value.Length != 0
            || slot.DeclaringType.Value is not TypeNode.Fqn { Args.Length: 1 } declaration
            || declaration.Args[0] != text || string.IsNullOrEmpty(slot.Assembly.Value)
            || external.Owner.Value != (declaration with { Assembly = slot.Assembly.Value })
            || external.Ret.Value is not TypeNode.Fqn { Args.Length: 1 } result || result.Args[0] != text)
            throw new InvalidOperationException("Typed external interface slots lost exact selected references or constructed declaring frames");
        Console.WriteLine("[typed interface slots] self-test OK (cross-file local frames, physical accessors, exclusions, external metadata, deduplication)");
    }

    static void TypedIdenticalConstructedSlotsSelfTest()
    {
        var text = new TypeNode.Fqn("System.String");
        var application = new TypeNode.Fqn("Fixture.Pair", [text, text]);
        var body = new BirFunctionDeclaration();
        BirMethodImpl Slot(string id) => new() {
            Owner = application, Member = "Read", Arity = 0, Params = new TypeNode[] { text }, Ret = text,
            LocalOverrideTarget = id,
        };
        var left = KotlinOverrideSlotBridge.AddSourceImpl(body, Slot("left"), isInterface: true);
        var right = KotlinOverrideSlotBridge.AddSourceImpl(body, Slot("right"), isInterface: true);
        var repeated = KotlinOverrideSlotBridge.AddSourceImpl(body, Slot("left"), isInterface: true);
        if (body.ClrInterfaceImpls.OrEmpty().Length != 2 || ReferenceEquals(left, right)
            || !ReferenceEquals(left, repeated) || left.LocalOverrideTarget != "left"
            || right.LocalOverrideTarget != "right")
            throw new InvalidOperationException("Distinct selected declarations with the same constructed slot were coalesced");
        BirFunctionDeclaration Target(string id, int index) => new() {
            Name = "Read", DeclarationId = id, Ret = text,
            Params = new[] { new BirParameter { Name = "value", Type = new TypeNode.Tv("type", index) } },
        };
        var first = Target("left", 0);
        var second = Target("right", 1);
        var leftMethod = left with { LocalOverrideTarget = null, LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(first) };
        var rightMethod = right with { LocalOverrideTarget = null, LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(second) };
        if (SameSelectedMethodImplDeclaration(leftMethod, rightMethod, null)
            || SameSelectedMethodImplDeclaration(leftMethod, right, null, _ => second.LocalMethodDefinition)
            || !SameSelectedMethodImplDeclaration(leftMethod, left, null, _ => first.LocalMethodDefinition))
            throw new InvalidOperationException("Changing a MethodImpl slot confused distinct local definitions or lost the same selection");
        var definition = new BirInterfaceDefinition { Name = application.Name, Kind = "interface",
            TypeParams = new[] { new BirTypeParameter { Name = "A" }, new BirTypeParameter { Name = "B" } },
            Methods = new[] { second, first } };
        BindLocalMethodImpl(application, definition, left, isInterface: true);
        BindLocalMethodImpl(application, definition, right, isInterface: true);
        var original = RuntimeMethodDefinitions.IdentityOf(body);
        var copy = RuntimeMethodDefinitions.CloneForNewDefinitions(body);
        if (!ReferenceEquals(body.LocalMethodDefinition, original) || copy.LocalMethodDefinition != null
            || !ReferenceEquals(copy.ClrInterfaceImpls.Value[0].LocalMethodDefinition, left.LocalMethodDefinition))
            throw new InvalidOperationException("Copying a new MethodDef lost the target or shared declaration custody");
        RuntimeMethodDefinitions.BindLocalSlots([new BirFileDeclaration {
            Methods = new[] { body }, Types = new IBirTypeDeclaration[] { definition },
        }]);
        if (!left.LocalMethodDefinitionSlot.HasValue || !right.LocalMethodDefinitionSlot.HasValue
            || left.LocalMethodDefinitionSlot != first.LocalMethodDefinitionSlot
            || right.LocalMethodDefinitionSlot != second.LocalMethodDefinitionSlot
            || left.LocalMethodDefinitionSlot == right.LocalMethodDefinitionSlot)
            throw new InvalidOperationException("Local MethodImpl lost its selected MethodDef at slot publication");
    }

    static void TypedInterfaceConstraintProbe<T>() where T : class, IComparable<T>, new() { }

    interface IMetadataSlot<T> { void Put(T value); void Ping(); }
    interface ISameConstructedSlot : IMetadataSlot<MetadataBase> { }
    interface IMetadataPair : IMetadataSlot<int>, IMetadataSlot<string> { }
    interface IHideInt : IMetadataSlot<int> { new void Ping(); }
    interface IShadow : IHideInt, IMetadataSlot<string> { }
    interface IHideArray<T> : IMetadataSlot<T[]> { new void Ping(); }
    interface IDiamond<T> : IHideArray<T>, IMetadataSlot<T[]> { }
    interface IMixed<T> : IMetadataSlot<int>, IMetadataSlot<T[]> { }
    class MetadataOuter<T> { internal interface IFace<U> { } }
    class MetadataOuter { internal interface IFace<T, U> { void Ping(); } }
    interface INestedPair : IMetadataSlot<MetadataOuter<string>.IFace<int>>, IMetadataSlot<MetadataOuter.IFace<string,int>> { }
    class MetadataBase : MetadataOuter.IFace<string, int> { public void Ping() { } }

    static void MetadataConstructedSlotsSelfTest()
    {
        // A CLR TypeDef reaches bir2cir scoped to its defining assembly.
        static TypeNode.Fqn Clr(Type type, TypeNode[] args = null) => new(type.FullName, args) { Assembly = type.Assembly.GetName().Name };
        var owner = Clr(typeof(IMetadataPair));
        var text = new TypeNode.Fqn("System.String");
        using var refs = ReferenceMetadataIndex.Build([typeof(object).Assembly.Location, typeof(IMetadataPair).Assembly.Location]);
        foreach (var inheritedFirst in new[] { false, true })
        {
            var argument = Clr(typeof(MetadataBase));
            var directOwner = Clr(typeof(IMetadataSlot<>), [argument]);
            var inheritedOwner = Clr(typeof(ISameConstructedSlot));
            var directSlot = SelectFixtureInterfaceSlot(refs, directOwner, "Ping", []);
            var inheritedSlot = SelectFixtureInterfaceSlot(refs, inheritedOwner, "Put", [argument]);
            var implementation = new BirClassDefinition { Name = "Fixture.MixedInterfaceViews", Kind = "class",
                Methods = new[] { new BirFunctionDeclaration { Name = "body",
                    ClrInterfaceImpls = inheritedFirst ? new[] { inheritedSlot, directSlot } : new[] { directSlot, inheritedSlot } } } };
            ResolveInterfaceSlots(null, [new BirFileDeclaration { Types = new IBirTypeDeclaration[] { implementation } }], refs);
            var linkedArgument = argument with { Assembly = typeof(MetadataBase).Assembly.GetName().Name };
            var expected = directOwner with { Args = [linkedArgument], Assembly = null };
            var exactOwner = expected with { Assembly = linkedArgument.Assembly };
            if (directSlot.Owner.Value != exactOwner || inheritedSlot.Owner.Value != exactOwner
                || directSlot.MemberRef.Value.DeclaringType.Value != expected || inheritedSlot.MemberRef.Value.DeclaringType.Value != expected
                || directSlot.MemberRef.Value.Name.Value != "Ping" || inheritedSlot.MemberRef.Value.Name.Value != "Put")
                throw new InvalidOperationException("Direct and inherited slots did not emit one scoped constructed owner");
        }
        var raw = new TypeNode.Fqn(typeof(IComparable).FullName);
        var constructed = raw with { Args = [text] };
        if (refs.PhysicalInterfaceSlotOwner(raw) != raw || refs.PhysicalInterfaceSlotOwner(constructed)
                != new TypeNode.Fqn(typeof(IComparable<>).FullName, [text]))
            throw new InvalidOperationException("Physical interface slots lost the selected declaring arity");
        bool ResolveOrdinary(string name, TypeNode[] parameters, out TypeNode.Fqn declaring) =>
            TryResolveAliasedInterfaceSlotByShape(null, refs, owner, name, 0, parameters, null,
                out declaring, out _, out _, out _);
        foreach (var argument in new[] { new TypeNode.Fqn("System.Int32"), text })
            if (!ResolveOrdinary("Put", [argument], out var declaring)
                || declaring.Args is not [var actual] || actual != argument)
                throw new InvalidOperationException($"Ordinary Put did not select its constructed declaration for {argument}");
        bool ambiguous = false;
        try { ResolveOrdinary("Ping", [], out _); }
        catch (InvalidOperationException error) when (error.Message.Contains("resolves to 2 declarations")) { ambiguous = true; }
        if (!ambiguous) throw new InvalidOperationException("Ordinary Ping selected one of two indistinguishable constructed slots");
        var number = new TypeNode.Fqn("System.Int32");
        if (!TryResolveAliasedInterfaceSlotByShape(null, refs, Clr(typeof(IMixed<>), [text]),
                "Put", 0, [new TypeNode.Array(text)], null, out var emitted, out _, out var formals, out _,
                emittedOwnerArgs: [number]) || emitted.Args is not [TypeNode.Array { Elem: var element }]
                || element != number || formals is not [TypeNode.Array { Elem: var formal }] || formal != number)
            throw new InvalidOperationException("Ordinary selection and emission did not follow the same constructed interface edge");
        var arguments = new TypeNode[] { text, new TypeNode.Fqn("System.Int32") };
        var direct = Clr(typeof(MetadataOuter<>.IFace<>), arguments);
        var required = Clr(typeof(MetadataOuter.IFace<,>), arguments);
        var derived = new BirClassDefinition { Name = "Fixture.Derived", Base = Clr(typeof(MetadataBase)),
            Interfaces = new TypeNode[] { direct }, Methods = new[] { new BirFunctionDeclaration { Name = "replacement",
                ClrInterfaceImpls = new[] { SelectFixtureInterfaceSlot(refs, required, "Ping", []) } } } };
        var root = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { derived } };
        ResolveInterfaceSlots(null, [root], refs, metadataBuild: true);
        TypeNode.Fqn Linked(TypeNode.Fqn owner) => owner with { Assembly = typeof(MetadataOuter).Assembly.GetName().Name };
        var linkedRequired = Linked(required);
        if (root.Types.Value is not [_, BirInterfaceDefinition bridge] || !bridge.Interfaces.Value.SequenceEqual([linkedRequired])
            || !derived.Interfaces.Value.SequenceEqual(new TypeNode[] { direct, new TypeNode.Fqn(bridge.Name.Value) }))
            throw new InvalidOperationException("An unrelated nested TypeDef covered an inherited interface MethodImpl");
        BirMethodImpl BindDescriptor(bool metadata, BirMethodImpl descriptor)
        {
            var cls = new BirClassDefinition { Name = "Fixture.Pair", Methods = new[] {
                new BirFunctionDeclaration { Name = "body", ClrInterfaceImpls = new[] { descriptor } } } };
            ResolveInterfaceSlots(null, [new BirFileDeclaration { Types = new IBirTypeDeclaration[] { cls } }], refs, metadataBuild: metadata);
            return descriptor;
        }
        BirMethodImpl Resolve(bool metadata, TypeNode.Fqn receiver, string name, params TypeNode[] parameters) =>
            BindDescriptor(metadata, SelectFixtureInterfaceSlot(refs, receiver, name, parameters));
        var nestedPair = Clr(typeof(INestedPair));
        foreach (var argument in new[] { direct, required })
            if (Resolve(false, nestedPair, "Put", argument).Owner.Value is not TypeNode.Fqn { Args: [var exact] }
                || exact != Linked(argument))
                throw new InvalidOperationException("Nested generic TypeDefs with different declaring arities selected the same slot");
        var nullable = new TypeNode.Nullable(new TypeNode.Tv("type", 0));
        var nestedArray = new TypeNode.Array(nullable);
        var nullableOwner = Clr(typeof(IMetadataSlot<>), [nestedArray]);
        var nullableSlot = new BirMethodImpl { Owner = nullableOwner, Member = "Put", Arity = 0,
            Params = new TypeNode[] { nestedArray }, Ret = MemberRefNode.Void,
            SelectedReferenceMethod = refs.ResolveSelectedType(nullableOwner)!.GetMethod("Put")! };
        if (BindDescriptor(false, nullableSlot).Owner.Value
            is not TypeNode.Fqn { Args: [var array] } || array != nestedArray)
            throw new InvalidOperationException("Final MethodImpl slot re-lowered a physical nullable owner argument");
        foreach (var metadata in new[] { false, true })
        {
            var hidingOwner = Clr(typeof(IHideInt));
            var closed = Clr(typeof(IHideArray<>), [text]);
            if (Resolve(metadata, Clr(typeof(IDiamond<>), [text]), "Ping").Owner.Value != Linked(closed))
                throw new InvalidOperationException("Diamond paths did not converge on the same constructed ancestor");
            if (Resolve(metadata, hidingOwner, "Ping").Owner.Value != Linked(hidingOwner))
                throw new InvalidOperationException("A redeclaration did not hide its own constructed ancestor");
            try {
                Resolve(metadata, Clr(typeof(IShadow)), "Ping");
                throw new InvalidOperationException("A redeclaration hid an unrelated construction of its ancestor");
            } catch (InvalidOperationException error) when (error.Message.Contains("resolves to 2 declarations")) { }
            var selectedOwner = Resolve(metadata, owner, "Put", text).Owner.Value;
            if (selectedOwner is not TypeNode.Fqn { Args: [var selected] } || selected != text
                || metadata && selectedOwner != Linked(Clr(typeof(IMetadataSlot<>), [text])))
                throw new InvalidOperationException("MethodImpl did not select the constructed string declaration");
            try { Resolve(metadata, owner, "Ping"); }
            catch (InvalidOperationException error) when (error.Message.Contains("resolves to 2 declarations")) { continue; }
            throw new InvalidOperationException("Distinct constructed slots collapsed to one MethodDef");
        }
    }

    // Exercise the real initial selector separately, then pass only its
    // exact declaring application and MethodDef to the final binder.
    static BirMethodImpl SelectFixtureInterfaceSlot(ReferenceMetadataIndex refs, TypeNode.Fqn receiver,
        string member, TypeNode[] parameters)
    {
        var method = ResolveAliasedInterfaceMethodByShape(null, refs, receiver, member, 0, parameters, null,
            out var owner, out var name, out var signature, out var result, wantedReturn: MemberRefNode.Void)
            ?? throw new InvalidOperationException($"Fixture '{receiver.Name}.{member}' has no selected slot");
        return new BirMethodImpl { Owner = owner, Member = name, Arity = 0,
            Params = signature, Ret = result, SelectedReferenceMethod = method };
    }

    static void TypedInterfaceConstraintSelfTest()
    {
        var generic = typeof(ClrMemberResolution).GetMethod(nameof(TypedInterfaceConstraintProbe), BindingFlags.Static | BindingFlags.NonPublic)
            .GetGenericArguments().Single();
        var scan = ReferenceMetadataReader.ScanScope.Defining(typeof(object).Assembly);
        var reflected = ReferenceMetadataReader.GenericParamSourceDeclaration(generic, scan);
        var nativeBound = ReferenceMetadataReader.GenericParamDeclaration(generic, native: true, scan).Constraints.Value.Single();
        if (nativeBound is not TypeNode.Fqn { Name: "System.IComparable`1", Args: [TypeNode.Tv { Scope: "method", I: 0 }] })
            throw new InvalidOperationException("Native interface constraint lost the reflected TypeDef or method argument");
        var descriptor = new BirTypeParameter { Name = "DifferentSourceName",
            // A descriptor names the constraint's exact TypeDef with its assembly, as kotc does.
            Constraints = new TypeNode[] { new TypeNode.Fqn("System.IComparable`1", new TypeNode[] { new TypeNode.Tv("method", 0) }) {
                Assembly = typeof(object).Assembly.GetName().Name } },
            SpecialConstraints = new[] { "class", "new" } };
        var reflectedShape = KotlinOverrideSlotBridge.MethodTypeParameterShapeKey(new[] { reflected }, Array.Empty<TypeNode>());
        if (reflectedShape != KotlinOverrideSlotBridge.MethodTypeParameterShapeKey(new[] { descriptor }, Array.Empty<TypeNode>())
            || reflected.Variance.IsPresent
            || !reflected.SpecialConstraints.Value.SequenceEqual(new[] { "class", "new" }))
            throw new InvalidOperationException("Typed reflected interface constraints lost class/new or recursive method-frame facts");
        descriptor.SpecialConstraints = new[] { "class" };
        if (reflectedShape == KotlinOverrideSlotBridge.MethodTypeParameterShapeKey(new[] { descriptor }, Array.Empty<TypeNode>()))
            throw new InvalidOperationException("Interface constraint selection ignored a reflected new() obligation");
        if (!reflected.Name.HasValue || !reflected.Constraints.HasValue || !reflected.SpecialConstraints.HasValue
            || reflected.Constraints.Value.Single() != descriptor.Constraints.Value.Single())
            throw new InvalidOperationException("Reflected constraint metadata changed its bound or optional-field presence");
    }
}
