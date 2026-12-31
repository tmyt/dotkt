using System.Reflection;
using System.Reflection.Emit;

if (args is ["--reorder-attribute-types", var propertySlotsImage, var propertySlotsReferences])
{
    WritePropertySlots(propertySlotsImage, propertySlotsReferences, reverseAttributeTypes: true);
    return;
}

if (args is ["--scoped-indexers", var directory, var framework])
{
    using var context = new MetadataLoadContext(new PathAssemblyResolver(
        Directory.EnumerateFiles(framework, "*.dll")), "System.Runtime");
    var core = context.CoreAssembly!;
    var integer = core.GetType("System.Int32", throwOnError: true)!;
    var text = core.GetType("System.String", throwOnError: true)!;
    var unit = core.GetType("System.Void", throwOnError: true)!;
    var defaultMember = core.GetType("System.Reflection.DefaultMemberAttribute", throwOnError: true)!
        .GetConstructor([text])!;
    WriteIndexer("SelectedIndexers", "Selected");
    WriteIndexer("NamesakeIndexers", "Decoy");
    return;

    void WriteIndexer(string assemblyName, string propertyName)
    {
        var fixture = new PersistedAssemblyBuilder(new AssemblyName(assemblyName), core);
        var indexModule = fixture.DefineDynamicModule(assemblyName);
        var type = indexModule.DefineType("ScopedIndexers.Indexed", TypeAttributes.Public);
        type.DefineDefaultConstructor(MethodAttributes.Public);
        type.SetCustomAttribute(defaultMember, [1, 0, (byte)propertyName.Length,
            .. System.Text.Encoding.UTF8.GetBytes(propertyName), 0, 0]);
        var property = type.DefineProperty(propertyName, PropertyAttributes.None, integer, [integer]);
        const MethodAttributes slot = MethodAttributes.Public | MethodAttributes.Virtual
            | MethodAttributes.NewSlot | MethodAttributes.SpecialName | MethodAttributes.HideBySig;
        var getter = type.DefineMethod("get_" + propertyName, slot, integer, [integer]);
        getter.DefineParameter(1, ParameterAttributes.None, "index");
        var get = getter.GetILGenerator();
        get.Emit(OpCodes.Ldarg_1);
        get.Emit(OpCodes.Ret);
        property.SetGetMethod(getter);
        var setter = type.DefineMethod("set_" + propertyName, slot, unit, [integer, integer]);
        setter.DefineParameter(1, ParameterAttributes.None, "index");
        setter.DefineParameter(2, ParameterAttributes.None, "value");
        setter.GetILGenerator().Emit(OpCodes.Ret);
        property.SetSetMethod(setter);
        var intermediate = indexModule.DefineType("ScopedIndexers.Middle", TypeAttributes.Public, type.CreateType());
        intermediate.DefineDefaultConstructor(MethodAttributes.Public);
        intermediate.CreateType();
        var face = indexModule.DefineType("ScopedIndexers.IndexedFace",
            TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract);
        face.SetCustomAttribute(defaultMember, [1, 0, 4, (byte)'F', (byte)'a', (byte)'c', (byte)'e', 0, 0]);
        var faceGetter = face.DefineMethod("get_Face", slot | MethodAttributes.Abstract, integer, [integer]);
        faceGetter.DefineParameter(1, ParameterAttributes.None, "index");
        face.DefineProperty("Face", PropertyAttributes.None, integer, [integer]).SetGetMethod(faceGetter);
        face.CreateType();
        fixture.Save(Path.Combine(directory, assemblyName + ".dll"));
    }
}

if (args is ["--closed-kotlin-slots", var contract, var kotlinRuntime, var refPack, var destination])
{
    using var context = new MetadataLoadContext(new PathAssemblyResolver(
        Directory.EnumerateFiles(refPack, "*.dll").Concat([contract, kotlinRuntime])), "System.Runtime");
    var core = context.CoreAssembly!;
    var face = context.LoadFromAssemblyPath(contract).GetType("slotcontract.Bound`1", throwOnError: true)!
        .MakeGenericType(core.GetType("System.String", throwOnError: true)!);
    var fixture = new PersistedAssemblyBuilder(new AssemblyName("ClosedKotlinSlots"), core);
    var explicitType = fixture.DefineDynamicModule("ClosedKotlinSlots")
        .DefineType("slotcontract.foreign.Explicit", TypeAttributes.Public);
    explicitType.DefineDefaultConstructor(MethodAttributes.Public);
    explicitType.AddInterfaceImplementation(face);
    // Bind the actual MethodImpl declarations, including the producer's generated carrier slots.
    var ordinal = 0;
    foreach (var slot in face.GetInterfaces().Prepend(face).SelectMany(owner => owner.GetMethods()))
    {
        var parameters = slot.GetParameters();
        var body = explicitType.DefineMethod("Slot" + ordinal++, MethodAttributes.Private | MethodAttributes.Virtual |
            MethodAttributes.Final | MethodAttributes.HideBySig | MethodAttributes.NewSlot,
            slot.ReturnType, parameters.Select(parameter => parameter.ParameterType).ToArray());
        var bodyIl = body.GetILGenerator();
        bodyIl.Emit(parameters.Length == 0 ? OpCodes.Ldnull : OpCodes.Ldarg_1);
        bodyIl.Emit(OpCodes.Ret);
        explicitType.DefineMethodOverride(body, slot);
    }
    explicitType.CreateType();
    fixture.Save(destination);
    return;
}

var output = Path.GetFullPath(args[0]);
using var transitiveReferences = new MetadataLoadContext(new PathAssemblyResolver(
    Directory.EnumerateFiles(args[2], "*.dll")), "System.Runtime");
var transitiveCore = transitiveReferences.CoreAssembly!;
var transitiveInt = transitiveCore.GetType("System.Int32", throwOnError: true)!;
var transitiveString = transitiveCore.GetType("System.String", throwOnError: true)!;
var transitiveVoid = transitiveCore.GetType("System.Void", throwOnError: true)!;
var transitiveEventHandler = transitiveCore.GetType("System.EventHandler", throwOnError: true)!;
var assembly = new PersistedAssemblyBuilder(new AssemblyName("TransitiveSlotProbe"), transitiveCore);
var module = assembly.DefineDynamicModule("TransitiveSlotProbe");

var publicInterface = module.DefineType(
    "TransitiveSlotProbe.IPublic",
    TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract);
publicInterface.DefineMethod(
    "Read",
    MethodAttributes.Public | MethodAttributes.Abstract | MethodAttributes.Virtual |
        MethodAttributes.NewSlot | MethodAttributes.HideBySig,
    transitiveInt,
    Type.EmptyTypes);
var publicInterfaceType = publicInterface.CreateType();

var hiddenInterface = module.DefineType(
    "TransitiveSlotProbe.IHidden",
    TypeAttributes.NotPublic | TypeAttributes.Interface | TypeAttributes.Abstract);
hiddenInterface.AddInterfaceImplementation(publicInterfaceType);
var hiddenInterfaceType = hiddenInterface.CreateType();

var carrier = module.DefineType(
    "TransitiveSlotProbe.Carrier",
    TypeAttributes.Public | TypeAttributes.Class);
carrier.AddInterfaceImplementation(hiddenInterfaceType);
carrier.DefineDefaultConstructor(MethodAttributes.Public);
var read = carrier.DefineMethod(
    "Read",
    MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.NewSlot |
        MethodAttributes.HideBySig,
    transitiveInt,
    Type.EmptyTypes);
var il = read.GetILGenerator();
il.Emit(OpCodes.Ldc_I4, 97);
il.Emit(OpCodes.Ret);
carrier.CreateType();

var publicGeneric = module.DefineType(
    "TransitiveSlotProbe.IPublicGeneric`1",
    TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract);
var publicGenericParameter = publicGeneric.DefineGenericParameters("T")[0];
publicGeneric.DefineMethod(
    "Echo",
    MethodAttributes.Public | MethodAttributes.Abstract | MethodAttributes.Virtual |
        MethodAttributes.NewSlot | MethodAttributes.HideBySig,
    publicGenericParameter,
    [publicGenericParameter]);
var publicGenericType = publicGeneric.CreateType();

var hiddenGeneric = module.DefineType(
    "TransitiveSlotProbe.IHiddenGeneric`1",
    TypeAttributes.NotPublic | TypeAttributes.Interface | TypeAttributes.Abstract);
var hiddenGenericParameter = hiddenGeneric.DefineGenericParameters("T")[0];
hiddenGeneric.AddInterfaceImplementation(publicGenericType.MakeGenericType(hiddenGenericParameter));
var hiddenGenericType = hiddenGeneric.CreateType();

var genericCarrier = module.DefineType(
    "TransitiveSlotProbe.GenericCarrier",
    TypeAttributes.Public | TypeAttributes.Class);
genericCarrier.AddInterfaceImplementation(hiddenGenericType.MakeGenericType(transitiveString));
genericCarrier.DefineDefaultConstructor(MethodAttributes.Public);
var echo = genericCarrier.DefineMethod(
    "Echo",
    MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.NewSlot |
        MethodAttributes.HideBySig,
    transitiveString,
    [transitiveString]);
var echoIl = echo.GetILGenerator();
echoIl.Emit(OpCodes.Ldarg_1);
echoIl.Emit(OpCodes.Ret);
genericCarrier.CreateType();

var publicExplicit = module.DefineType(
    "TransitiveSlotProbe.IPublicExplicit",
    TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract);
publicExplicit.DefineMethod(
    "ReadExplicit",
    MethodAttributes.Public | MethodAttributes.Abstract | MethodAttributes.Virtual |
        MethodAttributes.NewSlot | MethodAttributes.HideBySig,
    transitiveInt,
    Type.EmptyTypes);
var publicExplicitType = publicExplicit.CreateType();

var hiddenExplicit = module.DefineType(
    "TransitiveSlotProbe.IHiddenExplicit",
    TypeAttributes.NotPublic | TypeAttributes.Interface | TypeAttributes.Abstract);
hiddenExplicit.AddInterfaceImplementation(publicExplicitType);
var hiddenExplicitType = hiddenExplicit.CreateType();

var explicitCarrier = module.DefineType(
    "TransitiveSlotProbe.ExplicitCarrier",
    TypeAttributes.Public | TypeAttributes.Class);
explicitCarrier.AddInterfaceImplementation(hiddenExplicitType);
explicitCarrier.DefineDefaultConstructor(MethodAttributes.Public);
var explicitBody = explicitCarrier.DefineMethod(
    "TransitiveSlotProbe.IPublicExplicit.ReadExplicit",
    MethodAttributes.Private | MethodAttributes.Final | MethodAttributes.Virtual |
        MethodAttributes.NewSlot | MethodAttributes.HideBySig,
    transitiveInt,
    Type.EmptyTypes);
var explicitIl = explicitBody.GetILGenerator();
explicitIl.Emit(OpCodes.Ldc_I4, 98);
explicitIl.Emit(OpCodes.Ret);
explicitCarrier.DefineMethodOverride(explicitBody, publicExplicitType.GetMethod("ReadExplicit")!);
explicitCarrier.CreateType();

var publicDerived = module.DefineType(
    "TransitiveSlotProbe.IPublicDerived",
    TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract);
publicDerived.AddInterfaceImplementation(publicExplicitType);
var publicDerivedType = publicDerived.CreateType();

var publicDerivedCarrier = module.DefineType(
    "TransitiveSlotProbe.PublicDerivedCarrier",
    TypeAttributes.Public | TypeAttributes.Class);
publicDerivedCarrier.AddInterfaceImplementation(publicDerivedType);
publicDerivedCarrier.DefineDefaultConstructor(MethodAttributes.Public);
var publicDerivedBody = publicDerivedCarrier.DefineMethod(
    "TransitiveSlotProbe.IPublicExplicit.ReadExplicit",
    MethodAttributes.Private | MethodAttributes.Final | MethodAttributes.Virtual |
        MethodAttributes.NewSlot | MethodAttributes.HideBySig,
    transitiveInt,
    Type.EmptyTypes);
var publicDerivedIl = publicDerivedBody.GetILGenerator();
publicDerivedIl.Emit(OpCodes.Ldc_I4, 99);
publicDerivedIl.Emit(OpCodes.Ret);
publicDerivedCarrier.DefineMethodOverride(
    publicDerivedBody,
    publicExplicitType.GetMethod("ReadExplicit")!);
publicDerivedCarrier.CreateType();

// CLR event accessors may independently supply a default body or require an implementation.
foreach (var shape in new[] { ("IAllDefaultEvent", false, false), ("IAddAbstractEvent", true, false),
    ("IRemoveAbstractEvent", false, true), ("IAllAbstractEvent", true, true) })
{
    var iface = module.DefineType("TransitiveSlotProbe." + shape.Item1,
        TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract);
    MethodBuilder Accessor(string name, bool isAbstract)
    {
        var flags = MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.NewSlot |
            MethodAttributes.SpecialName | MethodAttributes.HideBySig;
        if (isAbstract) flags |= MethodAttributes.Abstract;
        var method = iface.DefineMethod(name, flags, transitiveVoid, [transitiveEventHandler]);
        if (!isAbstract) method.GetILGenerator().Emit(OpCodes.Ret);
        return method;
    }
    var ev = iface.DefineEvent("Changed", EventAttributes.None, transitiveEventHandler);
    ev.SetAddOnMethod(Accessor("add_Changed", shape.Item2));
    ev.SetRemoveOnMethod(Accessor("remove_Changed", shape.Item3));
    iface.CreateType();
}
assembly.Save(output);
WritePropertySlots(args[1], args[2]);

// This fixture is consumed through the SDK reference universe, not Private.CoreLib.
static void WritePropertySlots(string path, string refPack, bool reverseAttributeTypes = false)
{
    using var context = new MetadataLoadContext(new PathAssemblyResolver(Directory.GetFiles(refPack, "*.dll")), "System.Runtime");
    var asm = new PersistedAssemblyBuilder(new AssemblyName("NativePropertySlots"), context.CoreAssembly);
    var mod = asm.DefineDynamicModule("NativePropertySlots");
    var integer = context.CoreAssembly.GetType("System.Int32", throwOnError: true)!;
    const MethodAttributes slot = MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.NewSlot | MethodAttributes.SpecialName;
    var face = mod.DefineType("PropertySlots.I", TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract);
    var read = face.DefineMethod("ReadValue", slot | MethodAttributes.Abstract, integer, Type.EmptyTypes);
    face.DefineProperty("Value", PropertyAttributes.None, integer, Type.EmptyTypes).SetGetMethod(read);
    var owner = mod.DefineType("PropertySlots.Base", TypeAttributes.Public);
    owner.AddInterfaceImplementation(face.CreateType());
    owner.DefineDefaultConstructor(MethodAttributes.Public);
    var getter = owner.DefineMethod("Value", slot, integer, Type.EmptyTypes);
    var il = getter.GetILGenerator();
    il.Emit(OpCodes.Ldc_I4_1);
    il.Emit(OpCodes.Ret);
    owner.DefineProperty("Value", PropertyAttributes.None, integer, Type.EmptyTypes).SetGetMethod(getter);
    owner.DefineMethodOverride(getter, read);
    owner.CreateType();

    var defaultMember = context.CoreAssembly.GetType("System.Reflection.DefaultMemberAttribute", throwOnError: true)!;
    var text = context.CoreAssembly.GetType("System.String", throwOnError: true)!;
    var voidType = context.CoreAssembly.GetType("System.Void", throwOnError: true)!;

    // A hidden provider supplies only the setter. The public interface still owns a default getter.
    var splitContract = mod.DefineType("PropertySlots.ISplit",
        TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract);
    var split = splitContract.DefineProperty("Split", PropertyAttributes.None, integer, Type.EmptyTypes);
    var readSplit = splitContract.DefineMethod("ReadSplit", slot, integer, Type.EmptyTypes);
    readSplit.GetILGenerator().Emit(OpCodes.Ldc_I4, 42);
    readSplit.GetILGenerator().Emit(OpCodes.Ret);
    split.SetGetMethod(readSplit);
    var writeSplit = splitContract.DefineMethod("WriteSplit", slot | MethodAttributes.Abstract, voidType, [integer]);
    split.SetSetMethod(writeSplit);
    var contractType = splitContract.CreateType();
    var provider = mod.DefineType("PropertySlots.ISetterProvider",
        TypeAttributes.NotPublic | TypeAttributes.Interface | TypeAttributes.Abstract);
    provider.AddInterfaceImplementation(contractType);
    var supply = provider.DefineMethod("Supply", MethodAttributes.Private | MethodAttributes.Virtual |
        MethodAttributes.Final | MethodAttributes.NewSlot, voidType, [integer]);
    supply.GetILGenerator().Emit(OpCodes.Ret);
    provider.DefineMethodOverride(supply, contractType.GetMethod("WriteSplit")!);
    var splitCarrier = mod.DefineType("PropertySlots.SplitCarrier", TypeAttributes.Public);
    splitCarrier.AddInterfaceImplementation(provider.CreateType());
    splitCarrier.DefineDefaultConstructor(MethodAttributes.Public);
    splitCarrier.CreateType();

    // Identical signatures but different virtual slots. C# cannot declare
    // an independent non-final virtual instance method on a struct.
    foreach (var fresh in new[] { true, false })
    {
        var value = mod.DefineType(fresh ? "PropertySlots.Fresh" : "PropertySlots.Reuse",
            TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.SequentialLayout,
            context.CoreAssembly.GetType("System.ValueType", throwOnError: true));
        var method = value.DefineMethod("ToString", MethodAttributes.Public | MethodAttributes.Virtual |
            MethodAttributes.HideBySig | (fresh ? MethodAttributes.NewSlot : 0), text, Type.EmptyTypes);
        var body = method.GetILGenerator();
        body.Emit(OpCodes.Ldstr, fresh ? "fresh" : "reuse");
        body.Emit(OpCodes.Ret);
        var make = value.DefineMethod("Make", MethodAttributes.Public | MethodAttributes.Static, value, Type.EmptyTypes);
        var factory = make.GetILGenerator();
        factory.DeclareLocal(value);
        factory.Emit(OpCodes.Ldloc_0);
        factory.Emit(OpCodes.Ret);
        value.CreateType();
    }

    var indexed = mod.DefineType("PropertySlots.Indexed", TypeAttributes.Public);
    indexed.DefineDefaultConstructor(MethodAttributes.Public);
    var defaultByPosition = defaultMember.GetConstructor([text])!;
    byte[] defaultByPositionBlob = [1, 0, 10, .. "ByPosition"u8, 0, 0];
    indexed.SetCustomAttribute(defaultByPosition, defaultByPositionBlob);
    var lastWrite = indexed.DefineField("LastWrite", integer, FieldAttributes.Public);
    AddIndexers(indexed, twoIndices: true);
    AddIndexers(indexed, twoIndices: false);
    var indexedType = indexed.CreateType();

    // No local DefaultMemberAttribute: the derived owner inherits it, even though a named property occurs first.
    var derived = mod.DefineType("PropertySlots.DerivedIndexed", TypeAttributes.Public, indexedType);
    derived.DefineDefaultConstructor(MethodAttributes.Public);
    AddIndexers(derived, twoIndices: true);
    derived.CreateType();

    var indexedInterface = mod.DefineType("PropertySlots.IIndexed",
        TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract);
    indexedInterface.SetCustomAttribute(defaultByPosition, defaultByPositionBlob);
    var defaultSlot = DeclareIndexer("ByPosition", [integer, integer]);
    var namedSlot = DeclareIndexer("Alternate", [integer]);
    var explicitIndexed = mod.DefineType("PropertySlots.ExplicitIndexed", TypeAttributes.Public);
    explicitIndexed.AddInterfaceImplementation(indexedInterface.CreateType());
    explicitIndexed.DefineDefaultConstructor(MethodAttributes.Public);
    ImplementIndexer(defaultSlot, [integer, integer], 111);
    ImplementIndexer(namedSlot, [integer], 222);
    explicitIndexed.CreateType();

    var attributeBase = context.CoreAssembly.GetType("System.Attribute", throwOnError: true)!;
    var baseConstructor = attributeBase.GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic,
        binder: null, Type.EmptyTypes, modifiers: null)!;
    var marker = mod.DefineType("PropertySlots.ConstructorModifier", TypeAttributes.Public).CreateType();

    // Probe collides with the first two short names, but not the differently
    // cased one. The remaining types never publish a short name.
    string[] names = ["OccupiedAttribute", "AmbiguousAttribute", "occupiedAttribute", "Attribute", "_Attribute",
        "ModifiedConstructorAttributeAttribute", "OrdinaryAttribute", "HiddenAttribute"];
    foreach (var name in reverseAttributeTypes ? names.Reverse() : names)
        mod.DefineType("PropertySlots." + name, name == "HiddenAttribute" ? TypeAttributes.NotPublic : TypeAttributes.Public,
                name == "OrdinaryAttribute" ? null : attributeBase)
            .CreateType();

    var generic = mod.DefineType("PropertySlots.GenericAttribute`1", TypeAttributes.Public, attributeBase);
    generic.DefineGenericParameters("T");
    generic.CreateType();
    var container = mod.DefineType("PropertySlots.AttributeContainer", TypeAttributes.Public);
    container.DefineNestedType("NestedAttribute", TypeAttributes.NestedPublic, attributeBase).CreateType();
    container.CreateType();

    var annotation = mod.DefineType("PropertySlots.ModifiedConstructorAttribute", TypeAttributes.Public, attributeBase);
    // The inaccessible overload has the same underlying blob slot, but not
    // the same signature or parameter name as the one Kotlin was allowed to select.
    AddConstructor(MethodAttributes.Family, "wrong", required: true);
    AddConstructor(MethodAttributes.Public, "value", required: false);
    annotation.CreateType();
    // Neither row order nor an occupied type-based spelling can select a different overload.
    mod.DefineType("Views.ChoiceInt32Attribute", TypeAttributes.Public).CreateType();
    var choice = mod.DefineType("Views.ChoiceAttribute", TypeAttributes.Public, attributeBase);
    foreach (var type in reverseAttributeTypes ? new[] { text, integer } : new[] { integer, text })
    {
        var constructor = choice.DefineConstructor(MethodAttributes.Public, CallingConventions.Standard, [type]);
        constructor.DefineParameter(1, ParameterAttributes.None, "value");
        var body = constructor.GetILGenerator();
        body.Emit(OpCodes.Ldarg_0);
        body.Emit(OpCodes.Call, baseConstructor);
        body.Emit(OpCodes.Ret);
    }
    choice.CreateType();
    asm.Save(path);

    void AddConstructor(MethodAttributes access, string name, bool required)
    {
        var constructor = annotation.DefineConstructor(access, CallingConventions.Standard, [integer],
            required ? [[marker]] : null, required ? null : [[marker]]);
        constructor.DefineParameter(1, ParameterAttributes.None, name);
        var il = constructor.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Call, baseConstructor);
        il.Emit(OpCodes.Ret);
    }

    MethodBuilder DeclareIndexer(string name, Type[] indices)
    {
        var method = indexedInterface.DefineMethod("get_" + name, slot | MethodAttributes.Abstract, integer, indices);
        indexedInterface.DefineProperty(name, PropertyAttributes.None, integer, indices).SetGetMethod(method);
        return method;
    }

    void ImplementIndexer(MethodBuilder declaration, Type[] indices, int value)
    {
        var body = explicitIndexed.DefineMethod("PropertySlots.IIndexed." + declaration.Name,
            MethodAttributes.Private | MethodAttributes.Virtual | MethodAttributes.Final | MethodAttributes.NewSlot,
            integer, indices);
        var il = body.GetILGenerator();
        il.Emit(OpCodes.Ldc_I4, value);
        il.Emit(OpCodes.Ret);
        explicitIndexed.DefineMethodOverride(body, declaration);
    }

    void AddIndexers(TypeBuilder type, bool twoIndices)
    {
        var indices = twoIndices ? new[] { integer, integer } : [integer];
        if (twoIndices)
            AddIndexer("Item", 1000);
        AddIndexer("ByPosition", 0);

        void AddIndexer(string name, int offset)
        {
            var property = type.DefineProperty(name, PropertyAttributes.None, integer, indices);
            var flags = MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.HideBySig | MethodAttributes.Virtual;
            var read = type.DefineMethod("get_" + name, flags, integer, indices);
            var write = type.DefineMethod("set_" + name, flags, voidType, [.. indices, integer]);
            foreach (var accessor in new[] { read, write })
            {
                accessor.DefineParameter(1, ParameterAttributes.None, "first");
                if (twoIndices) accessor.DefineParameter(2, ParameterAttributes.None, "second");
            }
            write.DefineParameter(indices.Length + 1, ParameterAttributes.None, "value");
            var getIl = read.GetILGenerator();
            EmitIndices(getIl, offset);
            getIl.Emit(OpCodes.Ret);
            property.SetGetMethod(read);
            var setIl = write.GetILGenerator();
            setIl.Emit(OpCodes.Ldarg_0);
            EmitIndices(setIl, offset);
            setIl.Emit(OpCodes.Ldc_I4_S, (sbyte)100);
            setIl.Emit(OpCodes.Mul);
            setIl.Emit(twoIndices ? OpCodes.Ldarg_3 : OpCodes.Ldarg_2);
            setIl.Emit(OpCodes.Add);
            setIl.Emit(OpCodes.Stfld, lastWrite);
            setIl.Emit(OpCodes.Ret);
            property.SetSetMethod(write);
        }

        void EmitIndices(ILGenerator il, int offset)
        {
            il.Emit(OpCodes.Ldarg_1);
            if (twoIndices)
            {
                il.Emit(OpCodes.Ldc_I4_S, (sbyte)10);
                il.Emit(OpCodes.Mul);
                il.Emit(OpCodes.Ldarg_2);
                il.Emit(OpCodes.Add);
            }
            il.Emit(OpCodes.Ldc_I4, offset);
            il.Emit(OpCodes.Add);
        }
    }
}

var loaded = Assembly.LoadFile(output);
var loadedInterface = loaded.GetType("TransitiveSlotProbe.IPublic")!;
var loadedCarrier = loaded.GetType("TransitiveSlotProbe.Carrier")!;
var instance = Activator.CreateInstance(loadedCarrier)!;
if (!loadedInterface.IsAssignableFrom(loadedCarrier) ||
    !Equals(97, loadedInterface.GetMethod("Read")!.Invoke(instance, null)))
    throw new InvalidOperationException("generated transitive interface metadata does not satisfy its public slot");
var loadedGenericInterface = loaded.GetType("TransitiveSlotProbe.IPublicGeneric`1")!
    .MakeGenericType(typeof(string));
var loadedGenericCarrier = loaded.GetType("TransitiveSlotProbe.GenericCarrier")!;
var genericInstance = Activator.CreateInstance(loadedGenericCarrier)!;
if (!loadedGenericInterface.IsAssignableFrom(loadedGenericCarrier) ||
    !Equals("ok", loadedGenericInterface.GetMethod("Echo")!.Invoke(genericInstance, ["ok"])))
    throw new InvalidOperationException("generated generic transitive metadata does not satisfy its public slot");
var loadedExplicitInterface = loaded.GetType("TransitiveSlotProbe.IPublicExplicit")!;
var loadedExplicitCarrier = loaded.GetType("TransitiveSlotProbe.ExplicitCarrier")!;
var explicitInstance = Activator.CreateInstance(loadedExplicitCarrier)!;
if (!loadedExplicitInterface.IsAssignableFrom(loadedExplicitCarrier) ||
    !Equals(98, loadedExplicitInterface.GetMethod("ReadExplicit")!.Invoke(explicitInstance, null)))
    throw new InvalidOperationException("generated transitive explicit metadata does not satisfy its public slot");
var loadedPublicDerivedCarrier = loaded.GetType("TransitiveSlotProbe.PublicDerivedCarrier")!;
var publicDerivedInstance = Activator.CreateInstance(loadedPublicDerivedCarrier)!;
if (!loadedExplicitInterface.IsAssignableFrom(loadedPublicDerivedCarrier) ||
    !Equals(99, loadedExplicitInterface.GetMethod("ReadExplicit")!.Invoke(publicDerivedInstance, null)))
    throw new InvalidOperationException("generated public-derived metadata does not satisfy its base slot");

var runtime = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("EventSlotControl"), AssemblyBuilderAccess.Run);
var runtimeModule = runtime.DefineDynamicModule("EventSlotControl");
foreach (var iface in loaded.GetTypes().Where(type => type.Name.EndsWith("Event")))
{
    var methods = iface.GetMethods();
    Type Make(string suffix, bool implement)
    {
        var type = runtimeModule.DefineType(iface.Name + suffix, TypeAttributes.Public | TypeAttributes.Sealed);
        type.AddInterfaceImplementation(iface);
        type.DefineDefaultConstructor(MethodAttributes.Public);
        if (implement)
            foreach (var declaration in methods.Where(method => method.IsAbstract))
            {
                var body = type.DefineMethod(declaration.Name,
                    MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.NewSlot | MethodAttributes.Final |
                    MethodAttributes.HideBySig | MethodAttributes.SpecialName, typeof(void), [typeof(EventHandler)]);
                body.GetILGenerator().Emit(OpCodes.Ret);
                type.DefineMethodOverride(body, declaration);
            }
        return type.CreateType();
    }
    var correct = Activator.CreateInstance(Make("Implemented", true));
    foreach (var method in methods) method.Invoke(correct, [null]);
    var missingRejected = false;
    try { Activator.CreateInstance(Make("Missing", false)); }
    catch (TypeLoadException) { missingRejected = true; }
    if (missingRejected != methods.Any(method => method.IsAbstract))
        throw new InvalidOperationException("generated default/abstract event slots disagree with CLR requirements");
}
