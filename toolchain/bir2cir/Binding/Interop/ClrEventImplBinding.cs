using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// .NET EVENT IMPLEMENT/RAISE binding (§4.2/§4.3 of design-clr-event-model.md) — the Kotlin↔CLR relation for a Kotlin
// class that IMPLEMENTS a CLR interface event (`class ViewModelBase : INotifyPropertyChanged { override val
// PropertyChanged by clrEvent() }`) or DECLARES a new one (`val clicked: ClrEvent<D> by clrEvent()`). Sibling of the
// CONSUME pass ClrEventSubscriptionBinding.
//
// kotc emits a per-event `clrEventBacking{name, handlerType}` directive (the handler as a
// Kotlin function or nominal handler type) in the type's `clrEvents` array, plus three synthesized accessor methods add_/remove_/raise_<E>
// whose bodies are tagged `clrEventAccessor{kind,eventDeclarationId}`. Imported override edges carry the event's selected
// add/remove MethodDefs and its declaring application. This pass reads their exact EventDef and
// resolves the concrete delegate `D` (the selected event's EventHandlerType, or the physical delegate selected from the
// handler fn for a new event) and:
//   * inserts a real backing field `<E>$delegate : D`, or retains the explicit Kotlin policy field;
//   * rewrites each accessor's param signature to `D` (add/remove) / D.Invoke's params (raise) and its tagged body to a
//     `clrEventAccessorImpl` CIR directive carries the selected local FieldDef (ilemit emits the CAS loop / raise);
//   * routes custom-policy accessors through ordinary calls to that policy instead of the field-like directives;
//   * replaces `clrEventBacking` with a type-level `clrEventDecl{name, delegateType:D}` (ilemit emits the `.event` row).
// Imported add/remove override edges become exact CLR MethodImpls here;
// ilemit emits those operands and does not select a slot by name.
// A RAISE (`clrEventRaise`) is bound below to the selected static/instance accessor on its physical declaring type,
// with the §6 guard: raise is legal ONLY for a Kotlin-DECLARED event (one that has a synthesized `raise_<E>`).
static partial class ClrEventImplBinding
{
    sealed record RaiseBinding(string Name, TypeNode[] Signature, string DeclarationId, bool IsStatic);

    // Event accessors adopt their native delegate slot later. Keep Kotlin's complete handler type first,
    // including nominal nullability and covariant Nothing overrides, not only ordinary function shapes.
    public static BirFileDeclaration[] PreserveSourceFacts(IReadOnlyList<BirFileDeclaration> roots)
    {
        static OptionalField<string> Present(OptionalField<string> field) => field.HasValue ? field : OptionalField<string>.Null;
        OptionalField<BirFunctionDeclaration[]> Methods(OptionalField<BirFunctionDeclaration[]> methods,
            IEnumerable<(OptionalField<string> Id, OptionalField<string> Association)> events)
        {
            if (!methods.HasValue) return methods;
            return methods.Value.Select(method => {
                var carrier = method.KotlinPropertyAccessorCarrier;
                if (method.PropertyAccessor.OrDefault() == "get")
                {
                    if (method.FakeOverride.OrDefault() && method.EventProperty.OrDefault())
                        carrier = new EventPropertySourceFacts {
                            Name = Present(method.PropertyName), Kind = "get",
                            Association = Present(method.PropertyAssociation), Inherited = true,
                        };
                    if (method.PropertyAssociation.HasValue)
                        foreach (var declaration in events)
                            if (method.PropertyAssociation.Value == declaration.Association.OrDefault())
                                carrier = new EventPropertySourceFacts {
                                    Name = Present(method.PropertyName), Kind = "get",
                                    Association = Present(declaration.Association),
                                    EventAdderId = EventAccessorIdentity(declaration.Id.Value, "add"),
                                };
                }
                var parameters = method.Params;
                if (method.Body.OrEmpty().FirstOrDefault() is BirClrEventAccessor accessor
                    && accessor.Kind.OrDefault() is "add" or "remove"
                    && parameters.OrDefault() is { Length: 1 } slots && !slots[0].KotlinType.HasValue)
                    parameters = new[] { slots[0] with { KotlinType = slots[0].Type } };
                return method with { EventProperty = default, KotlinPropertyAccessorCarrier = carrier, Params = parameters };
            }).ToArray();
        }
        var none = Array.Empty<(OptionalField<string>, OptionalField<string>)>();
        IBirTypeDeclaration Owner(IBirTypeDeclaration declaration) => declaration switch {
            BirClassDefinition owner => owner with { Methods = Methods(owner.Methods,
                owner.ClrEvents.OrEmpty().Select(value => (value.EventDeclarationId, value.PropertyAssociation))
                    .Concat(owner.ClrEventForwarders.OrEmpty().Select(value => (value.EventDeclarationId, value.PropertyAssociation)))) },
            BirInterfaceDefinition owner => owner with { Methods = Methods(owner.Methods, none) },
            BirEnumDefinition owner => owner with { Methods = Methods(owner.Methods, none) },
            _ => throw new InvalidOperationException("Unaccounted event-source owner: " + declaration.GetType().Name),
        };
        return roots.Select(root => root with { Methods = Methods(root.Methods, none),
            Types = root.Types.HasValue ? root.Types.Value.Select(Owner).ToArray() : root.Types,
        }).ToArray();
    }

    internal static void SelfTestSourceFacts()
    {
        var handler = new TypeNode.Fqn("probe.Handler", new TypeNode[] { new TypeNode.Tv("method", 2) });
        var earlier = new TypeNode.Nullable(handler);
        BirFunctionDeclaration Getter(string name, string association) => new() {
            Name = "read", PropertyName = name, PropertyAccessor = "get", PropertyAssociation = association,
            FakeOverride = true, EventProperty = true,
        };
        BirFunctionDeclaration Accessor(string kind, OptionalField<TypeNode> previous) => new() {
            Name = kind, Body = new IBirStatement[] { new BirClrEventAccessor { Kind = kind, EventDeclarationId = "event-source" } },
            Params = new[] { new BirParameter { Name = "handler", Type = handler, KotlinType = previous } },
        };
        var methods = new[] { Getter("Changed.日本", "decl"), Getter("Forwarded", "forward"),
            Getter("Inherited", "base"), Accessor("add", default), Accessor("remove", earlier), Accessor("raise", default) };
        var owner = new BirClassDefinition { Kind = "class", Name = "probe.Owner", Methods = methods,
            ClrEvents = new[] { new BirClrEventBacking { Name = "Changed", EventDeclarationId = "declared-id", PropertyAssociation = "decl" } },
            ClrEventForwarders = new[] { new BirClrEventForwarder { Name = "Forwarded", EventDeclarationId = "forwarded-id", PropertyAssociation = "forward" } },
        };
        var input = new BirFileDeclaration { Methods = new[] { methods[2] }, Types = new IBirTypeDeclaration[] {
            owner, new BirInterfaceDefinition { Kind = "interface", Methods = new[] { methods[2] } },
            new BirEnumDefinition { Kind = "enum", Methods = new[] { methods[2] } },
        } };
        var result = PreserveSourceFacts(new[] { input }).Single();
        var rewritten = ((BirClassDefinition)result.Types.Value[0]).Methods.Value;
        var declared = rewritten[0].KotlinPropertyAccessorCarrier.Value;
        var forwarded = rewritten[1].KotlinPropertyAccessorCarrier.Value;
        var inherited = rewritten[2].KotlinPropertyAccessorCarrier.Value;
        if (declared.Name.Value != "Changed.日本" || declared.Association.Value != "decl"
            || declared.EventAdderId.Value != EventAccessorIdentity("declared-id", "add") || declared.Inherited.IsPresent
            || forwarded.EventAdderId.Value != EventAccessorIdentity("forwarded-id", "add") || forwarded.Association.Value != "forward"
            || !inherited.Inherited.Value || inherited.EventAdderId.IsPresent
            || rewritten.Any(method => method.EventProperty.IsPresent)
            || rewritten[3].Params.Value[0].KotlinType.Value != handler
            || rewritten[4].Params.Value[0].KotlinType.Value != earlier
            || rewritten[5].Params.Value[0].KotlinType.IsPresent
            || !methods[0].EventProperty.Value || methods[0].KotlinPropertyAccessorCarrier.IsPresent
            || methods[3].Params.Value[0].KotlinType.IsPresent)
            throw new InvalidOperationException("Typed event source capture lost association, source type precedence or input ownership");
        foreach (var method in new[] { result.Methods.Value[0],
            ((BirInterfaceDefinition)result.Types.Value[1]).Methods.Value[0],
            ((BirEnumDefinition)result.Types.Value[2]).Methods.Value[0] })
            if (!method.KotlinPropertyAccessorCarrier.Value.Inherited.Value || method.EventProperty.IsPresent)
                throw new InvalidOperationException("Typed event source capture missed a declaration owner");
        // An explicit selected declaration supersedes inherited bookkeeping.
        var overriding = owner with { ClrEventForwarders = new[] {
            new BirClrEventForwarder { Name = "Selected", EventDeclarationId = "selected-id", PropertyAssociation = "decl" },
        } };
        var selected = ((BirClassDefinition)PreserveSourceFacts(new[] { input with {
            Types = new IBirTypeDeclaration[] { overriding },
        } }).Single().Types.Value[0]).Methods.Value[0].KotlinPropertyAccessorCarrier.Value;
        if (selected.EventAdderId.Value != EventAccessorIdentity("selected-id", "add") || selected.Inherited.IsPresent)
            throw new InvalidOperationException("Typed event source capture changed declaration precedence");
        var nullFacts = new EventPropertySourceFacts { Name = OptionalField<string>.Null,
            Kind = "get", Association = OptionalField<string>.Null, Inherited = true };
        using var stream = new System.IO.MemoryStream();
        using (var writer = new System.Text.Json.Utf8JsonWriter(stream)) nullFacts.WriteJson(writer);
        var reader = new System.Text.Json.Utf8JsonReader(stream.ToArray());
        if (!reader.Read()) throw new InvalidOperationException();
        var roundtrip = BirGraphJson.ReadEventPropertySourceFacts(ref reader);
        if (reader.Read() || !roundtrip.Name.IsNull || !roundtrip.Association.IsNull
            || roundtrip.EventAdderId.IsPresent || !roundtrip.Inherited.Value
            || !JsonNode.DeepEquals(nullFacts.ToDom(), roundtrip.ToDom()))
            throw new InvalidOperationException("Typed event facts changed absent/null metadata at the codec boundary");
        Console.WriteLine("[event source facts] self-test OK (declared/forwarded/inherited association, source frame, first writer, typed leaf codec)");
    }

    internal static TypeNode.Fqn ApplySelectedEventOwner(TypeNode owner, BirNativeEventBinding binding)
    {
        if (owner is not TypeNode.Fqn application)
            throw new InvalidOperationException("bir2cir: projected CLR event has no nominal source owner");
        if (!binding.DeclaringOwner.HasValue) return application;
        return SupertypeGraph.SubstOwnerTvs(binding.DeclaringOwner.Value.Type, application.Args ?? []) as TypeNode.Fqn
            ?? throw new InvalidOperationException("bir2cir: projected CLR event has no nominal declaring application");
    }

    sealed record SelectedEvent(TypeNode.Fqn Declaring, EventInfo Event, MethodInfo Add, MethodInfo Remove, bool IsClassOverride);

    static SelectedEvent[] SelectEventOverrides(BirFunctionDeclaration method, ReferenceMetadataIndex refs)
        => method.Overrides.OrEmpty().Select(edge => {
            var owner = edge.Owner.OrDefault() as TypeNode.Fqn;
            if (edge.NativeEvent.OrDefault() is not { } binding)
            {
                if (owner?.DeclarationAssembly != null || edge.NativeClassEventOverride.OrDefault())
                    throw new InvalidOperationException($"bir2cir: imported event override '{owner?.Name}' has no selected accessors");
                return null;
            }
            var declaring = ApplySelectedEventOwner(owner, binding);
            var (definition, add) = ClrMemberResolution.SelectedEventAccessor(refs, declaring, false, binding.AddKey.Value);
            var (_, remove) = ClrMemberResolution.SelectedEventAccessor(refs, declaring, false, binding.RemoveKey.Value);
            // Read the EventDef owning the chosen MethodDefs, never its spelling.
            var row = definition.GetEvents(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                .Single(value => value.GetAddMethod(true)?.MetadataToken == add.MetadataToken
                    && value.GetRemoveMethod(true)?.MetadataToken == remove.MetadataToken);
            return new SelectedEvent(declaring, row, add, remove, edge.NativeClassEventOverride.OrDefault());
        }).OfType<SelectedEvent>().ToArray();

    static SelectedEvent SelectClassEventOverride(IEnumerable<SelectedEvent> overrides)
    {
        var selected = overrides.SingleOrDefault(slot => slot.IsClassOverride);
        if (selected == null && overrides.Any(slot => !slot.Event.DeclaringType.IsInterface))
            throw new InvalidOperationException("bir2cir: projected class event override has no selected base slot");
        return selected;
    }

    // The selected imported EventDef owns the delegate and raise signature.
    // For a new event, resolve the Kotlin handler shape instead.
    static (TypeNode Delegate, TypeNode[] Parameters) ResolveDelegate(
        string name, SelectedEvent selected, TypeNode handlerType, ReferenceMetadataIndex refs, bool policyArguments = false)
    {
        // Preserve the native declaration's unboxability fact before a reflection Type is projected to a
        // named Kotlin handler signature. Raw pointers are not object-array values, regardless of spelling.
        void CheckPointerArguments(MethodInfo invoke)
        {
            if (!policyArguments || invoke == null) return;
            var parameters = invoke.GetParameters();
            for (var i = 0; i < parameters.Length; i++)
                if (parameters[i].ParameterType.IsPointer || parameters[i].ParameterType.IsFunctionPointer)
                    throw new InvalidOperationException($"bir2cir: custom CLR event '{name}' parameter {i} "
                        + "cannot be represented in the ClrEventPolicy.invoke Any? argument array: native pointer");
        }
        if (selected?.Event.EventHandlerType is { } d)
        {
            var ownerArgs = selected.Declaring.Args ?? [];
            var invoke = d.GetMethod("Invoke");
            CheckPointerArguments(invoke);
            var invokeParams = invoke?.GetParameters()
                .Select(p => SubstituteOwnerTypeVariables(NetTypeToNode(p.ParameterType), ownerArgs)).ToArray()
                               ?? Array.Empty<TypeNode>();
            return (SubstituteOwnerTypeVariables(NetTypeToNode(d), ownerArgs), invokeParams);
        }

        // Nullability belongs to the logical handler contract, already preserved on the accessor metadata.
        // Select the native delegate from its shape, just as for a nullable nominal delegate below.
        var handler = handlerType;
        while (handler is TypeNode.Nullable nullable) handler = nullable.Of;
        while (handler is TypeNode.Oblivious oblivious) handler = oblivious.Of;

        // A NEW event: the overrides closure was empty (no interface slot). Map the handler fn -> Action/Func.
        if (handler is TypeNode.Fn fn)
            return FnToDelegate(fn);

        // A dll2klib-projected nominal delegate is the other natural Kotlin spelling of an event handler. Keep its
        // semantic classifier as the field/accessor type (the ordinary physical type lowering applies ClrExternal),
        // and derive only the raise parameter vector from the exact referenced Invoke declaration here.
        if (handler is TypeNode.Fqn named && refs.IsClrDelegate(named))
        {
            var declaration = ClrMemberResolution.ResolveOwnerType(named, refs);
            var invoke = declaration?.GetMethod("Invoke");
            if (invoke != null)
            {
                CheckPointerArguments(invoke);
                var ownerArgs = named.Args ?? Array.Empty<TypeNode>();
                var invokeParams = invoke.GetParameters()
                    .Select(p => SubstituteOwnerTypeVariables(NetTypeToNode(p.ParameterType), ownerArgs))
                    .ToArray();
                return (BirGraphValue.CopyType(named), invokeParams);
            }
        }

        throw new InvalidOperationException(
            $"bir2cir: cannot resolve the delegate type for event '{name}' — it neither overrides a resolvable .NET interface "
            + "event nor carries an inferable handler function type");
    }

    static TypeNode SubstituteOwnerTypeVariables(TypeNode type, TypeNode[] ownerArgs) =>
        SupertypeGraph.SubstOwnerTvs(type, ownerArgs ?? []);

    static (TypeNode, TypeNode[]) FnToDelegate(TypeNode.Fn fn)
    {
        var physical = BirTypeLowering.PhysicalDelegate(
            BirTypeLowering.DelegateReturnSlot(fn), fn.Params, fn.Recv, fn.Clr);
        return (BirGraphValue.CopyType(BirTypeLowering.DelegateFqnOf(physical)),
            physical.DelegateParams.Select(BirGraphValue.CopyType).ToArray());
    }

    // An MLC Type -> its concrete lowered TypeNode (BCL FullName spelling, generic args recursed, Nullable<T> -> T?). Keeps
    // the delegate's CONCRETE Fqn (a named event delegate like PropertyChangedEventHandler must link by name, not as a `fn`).
    static TypeNode NetTypeToNode(Type t)
    {
        if (t.IsGenericParameter) return new TypeNode.Tv(t.DeclaringMethod != null ? "method" : "type", t.GenericParameterPosition);
        if (t.IsByRef) return new TypeNode.ByRef(NetTypeToNode(t.GetElementType()));
        if (t.IsArray) return new TypeNode.Array(NetTypeToNode(t.GetElementType()));
        if (t.IsGenericType && !t.IsGenericTypeDefinition)
        {
            var def = t.GetGenericTypeDefinition();
            var args = t.GetGenericArguments().Select(NetTypeToNode).ToArray();
            if (def.FullName == "System.Nullable`1") return new TypeNode.Nullable(args[0]);
            return new TypeNode.Fqn(StripArity(Dotted(def.FullName ?? def.Name)), args);
        }
        return new TypeNode.Fqn(StripArity(Dotted(t.FullName ?? t.Name)));
    }

    static string Dotted(string s) => s.Replace('+', '.');
    static string StripArity(string s) { var i = s.IndexOf('`'); return i >= 0 ? s[..i] : s; }

}
