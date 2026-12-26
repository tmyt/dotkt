using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// A native declaration for the direct reflection selector test, not a Kotlin event implementation policy.
abstract class ClrEventImplementationNativeBase<T>
{
    public abstract event Action<T> Changed;
}

static partial class ClrEventImplBinding
{
    internal static void SelfTestTypedImplementations()
    {
        var refs = ReferenceMetadataIndex.Build(new[] {
            typeof(object).Assembly.Location, typeof(System.ComponentModel.INotifyPropertyChanged).Assembly.Location,
            Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location), "System.Runtime.dll"),
            typeof(ClrEventImplementationNativeBase<>).Assembly.Location,
        });
        try
        {
            var text = new TypeNode.Fqn("kotlin.String");
            var variable = new TypeNode.Tv("type", 0);
            var handler = new TypeNode.Fn(false, new TypeNode.Fqn("kotlin.Unit"), new TypeNode[] { variable });
            foreach (var ordinary in new[] { Array.Empty<TypeNode>(), new TypeNode[] { text } })
            {
                var extension = new TypeNode.Fn(false, new TypeNode.Fqn("kotlin.Unit"), ordinary, variable);
                var (delegateType, invokeParameters) = FnToDelegate(extension, refs);
                var expected = new TypeNode[] { variable }.Concat(ordinary).ToArray();
                if (delegateType is not TypeNode.Fqn { Assembly: not null } action || action.Name != $"System.Action`{expected.Length}"
                    || !action.Args.SequenceEqual(expected) || !invokeParameters.SequenceEqual(expected))
                    throw new InvalidOperationException("Event delegate shape omitted or reordered the extension receiver");
                var (resultDelegate, resultParameters) = FnToDelegate(extension with { Ret = text }, refs);
                if (resultDelegate is not TypeNode.Fqn { Assembly: not null } function || function.Name != $"System.Func`{expected.Length + 1}"
                    || !function.Args.SequenceEqual(expected.Append(text)) || !resultParameters.SequenceEqual(expected))
                    throw new InvalidOperationException("Value-returning event delegate shape lost receiver or result type");
            }
            BirFunctionDeclaration Accessor(string kind, TypeNode sourceHandler, string eventId) => new() {
                Name = kind + "_Changed", Params = kind == "raise" ? Array.Empty<BirParameter>()
                    : new[] { new BirParameter { Name = "value", Type = sourceHandler, KotlinType = sourceHandler } },
                Ret = new TypeNode.Fqn("kotlin.Unit"),
                Body = new IBirStatement[] { new BirClrEventAccessor { Kind = kind, EventDeclarationId = eventId } },
                Overrides = Array.Empty<BirOverride>(),
            };
            BirClassDefinition Owner(string name, TypeNode sourceHandler, string modality = "open") => new() {
                Name = name, Kind = "class", TypeParams = new[] { new BirTypeParameter { Name = "T" } },
                ClrEvents = new[] { new BirClrEventBacking { K = "clrEventBacking", Name = "Changed",
                    HandlerType = sourceHandler, Modality = modality, PropertyAssociation = "property",
                    EventDeclarationId = name + "-event" } },
                Methods = new[] { Accessor("add", sourceHandler, name + "-event"), Accessor("remove", sourceHandler, name + "-event"),
                    Accessor("raise", sourceHandler, name + "-event"),
                    new BirFunctionDeclaration { Name = "getChanged", PropertyAssociation = "property", PropertyAccessor = "get", Virtual = true } },
            };
            var sourceBase = Owner("LocalBase", handler);
            sourceBase.ClrEvents.Value[0].Name = "BaseDisplayLabel";
            var baseAdd = sourceBase.Methods.Value[0];
            baseAdd.Params.Value[0].FunctionSignatureType = handler;
            var unrelated = new BirFunctionDeclaration { Name = "add_Changed", Params = new[] { new BirParameter { Type = text } },
                Body = new IBirStatement[] { new BirExpressionStatement { Expr = new BirThis() } } };
            sourceBase.Methods = new[] { unrelated }.Concat(sourceBase.Methods.Value).ToArray();
            var baseFile = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { sourceBase } };
            var localDerived = Owner("LocalDerived", new TypeNode.Fqn("kotlin.Nothing"), "final");
            localDerived.ClrEvents.Value[0].ClassOverrideOwner = new TypeNode.Fqn("LocalBase", new TypeNode[] { text });
            localDerived.ClrEvents.Value[0].ClassOverrideEventDeclarationId = "LocalBase-event";
            var derivedAdd = localDerived.Methods.Value[0];
            var existingParameter = derivedAdd.Params.Value[0];
            var existingField = new BirFieldDeclaration { Name = "existing", Type = text };
            localDerived.Fields = new[] { existingField };
            var nativeDerived = Owner("NativeDerived", handler, "final");
            var nativeBaseType = typeof(ClrEventImplementationNativeBase<>);
            var nativeBaseOwner = new TypeNode.Fqn(nativeBaseType.FullName, new TypeNode[] { variable }) {
                Assembly = nativeBaseType.Assembly.GetName().Name,
            };
            var nativeAdd = nativeDerived.Methods.Value[0];
            nativeAdd.Overrides = new[] { new BirOverride { Owner = nativeBaseOwner, Kind = "event-add",
                Member = "DisplayOnly", Arity = 1, NativeClassEventOverride = true, NativeEvent = Selection(nativeBaseType, "Changed") } };
            var staticOwner = Owner("Static", new TypeNode.Nullable(new TypeNode.Fn(false,
                new TypeNode.Fqn("kotlin.Unit"), Array.Empty<TypeNode>())), "final");
            staticOwner.ClrEvents.Value[0].Static = true;
            foreach (var method in staticOwner.Methods.Value.Take(3)) method.Static = true;
            var interfaceType = typeof(System.ComponentModel.INotifyPropertyChanged);
            var interfaceOwner = new TypeNode.Fqn(interfaceType.FullName) { Assembly = interfaceType.Assembly.GetName().Name };
            var selectedEvent = Selection(interfaceType, "PropertyChanged");
            static BirNativeEventBinding Selection(Type type, string name)
            {
                var @event = type.GetEvent(name);
                using var stream = File.OpenRead(type.Assembly.Location);
                using var image = new PEReader(stream);
                var reader = image.GetMetadataReader();
                string Key(System.Reflection.MethodInfo method) => DotKt.Toolchain.RawSignatureTypeProvider<object>.MethodKey(
                    reader, MetadataTokens.MethodDefinitionHandle(method.MetadataToken & 0xffffff));
                return new BirNativeEventBinding { AddKey = Key(@event.GetAddMethod()), RemoveKey = Key(@event.GetRemoveMethod()) };
            }
            var forwardAdd = Accessor("add", handler, "forwarded-event");
            var forwardRemove = Accessor("remove", handler, "forwarded-event");
            foreach (var method in new[] { forwardAdd, forwardRemove }) {
                method.Name = method.Name.Value.Replace("Changed", "PropertyChanged");
                method.Overrides = new[] { new BirOverride { Owner = interfaceOwner, Member = "DisplayOnly", Arity = 1,
                    Kind = ReferenceEquals(method, forwardAdd) ? "event-add" : "event-remove", NativeEvent = selectedEvent } };
            }
            var receiver = new BirLocal { Binding = new BirLocalBinding(), Sty = interfaceOwner };
            var forwarding = new BirClassDefinition { Name = "Forwarding", Kind = "class",
                ClrEventForwarders = new[] { new BirClrEventForwarder { Name = "PropertyChanged", OwnerType = interfaceOwner,
                    Recv = receiver, NativeEvent = selectedEvent, EventDeclarationId = "forwarded-event" } },
                Methods = new[] { forwardAdd, forwardRemove },
            };
            var owners = new IBirTypeDeclaration[] { localDerived, nativeDerived, staticOwner, forwarding };
            var file = new BirFileDeclaration { Types = owners };
            var locals = new LocalEvents();
            locals.CaptureSource(baseFile);
            locals.CaptureSource(file);
            // Binding a derived event must use the captured recipe even if MemberStrip detached its source add.
            sourceBase.Methods = new[] { unrelated };
            handler.Params[0] = new TypeNode.Fqn("ChangedAfterCapture");
            if (!ReferenceEquals(BindImplementations(file, refs, locals), file)
                || !ReferenceEquals(file.Types.Value, owners)
                || !ReferenceEquals(derivedAdd.Params.Value[0], existingParameter)
                || !ReferenceEquals(localDerived.Fields.Value[0], existingField))
                throw new InvalidOperationException("Typed event binding replaced its owning declarations or existing storage");
            var declaration = localDerived.ClrEvents.Value.Single();
            if (declaration.K.Value != "clrEventDecl"
                || declaration.DelegateType.Value is not TypeNode.Fqn { Name: "System.Action`1", Assembly: not null, Args: [TypeNode.Fqn { Name: "kotlin.String" }] }
                || !derivedAdd.Override.Value || !derivedAdd.Virtual.Value || !derivedAdd.ClrFinal.Value
                || derivedAdd.ClrBaseImpls.Value.Single().LocalOverrideTarget != EventAccessorIdentity("LocalBase-event", "add")
                || derivedAdd.Overrides.IsPresent || !derivedAdd.SpecialName.Value
                || existingParameter.KotlinType.Value is not TypeNode.Fqn { Name: "kotlin.Nothing" }
                || !TypeNodeDataEquality.Equal(existingParameter.FunctionSignatureType.Value,
                    FunctionSignatureIdentity.DeclarationType(new TypeNode.Fn(false,
                        new TypeNode.Fqn("kotlin.Unit"), new TypeNode[] { text })))
                || localDerived.Methods.Value[2].Params.Value.Single().Type.Value != text
                || !localDerived.Methods.Value[2].Virtual.Value
                || !localDerived.Methods.Value[3].ClrFinal.Value
                || declaration.EventRaiseDeclarationId.Value != localDerived.Methods.Value[2].DeclarationId.Value
                || derivedAdd.Body.Value.Single() is not BirEventAccessorBody { Kind.Value: "add" }
                || localDerived.Fields.Value[1] is not { Name.Value: "Changed$delegate", Vis.Value: "private" })
                throw new InvalidOperationException("Typed local event binding lost source recipe, exact slot, modality or raise identity");
            var nativeSlot = nativeAdd.ClrBaseImpls.Value.Single();
            if (nativeSlot.Member.Value != "add_Changed" || nativeSlot.Arity.Value != 0
                || nativeSlot.Owner.Value is not TypeNode.Fqn { Args: [TypeNode.Tv { Scope: "type", I: 0 }] }
                || !nativeAdd.Override.Value || !nativeAdd.ClrFinal.Value
                || nativeAdd.Params.Value[0].FunctionSignatureType.IsPresent
                || !TypeNodeDataEquality.Equal(nativeAdd.Params.Value[0].Type.Value, nativeSlot.Params.Value.Single()))
                throw new InvalidOperationException("Typed native event override lost its open frame or exact native signature");
            if (staticOwner.ClrEvents.Value[0].DelegateType.Value is not TypeNode.Fqn { Name: "System.Action", Assembly: not null, Args: null }
                || !staticOwner.Fields.Value[0].Static.Value || staticOwner.Methods.Value.Take(3).Any(method =>
                    method.Override.Value || method.Virtual.Value || method.ClrFinal.Value
                    || method.Body.Value[0] is not BirEventAccessorBody { Static.Value: true }))
                throw new InvalidOperationException("Typed static nullable handler binding changed delegate shape or static slot flags");
            if (forwarding.ClrEventForwarders.IsPresent || forwarding.Fields.Value.Length != 0
                || forwarding.ClrEvents.Value.Single().EventRaiseDeclarationId.IsPresent
                || forwardAdd.Body.Value.Single() is not BirExpressionStatement { Expr.Value: BirEventAdd add }
                || !add.HandlerExact.Value || add.Static.Value || !forwardAdd.SpecialName.Value
                || ReferenceEquals(add.Recv.Value, receiver)
                || forwardRemove.Body.Value.Single() is not BirExpressionStatement { Expr.Value: BirEventRemove remove }
                || ReferenceEquals(add.Recv.Value, remove.Recv.Value) || !remove.HandlerExact.Value)
                throw new InvalidOperationException("Typed delegated event forwarding lost exact handlers or independent receiver occurrences");
            if (!locals.TryGetSource(new TypeNode.Fqn("LocalBase"), "LocalBase-event", out var recipe)
                || recipe.Add.Params.Value[0].Type.Value is not TypeNode.Fn { Params: [TypeNode.Tv] })
                throw new InvalidOperationException("Typed event binding recaptured a changed or detached source accessor");

            // There is another method with the emitted add name, but it has
            // no EventDef association. Reorder the methods after binding.
            forwarding.Methods = new[] { forwardRemove, forwardAdd, unrelated with { Name = forwardAdd.Name } };
            var copied = RuntimeMethodDefinitions.CloneForNewDefinitions(forwarding);
            RuntimeMethodDefinitions.BindLocalSlots([file, new BirFileDeclaration { Types = new IBirTypeDeclaration[] { copied } }]);
            var forwarded = forwarding.ClrEvents.Value.Single();
            var copiedEvent = copied.ClrEvents.Value.Single();
            if (forwarded.AddSlot != forwardAdd.LocalMethodDefinitionSlot
                || forwarded.RemoveSlot != forwardRemove.LocalMethodDefinitionSlot || forwarded.RaiseSlot.IsPresent
                || declaration.RaiseSlot != localDerived.Methods.Value[2].LocalMethodDefinitionSlot
                || copiedEvent.AddSlot != copied.Methods.Value[1].LocalMethodDefinitionSlot || copiedEvent.AddSlot == forwarded.AddSlot)
                throw new InvalidOperationException("Event metadata did not preserve the selected accessor occurrences");
            LocalFieldDefinitions.BindSlots([file], firstSlot: 12);
            foreach (var owner in new[] { localDerived, nativeDerived, staticOwner })
            {
                var field = owner.Fields.Value.Last();
                if (!field.LocalFieldDefinitionSlot.HasValue || owner.Methods.Value.Take(3).Any(method =>
                    method.Body.Value.Single() is not BirEventAccessorBody body
                    || body.LocalFieldDefinitionSlot != field.LocalFieldDefinitionSlot))
                    throw new InvalidOperationException("Event accessors lost the common selected backing FieldDef");
            }
        }
        finally { refs.Dispose(); }
        Console.WriteLine("[typed event implementations] self-test OK (continuing owners, local/native frames, static/final slots, exact forwarding, pre-strip authority)");
    }
}
