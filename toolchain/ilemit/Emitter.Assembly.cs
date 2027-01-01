// AUTO-SPLIT from Program.cs — part of the `Emitter` partial class (see Program.cs for the overview).
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using DotKt.Bir;
using DotKt.Toolchain;
using DotKt.Cir;

// EmitAssembly passes 1-6 (DefineType/bases/signatures/bodies/.cctor/entry/bake), bridges, and Save.
sealed partial class Emitter
{
    CirMethod _entryPoint;

    public void EmitAssembly(IReadOnlyList<(string OutputName, CirFileDeclaration Model)> inputs, bool library,
        Action<Guid, IReadOnlyList<(object Declaration, int MetadataToken)>> implementationDefinitions = null,
        Action<object, object, int> implementationConstant = null,
        Action<IReadOnlyList<IlEmitDefinitionUse>> implementationUses = null, IlEmitOptions debug = null)
    {
        _implementationConstant = implementationConstant;
        _implementationUses = implementationUses;
        _inputs = inputs;
        var documents = inputs.Select(file => file.Model).ToList();
        var mergedFrom = implementationDefinitions == null && debug?.ImplementationDebugInformation == null ? null
            : new Dictionary<CirFileDeclaration, List<CirFileDeclaration>>(ReferenceEqualityComparer.Instance);
        var files = IlEmit.MergeByFileClass(documents, mergedFrom);
        // A library can contain unrelated main functions. Only a PE startup
        // request consumes the compiler's entry markers.
        if (!library)
            foreach (var method in files.SelectMany(file => file.Methods).Where(method => method.EntryPoint.OrDefault()))
            {
                if (_entryPoint != null) throw new IlEmitCompilationException("multiple entry points for one executable");
                _entryPoint = method;
            }
        // An empty source set has no body/signature operation that can consume a fixed member. Keep empty-library
        // emission independent of the stdlib binding table so deleting the final source can replace the previous
        // assembly with a valid metadata-only shell instead of retaining stale declarations.
        // Fixed references belong to each input document, not the combined facade.
        if (documents.Count != 0) LoadWellKnown(documents);
        // #370: how many references these documents carry, so the parity check below can be held to all of them.
        // #336: PersistedAssemblyBuilder and every external type/member below share one target
        // MetadataLoadContext. The compiler host still supplies Reflection.Emit's implementation, never an emitted
        // identity. Mixing a host Type with this graph is invalid even when its FullName matches a target Type.
        var ab = new PersistedAssemblyBuilder(new AssemblyName(_asmName) { Version = _versions?.Identity }, _target.CoreAssembly);
        if (_referenceAssemblyPath != null)
        {
            // member-lookup-residual: CLR reference image marker, not a Kotlin program operation
            var marker = Bcl("System.Runtime.CompilerServices.ReferenceAssemblyAttribute").GetConstructor(Type.EmptyTypes);
            SetAttribute(ab.SetCustomAttribute, marker, Type.EmptyTypes);
        }
        if (_versions != null)
        {
            foreach (var attribute in _versions.Attributes)
            {
                // member-lookup-residual: project-selected assembly boilerplate, not a Kotlin program operation
                var ctor = Bcl(attribute.TypeName).GetConstructor(new[] { Bcl("System.String") });
                ab.SetCustomAttribute(ctor, attribute.Blob);
            }
        }
        if (_friendAssemblies is { Count: > 0 })
        {
            var parameters = new[] { Bcl("System.String") };
            // member-lookup-residual: evaluated SDK assembly attributes, not Kotlin visibility or a program call.
            var ctor = Bcl(SdkAssemblyOptions.InternalsVisibleToAttributeName).GetConstructor(parameters);
            foreach (var identity in _friendAssemblies)
                SetAttribute(ab.SetCustomAttribute, ctor, parameters, identity);
        }
        // The driver supplies physical JIT policy, independently of symbols or project configuration names.
        // This constructor sets only Default/DisableOptimizations, never Edit and Continue or PDB suppression.
        if (_jitDebugging is bool jitDebugging)
        {
            var parameters = new[] { Bcl("System.Boolean"), Bcl("System.Boolean") };
            // member-lookup-residual: driver-selected physical assembly metadata, not a Kotlin program call
            var constructor = Bcl("System.Diagnostics.DebuggableAttribute").GetConstructor(parameters);
            SetAttribute(ab.SetCustomAttribute, constructor, parameters, jitDebugging, jitDebugging);
        }

        // The project/direct driver owns the target framework fact. Stamp it only when explicitly supplied; deriving
        // it from ilemit's net10 host would make cross-target output lie about its contract.
        if (_targetFrameworkMoniker != null)
        {
            var targetFrameworkCtor = Bcl("System.Runtime.Versioning.TargetFrameworkAttribute")
                // member-lookup-residual: metadata the output format obliges: an attribute the emitter stamps to DESCRIBE the assembly, not a call any program makes
                .GetConstructor(new[] { Bcl("System.String") });
            SetAttribute(ab.SetCustomAttribute, targetFrameworkCtor,
                new[] { Bcl("System.String") }, _targetFrameworkMoniker);
        }
        // Platform-qualified TFMs carry two independent SDK-owned facts. MSBuild supplies the exact strings it would
        // emit as attributes; ilemit preserves them on the final assembly without parsing a TFM name or deriving
        // target capabilities from its host.
        if (_targetPlatform != null)
        {
            var targetPlatformCtor = Bcl("System.Runtime.Versioning.TargetPlatformAttribute")
                // member-lookup-residual: metadata the output format obliges: an attribute the emitter stamps to DESCRIBE the target platform, not a call any program makes
                .GetConstructor(new[] { Bcl("System.String") });
            SetAttribute(ab.SetCustomAttribute, targetPlatformCtor,
                new[] { Bcl("System.String") }, _targetPlatform);
        }
        if (_supportedOsPlatform != null)
        {
            var supportedOsPlatformCtor = Bcl("System.Runtime.Versioning.SupportedOSPlatformAttribute")
                // member-lookup-residual: metadata the output format obliges: an attribute the emitter stamps to DESCRIBE the supported platform floor, not a call any program makes
                .GetConstructor(new[] { Bcl("System.String") });
            SetAttribute(ab.SetCustomAttribute, supportedOsPlatformCtor,
                new[] { Bcl("System.String") }, _supportedOsPlatform);
        }
        // The frontend stdlib KLIB is the authoritative Kotlin declaration surface. Mark both CLR stdlib twins so
        // generic CLR-reference projectors can route them away from dll2klib without guessing from assembly names.
        if (_stdlibAssembly || _assemblyMetadata is { Count: > 0 })
        {
            var parameters = new[] { Bcl("System.String"), Bcl("System.String") };
            // member-lookup-residual: physical assembly metadata selected by the build driver or stdlib emission mode.
            var ctor = Bcl(AssemblyAbiProfile.AttributeName).GetConstructor(parameters);
            void Metadata(string key, string value) => SetAttribute(ab.SetCustomAttribute, ctor, parameters, key, value);
            if (_stdlibAssembly)
            {
                Metadata(AssemblyAbiProfile.OriginKey, AssemblyAbiProfile.OriginValue);
                Metadata(AssemblyAbiProfile.ProfileKey, AssemblyAbiProfile.V1);
                Metadata("DotKt.LibraryKind", "stdlib");
            }
            if (_assemblyMetadata != null)
                foreach (var (key, value) in _assemblyMetadata.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                {
                    if (key is AssemblyAbiProfile.OriginKey or AssemblyAbiProfile.ProfileKey)
                        throw new InvalidOperationException($"Assembly metadata '{key}' is reserved for the compiler");
                    Metadata(key, value);
                }
        }
        _mod = ab.DefineDynamicModule(_asmName);
        // #71 S2: DotKt.Runtime.CompilerServices.* carrier classes are ordinary CIR type declarations. Standard
        // nullable metadata attributes resolve from the target BCL and are never redefined in user assemblies.

        // Pass 1: DefineType for every file-static-class and every user class.
        var pendingTypes = files.SelectMany(file => file.Types).ToList();
        var materializedFileClasses = DeclarationEmission.MaterializedFileClasses(files);
        foreach (var file in files)
        {
            if (materializedFileClasses.Contains(file.FileClass))
                _types[file.FileClass] = new TypeInfo {
                    TB = _mod.DefineType(file.FileClass, TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.Abstract),
                    Def = file, IsFileClass = true,
                };
        }

        // CIR states the enclosing declaration explicitly; a child may precede that declaration in its input file.
        while (pendingTypes.Count > 0)
        {
            var progressed = false;
            foreach (var type in pendingTypes.ToArray())
            {
                if (type.NestedIn.HasValue && !_types.ContainsKey(type.NestedIn.Value)) continue;
                pendingTypes.Remove(type);
                progressed = true;
                var name = type.Name;
                var generated = type.Generated.OrDefault();
                if (_types.ContainsKey(name))
                    throw new InvalidOperationException($"CIR type '{name}' conflicts with a materialized file class");

                if (type.Kind == CirTypeKind.Delegate)
                {
                    var builder = _mod.DefineType(type.TypeDefName.OrDefault(name), TypeAccess(type.Vis.OrDefault("public"), false) | TypeAttributes.Sealed | TypeAttributes.Class,
                        Bcl("System.MulticastDelegate"));
                    if (generated) StampCompilerGenerated(builder);
                    var declaration = new TypeInfo { TB = builder, Def = type, IsDelegate = true };
                    var parameters = type.TypeParams.OrEmpty();
                    if (parameters.Length > 0)
                        declaration.TypeParams.AddRange(builder.DefineGenericParameters(parameters.Select(p => p.Name).ToArray()));
                    _types[name] = declaration;
                    continue;
                }

                var visibility = type.Vis.OrDefault("public");
                TypeInfo parent = null;
                var nested = type.NestedIn.HasValue && _types.TryGetValue(type.NestedIn.Value, out parent);
                var simpleName = nested && name.Contains('.') ? name[(name.LastIndexOf('.') + 1)..] : name;
                if (type.Kind == CirTypeKind.Enum)
                {
                    simpleName = type.TypeDefName.OrDefault(simpleName);
                    // Spell the target ECMA enum shape without host Reflection.Emit enum classification.
                    var builder = nested
                        ? parent.TB.DefineNestedType(simpleName, TypeAccess(visibility, true) | TypeAttributes.Sealed, Bcl("System.Enum"))
                        : _mod.DefineType(name, TypeAccess(visibility, false) | TypeAttributes.Sealed, Bcl("System.Enum"));
                    var declaration = new TypeInfo { TB = builder, Def = type, IsEnum = true };
                    var underlying = type.Underlying.HasValue ? MapType(type.Underlying.Value) : Bcl("System.Int32");
                    builder.DefineField("value__", underlying,
                        FieldAttributes.Public | FieldAttributes.SpecialName | FieldAttributes.RTSpecialName);
                    foreach (var literalEntry in type.Entries.OrEmpty())
                    {
                        var field = builder.DefineField(literalEntry.Name, builder,
                            FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal);
                        field.SetConstant(literalEntry.PhysicalValue.HasValue && literalEntry.Underlying.HasValue
                            ? EnumConstantValue(literalEntry.Underlying.Value, literalEntry.PhysicalValue.Value) : literalEntry.Ordinal.Value);
                        declaration.DeclaredEnumEntries.Add(literalEntry, field);
                    }
                    _types[name] = declaration;
                    continue;
                }

                var isInterface = type.Kind == CirTypeKind.Interface;
                var attributes = TypeAccess(visibility, nested) | (isInterface
                    ? TypeAttributes.Interface | TypeAttributes.Abstract : TypeAttributes.Class);
                if (!isInterface && type.Abstract.OrDefault()) attributes |= TypeAttributes.Abstract;
                if (!isInterface && type.Final.OrDefault()) attributes |= TypeAttributes.Sealed;
                if (type.SpecialName.OrDefault()) attributes |= TypeAttributes.SpecialName;
                if (type.BeforeFieldInit.OrDefault()) attributes |= TypeAttributes.BeforeFieldInit;
                // Only the type's own declarations contribute to the metadata-name suffix, not nested captures.
                var arity = type.TypeParams.OrEmpty().Length;
                var metadataName = type.TypeDefName.OrDefault(arity > 0 ? simpleName + "`" + arity : simpleName);
                var typeBuilder = nested ? parent.TB.DefineNestedType(metadataName, attributes) : _mod.DefineType(metadataName, attributes);
                if (generated) StampCompilerGenerated(typeBuilder);
                var baseType = type.Base.OrDefault() as DotKt.Bir.TypeNode.Fqn;
                if (type.Base.HasValue && baseType == null) throw new FormatException("CIR base must be an fqn Type node");
                var info = new TypeInfo {
                    TB = typeBuilder, Def = type, IsInterface = isInterface, BaseFqn = baseType,
                };
                var names = type.CapturedTypeParams.OrEmpty().Concat(type.TypeParams.OrEmpty()).Select(p => p.Name).ToArray();
                if (names.Length > 0) info.TypeParams.AddRange(typeBuilder.DefineGenericParameters(names));
                _types[name] = info;
            }
            if (!progressed)
                throw new InvalidOperationException("Nested CIR types have missing or cyclic owners: "
                    + string.Join(", ", pendingTypes.Select(type => type.Name + " -> " + type.NestedIn.OrDefault())));
        }

        foreach (var ti in _types.Values)
            _emittedMetadataTypes.Add(ti.TB.FullName, ti);

        // Bake enums up front: their literals are fully defined in pass 1, and baking now gives a real metadata
        // token usable in other types' IL (box/castclass/ldtoken) — an un-baked EnumBuilder token breaks the PE.
        foreach (var ti in _types.Values)
            if (ti.IsEnum) ti.Created = ti.TB.CreateType();

        // Pass 2: set parents and interface implementations (DefineGenericParameters already ran in pass 1, so a
        // generic base/interface that references the type's own params resolves).
        foreach (var ti in _types.Values)
        {
            T($"pass2 parent/iface: {ti.TB?.Name}");
            _curTypeParams = EffectiveTps(ti);
            // Bounds may reference any type (now all defined) and the type's own params (now in _curTypeParams).
            if (ti.IsGeneric && ti.TypeDeclaration is { } genericDeclaration)
            {
                var captured = genericDeclaration.CapturedTypeParams.OrEmpty();
                ApplyConstraints(captured, ti.TypeParams, false);
                ApplyConstraints(genericDeclaration.TypeParams.OrEmpty(), ti.TypeParams, ti.IsInterface || ti.IsDelegate,
                    captured.Length);
            }
            if (ti.BaseFqn is { } selectedBase)
            {
                ti.LocalBase = EmittedMemberOwner(selectedBase);
                if (ti.LocalBase is { } local && (selectedBase.Args?.Length ?? 0) != EffectiveTps(local).Count)
                    throw new InvalidOperationException($"base '{selectedBase.Name}' on '{ti.TB.Name}' disagrees with its selected TypeDef arity");
                var parent = ti.LocalBase is not { } localBase ? MapType(selectedBase)
                    : selectedBase.Args is { Length: > 0 } args
                        ? ConstructedType(localBase.AsType, args.Select(a => RequireGenericArgument(MapType(a), a)).ToArray())
                        : localBase.AsType;
                ti.TB.SetParent(ParentType(parent));
            }
            if (ti.TypeDeclaration is { } implementingDeclaration)
            {
                // One InterfaceImpl row per stated interface, in the stated order. The set is complete as it arrives:
                // every physical face a type owes — including the read-only sibling of a mutable collection face, which
                // bir2cir's ReadOnlyCollectionViewInterfaces states — is already in this array.
                foreach (var i in implementingDeclaration.Interfaces.OrEmpty())
                {
                    if (i is not DotKt.Bir.TypeNode.Fqn iFqn)
                        throw new FormatException("CIR interface must be an fqn Type node");
                    var application = InterfaceOwnerType(iFqn, out var localInterface);
                    ti.TB.AddInterfaceImplementation(application);
                    if (!_interfaceApplications.TryGetValue(ti.TB, out var applications))
                        _interfaceApplications.Add(ti.TB, applications = []);
                    applications.Add(application);
                    if (localInterface != null) (ti.LocalInterfaces ??= new()).Add(localInterface);
                }
            }
        }
        _curTypeParams = null;

        // Pass 3: declare fields, ctors, methods (signatures) so cross-refs resolve.
        foreach (var ti in _types.Values)
        {
            if (ti.IsEnum) continue;   // enums are fully defined (literals) in pass 1
            T($"pass3 signatures: {ti.TB?.Name}");
            _curTypeParams = EffectiveTps(ti);   // so `gp:T` in field/ctor/method signatures resolves
            if (ti.IsDelegate)
            {
                DefineDelegateMembers(ti);
                continue;
            }
            foreach (var field in ti.Def.DeclaredFields)
            {
                if (ti.IsInterface && !field.Static.OrDefault()) continue;
                DeclareField(ti, field, ti.IsFileClass);
            }
            foreach (var method in ti.Def.DeclaredMethods) DeclareMethod(ti, method, ti.IsFileClass);
            DeclareProperties(ti);
            if (!ti.IsFileClass)
            {
                foreach (var declaration in ti.TypeDeclaration.ClrEvents.OrEmpty())
                    DeclareEvent(ti, declaration);
                EnsureCtorsDefined(ti);
            }
        }

        // Resolve all MethodImpl rows after both local declarations and their body frames exist.
        foreach (var ti in _types.Values)
            if (!ti.IsFileClass) WireMethodImpls(ti);
        _curTypeParams = null;

        // Pass 4: emit all bodies (every ctor/method signature already exists). Each body emit is GUARDED (#84 Phase 1):
        // a throw is re-tagged with the declaration being emitted (via CurrentDecl) so one bad method names itself in a
        // clean `ilemit: <Type>.<method>: <message>` line; successful body emission is unaffected by the guard.
        foreach (var ti in _types.Values)
            if (!ti.IsDelegate)
                for (int ci = 0; ci < ti.Ctors.Count; ci++) { T($"pass4 ctor body: {ti.TB?.Name}#{ci}"); var cb = ti.Ctors[ci]; var cd = ti.CtorDefs[ci]; GuardBody(() => EmitCtorBody(ti, cb, cd)); }
        foreach (var ti in _types.Values)
            if (!ti.IsEnum && !ti.IsDelegate)
                foreach (var m in ti.Def.DeclaredMethods)
                {
                    // A CIR extern is deliberately bodyless (currently caller-side UnsafeAccessor). Its signature and
                    // custom attributes were defined above; the CLR supplies the implementation.
                    if (m.Extern.OrDefault()) continue;
                    // Interfaces: the CIR `abstract` fact distinguishes an abstract slot from a default method.
                    // A valid void default implementation may have an empty statement list (`set(value) {}`), so
                    // body presence is not a semantic discriminator. EmitMethodBody will append its required `ret`.
                    if (ti.IsInterface
                        && !m.Static && m.Abstract.Value) continue;
                    T($"pass4 method body: {ti.TB?.Name}.{m.Name}"); GuardBody(() => EmitMethodBody(ti, m));
                }

        // User annotations -> .NET custom attributes, applied on the type and its methods (the ctor builder of the
        // synthesized `: System.Attribute` class already exists). Args are compile-time constants.
        foreach (var ti in _types.Values)
        {
            // User annotations and compiler carriers are ordinary CIR attributes.
            // bir2cir already selected which ones belong to this build.
            if (ti.TB != null)
                StampMemberAttrs(ti.TB.SetCustomAttribute, ti.Def.Attrs);
            if (ti.IsDelegate)
                StampMemberAttrs(ti.Ctors.Single().SetCustomAttribute, ti.TypeDeclaration.Ctors.Value.Single().Attrs);
            // Enum fields are allocated before local attribute type constructors. Stamp their CIR attributes
            // here with the other declaration metadata, after all constructor targets are available.
            if (ti.IsEnum && ti.Def is CirTypeDeclaration enumDeclaration)
                foreach (var literalEntry in enumDeclaration.Entries.OrEmpty())
                    StampMemberAttrs(ti.DeclaredEnumEntries[literalEntry].SetCustomAttribute, literalEntry.Attrs);
                foreach (var m in ti.Def.DeclaredMethods)
                {
                    var mattrs = m.Attrs.OrEmpty();
                    var rattrs = m.RetAttrs.OrEmpty();
                    bool hasA = mattrs.Length > 0;
                    bool hasR = rattrs.Length > 0;
                    if (!hasA && !hasR) continue;
                    var mb = ti.DeclaredMethods[m];
                    if (hasA)
                        StampMemberAttrs(mb.SetCustomAttribute, m.Attrs);
                    // Return-position attrs ride the return parameter (position 0), defined once.
                    if (hasR)
                    {
                        var retPb = mb.DefineParameter(0, ParameterAttributes.None, null);
                        _definedParameters.Add((mb, retPb));
                        StampMemberAttrs(retPb.SetCustomAttribute, m.RetAttrs);
                    }
                }
        }

        // Pass 4b: static-field initializers -> a type initializer (.cctor). A CLR interface may legally have one.
        foreach (var ti in _types.Values)
        {
            // Absent/null initializers both leave the CLR default; only an expression needs a .cctor store.
            var inits = ti.Def.DeclaredFields.Where(f => f.Init.HasValue && f.Static.OrDefault()).ToList();
            if (inits.Count == 0) continue;
            var initializer = ti.TB.DefineTypeInitializer();
            var il = initializer.GetILGenerator();
            if (EmitReferenceStub(il)) continue;
            // A synthesized .cctor is a type method with no method-generic scope. Carry the declaring type's generic
            // parameters and clear whatever method scope pass 4 last visited; otherwise a generic nested singleton
            // initializer can encode `new ...<!!0>` and produce a BadImageFormatException at type initialization.
            _curTypeParams = EffectiveTps(ti);
            _curMethodParams = null;
            BeginMethod(initializer, il, [], isStatic: true);
            _methodRetType = Bcl("System.Void");
            // A field initializer can contain CFG control flow (a `while`/`when` lowered to label/goto), so its labels
            // must be pre-defined just like a method body — otherwise MarkLabel/Br throws "key not in _cfgLabels".
            // Coerce the init value to the field's declared type (box a value-type/enum RHS stored into an
            // `object`/wider reference field) — the SAME shared store coercion the method-body sites use; without
            // it, `val X: Any = SomeEnum.ENTRY` stored the raw ordinal (int) into an object field as a null ref.
            // #84: the type initializer emits USER initializer expressions (which may carry full CFG), so guard each
            // field's emit with a `.cctor(<field>)` breadcrumb — a throw here names the failing field like a body throw.
            _ctxType = ti.TB?.Name;
            foreach (var f in inits)
            {
                // Each CIR initializer has its own local and label namespace.
                _locals.Clear();
                var fname = f.Name;
                _ctxMethod = ".cctor(" + fname + ")";
                _ctxNode = null;
                _ctxPos = PosOf(f.Pos.OrDefault() ?? ti.Def.Pos.OrDefault());
                _ctxDefinition = f;
                var fb = ti.DeclaredFields[f];
                GuardBody(() => { PrescanCfgLabels([f.Init.Value]); EmitStoreCoerced(f.Init.Value, fb.FieldType); MaybeVolatile(fb); EmitField(_il, OpCodes.Stsfld, fb); });
            }
            _il.Emit(OpCodes.Ret);
        }
        _curTypeParams = null;

        // The public startup wrapper always takes string[], even if the Kotlin target takes System.Array.
        MethodBuilder entry = null;
        foreach (var ti in _types.Values)
            if (ti.EntryPointTarget is {} mainMb)
            {
                var wrapperName = "Main";
                for (var suffix = 1; ti.MethodNameCounts.ContainsKey(wrapperName); suffix++)
                    wrapperName = $"Main${suffix}";
                entry = ti.TB.DefineMethod(wrapperName, MethodAttributes.Public | MethodAttributes.Static, Bcl("System.Void"), new[] { Bcl("System.String").MakeArrayType() });
                StampMemberAttrs(entry.SetCustomAttribute, ti.EntryPointAttrs);
                var il = entry.GetILGenerator();
                if (EmitReferenceStub(il)) continue;
                if (_mparams.TryGetValue(mainMb, out var mp) && mp.Length > 0) il.Emit(OpCodes.Ldarg_0);
                EmitMethod(il, OpCodes.Call, mainMb);
                il.Emit(OpCodes.Ret);
            }

        // Pass 6: bake types (base before derived). Enums were already baked up front.
        PrepareMethodImpls();
        foreach (var ti in Ordered()) { if (!ti.IsEnum) { T($"pass6 createType: {ti.TB?.Name}"); ti.TB.CreateType(); } }
        // BCL Func/Action Invoke trampolines used when a TypeSpec contains a composite open type (Func<E[]>).
        if (_delegateInvokeAdapterTB != null && !_delegateInvokeAdapterTB.IsCreated()) _delegateInvokeAdapterTB.CreateType();
        // Safety net: any user type Ordered() somehow missed (so Save won't throw "not supported before the type is
        // created"). Repeat until stable, since creating one may be a prerequisite for another.
        for (bool again = true; again;)
        {
            again = false;
            foreach (var ti in _types.Values)
                if (!ti.IsEnum && ti.TB != null && !ti.TB.IsCreated())
                {
                    T($"pass6 createType (leftover): {ti.TB.Name}");
                    ti.TB.CreateType(); again = true;
                }
        }

        // Assembly attributes are literal CIR descriptions. PersistedAssemblyBuilder captures a local builder's
        // still-unassigned MethodDef token when SetCustomAttribute is called, producing token 0x06000000. Defer
        // those rows until GenerateMetadata assigns the local tokens; external constructors use the ordinary API.
        var localAssemblyAttrs = new List<EncodedAttribute>();
        foreach (var file in files)
                foreach (var attribute in file.AssemblyAttrs.OrEmpty())
                {
                    if (DeferTokenOperands(attribute, null)) continue;
                    var encoded = BuildAttribute(attribute);
                    if (encoded == null) continue;
                    if (encoded.Constructor is ConstructorBuilder) localAssemblyAttrs.Add(encoded);
                    else ab.SetCustomAttribute(encoded.Constructor, encoded.Blob);
                }
        T("save: writing PE");
        Save(ab, entry, localAssemblyAttrs, files.SelectMany(file => file.LinkedResources.OrEmpty()).ToArray(),
            files.SelectMany(file => file.DefinitionReferences.OrEmpty()),
            implementationDefinitions, mergedFrom, debug);
        T("save: done");
    }

    static TypeAttributes TypeAccess(string visibility, bool nested) => nested ? visibility switch
    {
        "private" => TypeAttributes.NestedPrivate,
        "internal" => TypeAttributes.NestedAssembly,
        "protected" => TypeAttributes.NestedFamily,
        "protectedInternal" => TypeAttributes.NestedFamORAssem,
        _ => TypeAttributes.NestedPublic,
    } : visibility == "public" ? TypeAttributes.Public : TypeAttributes.NotPublic;

    // #84 Phase 1: run one body-emit, re-tagging any failure with the declaration being emitted (CurrentDecl). The
    // breadcrumb (_ctxType/_ctxMethod/_ctxNode) is set at the emit's head, so by the time a resolution throw
    // propagates here it names the right method. An already-tagged CirEmitException passes through unchanged.
    void GuardBody(Action emit)
    {
        try { emit(); }
        catch (CirEmitException) { throw; }
        catch (Exception ex) { throw new CirEmitException(CurrentDecl, ex.Message, ex); }
    }

    IEnumerable<TypeInfo> Ordered()
    {
        // Dedup by type IDENTITY, not simple name: two distinct types can share a simple name (a top-level `State`
        // and a nested `X.State`, or same-named types in different files). Keying by name dropped the second from the
        // create order -> it was never CreateType()'d -> Save threw "not supported before the type is created".
        var done = new HashSet<TypeInfo>();
        var result = new List<TypeInfo>();
        void Visit(TypeInfo ti)
        {
            if (!done.Add(ti)) return;
            if (ti.LocalBase is { } b) Visit(b);
            // A generic interface used as a constructed parent/interface must be created before its implementers
            // (PersistedAssemblyBuilder materializes the instantiation at the implementer's CreateType).
            if (ti.LocalInterfaces != null)
                foreach (var inf in ti.LocalInterfaces) Visit(inf);
            // A nested type must be CreateType()'d BEFORE its enclosing type (Reflection.Emit bakes children into the
            // parent). `done` already holds `ti` (added at entry), so a child whose base IS `ti` won't recurse forever.
            var myName = ti.TypeDeclaration?.Name;
            if (myName != null)
                foreach (var child in _types.Values)
                    if (child.TypeDeclaration?.NestedIn.OrDefault() == myName)
                        Visit(child);
            result.Add(ti);
        }
        foreach (var ti in _types.Values) Visit(ti);
        return result;
    }

    // Kotlin visibility -> CLR method/ctor access flag (default public).
    static MethodAttributes AccessOf(OptionalField<string> visibility) =>
        visibility.OrDefault("public") switch
        {
            "private" => MethodAttributes.Private,
            "internal" => MethodAttributes.Assembly,
            "protected" => MethodAttributes.Family,
            "protectedInternal" => MethodAttributes.FamORAssem,
            _ => MethodAttributes.Public,
        };

    void DeclareField(TypeInfo owner, CirField field, bool fileStatic)
    {
        var slot = MapSignatureSlot(field.Type);
        var attributes = field.Vis.OrDefault("public") switch
        {
            "private" => FieldAttributes.Private,
            "internal" => FieldAttributes.Assembly,
            "protected" => FieldAttributes.Family,
            "protectedInternal" => FieldAttributes.FamORAssem,
            _ => FieldAttributes.Public,
        };
        if (fileStatic || field.Static.OrDefault()) attributes |= FieldAttributes.Static;
        if (field.InitOnly.OrDefault()) attributes |= FieldAttributes.InitOnly;
        if (field.Constant.IsPresent) attributes |= FieldAttributes.Static | FieldAttributes.Literal;
        var builder = field.Volatile.OrDefault()
            ? DefineVolatileField(owner.TB, field.Name, slot.Type, attributes, slot.Required, slot.Optional)
            : owner.TB.DefineField(field.Name, slot.Type, slot.Required, slot.Optional, attributes);
        StampMemberAttrs(builder.SetCustomAttribute, field.Attrs);
        if (field.Constant.IsPresent) builder.SetConstant(ConstArgValue(field.Constant.Value));
        owner.DeclaredFields.Add(field, builder);
        if (field.LocalFieldDefinitionSlot.IsPresent
            && (!field.LocalFieldDefinitionSlot.HasValue || field.LocalFieldDefinitionSlot.Value < 0
                || !_localFieldDefinitions.TryAdd(field.LocalFieldDefinitionSlot.Value, new(owner, builder))))
            throw new InvalidOperationException($"ilemit: invalid or duplicate local FieldDef slot on '{owner.TB.Name}.{field.Name}'");
    }

    LocalMethodDefinition RequiredMetadataAccessor(TypeInfo owner, int slot, string role)
    {
        if (!_localMethodDefinitions.TryGetValue(slot, out var selected) || !ReferenceEquals(selected.Owner, owner))
            throw new InvalidOperationException($"ilemit: '{owner.TB.Name}' has no selected {role} accessor at slot {slot}");
        return selected;
    }

    void DeclareEvent(TypeInfo owner, CirEvent declaration)
    {
        var add = RequiredMetadataAccessor(owner, declaration.AddSlot, "event add");
        var remove = RequiredMetadataAccessor(owner, declaration.RemoveSlot, "event remove");
        var raise = declaration.RaiseSlot.HasValue
            ? RequiredMetadataAccessor(owner, declaration.RaiseSlot.Value, "event raise").Builder : null;
        var handler = MapType(declaration.DelegateType);
        bool AcceptsHandler(LocalMethodDefinition accessor) =>
            _mparams[accessor.Builder] is [var parameter] && SlotParamMatches(parameter, handler)
            && accessor.Builder.ReturnType == Bcl("System.Void");
        if (ReferenceEquals(add.Builder, remove.Builder) || add.Builder.IsStatic != remove.Builder.IsStatic
            || !AcceptsHandler(add) || !AcceptsHandler(remove)
            || (raise != null && (ReferenceEquals(raise, add.Builder) || ReferenceEquals(raise, remove.Builder)
                || raise.IsStatic != add.Builder.IsStatic)))
            throw new InvalidOperationException($"ilemit: event '{owner.TB.Name}.{declaration.Name}' has inconsistent accessor signatures");
        var row = owner.TB.DefineEvent(declaration.Name, EventAttributes.None, handler);
        row.SetAddOnMethod(add.Builder);
        row.SetRemoveOnMethod(remove.Builder);
        if (raise != null) row.SetRaiseMethod(raise);
    }

    // Real CLR properties over already-declared accessor methods. Both ordinary types and file facades use the same
    // CIR declaration record; a top-level delegated property's physical storage is `<name>$delegate`.
    void DeclareProperties(TypeInfo ti)
    {
        foreach (var p in ti.Def.DeclaredProperties)
        {
            var gm = p.GetSlot.HasValue ? RequiredMetadataAccessor(ti, p.GetSlot.Value, "property get").Builder : null;
            var sm = p.SetSlot.HasValue ? RequiredMetadataAccessor(ti, p.SetSlot.Value, "property set").Builder : null;
            var accessor = gm ?? sm ?? throw new InvalidOperationException($"ilemit: property '{ti.TB.Name}.{p.Name}' has no selected accessor");
            var propertyType = MapSignatureSlot(p.Type);
            var getter = gm == null ? null : Signature(gm);
            var setter = sm == null ? null : Signature(sm);
            // Context and extension receivers are index parameters. The final
            // setter argument is the property value, not part of that index.
            // Optional modifiers can distinguish erased method signatures without
            // changing the value exposed by the property.
            bool SameValue(DeclaredSignatureSlot left, DeclaredSignatureSlot right) =>
                SlotParamMatches(left.Type, right.Type) && MatchModifiers(left.Required, right.Required);
            if (getter != null && (gm.IsGenericMethod || !SameValue(getter.Return, propertyType))
                || setter != null && (sm.IsGenericMethod || setter.Return.Type != Bcl("System.Void")
                    || setter.Parameters.Length == 0 || !SameValue(setter.Parameters[^1], propertyType))
                || getter != null && setter != null && (gm.IsStatic != sm.IsStatic
                    || getter.Parameters.Length != setter.Parameters.Length - 1
                    || !getter.Parameters.Zip(setter.Parameters, SameValue).All(equal => equal)))
                throw new InvalidOperationException($"ilemit: property '{ti.TB.Name}.{p.Name}' has inconsistent accessor signatures");
            var propertySlots = getter?.Parameters ?? setter.Parameters[..^1];
            // The Property signature must carry the same instance/static convention as its linked accessor.
            // Omitting HASTHIS makes an instance override's signature differ from its inherited Property row.
            var convention = accessor.IsStatic
                ? CallingConventions.Standard
                : CallingConventions.Standard | CallingConventions.HasThis;
            var pb = ti.TB.DefineProperty(
                p.Name,
                PropertyAttributes.None, convention,
                propertyType.Type, propertyType.Required, propertyType.Optional,
                propertySlots.Select(slot => slot.Type).ToArray(),
                propertySlots.Select(slot => slot.Required).ToArray(),
                propertySlots.Select(slot => slot.Optional).ToArray());
            if (gm != null) pb.SetGetMethod(gm);
            if (sm != null) pb.SetSetMethod(sm);
            StampMemberAttrs(pb.SetCustomAttribute, p.Attrs);
        }
    }

    // Method-level generic params, keyed by MethodInfo, so call sites can MakeGenericMethod.
    readonly Dictionary<MethodBuilder, GenericTypeParameterBuilder[]> _methodTypeParams = new();

    // Every generic parameter belonging to an EMITTED METHOD, by identity. `GenericTypeParameterBuilder` reports
    // neither `DeclaringMethod` nor `DeclaringType` — measured, and identically so for a TYPE's parameter — so
    // nothing on the object itself says which scope it is in, and `!!i` vs `!i` is a signature difference. Every
    // method that declares generic parameters records them here, through `RecordMethodTps`.
    readonly HashSet<Type> _emittedMethodTps = new(ReferenceEqualityComparer.Instance);

    void RecordMethodTps(MethodBuilder mb, GenericTypeParameterBuilder[] parameters)
    {
        _methodTypeParams[mb] = parameters;
        foreach (var g in parameters) _emittedMethodTps.Add(g);
    }

    void DeclareMethod(TypeInfo ti, CirMethod m, bool isStatic)
    {
        var name = PhysicalMethodName(m);
        // bir2cir owns physical method allocation (#395). A duplicate CIR signature is therefore malformed input;
        // ilemit must not invent an order-dependent `$dupN` name that declarations and use sites cannot share.
        var dupKey = DefinitionSigKey(name, m);
        if (!ti.MethodSignatures.Add(dupKey))
            throw new InvalidOperationException(
                $"ilemit: duplicate physical method signature {ti.TB?.FullName}.{name}; bir2cir must allocate a unique MethodDef name");
        var interfaceAbstract = false;
        var interfaceSlot = ti.IsInterface && !(isStatic || m.Static);
        if (interfaceSlot)
        {
            if (!m.Abstract.HasValue)
                throw new InvalidOperationException(
                    $"ilemit: interface method '{ti.TB?.FullName}.{name}' has no explicit CIR abstract modality fact");
            interfaceAbstract = m.Abstract.Value;
        }
        var clrInterfaceSlotBridge = ti.IsInterface && m.ClrInterfaceSlotBridge.OrDefault();
        var attrs = AccessOf(m.Vis);
        // A method's own `static` flag (companion methods are static members of a user class).
        isStatic = isStatic || m.Static;
        // Overriding a .NET base virtual (`override val Message`, or a System.Object slot) reuses the base slot.
        // `requiresClrOverride` is the one-to-one CIR instruction to emit a MethodImpl; `clrOverrideRef` is its
        // already-selected operand. Keeping the trigger separate from the operand makes either missing half a
        // malformed document instead of silently changing virtual dispatch.
        var hasClrOverride = m.RequiresClrOverride.OrDefault();
        if (m.ClrOverrideRef.HasValue && !hasClrOverride)
            throw new InvalidOperationException($"ilemit: override '{m.Name}' has a selected reference without requiresClrOverride");
        // The frontend-stated abstract modality decides whether an interface member is a CLR abstract slot. A concrete
        // Kotlin DIM may have an empty Unit body, so body length is not a declaration-semantics oracle.
        // A compiler-authored static interface helper takes no slot, so it must NOT be marked Virtual/NewSlot/Abstract
        // (a static abstract interface method would demand an implementer). Only genuine instance interface members
        // become virtual slots / abstract DIMs.
        // A concrete body can be callable within an interface without being
        // an inheritable slot. Its accessibility does not decide virtuality.
        if (interfaceSlot && (m.Virtual || m.Override || interfaceAbstract || clrInterfaceSlotBridge))
        {
            attrs |= MethodAttributes.Virtual | MethodAttributes.NewSlot;
            if (clrInterfaceSlotBridge)
                attrs |= MethodAttributes.Final | MethodAttributes.HideBySig;
            else if (interfaceAbstract)
                attrs |= MethodAttributes.Abstract;
        }
        else if (isStatic) attrs |= MethodAttributes.Static;
        if (m.Extern.OrDefault())
            attrs |= MethodAttributes.HideBySig;
        // .NET base overrides, System.Object slots included, reuse the base slot (Virtual, no NewSlot).
        else if (hasClrOverride) attrs |= MethodAttributes.Virtual | MethodAttributes.HideBySig;
        else if (m.Override) attrs |= MethodAttributes.Virtual;
        else if (m.Virtual) attrs |= MethodAttributes.Virtual | MethodAttributes.NewSlot;
        // An `abstract fun` (no body) -> a CLR abstract method: Virtual|Abstract, no IL body (subclasses override).
        if (m.Abstract.OrDefault()) attrs |= MethodAttributes.Abstract | MethodAttributes.Virtual;
        if (m.ClrFinal.OrDefault()) attrs |= MethodAttributes.Final;
        // A synthesized event accessor (add_/remove_/raise_<E>, §4.2) is `specialname` (the ECMA-335 event-accessor
        // convention) so the emitted `.event` is a clean reflectable member. bir2cir stamps the flag on the rewritten accessor.
        if (m.SpecialName.OrDefault()) attrs |= MethodAttributes.SpecialName;
        if (m.HideBySig.OrDefault()) attrs |= MethodAttributes.HideBySig;

        // Coroutine bridges and cold entries arrive as ordinary CIR methods.
        // The Kotlin `suspend` modifier itself does not reach CIR.

        MethodBuilder mb;
        Type[] ps;
        var genTps = m.TypeParams.OrEmpty();
        if (genTps.Length > 0)
        {
            // Generic method `fun <T> id(x: T): T`: the signature references the method's own type params, so
            // they must be defined before SetParameters/SetReturnType (staged form, not the one-shot DefineMethod).
            var genNames = genTps.Select(p => p.Name).ToArray();
            mb = ti.TB.DefineMethod(name, attrs);
            var gps = mb.DefineGenericParameters(genNames);
            RecordMethodTps(mb, gps);
            _curMethodParams = gps;
            ApplyConstraints(genTps, gps, false);   // `<T : Comparable<T>>` on the method (variance N/A on methods)
        }
        else
        {
            mb = ti.TB.DefineMethod(name, attrs);
        }
        var parameterSlots = m.Params.Select(p => MapSignatureSlot(p.Type)).ToArray();
        var returnSlot = MapSignatureSlot(m.Ret);
        ps = parameterSlots.Select(slot => slot.Type).ToArray();
        mb.SetSignature(returnSlot.Type, returnSlot.Required, returnSlot.Optional, ps,
            parameterSlots.Select(slot => slot.Required).ToArray(),
            parameterSlots.Select(slot => slot.Optional).ToArray());
        RecordMethodSignature(mb, m, returnSlot, parameterSlots);
        if (genTps.Length > 0) _curMethodParams = null;
        // A kotc-authored lifted method (`newDelegate` target) carries the same structural generated fact as
        // synthesized types. Stamp the standard marker here; dll2klib uses it to keep implementation-only helpers
        // out of the re-imported Kotlin surface. This is a direct CIR flag -> metadata mapping, not name inference.
        if (m.Generated.OrDefault())
            StampCompilerGenerated(mb);
        RecordMethodDefinition(ti, m, mb);
        if (ti.IsFileClass && ReferenceEquals(m, _entryPoint))
        {
            ti.EntryPointTarget = mb;
            ti.EntryPointAttrs = m.EntryPointAttrs;
        }
        ti.MethodNameCounts[name] = ti.MethodNameCounts.TryGetValue(name, out var nameCount) ? nameCount + 1 : 1;
        _mparams[mb] = ps;   // MethodBuilder.GetParameters() throws pre-bake; record param types for call-site boxing
        DefineParamNames(mb, m);
        if (m.Pinvoke.HasValue) ApplyPInvokeDescriptor(mb, m.Pinvoke.Value);
        // Kotlin's `@kotlin.internal.InlineOnly` says "this fn is meant to be inlined, not called as a method". The direct
        // CLR translation is a [MethodImpl(AggressiveInlining)] hint on the emitted method. kotc reads the annotation and
        // emits `mods.inlineOnly`; ilemit stamps the flag. Pure metadata, no behavior change; the JIT ignores the hint for
        // a too-large method. Skip abstract slots (no body to inline). ilemit adds no Kotlin knowledge — it stamps a flag.
        if (m.Mods.OrDefault()?.InlineOnly.OrDefault() == true && (attrs & MethodAttributes.Abstract) == 0)
            mb.SetImplementationFlags(mb.GetMethodImplementationFlags() | MethodImplAttributes.AggressiveInlining);
    }

    void RecordMethodDefinition(TypeInfo owner, CirMethod declaration, MethodBuilder builder)
    {
        owner.DeclaredMethods.Add(declaration, builder);
        if (declaration.LocalMethodDefinitionSlot.HasValue
            && (declaration.LocalMethodDefinitionSlot.Value < 0
                || !_localMethodDefinitions.TryAdd(declaration.LocalMethodDefinitionSlot.Value, new(owner, declaration, builder))))
            throw new InvalidOperationException("ilemit: invalid or duplicate local method definition slot");
    }

    // Define a type's constructors from its CIR (idempotent). Normally runs in pass 3, but BuildAttribute pulls it EARLY when
    // stamping a param/method attribute whose attribute type is emitted in THIS assembly (e.g. the generated
    // `KotlinBodyAttribute(int,string,byte[])` on a defaulted parameter). Pass 3 declares members type-by-type,
    // so an attribute on an earlier type may need a constructor declared by a later type. Defining constructors
    // on demand makes that exact constructor available at its first use. Interfaces/enums/file classes have no CIR ctors.
    void EnsureCtorsDefined(TypeInfo ti)
    {
        if (ti.CtorsDefined) return;
        ti.CtorsDefined = true;
        if (ti.IsInterface || ti.IsEnum || ti.IsFileClass) return;
        var saved = _curTypeParams;
        _curTypeParams = EffectiveTps(ti);   // so a `gp:T` ctor param resolves when pulled early out of pass-3 order
        foreach (var c in ti.Def.DeclaredConstructors)
        {
            var slots = c.Params.Select(p => MapSignatureSlot(p.Type)).ToArray();
            var ps = slots.Select(slot => slot.Type).ToArray();
            var cb = ti.TB.DefineConstructor(AccessOf(c.Vis), CallingConventions.Standard, ps,
                slots.Select(slot => slot.Required).ToArray(), slots.Select(slot => slot.Optional).ToArray());
            RecordConstructorSignature(cb, c, slots);
            ti.Ctors.Add(cb);
            ti.CtorDefs.Add(c);
        }
        // A ctor or its parameter can carry an attribute selecting this very
        // constructor, another one in this type, or one on a mutually annotated type.
        for (var i = 0; i < ti.Ctors.Count; i++)
        {
            var cb = ti.Ctors[i];
            var c = ti.CtorDefs[i];
            DefineParamNames(cb, c);
            StampMemberAttrs(cb.SetCustomAttribute, c.Attrs);
        }
        _curTypeParams = saved;
    }

    // Apply generic constraints (`<T : Comparable<T>>` -> `T : IComparable<T>`) to already-defined params. The
    // constraint context map (type or method params) must be current so a `gp:T` inside a bound resolves.
    void ApplyConstraints(CirTypeParameter[] tps, IReadOnlyList<GenericTypeParameterBuilder> parameters, bool isInterface,
        int offset = 0)
    {
        foreach (var x in tps)
        {
            var gp = parameters[offset++];
            var parameterAttributes = GenericParameterAttributes.None;
            // bir2cir has resolved the physical flags over signatures and inheritance. Emit that CIR fact directly.
            if (isInterface && x.Variance.HasValue)
            {
                var vs = x.Variance.Value;
                var attr = vs == "out" ? GenericParameterAttributes.Covariant
                         : vs == "in" ? GenericParameterAttributes.Contravariant
                         : GenericParameterAttributes.None;
                parameterAttributes |= attr;
            }
            if (x.SpecialConstraints.HasValue)
            {
                foreach (var special in x.SpecialConstraints.Value)
                    parameterAttributes |= special switch
                    {
                        "class" => GenericParameterAttributes.ReferenceTypeConstraint,
                        "struct" => GenericParameterAttributes.NotNullableValueTypeConstraint,
                        "new" => GenericParameterAttributes.DefaultConstructorConstraint,
                        "allowsRefStruct" => GenericParameterAttributes.AllowByRefLike,
                        var value => throw new InvalidDataException(
                            $"unknown generic-parameter special constraint '{value}'"),
                    };
            }
            if (parameterAttributes != GenericParameterAttributes.None)
                gp.SetGenericParameterAttributes(parameterAttributes);
            _parameterFlags[gp] = parameterAttributes;
            StampMemberAttrs(gp.SetCustomAttribute, x.Attrs);
            if (x.Constraints.HasValue)
            {
                var types = x.Constraints.Value.Select(MapType).ToList();
                _parameterBounds[gp] = types.ToArray();
                var baseT = types.FirstOrDefault(t => !t.IsGenericParameter && !IsInterfaceType(t));
                // Reflection.Emit stores additional constraint rows through this API, including type parameters.
                // A parameter constraint is not an interface, but must not disappear behind a nominal base bound.
                var additional = types.Where(t => t != baseT).ToArray();
                if (baseT != null) gp.SetBaseTypeConstraint(baseT);
                if (additional.Length > 0) gp.SetInterfaceConstraints(additional);
            }
        }
    }

    static void RequireLocalTypeArity(DotKt.Bir.TypeNode.Fqn owner, TypeInfo definition, string operation)
    {
        var arity = definition.TypeParams.Count;
        var supplied = owner.Args?.Length ?? 0;
        if (supplied != arity)
            throw new InvalidOperationException(
                $"ilemit: {operation} carries {supplied} type argument(s), but its emitted TypeDef declares {arity}");
    }

    // A structured owner Fqn -> (open name, constructed .NET type or null for a non-generic). An emitted open type
    // (`_types`) is MakeGenericType'd; a referenced generic is arity-suffixed by reflection.
    (string open, Type constructed) ParseOwnerT(DotKt.Bir.TypeNode.Fqn f)
    {
        if (f.Assembly != null && SelfScopedDefinition(f) is { } self)
        {
            RequireLocalTypeArity(f, self, $"owner '{f.Name}'");
            return (self.TypeDeclaration?.Name ?? self.TB.FullName, f.Args is { Length: > 0 } ? MapType(f) : null);
        }
        if (f.DeclarationAssembly != null) return (f.Name, MapType(f));
        // Every caller links a member through its selected local definition slot, so an unscoped owner here is that
        // local declaration's application and must state exactly its arity.
        var local = _types.GetValueOrDefault(f.Name);
        if (local != null) RequireLocalTypeArity(f, local, $"owner '{f.Name}'");
        if (f.Args == null) return (f.Name, null);
        var args = f.Args.Select(a => RequireGenericArgument(MapType(a), a)).ToArray();
        if (local != null) return (f.Name, ConstructedType(local.TB, args));
        return (f.Name, ConstructedType(UnscopedType(f.Name, args.Length), args));
    }

    BlobBuilder WriteManagedResources(MetadataBuilder metadata, CirLinkedResource[] linked, IReadOnlyDictionary<string, int> rows)
    {
        if (linked.Length == 0 && _managedResources is not { Count: > 0 }) return null;
        var data = new BlobBuilder();
        var reserved = new HashSet<string>(StringComparer.Ordinal);
        foreach (var resource in linked)
        {
            if (!reserved.Add(resource.Name))
                throw new InvalidOperationException($"Duplicate compiler resource '{resource.Name}'");
            var bytes = LinkTokens(resource.Bytes, resource.TokenKeys, resource.TokenOffsets, rows);
            var compressed = resource.TryDeflate ? IrMessagePack.TryDeflate(bytes, 0) : null;
            metadata.AddManifestResource(ManifestResourceAttributes.Private,
                metadata.GetOrAddString(resource.Name), default, (uint)data.Count);
            data.WriteInt32(checked((compressed ?? bytes).Length + 1));
            data.WriteByte(compressed == null ? (byte)0 : (byte)1);
            data.WriteBytes(compressed ?? bytes);
            data.Align(8);
        }
        foreach (var resource in _managedResources ?? [])
        {
            if (reserved.Contains(resource.Name))
                throw new InvalidOperationException($"Managed resource name '{resource.Name}' is reserved by the compiler");
            // An embedded ManifestResource points to the length prefix in the CLR resources directory.
            metadata.AddManifestResource(resource.IsPublic ? ManifestResourceAttributes.Public : ManifestResourceAttributes.Private,
                metadata.GetOrAddString(resource.Name), default, (uint)data.Count);
            using var input = File.OpenRead(resource.Path);
            var size = checked((int)input.Length);
            data.WriteInt32(size);
            if (data.TryWriteBytes(input, size) != size) throw new EndOfStreamException(resource.Path);
            data.Align(8);
        }
        return data;
    }

    void Save(PersistedAssemblyBuilder ab, MethodBuilder entry, IReadOnlyList<EncodedAttribute> localAssemblyAttrs,
        CirLinkedResource[] linked, IEnumerable<CirDefinitionReference> references,
        Action<Guid, IReadOnlyList<(object Declaration, int MetadataToken)>> implementationDefinitions,
        Dictionary<CirFileDeclaration, List<CirFileDeclaration>> mergedFrom, IlEmitOptions debug)
    {
        // How much of what these documents carry this build put through the parity check. A measurement, not
        // the gate — the enforcement is at the call sites, which compare before every legacy resolution.
        MetadataBuilder metadata = ab.GenerateMetadata(out BlobBuilder ilStream, out BlobBuilder fieldData);
        WriteExactMethodImpls(metadata);
        var rows = linked.Length != 0 || _linkedAttributes.Count != 0
            ? EmittedRows().ToDictionary(row => row.Key, row => row.Token, StringComparer.Ordinal) : null;
        if (rows != null) WriteLinkedDefinitionReferences(metadata, references, rows);
        WriteLinkedAttributes(metadata, rows);
        foreach (var attribute in localAssemblyAttrs)
            metadata.AddCustomAttribute(MetadataTokens.EntityHandle(0x20000001),
                MetadataTokens.EntityHandle(attribute.Constructor.MetadataToken), metadata.GetOrAddBlob(attribute.Blob));
        var managedResources = WriteManagedResources(metadata, linked, rows);
        var applyOrderedSignatures = PrepareOrderedSignatures(metadata);
        var entryPoint = entry != null && _referenceAssemblyPath == null
            ? MetadataTokens.MethodDefinitionHandle(entry.MetadataToken) : default;
        // Libraries and reference images have no PE startup method.
        var characteristics = Characteristics.ExecutableImage;
        if (entryPoint.IsNil) characteristics |= Characteristics.Dll;
        var peHeader = new PEHeaderBuilder(imageCharacteristics: characteristics);
        var custom = debug?.ImplementationDebugInformation;
        if (custom != null) ReportDefinitionUses();
        var records = custom?.Invoke(ImplementationRows(mergedFrom).ToArray());
        var checksums = debug?.ImplementationSourceChecksums;
        var symbolsId = _portablePdbPath == null ? default
            : _deterministic ? DeterministicSymbolsSeed(checksums, records)
            : BlobContentId.GetTimeBasedProvider()(Array.Empty<Blob>());
        var debugDirectory = _portablePdbPath == null ? null : new DebugDirectoryBuilder();
        debugDirectory?.AddCodeViewEntry(Path.GetFileName(_portablePdbPath), symbolsId, PortablePdbFormatVersion);
        if (_deterministic) debugDirectory?.AddReproducibleEntry();
        var peBuilder = new ManagedPEBuilder(
            peHeader, new MetadataRootBuilder(metadata), ilStream,
            mappedFieldData: fieldData,
            managedResources: managedResources,
            nativeResources: _nativeResources,
            debugDirectoryBuilder: debugDirectory,
            entryPoint: entryPoint,
            deterministicIdProvider: _deterministic ? blobs => DeterministicPeId(blobs, applyOrderedSignatures) : null);
        var blob = new BlobBuilder();
        var imageId = peBuilder.Serialize(blob);
        var implementationMvid = default(Guid);
        Action<FileStream> writeImage;
        if (!_deterministic && _portablePdbPath == null && applyOrderedSignatures == null && implementationDefinitions == null)
        {
            writeImage = blob.WriteContentTo;
        }
        else
        {
            var imageBytes = blob.ToArray();
            applyOrderedSignatures?.Invoke(imageBytes);
            var mvidOffset = _deterministic || implementationDefinitions != null || custom != null ? ModuleVersionIdOffset(imageBytes) : 0;
            if (_deterministic)
            {
                imageId.Guid.TryWriteBytes(imageBytes.AsSpan(mvidOffset, 16));
                if (_portablePdbPath != null)
                {
                    symbolsId = imageId;
                    SetSymbolsId(imageBytes, symbolsId);
                }
            }
            if (_portablePdbPath != null)
                WritePortablePdb(imageBytes, metadata.GetRowCounts(), entryPoint, symbolsId, checksums, records);
            if (implementationDefinitions != null || custom != null)
                implementationMvid = new Guid(imageBytes.AsSpan(mvidOffset, 16));
            writeImage = fs => fs.Write(imageBytes);
        }
        // #52 — write ATOMICALLY (temp + rename): FileMode.Create truncates-then-writes in place, so a concurrent
        // reader (dll2klib/bir2cir loading this same dll) can observe a partial image and fail with a
        // spurious "Format of the executable is invalid" / BadImageFormatException. A same-directory rename is atomic,
        // so a reader always sees either the whole old file or the whole new one — never a torn write.
        var dllPath = _referenceAssemblyPath ?? Path.Combine(_outDir, _asmName + ".dll");
        AtomicFile.Write(dllPath, writeImage);
        if (_stdlibAssembly)
            AtomicFile.Write(dllPath + ".definitions", stream => DefinitionRows.Write(stream, dllPath, EmittedRows()));
        if (custom == null) ReportDefinitionUses();
        debug?.ImplementationModuleId?.Invoke(implementationMvid);
        if (implementationDefinitions != null)
            implementationDefinitions(implementationMvid, ImplementationRows(mergedFrom).ToArray());
        _diagnostic?.Invoke(new(IlEmitDiagnosticKind.Progress,
            _referenceAssemblyPath == null ? $"emitted {_asmName}.dll" : $"emitted reference assembly {dllPath}"));
    }

    // Use only the declaration/builder pairs kept when the rows were defined. The builders
    // have their final tokens after GenerateMetadata; signature fixups do not change rows.
    IEnumerable<(object Declaration, int MetadataToken)> ImplementationRows(
        Dictionary<CirFileDeclaration, List<CirFileDeclaration>> mergedFrom)
    {
        foreach (var type in _types.Values)
        {
            if (type.Def is CirFileDeclaration facade && mergedFrom.TryGetValue(facade, out var originals))
                foreach (var original in originals) yield return (original, type.AsType.MetadataToken);
            else
                yield return (type.Def, type.AsType.MetadataToken);
            foreach (var (field, builder) in type.DeclaredFields)
                yield return (field, builder.MetadataToken);
            foreach (var (entry, builder) in type.DeclaredEnumEntries)
                yield return (entry, builder.MetadataToken);
            foreach (var (method, builder) in type.DeclaredMethods)
                yield return (method, builder.MetadataToken);
            for (int i = 0; i < type.CtorDefs.Count; i++)
                yield return (type.CtorDefs[i], type.Ctors[i].MetadataToken);
        }
    }

    IEnumerable<(int Token, string Key)> EmittedRows()
    {
        foreach (var type in _types.Values)
        {
            if (type.Def.DefinitionKey.OrDefault() is { } classifier)
                yield return (type.AsType.MetadataToken, classifier);
            foreach (var (field, builder) in type.DeclaredFields)
                if (field.DefinitionKey.OrDefault() is { } storage)
                    yield return (builder.MetadataToken, storage);
            foreach (var (method, builder) in type.DeclaredMethods)
                if (method.DefinitionKey.OrDefault() is { } callable)
                    yield return (builder.MetadataToken, callable);
            for (int i = 0; i < type.CtorDefs.Count; i++)
                if (type.CtorDefs[i].DefinitionKey.OrDefault() is { } constructor)
                    yield return (type.Ctors[i].MetadataToken, constructor);
        }
    }
}
