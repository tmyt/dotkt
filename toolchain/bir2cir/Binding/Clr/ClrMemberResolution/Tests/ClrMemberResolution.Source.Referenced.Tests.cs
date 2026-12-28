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
    internal static void ReferencedSourceSelfTest()
    {
        static void Require(bool value, string reason)
        { if (!value) throw new InvalidOperationException("Source final referenced calls: " + reason); }
        using var refs = ReferenceMetadataIndex.ReferencedSourceTestIndex(out var selectedPropertyId);
        var text = new TypeNode.Fqn("System.String"); var obj = new TypeNode.Fqn("System.Object");
        var integer = new TypeNode.Fqn("System.Int32"); var unit = new TypeNode.Fqn("void");
        // Incoming descriptors can use primitive tokens. The selected metadata
        // declaration read through MetadataLoadContext retains its CLR names.
        var declarationText = new TypeNode.Fqn("string"); var declarationObject = new TypeNode.Fqn("object");
        var declarationInteger = new TypeNode.Fqn("int");
        var listType = new TypeNode.Fqn("System.Collections.Generic.List`1", new TypeNode[] { text });
        var interfaceType = new TypeNode.Fqn("System.Collections.Generic.IList`1", new TypeNode[] { text });
        var tokenType = new TypeNode.Fqn("System.Threading.CancellationToken");
        var locals = new HashSet<string>(StringComparer.Ordinal) { "Consumer", "System.String" };
        var ids = new HashSet<string>(StringComparer.Ordinal) { "local-method" };
        using var pe = new PEReader(System.IO.File.OpenRead(typeof(object).Assembly.Location));
        string Key(MethodInfo method) => RawSignatureTypeProvider<object>.MethodKey(pe.GetMetadataReader(),
            (MethodDefinitionHandle)MetadataTokens.Handle(method.MetadataToken));
        var concatMethod = typeof(string).GetMethod("Concat", new[] { typeof(string), typeof(string) })!;
        var concatKey = Key(concatMethod);
        BirFileDeclaration File(params IBirExpression[] expressions) => new() { FileClass = "Consumer", Methods = new[] {
            new BirFunctionDeclaration { Name = "use", Ret = unit,
                TypeParams = new[] { new BirTypeParameter { Name = "Receiver", Constraints = new TypeNode[] { interfaceType } } },
                Params = new[] { new BirParameter { Name = "list", Type = listType },
                    new BirParameter { Name = "text", Type = text }, new BirParameter { Name = "subject", Type = new TypeNode.Tv("method", 0) },
                    new BirParameter { Name = "token", Type = tokenType } },
                Body = expressions.Select(expression => (IBirStatement)new BirExpressionStatement {
                    Expr = OptionalField<IBirExpression>.Of(expression) }).ToArray() },
            new BirFunctionDeclaration { Name = "local", DeclarationId = "local-method", Static = true,
                Ret = unit, Params = Array.Empty<BirParameter>(), Body = Array.Empty<IBirStatement>() },
        } };
        BirCallStatic Concat() => new() { Target = BirStaticTarget.Native(concatKey, owner: text), Method = "Concat",
            Sig = new TypeNode[] { declarationText, declarationText },
            Ret = text, Sty = text, Args = new IBirExpression[] {
                new BirConstant { Type = text, Value = new BirLiteral.TextLiteral("left") },
                new BirConstant { Type = text, Value = new BirLiteral.TextLiteral("right") } } };
        {
            var call = Concat();
            // The exact key stays authoritative even after the visible shape changed.
            call.Sig = new TypeNode[] { declarationObject, declarationObject }; call.ArgTypes = new TypeNode[] { declarationObject, declarationObject };
            var receiver = new BirLocal { Binding = new BirLocalBinding(), Sty = listType };
            var index = new BirConstant { Type = integer, Value = new BirLiteral.IntegerLiteral(0) };
            var item = new BirCallInstance { Target = BirInstanceTarget.Native(receiver.Sty, Key(typeof(List<>).GetProperty("Item")!.GetMethod!)), Method = "get_Item", Ret = text, Sty = text,
                Sig = new TypeNode[] { declarationInteger }, Args = new IBirExpression[] { index },
                Recv = OptionalField<IBirExpression>.Of(receiver), Virtual = false };
            var keylessInstance = item with { Target = item.Target.ConsumeNativeKey() };
            var generic = new BirCallStatic {
                Target = BirStaticTarget.Native(Key(typeof(Array).GetMethod("Empty")!), owner: new TypeNode.Fqn("System.Array")),
                Method = "Empty",
                TypeArgs = new TypeNode[] { text }, Sig = Array.Empty<TypeNode>(), Args = Array.Empty<IBirExpression>(),
                Ret = new TypeNode.Array(text) };
            var direct = new BirNewDelegate { CalleeOwner = text, Method = "Concat", Sig = new TypeNode[] { declarationText, declarationText },
                MemberRef = BirMemberReference.FromPhysical(ClrMemberReferences.MemberRefOf(refs, locals, concatMethod,
                    MemberRefNode.Kinds.Method, typeof(string), null)),
                FuncType = new TypeNode.Fn(false, text, new TypeNode[] { text, text }) };
            var keyless = Concat() with { Target = BirStaticTarget.Lowered(text) };
            var keylessDelegate = direct with { MemberRef = default };
            var boundReceiver = new BirLocal { Binding = new BirLocalBinding(), Sty = text };
            var startsWith = typeof(string).GetMethod("StartsWith", new[] { typeof(string) })!;
            var selectedBound = BirMemberReference.FromPhysical(ClrMemberReferences.MemberRefOf(refs, locals, startsWith,
                MemberRefNode.Kinds.Method, typeof(string), null));
            var bound = new BirNewBoundDelegate { OwnerType = text, Method = "StartsWith", Sig = new TypeNode[] { declarationText },
                MemberRef = selectedBound, Recv = OptionalField<IBirExpression>.Of(boundReceiver),
                FuncType = new TypeNode.Fn(false, new TypeNode.Fqn("System.Boolean"), new TypeNode[] { text }) };
            var keylessBound = bound with { MemberRef = default };
            var localBound = (BirNewBoundDelegate)keylessBound.DeepClone();
            localBound.LocalMethodDefinition = new MethodDefinitionIdentity();
            var argument = new BirNewDelegate { CalleeOwner = new TypeNode.Fqn("Consumer"), Method = "local",
                DeclarationId = "local-method", Sig = Array.Empty<TypeNode>(), FuncType = new TypeNode.Fn(false, unit, Array.Empty<TypeNode>()) };
            var registration = new BirCallInstance { Target = BirInstanceTarget.Native(tokenType, Key(typeof(System.Threading.CancellationToken).GetMethod("Register", new[] { typeof(Action) })!)), Method = "Register",
                Recv = OptionalField<IBirExpression>.Of(new BirLocal { Binding = new BirLocalBinding(), Sty = tokenType }),
                Sig = new TypeNode[] { new TypeNode.Fn(false, unit, Array.Empty<TypeNode>(), Clr: "System.Action") },
                Args = new IBirExpression[] { argument } };
            var selectedLocal = new BirCallStatic {
                Target = BirStaticTarget.Kotlin("local-method", owner: text),
                Method = "local",
                Sig = Array.Empty<TypeNode>(), Args = Array.Empty<IBirExpression>() };
            var concat = typeof(string).GetMethod("Concat", new[] { typeof(object), typeof(object) })!;
            var exact = ExactStaticCall(null, refs, concat, text, new IBirExpression[] {
                new BirConstant { Type = obj, Value = new BirLiteral.NullLiteral() },
                new BirConstant { Type = obj, Value = new BirLiteral.NullLiteral() } });
            var exactMember = exact.MemberRef.Value; var exactSignature = exact.Sig.Value;
            var unselected = new BirConstrainedCall { Target = BirConstrainedTarget.Lowered(interfaceType), RecvType = new TypeNode.Tv("method", 0),
                Recv = OptionalField<IBirExpression>.Of(new BirLocal { Binding = new BirLocalBinding(), Sty = new TypeNode.Tv("method", 0) }),
                Method = "get_Item", Sig = new TypeNode[] { integer }, Args = new IBirExpression[] {
                    new BirConstant { Type = integer, Value = new BirLiteral.IntegerLiteral(0) } } };
            var root = File(call, item, generic, direct, bound, registration, selectedLocal, exact, unselected,
                localBound, keyless, keylessDelegate, keylessInstance, keylessBound);
            var methods = root.Methods.Value; var body = methods[0].Body.Value; var callArguments = call.Args.Value;
            var saved = new byte[] { 1, 2, 4 }; methods[0].InlineBir = saved;
            ResolveReferencedStaticCalls(root, refs, locals, ids, "Consumer.kt");
            Require(!localBound.MemberRef.IsPresent, "reference binding overwrote a selected local delegate target");
            Require(!keyless.MemberRef.IsPresent && !keylessDelegate.MemberRef.IsPresent
                && !keylessInstance.MemberRef.IsPresent && !keylessBound.MemberRef.IsPresent,
                "operand without a selected declaration linked by descriptor");
            Require(call.MemberRef.Value.Name.Value == "Concat", "canonical runtime owner did not bind Concat");
            var prelinked = call with { Target = call.Target.WithNativeKey(concatKey) };
            var local = call with { Target = call.Target.WithDeclarationId("local-method") };
            ResolveReferencedStaticCalls(File(prelinked, local), refs, locals, ids);
            Require(ReferenceEquals(prelinked.MemberRef.Value, call.MemberRef.Value) && !prelinked.NativeMethodKey.IsPresent
                && ReferenceEquals(local.MemberRef.Value, call.MemberRef.Value) && local.DeclarationId.Value == "local-method",
                "reference binding replaced a native link or consumed a local declaration");
            Require(call.MemberRef.Value.ParameterTypes.Value.SequenceEqual(new TypeNode[] { text, text }),
                "native key selected unexpected MemberRef parameters: " + string.Join(", ", call.MemberRef.Value.ParameterTypes.Value.AsEnumerable()));
            Require(call.Sig.Value.SequenceEqual(new TypeNode[] { text, text }),
                "selected comparison signature changed: " + string.Join(", ", call.Sig.Value.AsEnumerable()));
            Require(!call.ArgTypes.IsPresent, "selected call retained its old argument descriptor");
            Require(item.MemberRef.Value.DeclaringType.Value == receiver.Sty.Value
                && item.MemberRef.Value.ReturnType.Value == new TypeNode.Tv("type", 0)
                && item.Ret.Value == text && item.Sty.Value == text && !item.Super.IsPresent && !item.Virtual.Value
                && ReferenceEquals(item.Recv.Value, receiver) && ReferenceEquals(item.Args.Value[0], index),
                "closed owner versus open declaration frame, exact dispatch or receiver/argument identity changed");
            var arrayParameter = typeof(Array).GetMethod("Empty")!.GetGenericArguments().Single();
            Require(generic._resolvedMethodTypeParams.Value.Single().StructurallyEquals(
                    ReferenceMetadataReader.GenericParamSourceDeclaration(arrayParameter, refs))
                && generic.MemberRef.Value.GenericArity.Value == 1
                && generic.MemberRef.Value.ReturnType.Value == new TypeNode.Array(new TypeNode.Tv("method", 0))
                && generic.TypeArgs.Value.Single() == text,
                "selected physical generic flags/frame were replaced by source parameter facts");
            Require(direct.MemberRef.Value.Name.Value == "Concat"
                && !direct._resolvedMethodTypeParams.IsPresent,
                "static delegate declaration or optional false presence changed");
            Require(ReferenceEquals(bound.MemberRef.OrDefault(), selectedBound) && !bound.ArgTypes.IsPresent
                && ReferenceEquals(bound.Recv.Value, boundReceiver), "bound delegate declaration or receiver ownership changed");
            Require(argument.DeclarationId.Value == "local-method" && ReferenceEquals(registration.Args.Value[0], argument),
                "local delegate identity or argument ownership changed");
            Require(registration.MemberRef.HasValue && argument.DotktDelegateSlot.HasValue
                && argument.DotktDelegateSlot.Value == new TypeNode.Fqn("System.Action") {
                    Assembly = typeof(Action).Assembly.GetName().Name,
                },
                "selected delegate slot changed: " + argument.DotktDelegateSlot.OrDefault());
            Require(selectedLocal.DeclarationId.Value == "local-method" && !selectedLocal.MemberRef.IsPresent
                && ReferenceEquals(exact.MemberRef.Value, exactMember) && ReferenceEquals(exact.Sig.Value, exactSignature)
                && !unselected.MemberRef.IsPresent && ReferenceEquals(root.Methods.Value, methods)
                && ReferenceEquals(methods[0].Body.Value, body) && ReferenceEquals(methods[0].InlineBir.Value, saved)
                && ReferenceEquals(call.Args.Value, callArguments),
                "local/source-bound priority, constrained ID guard or continuing graph identity changed");
            var stale = new BirCallStatic {
                Target = BirStaticTarget.Kotlin("referenced-wrapper", owner: new TypeNode.Fqn("Consumer")),
                Method = "local",
                Sig = Array.Empty<TypeNode>(), Args = Array.Empty<IBirExpression>() };
            bool rejectedMismatchedOwner = false;
            try
            {
                ResolveReferencedStaticCalls(File(stale), refs, locals, ids);
            }
            catch (InvalidOperationException) when (stale.DeclarationId.OrDefault() == "referenced-wrapper"
                && !stale.MemberRef.HasValue)
            {
                rejectedMismatchedOwner = true;
            }
            Require(rejectedMismatchedOwner, "a local namesake discarded an unresolved declaration identity");

            var constrainedReceiver = new BirLocal { Binding = new BirLocalBinding(), Sty = new TypeNode.Tv("method", 0) };
            var constrainedIndex = new BirConstant { Type = integer, Value = new BirLiteral.IntegerLiteral(0) };
            var selectedConstrained = new BirConstrainedCall { Target = BirConstrainedTarget.Kotlin(interfaceType, selectedPropertyId),
                RecvType = new TypeNode.Tv("method", 0), Recv = OptionalField<IBirExpression>.Of(constrainedReceiver),
                Method = "element", Prop = "get",
                Sig = new TypeNode[] { integer }, ArgTypes = new TypeNode[] { integer }, Args = new IBirExpression[] { constrainedIndex } };
            var selectedReceiver = new BirLocal { Binding = new BirLocalBinding(), Sty = listType };
            var selectedIndex = new BirConstant { Type = integer, Value = new BirLiteral.IntegerLiteral(0) };
            var inheritedSelection = new BirCallInstance { Target = BirInstanceTarget.Kotlin(listType, selectedPropertyId),
                Recv = OptionalField<IBirExpression>.Of(selectedReceiver), Method = "element",
                Sig = new TypeNode[] { integer }, Args = new IBirExpression[] { selectedIndex } };
            BirCallInstance Property(bool super) => new() { Target = BirInstanceTarget.Kotlin(interfaceType, selectedPropertyId),
                Recv = OptionalField<IBirExpression>.Of(new BirLocal { Binding = new BirLocalBinding(), Sty = listType }),
                Method = "element", Prop = "get", Super = super, Virtual = false,
                PropertyName = "element", PropertyAccessor = "get",
                Sig = new TypeNode[] { integer }, Args = new IBirExpression[] {
                    new BirConstant { Type = integer, Value = new BirLiteral.IntegerLiteral(0) } } };
            var ordinaryProperty = Property(false) with { Method = "unused-display-label" };
            var superProperty = Property(true);
            var keylessProperty = Property(false) with { Target = Property(false).Target.ConsumeDeclaration() };
            var conflicting = Property(false) with { Target = Property(false).Target.WithNativeMethodKey(Key(typeof(IList<>).GetMethod("RemoveAt")!)) };
            var rejected = false;
            try
            {
                ResolveReferencedStaticCalls(File(conflicting), refs, locals, ids);
            }
            catch (InvalidOperationException) when (!conflicting.MemberRef.IsPresent) { rejected = true; }
            Require(rejected, "the native key replaced the selected getter with " + conflicting.MemberRef.OrDefault()?.Name.OrDefault());
            var witnessed = Property(false) with { Target = Property(false).Target.WithNativeMethodKey(Key(typeof(IList<>).GetProperty("Item")!.GetMethod!)) };
            var witnessedFile = File(witnessed);
            NetInteropBinding.Apply(witnessedFile, refs);
            Require(witnessed.DeclarationId.OrDefault() == selectedPropertyId && !witnessed.NativeMethodKey.IsPresent,
                "the native witness survived as an independent selection");
            ResolveReferencedStaticCalls(witnessedFile, refs, locals, ids);
            Require(witnessed.MemberRef.Value.Name.Value == "get_Item" && !witnessed.NativeMethodKey.IsPresent
                && !witnessed.DeclarationId.IsPresent && witnessed.Virtual.Value,
                "an agreeing native witness bypassed the Kotlin property contract");
            var retained = witnessed with { Target = BirInstanceTarget.Kotlin(witnessed.OwnerType, selectedPropertyId, nativeMethodKey: Key(typeof(IList<>).GetProperty("Item")!.GetMethod!)),
 };
            ResolveReferencedStaticCalls(File(retained), refs, locals, ids);
            Require(ReferenceEquals(retained.MemberRef.Value, witnessed.MemberRef.Value)
                && !retained.DeclarationId.IsPresent && !retained.NativeMethodKey.IsPresent,
                "an exact link was rebuilt or kept a second selector");
            var mixed = retained with { Target = retained.Target.WithNativeMethodKey(Key(typeof(IList<>).GetMethod("RemoveAt")!)) };
            rejected = false;
            try
            {
                ResolveReferencedStaticCalls(File(mixed), refs, locals, ids);
            }
            catch (InvalidOperationException) when (ReferenceEquals(mixed.MemberRef.Value, retained.MemberRef.Value))
            { rejected = true; }
            Require(rejected, "a contradictory native key survived an exact link");
            var delegateReceiver = new BirLocal { Binding = new BirLocalBinding(), Sty = listType };
            var selectedDelegate = new BirNewBoundDelegate { OwnerType = listType, Method = "element",
                DeclarationId = selectedPropertyId, Recv = delegateReceiver, Sig = new TypeNode[] { integer },
                FuncType = new TypeNode.Fn(false, text, new TypeNode[] { integer }) };
            const string selectedStaticId = "selected-reference-static-test";
            refs.RegisterFixtureSourceMethod(typeof(Array).GetMethod("Empty")!, selectedStaticId, "emptyArray");
            var arrayText = new TypeNode.Array(text);
            var selectedStatic = new BirCallStatic { Target = BirStaticTarget.Kotlin(selectedStaticId),
                Method = "emptyArray", Sig = Array.Empty<TypeNode>(), Args = Array.Empty<IBirExpression>(),
                TypeArgs = new TypeNode[] { text }, Ret = arrayText };
            var selectedStaticDelegate = new BirNewDelegate { Method = "emptyArray", DeclarationId = selectedStaticId,
                Sig = Array.Empty<TypeNode>(), TypeArgs = new TypeNode[] { text },
                FuncType = new TypeNode.Fn(false, arrayText, Array.Empty<TypeNode>()) };
            var selectedRoot = File(selectedConstrained, inheritedSelection, ordinaryProperty, superProperty, keylessProperty,
                selectedDelegate, selectedStatic, selectedStaticDelegate);
            foreach (var deferUnknown in new[] { true, false })
            {
                DeclarationIdentityBinding.BindReferenced(selectedRoot, refs, ids, deferUnknown: deferUnknown);
                Require(selectedConstrained.Method.Value == "get_Item" && !selectedConstrained.Prop.IsPresent
                    && !selectedConstrained.PropertyName.IsPresent && !selectedConstrained.PropertyAccessor.IsPresent
                    && selectedConstrained.DeclarationId.Value == selectedPropertyId && !selectedConstrained.MemberRef.IsPresent
                    && inheritedSelection.DeclarationId.Value == selectedPropertyId && !inheritedSelection.MemberRef.IsPresent
                    && selectedDelegate.DeclarationId.Value == selectedPropertyId && !selectedDelegate.MemberRef.IsPresent,
                    "instance, constrained or bound delegate selection did not survive preparation");
                Require(selectedStatic.Method.Value == "Empty" && selectedStaticDelegate.Method.Value == "Empty"
                    && selectedStatic.DeclarationId.Value == selectedStaticId && !selectedStatic.MemberRef.IsPresent
                    && selectedStaticDelegate.DeclarationId.Value == selectedStaticId && !selectedStaticDelegate.MemberRef.IsPresent
                    && selectedStatic.SelectedGenericCallable == selectedStaticId
                    && selectedStaticDelegate.SelectedGenericCallable == selectedStaticId,
                    "static call or delegate lost its selection or generic origin during preparation");
            }
            // Display spellings cannot change the prepared selection.
            selectedStatic.Method = "unused-display-label";
            selectedStaticDelegate.Method = "unused-display-label";
            locals.Add(((TypeNode.Fqn)interfaceType).Name);
            ResolveReferencedStaticCalls(selectedRoot, refs, locals, ids, "Selected.kt");
            Require(!selectedStatic.DeclarationId.IsPresent && !selectedStaticDelegate.DeclarationId.IsPresent
                && selectedStatic.MemberRef.Value.Name.Value == "Empty"
                && selectedStatic.MemberRef.Value.StructurallyEquals(selectedStaticDelegate.MemberRef.Value)
                && selectedStatic.MemberRef.Value.ReturnType.Value == new TypeNode.Array(new TypeNode.Tv("method", 0))
                && selectedStatic.SelectedGenericCallable == selectedStaticId
                && selectedStaticDelegate.SelectedGenericCallable == selectedStaticId,
                "static call or delegate did not consume its selection when installing the exact operand and retaining the generic origin");
            Require(!selectedDelegate.DeclarationId.IsPresent
                && selectedDelegate.MemberRef.Value.Name.Value == "get_Item"
                && selectedDelegate.MemberRef.Value.DeclaringType.Value == interfaceType
                && selectedDelegate.MemberRef.Value.ReturnType.Value == new TypeNode.Tv("type", 0)
                && ReferenceEquals(selectedDelegate.Recv.Value, delegateReceiver),
                "selected bound delegate did not bind its exact MethodDef through the live receiver");
            Require(selectedConstrained.MemberRef.Value.Name.Value == "get_Item"
                && selectedConstrained.MemberRef.Value.DeclaringType.Value == interfaceType
                && selectedConstrained.MemberRef.Value.ReturnType.Value == new TypeNode.Tv("type", 0)
                && selectedConstrained.ResolvedMemberReturn.Value == new TypeNode.Tv("type", 0)
                && !selectedConstrained.DeclarationId.IsPresent
                && !selectedConstrained.ArgTypes.IsPresent && !selectedConstrained.PropertyName.IsPresent
                && ReferenceEquals(selectedConstrained.Recv.Value, constrainedReceiver)
                && ReferenceEquals(selectedConstrained.Args.Value[0], constrainedIndex),
                "constrained identity selection reinterpreted a physical getter name, changed its frame or copied an operand");
            var selectedTarget = selectedConstrained.Target;
            var restoredInstance = ConstrainedTypeParameterReceiverBinding.RestoreInstance(selectedConstrained,
                selectedConstrained.Iface.Value, selectedConstrained.Recv);
            ResolveReferencedStaticCalls(File(selectedConstrained, restoredInstance), refs, locals, ids, "SecondPass.kt");
            Require(ReferenceEquals(selectedConstrained.Target, selectedTarget)
                && ReferenceEquals(restoredInstance.MemberRef.Value, selectedTarget.MemberRef.Value),
                "converting or rebinding a linked constrained call changed its selected MethodDef");
            Require(inheritedSelection.MemberRef.Value.DeclaringType.Value == interfaceType
                && inheritedSelection.MemberRef.Value.ReturnType.Value == new TypeNode.Tv("type", 0)
                && !inheritedSelection.DeclarationId.IsPresent
                && ReferenceEquals(inheritedSelection.Recv.Value, selectedReceiver)
                && ReferenceEquals(inheritedSelection.Args.Value[0], selectedIndex),
                "selected interface MethodDef was not projected through the constructed implementing receiver");
            foreach (var property in new[] { ordinaryProperty, superProperty })
                Require(property.MemberRef.HasValue
                    && property.MemberRef.Value.Name.Value == "get_Item" && property.Method.Value == "get_Item"
                    && property.PropertyName.OrDefault() == "element" && property.PropertyAccessor.OrDefault() == "get"
                    && !property.Prop.IsPresent && property.Virtual.Value == !property.Super.Value
                    && property.MemberRef.Value.DeclaringType.Value == interfaceType,
                    "source property association changed its selected physical accessor or super dispatch");
            Require(!keylessProperty.MemberRef.IsPresent && keylessProperty.Method.Value == "element"
                && keylessProperty.Prop.Value == "get" && !keylessProperty.Virtual.Value,
                "an unselected property changed its dispatch through a name lookup");
            // Identical current slot vectors need not describe the two
            // physical MethodDefs. Only the selected declaration does.
            const string textId = "selected-concat-text", objectId = "selected-concat-object";
            refs.RegisterFixtureSourceMethod(concatMethod, textId, "concat");
            refs.RegisterFixtureSourceMethod(concat, objectId, "concat");
            BirCallStatic ErasedConcat(string id) => Concat() with {
                Target = BirStaticTarget.Kotlin(id, owner: text), Method = "concat",
                Sig = new TypeNode[] { declarationObject, declarationObject },
            };
            var selectedText = ErasedConcat(textId);
            var clone = (BirCallStatic)selectedText.DeepClone();
            var selectedObject = ErasedConcat(objectId);
            ResolveReferencedStaticCalls(File(selectedText, selectedObject), refs, locals, ids, "First.kt");
            ResolveReferencedStaticCalls(File(clone), refs, locals, ids, "Clone.kt");
            Require(!selectedText.DeclarationId.IsPresent && !clone.DeclarationId.IsPresent && !selectedObject.DeclarationId.IsPresent
                && selectedText.MemberRef.Value.ParameterTypes.Value.SequenceEqual(new[] { text, text })
                && clone.MemberRef.Value.StructurallyEquals(selectedText.MemberRef.Value)
                && selectedObject.MemberRef.Value.ParameterTypes.Value.SequenceEqual(new[] { obj, obj }),
                "identical erased descriptors or a cross-file clone changed the selected MethodDef");
            var wrongCount = ErasedConcat(textId) with { Sig = new TypeNode[] { declarationObject } };
            rejected = false;
            try { ResolveReferencedStaticCalls(File(wrongCount), refs, locals, ids); }
            catch (InvalidOperationException ex) when (ex.Message.Contains("1 parameter(s)")) { rejected = true; }
            Require(rejected && !wrongCount.MemberRef.IsPresent && wrongCount.DeclarationId.OrDefault() == textId,
                "a missing current parameter slot was silently ignored");
            Console.WriteLine("[source final referenced calls] exact selection, current slot counts, delegate slots and physical frames: OK");
        }
    }
}

sealed partial class ReferenceMetadataIndex
{
    internal static ReferenceMetadataIndex ReferencedSourceTestIndex(out string selectedPropertyId)
    {
        var index = Build(new[] { typeof(object).Assembly.Location });
        selectedPropertyId = "selected-reference-property-test";
        index.RegisterFixtureSourceMethod(typeof(IList<>).GetProperty("Item")!.GetMethod!, selectedPropertyId, "element", "get");
        return index;
    }

    internal void RegisterFixtureSourceMethod(MethodInfo method, string id, string sourceName, string accessor = null)
    {
        // Like the physical-parameter facts tests, attach a trusted source
        // association to an ACTUAL parsed reference row. Keep its exact token,
        // physical owner, signature, staticness and virtual declaration facts.
        var source = SemanticMembersOf(TypeKeyOf(method.DeclaringType).Value)
            .Single(binding => binding.MetadataToken == method.MetadataToken);
        var selected = source with { DeclarationId = id, DeclarationSourceName = sourceName,
            SourcePropertyName = accessor == null ? null : sourceName, AccessorKind = accessor };
        _snapshot.DeclarationById.Add(id, selected);
        ReplaceFixtureMember(source, selected);
    }
}
