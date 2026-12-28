using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using DotKt.Toolchain;

static partial class ClrMemberResolution
{
    internal static void NativeStorageSourceSelfTest()
    {
        static void Need(bool value, string reason)
        { if (!value) throw new InvalidOperationException("Native storage binding: " + reason); }
        static TypeNode.Fqn Type(string name, params TypeNode[] arguments)
            => new(name, arguments.Length == 0 ? null : arguments);
        static string Key(PEReader pe, MethodInfo method) => DotKt.Toolchain.RawSignatureTypeProvider<object>.MethodKey(
            pe.GetMetadataReader(), MetadataTokens.MethodDefinitionHandle(method.MetadataToken & 0xffffff));
        static void Reject(Action action)
        {
            try { action(); } catch (InvalidOperationException) { return; }
            throw new InvalidOperationException("Native storage binding accepted a missing or ambiguous declaration");
        }
        {
            var references = ReferenceMetadataIndex.Build(new[] { typeof(object).Assembly.Location });
            var localTypes = new HashSet<string>(StringComparer.Ordinal);
            void Resolve(BirGraphValue node) => Apply(node, references, localTypes);
            var text = Type("System.String"); var integer = Type("System.Int32");
            var list = Type("System.Collections.Generic.IReadOnlyList", text);
            var receiver = new BirLocal { Binding = new BirLocalBinding(), Sty = list };
            var read = new BirPropertyGet { Type = list, Name = "Count", Recv = receiver, Ret = integer,
                DeclarationId = "selected-before-physical-storage" };
            Reject(() => Resolve(read));
            SelectProjectedStorage(references, read);
            var selectedCount = read.SelectedStorage.Value;
            Need(!read.MemberRef.HasValue, "Kotlin mapping acted as proof of an exact CLR receiver");
            read.Name = "diagnostic-only";
            Resolve(read);
            Need(read.Type.Value is TypeNode.Fqn { Name: "System.Collections.Generic.IReadOnlyCollection`1", Args: [var argument] } target
                && target.Assembly == read.MemberRef.Value.Assembly.Value
                && argument == text && read.Member.Value == "accessor" && read.Accessor.Value == "get_Count"
                && read.MemberRef.Value.Kind.Value == MemberRefNode.Kinds.PropertyAccessor
                && read.MemberRef.Value.DeclaringType.Value is TypeNode.Fqn { Args: [var referenceArgument] } && referenceArgument == text
                && read.ResolvedMemberReturn.Value == integer && !read.DeclarationId.IsPresent && !read.SelectedStorage.IsPresent
                && ReferenceEquals(read.MemberRef.Value, selectedCount) && ReferenceEquals(read.Recv.Value, receiver) && read.Ret.Value == integer,
                "base-interface owner projection, selected declaration, return stamp or actual receiver changed");

            var listClass = Type("System.Collections.Generic.List", text);
            var capacity = new BirLocal { Binding = new BirLocalBinding(), Sty = integer };
            var setter = new BirPropertySet { Type = listClass, Name = "Capacity", Value = capacity,
                Recv = new BirLocal { Binding = new BirLocalBinding(), Sty = listClass }, DeclarationId = OptionalField<string>.Null };
            Reject(() => Resolve(setter));
            Resolve(Authored(references, setter));
            Need(setter.Accessor.Value == "set_Capacity" && setter.Member.Value == "accessor"
                && setter.MemberRef.Value.ParameterTypes.Value.Single() == integer
                && setter.ResolvedMemberReturn.Value == MemberRefNode.Void
                && setter.ResolvedMemberReturn.Value == setter.MemberRef.Value.ReturnType.Value && !setter.DeclarationId.IsPresent
                && ReferenceEquals(setter.Value.Value, capacity), "property setter physical slot or value ownership changed");

            var now = new BirPropertyGet { Type = Type("System.DateTime"), Name = "Now", Static = true, Dispatch = "authored" };
            Resolve(Authored(references, now));
            Need(now.MemberRef.Value.Name.Value == "get_Now" && now.Dispatch.Value == "authored",
                "static property binding overwrote a dispatch fact the old owner did not write");
            var superMessage = new BirPropertyGet { Type = Type("System.Exception"), Name = "Message", Super = true, Recv = new BirThis() };
            Resolve(Authored(references, superMessage));
            Need(superMessage.Dispatch.Value == "call" && superMessage.MemberRef.Value.Name.Value == "get_Message",
                "lexical super property call lost direct base dispatch");
            var tuple = Type("System.ValueTuple", integer, text);
            var tupleReceiver = new BirLocal { Binding = new BirLocalBinding(), Sty = tuple };
            var directProperty = new BirPropertyGet { Type = tuple, Name = "Item1", Recv = tupleReceiver };
            Authored(references, directProperty);
            using var pe = new PEReader(File.OpenRead(typeof(ValueTuple<,>).Assembly.Location));
            var itemOne = typeof(ValueTuple<,>).GetField("Item1")!;
            var key = RawSignatureTypeProvider<object>.FieldKey(pe.GetMetadataReader(),
                (FieldDefinitionHandle)MetadataTokens.Handle(itemOne.MetadataToken));
            var selectedOwner = ReferenceMetadataIndex.ClrDefinitionType(itemOne.DeclaringType) with { Args = tuple.Args };
            var field = new BirFieldGet { OwnerType = selectedOwner, Name = "Item1", Recv = tupleReceiver, NativeFieldKey = key };
            var fieldValue = new BirLocal { Binding = new BirLocalBinding(), Sty = integer };
            var fieldWrite = new BirFieldSetExpression {
                OwnerType = selectedOwner, Name = "Item1", Recv = tupleReceiver, Value = fieldValue, NativeFieldKey = key,
            };
            var statementWrite = new BirSetField {
                OwnerType = selectedOwner, Name = "Item1", Recv = tupleReceiver, Value = fieldValue, NativeFieldKey = key,
            };
            var directPropertySet = new BirPropertySet { Type = tuple, Name = "Item1", Recv = tupleReceiver, Value = fieldValue };
            Authored(references, directPropertySet);
            foreach (var node in new BirGraphValue[] { directProperty, directPropertySet, field, fieldWrite, statementWrite })
            {
                var instruction = node as IBirStatement ?? new BirExpressionStatement {
                    Expr = OptionalField<IBirExpression>.Of((IBirExpression)node),
                };
                NetInteropBinding.Apply(Document(instruction), references);
                NetInteropBinding.BindProjectedField(node, references, static owner => owner);
                Resolve(node);
            }
            Need(directProperty.Member.Value == "field" && directProperty.MemberRef.Value.ReturnType.Value is TypeNode.Tv { Scope: "type", I: 0 }
                && field.MemberRef.Value.Kind.Value == MemberRefNode.Kinds.Field && !field.Member.IsPresent
                && field.ResolvedMemberReturn.Value is TypeNode.Tv { Scope: "type", I: 0 }
                && fieldWrite.MemberRef.Value.Name.Value == "Item1" && statementWrite.MemberRef.Value.Name.Value == "Item1"
                && ReferenceEquals(fieldWrite.Value.Value, fieldValue) && ReferenceEquals(statementWrite.Value.Value, fieldValue)
                && ReferenceEquals(field.Recv.Value, tupleReceiver), "field spelling, open declaration slots or actual operands changed");

            var address = new BirFieldGet { OwnerType = selectedOwner, Name = "Item2", Recv = tupleReceiver, NativeFieldKey = key };
            var store = new BirFieldSetExpression {
                OwnerType = selectedOwner, Name = "Item2", Recv = tupleReceiver, Value = fieldValue, NativeFieldKey = key,
            };
            static BirFileDeclaration Document(params IBirStatement[] body) => new() {
                FileClass = "Caller", Methods = new[] { new BirFunctionDeclaration { Name = "use", Body = body } },
            };
            var file = Document(new BirExpressionStatement { Expr = new BirByRefOf { Inner = address } },
                new BirExpressionStatement { Expr = store });
            NetInteropBinding.Apply(file, references);
            NetInteropBinding.BindProjectedField(address, references, static owner => owner);
            NetInteropBinding.BindProjectedField(store, references, static owner => owner);
            Need(address.MemberRef.Value.Name.Value == "Item1"
                && address.MemberRef.Value.StructurallyEquals(store.MemberRef.Value)
                && store.MemberRef.Value.ReturnType.Value is TypeNode.Tv { Scope: "type", I: 0 }
                && !address.NativeFieldKey.IsPresent && !store.NativeFieldKey.IsPresent
                && ReferenceEquals(store.Recv.Value, tupleReceiver) && ReferenceEquals(store.Value.Value, fieldValue),
                "projected field address or store was reselected by its display name");

            var getReference = directProperty.MemberRef.Value;
            var setReference = directPropertySet.MemberRef.Value;
            directProperty.Name = directPropertySet.Name = "Item2";
            Resolve(directProperty);
            Resolve(directPropertySet);
            Need(ReferenceEquals(directProperty.MemberRef.Value, getReference)
                && ReferenceEquals(directPropertySet.MemberRef.Value, setReference)
                && directProperty.Member.Value == "field" && directPropertySet.Member.Value == "field"
                && ReferenceEquals(directPropertySet.Value.Value, fieldValue),
                "a surviving descriptor replaced the exact field of a bound CLR property");

            var accessorReference = read.MemberRef.Value;
            var accessorOwner = read.Type.Value;
            var accessorField = new BirFieldGet { OwnerType = accessorOwner, Name = "Count", Recv = receiver,
                MemberRef = accessorReference, Member = read.Member, Accessor = read.Accessor };
            accessorField.Name = "Capacity";
            Resolve(accessorField);
            Need(ReferenceEquals(accessorField.MemberRef.Value, accessorReference)
                && accessorField.Accessor.Value == "get_Count" && accessorField.OwnerType.Value == accessorOwner,
                "a bound backing-storage accessor re-entered the name selector");
            var exactField = field.MemberRef.Value;
            var exact = new BirFieldSetExpression { OwnerType = Type("NotAReferenceType"), Name = "not-looked-up",
                MemberRef = exactField, Value = fieldValue, ResolvedMemberReturn = OptionalField<TypeNode>.Null };
            Resolve(exact);
            Need(ReferenceEquals(exact.MemberRef.Value, exactField) && exact.ResolvedMemberReturn.IsNull
                && ReferenceEquals(exact.Value.Value, fieldValue), "exact selected family field was rebound or restamped");
            var fieldSignature = new TypeNode.Mod(true, Type("System.Runtime.CompilerServices.IsVolatile"), exactField.ReturnType.Value);
            var volatileReference = exactField with { ReturnType = fieldSignature };
            var volatileRead = new BirFieldGet();
            StampSelectedField(volatileRead, selectedOwner, volatileReference);
            Need(ReferenceEquals(volatileRead.MemberRef.Value, volatileReference)
                && volatileRead.MemberRef.Value.ReturnType.Value == fieldSignature
                && volatileRead.ResolvedMemberReturn.Value == exactField.ReturnType.Value,
                "selected field signature modifiers leaked into the type of the value");
            var delegateValue = new BirNewDelegate { Method = "target",
                FuncType = new TypeNode.Fn(false, Type("void"), Array.Empty<TypeNode>(), Clr: "System.Action") };
            var delegateWrite = new BirFieldSetExpression {
                OwnerType = selectedOwner with { Args = new[] { Type("System.Threading.ThreadStart"), integer } },
                Name = "Item1", Value = delegateValue, NativeFieldKey = key };
            NetInteropBinding.BindProjectedField(delegateWrite, references, static owner => owner);
            Resolve(delegateWrite);
            Need(ReferenceEquals(delegateWrite.Value.Value, delegateValue)
                && delegateValue.DotktDelegateSlot.Value is TypeNode.Fqn { Name: "System.Threading.ThreadStart" },
                "generic written delegate slot did not use the actual closed owner frame and actual construction");
            localTypes.Add("System.String");
            var stale = new BirFieldGet { OwnerType = text, Name = "private-local-storage" };
            var localStatic = new BirStaticFieldGet { OwnerType = text, Name = "Empty" };
            Resolve(stale); Resolve(localStatic);
            Need(!stale.MemberRef.IsPresent && !localStatic.FieldRef.IsPresent, "same-emission storage bound a stale reference twin");
            localTypes.Clear();
            var empty = typeof(string).GetField(nameof(string.Empty))!;
            var emptyKey = RawSignatureTypeProvider<object>.FieldKey(pe.GetMetadataReader(),
                (FieldDefinitionHandle)MetadataTokens.Handle(empty.MetadataToken));
            var stringDeclaration = ReferenceMetadataIndex.ClrDefinitionType(typeof(string));
            var staticRead = new BirStaticFieldGet { OwnerType = stringDeclaration, Name = "Empty", NativeFieldKey = emptyKey };
            var staticWrite = new BirStaticFieldSet {
                OwnerType = stringDeclaration, Name = "Empty", Value = fieldValue, NativeFieldKey = emptyKey,
            };
            var nullReference = new BirStaticFieldGet { OwnerType = text, Name = "Empty", FieldRef = OptionalField<BirMemberReference>.Null };
            NetInteropBinding.BindProjectedField(staticRead, references, static owner => owner);
            NetInteropBinding.BindProjectedField(staticWrite, references, static owner => owner);
            foreach (var node in new BirGraphValue[] { staticRead, staticWrite, nullReference }) Resolve(node);
            Need(staticRead.FieldRef.Value.Name.Value == "Empty"
                && ExactDeclaringOwner(staticRead.FieldRef.Value).Name == text.Name
                && staticWrite.FieldRef.Value.Name.Value == "Empty" && ReferenceEquals(staticWrite.Value.Value, fieldValue)
                && nullReference.FieldRef.IsNull, "static storage or explicit-null field identity guard changed");

            var appDomain = Type("System.AppDomain");
            var appDomainDeclaration = appDomain with { Assembly = typeof(AppDomain).Assembly.GetName().Name };
            using var corePe = new PEReader(File.OpenRead(typeof(AppDomain).Assembly.Location));
            var assemblyLoad = typeof(AppDomain).GetEvent(nameof(AppDomain.AssemblyLoad));
            var addKey = Key(corePe, assemblyLoad.GetAddMethod());
            var removeKey = Key(corePe, assemblyLoad.GetRemoveMethod());
            var handler = new BirLocal { Binding = new BirLocalBinding(), Sty = Type("System.AssemblyLoadEventHandler") };
            var add = new BirEventAdd { Type = appDomainDeclaration, Event = "DisplayOnly", Handler = handler, Recv = receiver,
                NativeDeclaringOwner = appDomainDeclaration, NativeMethodKey = addKey };
            var remove = new BirEventRemove { Type = appDomainDeclaration, Event = "DisplayOnly", Handler = handler, Recv = receiver,
                NativeDeclaringOwner = appDomainDeclaration, NativeMethodKey = removeKey };
            Reject(() => Resolve(new BirEventAdd { Type = appDomainDeclaration, Event = "AssemblyLoad" }));
            Reject(() => Resolve(new BirEventRemove { Type = appDomainDeclaration, Event = "AssemblyLoad" }));
            Resolve(add); Resolve(remove);
            Need(add.Accessor.Value == "add_AssemblyLoad" && remove.Accessor.Value == "remove_AssemblyLoad"
                && add.MemberRef.Value.Kind.Value == MemberRefNode.Kinds.EventAccessor
                && add.ResolvedMemberReturn.Value == MemberRefNode.Void && remove.ResolvedMemberReturn.Value == MemberRefNode.Void
                && add.ResolvedMemberReturn.Value == add.MemberRef.Value.ReturnType.Value
                && remove.ResolvedMemberReturn.Value == remove.MemberRef.Value.ReturnType.Value
                && add.Handler.Value is BirCast addCast && ReferenceEquals(addCast.E.Value, handler)
                && remove.Handler.Value is BirCast removeCast && ReferenceEquals(removeCast.E.Value, handler)
                && ReferenceEquals(add.Recv.Value, receiver), "event accessor, foreign void or actual handler MOVE changed");
            localTypes.Add("System.AppDomain");
            var sameName = new BirEventAdd { Type = appDomainDeclaration, Event = "AssemblyLoad", Handler = handler, Recv = receiver,
                NativeDeclaringOwner = appDomainDeclaration, NativeMethodKey = addKey };
            Resolve(sameName);
            Need(sameName.MemberRef.Value.StructurallyEquals(add.MemberRef.Value),
                "a local namesake must not shadow an already scoped event accessor");
            localTypes.Clear();

            // An override names the base slot its producer selected; a bare
            // owner/member/return descriptor is not searched for one.
            var implementation = new BirFunctionDeclaration { Name = "implementationName", PendingOverrideOwner = Type("System.Exception"),
                Params = Array.Empty<BirParameter>() };
            Reject(() => Resolve(implementation));
            Need(!implementation.RequiresClrOverride.IsPresent && !implementation.ClrOverrideRef.IsPresent,
                "a descriptor-only override was bound by searching its owner");
            var message = typeof(Exception).GetProperty(nameof(Exception.Message))!.GetMethod!;
            var keyed = new BirFunctionDeclaration { Name = "implementationName",
                PendingOverrideOwner = ReferenceMetadataIndex.ClrDefinitionType(typeof(Exception)),
                PendingOverrideNativeKey = Key(pe, message), Params = Array.Empty<BirParameter>() };
            var pending = keyed with { };
            var decoy = typeof(ArgumentException).GetProperty(nameof(Exception.Message))!.GetMethod!;
            Need(decoy.DeclaringType != message.DeclaringType && decoy.Name == message.Name && decoy.ReturnType == message.ReturnType,
                "the decoy must present the same accessor name and return");
            DischargePendingNativeOverride(pending, new BirMethodImpl { Member = message.Name, SelectedReferenceMethod = decoy }, references);
            var neighbor = typeof(Exception).GetProperty(nameof(Exception.HelpLink))!.GetMethod!;
            DischargePendingNativeOverride(pending, new BirMethodImpl { Member = message.Name, SelectedReferenceMethod = neighbor }, references);
            DischargePendingNativeOverride(pending, new BirMethodImpl { Member = message.Name }, references);
            Need(pending.PendingOverrideOwner.HasValue && pending.PendingOverrideNativeKey.HasValue,
                "an unrelated MethodDef or an unlinked descriptor discharged a selected base slot");
            DischargePendingNativeOverride(pending, new BirMethodImpl { Member = "display-only", SelectedReferenceMethod = message }, references);
            Need(!pending.PendingOverrideOwner.IsPresent && !pending.PendingOverrideNativeKey.IsPresent,
                "the actually attached MethodDef must discharge its pending slot even after a display-name rewrite");
            Resolve(keyed);
            Need(keyed.RequiresClrOverride.Value && keyed.ClrOverrideRef.Value.Name.Value == "get_Message"
                && keyed.ClrOverrideRef.Value.ReturnType.Value == text && keyed.Name.Value == "implementationName"
                && !keyed.PendingOverrideOwner.IsPresent && !keyed.PendingOverrideNativeKey.IsPresent,
                "a selected base MethodDef must bind without reselecting a method by descriptor");
            var untouched = new BirFunctionDeclaration { PendingOverrideOwner = OptionalField<TypeNode>.Null };
            Resolve(untouched);
            Need(untouched.PendingOverrideOwner.IsNull && !untouched.RequiresClrOverride.IsPresent, "noncandidate override presence changed");
            Reject(() => Resolve(new BirFunctionDeclaration { Name = "get_Message",
                PendingOverrideOwner = Type("System.Exception"), Params = Array.Empty<BirParameter>() }));

            // Real CLR declarations pin the nearest-member/protected/interface
            // policies without a second DOM resolver or fabricated metadata.
            var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.FlattenHierarchy;
            Need(FindPropAccessor(typeof(NativeStorageNearestField), "Slot", false, flags) == null
                && FindFieldMember(typeof(NativeStorageNearestField), "Slot", flags)?.DeclaringType == typeof(NativeStorageNearestField)
                && FindPropAccessor(typeof(NativeStorageNearestProperty), "Slot", false, flags)?.DeclaringType == typeof(NativeStorageNearestProperty)
                && FindPropAccessor(typeof(NativeStorageProtected), "Slot", true, flags)?.IsFamily == true,
                "nearest field/property precedence or protected accessor visibility changed");
            var eventAssembly = typeof(NativeStorageEventChild).Assembly;
            var eventScope = eventAssembly.GetName().Name;
            using var eventPe = new PEReader(File.OpenRead(eventAssembly.Location));
            using var eventRefs = ReferenceMetadataIndex.Build(
                [typeof(object).Assembly.Location, Assembly.Load("System.Runtime").Location, eventAssembly.Location]);
            var superRoot = eventRefs.ScopedTypeNode(typeof(NativeStorageSuperRoot<>), [text]);
            var superStart = eventRefs.ScopedTypeNode(typeof(NativeStorageSuperHiding<,>), [integer, text]);
            var superBody = eventRefs.ScopedTypeNode(typeof(NativeStorageSuperOverride<>), [text]);
            var superRead = new BirPropertyGet { Type = superRoot, Name = "Value", Super = true, Recv = new BirThis() };
            var superWrite = new BirPropertySet { Type = superRoot, Name = "Value", Super = true, Recv = new BirThis(),
                Value = new BirLocal { Binding = new BirLocalBinding(), Sty = text } };
            SelectProjectedStorage(eventRefs, superRead, superStart);
            var rootSetter = eventRefs.ResolveSelectedType(superRoot).GetProperty("Value").GetSetMethod();
            LinkSelectedNativeProperty(eventRefs, superWrite, superRoot, rootSetter, superStart);
            Need(ExactDeclaringOwner(superRead.SelectedStorage.Value) == superBody && superRead.Dispatch.Value == "call"
                && ExactDeclaringOwner(superWrite.MemberRef.Value) == superBody && superWrite.Dispatch.Value == "call",
                "qualified get/set used a same-name NewSlot or lost the selected override's constructed frame");

            // Preserve the selected MethodDef. A projected accessor's old owner
            // arguments do not describe the emitted local/reference base path.
            var rootGetter = typeof(NativeStorageSuperRoot<>).GetProperty("Value").GetMethod;
            BirFunctionDeclaration Pending(MethodInfo accessor) => new() {
                Name = "display-only", PendingOverrideOwner = superRoot with { Args = [integer] },
                PendingOverrideNativeKey = Key(eventPe, accessor), Params = Array.Empty<BirParameter>(),
            };
            var get = Pending(rootGetter);
            var set = Pending(typeof(NativeStorageSuperRoot<>).GetProperty("Value").SetMethod);
            var middle = new BirClassDefinition {
                Name = "NativeOverrideMiddle", Kind = "class", TypeParams = new[] { new BirTypeParameter { Name = "T" } },
                Base = superStart with { Args = [integer, new TypeNode.Tv("type", 0)] },
            };
            var leaf = new BirClassDefinition {
                Name = "NativeOverrideLeaf", Kind = "class", Base = Type(middle.Name.Value, text), Methods = new[] { get, set },
            };
            var offPath = new BirClassDefinition {
                Name = "NativeOverrideNoBase", Kind = "class", Methods = new[] { Pending(rootGetter) },
            };
            var leafFile = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { leaf } };
            var baseFile = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { middle, offPath } };
            var bases = new SupertypeGraph.PhysicalBaseApplications([leafFile, baseFile], eventRefs);
            Apply(leafFile, eventRefs, localTypes, physicalBases: bases);
            Need(ExactDeclaringOwner(get.ClrOverrideRef.Value) == superRoot
                && get.ClrOverrideRef.Value.ReturnType.Value is TypeNode.Tv { Scope: "type", I: 0 }
                && ExactDeclaringOwner(set.ClrOverrideRef.Value) == superRoot
                && set.ClrOverrideRef.Value.ParameterTypes.Value is [TypeNode.Tv { Scope: "type", I: 0 }],
                "pending accessor changed MethodDef or did not use the constructed physical base");
            Reject(() => Apply(offPath, eventRefs, localTypes, physicalBases: bases));

            var ambiguousOwner = Type(nameof(INativeStorageAmbiguousEvents)) with { Assembly = eventScope };
            var selectedInterface = Type(nameof(INativeStorageEventRight)) with { Assembly = eventScope };
            var selectedEvent = typeof(INativeStorageEventRight).GetEvent("Changed").GetAddMethod();
            var ambiguous = new BirEventAdd { Type = ambiguousOwner, Event = "Changed",
                Recv = new BirLocal { Binding = new BirLocalBinding(), Sty = ambiguousOwner }, Handler = handler };
            Reject(() => Apply(ambiguous, eventRefs, localTypes));
            ambiguous.NativeDeclaringOwner = selectedInterface;
            ambiguous.NativeMethodKey = Key(eventPe, selectedEvent);
            Apply(ambiguous, eventRefs, localTypes);
            Need(ambiguous.MemberRef.Value.DeclaringType.Value is TypeNode.Fqn { Name: nameof(INativeStorageEventRight) },
                "an inherited same-name event must use the selected interface declaration");
            var eventOwner = Type(nameof(NativeStorageEventChild)) with { Assembly = eventScope };
            var eventDeclaration = Type(typeof(NativeStorageEventBase<>).Name, integer) with { Assembly = eventScope };
            var protectedEvent = typeof(NativeStorageEventBase<>).GetEvent("Changed", BindingFlags.Instance | BindingFlags.NonPublic);
            var eventReceiver = new BirLocal { Binding = new BirLocalBinding(), Sty = eventOwner };
            Need(RestrictedEventCall(new BirEventAdd { Type = eventOwner, Event = "Changed", Recv = eventReceiver, Handler = handler },
                eventRefs) == null, "a restricted event cannot be selected by name");
            foreach (var (call, name) in new[] {
                (RestrictedEventCall(new BirEventAdd { Type = eventOwner, Event = "DisplayOnly", Recv = eventReceiver, Handler = handler,
                    MemberVisibility = "protected",
                    NativeDeclaringOwner = eventDeclaration, NativeMethodKey = Key(eventPe, protectedEvent.GetAddMethod(true)) }, eventRefs), "add_Changed"),
                (RestrictedEventCall(new BirEventRemove { Type = eventOwner, Event = "DisplayOnly", Recv = eventReceiver, Handler = handler,
                    MemberVisibility = "protected",
                    NativeDeclaringOwner = eventDeclaration, NativeMethodKey = Key(eventPe, protectedEvent.GetRemoveMethod(true)) }, eventRefs), "remove_Changed"),
            })
                Need(call is BirCallInstance instance
                    && instance.MemberRef.OrDefault() is { } selected
                    && selected.Assembly.Value == eventScope && selected.Name.Value == name
                    && selected.DeclaringType.Value is TypeNode.Fqn {
                        Name: "NativeStorageEventBase`1", Args: [TypeNode.Fqn { Name: "System.Int32" }] }
                    && selected.ParameterTypes.Value is [TypeNode.Fqn { Args: [TypeNode.Tv { I: 0 }] }]
                    && instance.Sig.Value is [TypeNode.Fqn { Args: [TypeNode.Fqn { Name: "System.Int32" }] }]
                    && ReferenceEquals(instance.Recv.Value, eventReceiver) && ReferenceEquals(instance.Args.Value[0], handler),
                    "restricted event lost the selected accessor, closed frame or actual operands");

            // Both the result stamp and the supplied value must follow the
            // exact MemberRef, rather than independently walking reflection.
            ReferenceMetadataIndex.AddNativeStorageTestAlias(eventRefs, nameof(NativeStorageEventChild), "System.String");
            var valueOwner = Type(nameof(NativeStorageValueOwner)) with { Assembly = eventScope };
            var readValue = new BirPropertyGet { Type = valueOwner, Name = "Value", Ret = text };
            var stored = typeof(NativeStorageValueOwner).GetField(nameof(NativeStorageValueOwner.Stored))!;
            var storedKey = RawSignatureTypeProvider<object>.FieldKey(eventPe.GetMetadataReader(),
                (FieldDefinitionHandle)MetadataTokens.Handle(stored.MetadataToken));
            var readField = new BirFieldGet { OwnerType = valueOwner, Name = "Stored", NativeFieldKey = storedKey };
            var readMethod = new BirNativeInstance { Type = valueOwner, Method = "Read",
                Recv = new BirLocal { Binding = new BirLocalBinding(), Sty = valueOwner }, Ret = text,
                Args = Array.Empty<IBirExpression>(), ArgTypes = Array.Empty<TypeNode>(),
                NativeMethodKey = RawSignatureTypeProvider<object>.MethodKey(eventPe.GetMetadataReader(), (MethodDefinitionHandle)MetadataTokens.Handle(
                    typeof(NativeStorageValueOwner).GetMethod(nameof(NativeStorageValueOwner.Read))!.MetadataToken)) };
            Apply(Authored(eventRefs, readValue), eventRefs, localTypes);
            NetInteropBinding.BindProjectedField(readField, eventRefs, static owner => owner);
            Apply(readField, eventRefs, localTypes);
            Apply(readMethod, eventRefs, localTypes);
            Need(readValue.ResolvedMemberReturn.Value == readValue.MemberRef.Value.ReturnType.Value
                && readValue.ResolvedMemberReturn.Value is TypeNode.Fqn { Name: nameof(NativeStorageEventChild), Assembly: var scope }
                && scope == eventScope && readValue.Ret.Value == text
                && readField.ResolvedMemberReturn.Value == readValue.ResolvedMemberReturn.Value
                && readMethod.ResolvedMemberReturn.Value == readMethod.MemberRef.Value.ReturnType.Value
                && readMethod.ResolvedMemberReturn.Value == readValue.ResolvedMemberReturn.Value,
                "native result stamp aliased the selected value TypeDef or changed the caller view");

            var open = ResolveOwnerType(valueOwner, refs: eventRefs);
            var declaration = open.GetMethod(nameof(NativeStorageValueOwner.Read));
            var selectedReference = ClrMemberReferences.MemberRefOf(eventRefs, localTypes, declaration,
                MemberRefNode.Kinds.Method, open, Array.Empty<TypeNode>());
            var constrained = new BirConstrainedCall {
                Target = BirConstrainedTarget.Kotlin(valueOwner, "selected-read"), Ret = text,
            };
            WriteSourceReferencedCall(localTypes, eventRefs, constrained, new ReferencedCallPlan(
                declaration, selectedReference, StampReturn: true));
            Need(constrained.ResolvedMemberReturn.Value == constrained.MemberRef.Value.ReturnType.Value
                && constrained.ResolvedMemberReturn.Value == readMethod.ResolvedMemberReturn.Value
                && constrained.Ret.Value == text,
                "referenced constrained result stamp reinterpreted the selected declaration type");

            var storage = Type("NativeStorageValueDerived`2", text, Type("System.Action`1", integer)) with { Assembly = eventScope };
            var writeValue = SelectNativePropertyStorage(localTypes, eventRefs, storage, "Value", true, false, false);
            Need(writeValue.Reference.ParameterTypes is [TypeNode.Tv { Scope: "type", I: 0 }]
                && writeValue.Reference.DeclaringType is TypeNode.Fqn { Name: "NativeStorageValueBase`1", Args: [var closed] }
                && writeValue.WrittenSlot == closed && closed is TypeNode.Fqn { Name: "System.Action`1", Args: [var argumentType] }
                && argumentType == integer,
                "inherited native write used the receiver frame instead of the selected declaring frame");
            var callback = new BirNewDelegate { Method = "fresh",
                FuncType = new TypeNode.Fn(false, MemberRefNode.Void, [integer], Clr: "System.Action") };
            var boundWrite = new BirPropertySet {
                Type = storage, Name = "Value", Value = callback, Recv = new BirLocal { Binding = new BirLocalBinding(), Sty = storage },
            };
            WriteNativeStorage(boundWrite, writeValue);
            var setterReference = boundWrite.MemberRef.Value;
            boundWrite.Name = "not-looked-up";
            Apply(boundWrite, eventRefs, localTypes);
            Need(ReferenceEquals(boundWrite.MemberRef.Value, setterReference)
                && ReferenceEquals(boundWrite.Value.Value, callback) && callback.DotktDelegateSlot.Value == writeValue.WrittenSlot,
                "consuming a selected setter lost its closed delegate slot");
            Console.WriteLine("[native storage binding] self-test OK (properties, fields, events, exact overrides, presence and owning operands)");
        }
        {
            var refs = ReferenceMetadataIndex.Build([typeof(object).Assembly.Location])
                .AsFixtureCompileStdlib("storage-frame-twin", compiling: true);
            const string name = "probe.StorageFrameAlias";
            var alias = new BirClassDefinition { Name = name, Kind = "class",
                TypeParams = new[] { new BirTypeParameter { Name = "T" } },
                Attrs = new[] { new BirAttribute { Attr = Type("kotlin.clr.ClrTypeAlias"),
                    Args = new IBirAttributeValue[] { new BirConstant { Value = new BirLiteral.TextLiteral(typeof(List<>).FullName) } } } },
            };
            var file = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { alias } };
            refs.SetLocalEmittedTypes(new HashSet<string> { name });
            refs.CaptureCompilerRuntimeDeclarations([file]);
            NullableRepresentationViews.SetTypeFacts(alias, SourceTypeFacts.Empty.MergeNullableFrame(
                new(1, [0], physicalOrder: [1, 0, 2], storageIndices: [0])));
            refs.CaptureLocalAliasFrames([file]);

            var text = Type("System.String");
            var integer = Type("System.Int32");
            var view = Type(name, integer, text, Type("System.Object"));
            var receiver = new BirLocal { Binding = new BirLocalBinding(), Sty = view };
            var read = new BirPropertyGet { Type = view, Name = "Capacity", Recv = receiver };
            var write = new BirPropertySet { Type = view, Name = "Capacity", Recv = receiver,
                Value = new BirLocal { Binding = new BirLocalBinding(), Sty = integer } };
            SelectProjectedStorage(refs, read);
            SelectProjectedStorage(refs, write);
            Need(read.SelectedStorage.Value.Name.Value == "get_Capacity"
                && write.SelectedStorage.Value.Name.Value == "set_Capacity"
                && read.Type.Value is TypeNode.Fqn { Name: "System.Collections.Generic.List`1", Args: [var element] }
                && element == text && write.Type.Value == read.Type.Value,
                "mapped storage used the local classifier's companion slots as CLR type arguments");
        }
    }
}

class NativeStoragePropertyBase { public virtual object Slot { get; set; } }
class NativeStorageSuperRoot<T> { public virtual T Value { get; set; } }
class NativeStorageSuperOverride<T> : NativeStorageSuperRoot<T> { public override T Value { get; set; } }
class NativeStorageSuperHiding<TUnused, T> : NativeStorageSuperOverride<T> { public new virtual T Value { get; set; } }
class NativeStorageNearestField : NativeStoragePropertyBase { public new object Slot = null; }
class NativeStorageFieldBase { public object Slot = null; }
class NativeStorageNearestProperty : NativeStorageFieldBase { public new object Slot { get; set; } }
class NativeStorageProtected { public object Slot { get; protected set; } }
class NativeStorageEventBase<T> { protected event Action<T> Changed { add { } remove { } } }
sealed class NativeStorageEventChild : NativeStorageEventBase<int> { }
class NativeStorageValueOwner
{
    public NativeStorageEventChild Value { get; set; }
    public NativeStorageEventChild Stored = null;
    public NativeStorageEventChild Read() => Value;
}
interface NativeStorageValueBase<T> { T Value { set; } }
interface NativeStorageValueDerived<TIgnored, TValue> : NativeStorageValueBase<TValue> { }
interface INativeStorageEventLeft { event Action Changed; }
interface INativeStorageEventRight { event Action Changed; }
interface INativeStorageAmbiguousEvents : INativeStorageEventLeft, INativeStorageEventRight { }

sealed partial class ReferenceMetadataIndex
{
    internal static void AddNativeStorageTestAlias(ReferenceMetadataIndex index, string source, string alias) =>
        index.WithFixtureReference("native-storage-alias", new ReferenceDotKtMetadata().Declare(source, alias: alias));
}
