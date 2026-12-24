using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class NetInteropBinding
{
    internal static void TypedSelfTest()
    {
        SelectedExternalMemberSelfTest();
        SelectedConversionSelfTest();
        SelectedComparisonSelfTest();
        var refs = ReferenceMetadataIndex.Build(new[] {
            typeof(object).Assembly.Location, typeof(System.Numerics.Vector3).Assembly.Location,
            typeof(Console).Assembly.Location, typeof(System.Collections.ObjectModel.KeyedCollection<,>).Assembly.Location,
        }.Distinct().ToArray());
        var text = new TypeNode.Fqn("System.String");
        var integer = new TypeNode.Fqn("kotlin.Int");
        var builder = new TypeNode.Fqn("System.Text.StringBuilder");
        var vectorType = typeof(System.Numerics.Vector3);
        var vector = ReferenceMetadataIndex.ClrDefinitionType(vectorType);
        using var vectorPe = new PEReader(File.OpenRead(vectorType.Assembly.Location));
        var component = vectorType.GetField(nameof(System.Numerics.Vector3.X))!;
        var fieldKey = DotKt.Toolchain.RawSignatureTypeProvider<object>.FieldKey(vectorPe.GetMetadataReader(),
            (FieldDefinitionHandle)MetadataTokens.EntityHandle(component.MetadataToken));
        var floating = new TypeNode.Fqn("System.Single");
        var decimalType = new TypeNode.Fqn("System.Decimal");
        BirLocal Local(string name) => new() { Name = name };
        BirExpressionStatement Statement(IBirExpression value) => new() { Expr = OptionalField<IBirExpression>.Of(value) };
        var fieldReceiver = Local("vector");
        var indexReceiver = Local("text");
        var index = new BirConstant { Type = integer, Value = new BirLiteral.IntegerLiteral(0) };
        var memberReceiver = Local("builder");
        var wrappedBuilder = new TypeNode.Nullable(builder);
        var boundReceiver = Local("bound");
        var operatorReceiver = Local("left");
        var operatorArgument = Local("right");
        using var decimalPe = new PEReader(File.OpenRead(typeof(decimal).Assembly.Location));
        var addition = typeof(decimal).GetMethod("op_Addition", new[] { typeof(decimal), typeof(decimal) });
        var operatorKey = DotKt.Toolchain.RawSignatureTypeProvider<object>.MethodKey(decimalPe.GetMetadataReader(),
            (MethodDefinitionHandle)MetadataTokens.EntityHandle(addition.MetadataToken));
        var assigned = new BirConstant { Type = floating, Value = new BirLiteral.RealLiteral(1.0) };
        var opaqueCall = new BirCallStatic {
            Target = BirStaticTarget.Native(CoreKey(typeof(Math).GetMethod("Abs", [typeof(int)])), ownerType: new TypeNode.Fqn("System.Math")),
            Method = "Abs",
            Sig = new TypeNode[] { integer }, Args = new IBirExpression[] { index } };
        var opaque = new BirInlinePayload { V = 1, Fqn = "NativeProbeKt.carrier", FileClass = "NativeProbeKt", Static = true,
            Recv = "none", Params = Array.Empty<BirParameter>(), Ret = new TypeNode.Fqn("kotlin.Unit"),
            Body = new IBirStatement[] { Statement(opaqueCall) } };
        string CoreKey(System.Reflection.MethodInfo selected)
        {
            using var corePe = new PEReader(File.OpenRead(selected.Module.Assembly.Location));
            return DotKt.Toolchain.RawSignatureTypeProvider<object>.MethodKey(corePe.GetMetadataReader(),
                (MethodDefinitionHandle)MetadataTokens.EntityHandle(selected.MetadataToken));
        }
        var createKey = CoreKey(typeof(Activator).GetMethods().Single(candidate => candidate.Name == "CreateInstance"
            && candidate.IsGenericMethodDefinition && candidate.GetParameters().Length == 0));
        var charsKey = CoreKey(typeof(string).GetMethod("get_Chars")!);
        var lengthKey = CoreKey(typeof(System.Text.StringBuilder).GetProperty("Length")!.GetMethod!);
        var selectedString = ReferenceMetadataIndex.ClrDefinitionType(typeof(string));
        var preboundRef = new BirMemberReference { Kind = "method", Assembly = selectedString.Assembly,
            DeclaringType = selectedString, Name = "get_Chars", CallingConvention = "instance", GenericArity = 0,
            ParameterTypes = new[] { new TypeNode.Fqn("System.Int32") },
            ReturnType = new TypeNode.Fqn("System.Char") };
        var preboundRead = new BirCallInstance { Target = BirInstanceTarget.Lowered(selectedString), MemberRef = preboundRef,
            Method = "get", Recv = Local("source"), Sig = new TypeNode[] { integer },
            Args = new IBirExpression[] { index }, Ret = new TypeNode.Fqn("kotlin.Char") };
        var call = new BirCallStatic {
            Target = BirStaticTarget.Native(createKey, ownerType: new TypeNode.Fqn("System.Activator")),
            Method = "CreateInstance",
            TypeArgs = new TypeNode[] { builder }, ShapeTypes = Array.Empty<TypeNode>(),
            Args = Array.Empty<IBirExpression>(), Ret = builder, Sty = builder };
        var eventHandle = new TypeNode.Fqn("kotlin.clr.ClrEvent", new TypeNode[] {
            new TypeNode.Fqn("System.ConsoleCancelEventHandler"),
        });
        var eventStamp = new TypeNode.Oblivious(eventHandle);
        using var consolePe = new PEReader(File.OpenRead(typeof(Console).Assembly.Location));
        var consoleEvent = typeof(Console).GetEvent("CancelKeyPress");
        string EventKey(System.Reflection.MethodInfo accessor) => DotKt.Toolchain.RawSignatureTypeProvider<object>.MethodKey(
            consolePe.GetMetadataReader(), (MethodDefinitionHandle)MetadataTokens.EntityHandle(accessor.MetadataToken));
        var nativeEvent = new BirNativeEventBinding {
            AddKey = EventKey(consoleEvent.GetAddMethod()), RemoveKey = EventKey(consoleEvent.GetRemoveMethod()),
        };
        var eventRead = new BirEventGet { Type = new TypeNode.Fqn("System.Console") { Assembly = "System.Console" },
            Name = "DisplayOnly", Static = false, Recv = Local("companion"),
            NativeEvent = nativeEvent, Ret = eventHandle, Sty = eventStamp };
        var protectedOwner = new TypeNode.Fqn("System.Collections.ObjectModel.KeyedCollection", new TypeNode[] { text, text });
        var protectedCall = new BirCallInstance { Target = BirInstanceTarget.Kotlin(protectedOwner, "selected-protected-member"), Method = "GetKeyForItem",
            MemberVisibility = "protected",
            Recv = Local("keys"), Args = new IBirExpression[] { Local("item") },
            Sig = new TypeNode[] { text }, Ret = text, Sty = text };
        var getter = typeof(System.Collections.ObjectModel.KeyedCollection<,>)
            .GetProperty("Dictionary", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetMethod!;
        using var getterPe = new PEReader(File.OpenRead(getter.Module.Assembly.Location));
        var getterKey = DotKt.Toolchain.RawSignatureTypeProvider<object>.MethodKey(getterPe.GetMetadataReader(),
            (MethodDefinitionHandle)MetadataTokens.EntityHandle(getter.MetadataToken));
        var protectedProperty = new BirCallInstance { Target = BirInstanceTarget.Native(protectedOwner, getterKey), Method = "Dictionary", Prop = "get",
            MemberVisibility = "protected", Recv = Local("keys"), Args = Array.Empty<IBirExpression>() };
        var method = new BirFunctionDeclaration { Name = "nativeProbe", DeclarationId = "native-probe",
            Ret = new TypeNode.Fqn("kotlin.Unit"), Params = Array.Empty<BirParameter>(),
            Body = new IBirStatement[] {
                Statement(call),
                Statement(new BirFieldGet { OwnerType = vector, Name = "display", NativeFieldKey = fieldKey,
                    Recv = fieldReceiver, Ret = floating, Sty = floating }),
                Statement(new BirCallInstance { Target = BirInstanceTarget.Native(new TypeNode.Fqn("System.String"), charsKey), Method = "get", Prop = "index-get",
                    Recv = indexReceiver, Args = new IBirExpression[] { index }, Sig = new TypeNode[] { integer }, Ret = new TypeNode.Fqn("kotlin.Char") }),
                Statement(new BirCallInstance { Target = BirInstanceTarget.Native(wrappedBuilder, lengthKey), Method = "Length", Prop = "get", Recv = memberReceiver,
                    Args = Array.Empty<IBirExpression>(), Sig = Array.Empty<TypeNode>(), Ret = integer, Sty = integer, Super = false }),
                Statement(new BirCallInstance { Target = BirInstanceTarget.Lowered(new TypeNode.Fqn("System.Func", new TypeNode[] { text })),
                    Method = "invoke", Recv = boundReceiver, Args = Array.Empty<IBirExpression>(),
                    Sig = Array.Empty<TypeNode>(), Ret = text, Sty = text }),
                Statement(new BirCallInstance { Target = BirInstanceTarget.Lowered(new TypeNode.Fqn("System.DayOfWeek")), Method = "ordinal", Prop = "get",
                    Recv = Local("day"), Args = Array.Empty<IBirExpression>(), Sig = Array.Empty<TypeNode>(), Ret = integer }),
                new BirSetField { OwnerType = vector, Name = "display", NativeFieldKey = fieldKey,
                    Recv = Local("destination"), Value = assigned },
                Statement(new BirCallInstance { Target = BirInstanceTarget.Native(decimalType, operatorKey), Method = "unrelatedDisplayName", Recv = operatorReceiver,
                    Args = new IBirExpression[] { operatorArgument }, ArgTypes = new TypeNode[] { decimalType }, Ret = decimalType }),
                Statement(eventRead), Statement(protectedCall), Statement(protectedProperty), Statement(preboundRead),
            },
        };
        var file = new BirFileDeclaration { FileClass = "NativeProbeKt", Methods = new[] { method },
            Types = Array.Empty<IBirTypeDeclaration>() };
        if (!ReferenceEquals(Apply(file, refs), file) || !ReferenceEquals(file.Methods.Value.Single(), method)
            || method.DeclarationId.Value != "native-probe")
            throw new InvalidOperationException("Native binding replaced a continuing declaration");
        IBirExpression At(int position) => ((BirExpressionStatement)method.Body.Value[position]).Expr.Value;
        BindProjectedField((BirGraphValue)At(1), refs, static owner => owner);
        BindProjectedField((BirGraphValue)method.Body.Value[6], refs, static owner => owner);
        if (!ReferenceEquals(At(11), preboundRead) || !ReferenceEquals(preboundRead.MemberRef.Value, preboundRef))
            throw new InvalidOperationException("Import lowering reselected a physically bound call");
        if (At(0) is not BirGenericStatic { Method.Value: "CreateInstance", ResolvedMemberParams.Value.Length: 0 } generic
            || generic.NativeMethodKey.Value != createKey
            || generic.Ret.OrDefault() != builder || generic.Sty.OrDefault() != builder || generic.TypeArgs.Value.Single() != builder
            || At(1) is not BirFieldGet { MemberRef.Value.Name.Value: "X" } field
            || field.Ret.OrDefault() != floating || field.Sty.OrDefault() != floating || !ReferenceEquals(field.Recv.Value, fieldReceiver)
            || At(2) is not BirNativeInstance { Method.Value: "get_Chars" } indexed
            || !ReferenceEquals(indexed.Recv.Value, indexReceiver) || !ReferenceEquals(indexed.Args.Value.Single(), index)
            || indexed.ArgTypes.Value.Single() != integer || indexed.ResolvedMemberParams.Value.Single() != integer
            || At(3) is not BirNativeInstance { Method.Value: "get_Length", Super.Value: false } property
            || property.Type.OrDefault() != wrappedBuilder || !ReferenceEquals(property.Recv.Value, memberReceiver)
            || property.NativeMethodKey.OrDefault() != lengthKey
            || !property._foreignDeclarationSignature.HasValue || property._foreignDeclarationSignature.Value.Types.Count != 0
            || indexed.NativeMethodKey.Value != charsKey
            || At(4) is not BirNativeInstance { Method.Value: "Invoke", ArgTypes.Value.Length: 0, NativeMethodKey.HasValue: true } reference
            || !ReferenceEquals(reference.Recv.Value, boundReceiver) || reference.Ret.Value != text || reference.Sty.Value != text
            || At(5) is not BirEnumOrdinal { Values.Value.Length: 7, E.Value: BirCast } ordinal || ordinal.Values.Value[0].Ordinal.Value != 0
            || method.Body.Value[6] is not BirSetField { MemberRef.Value.Name.Value: "X" } store
            || !ReferenceEquals(store.Value.Value, assigned)
            || At(7) is not BirNativeStatic { Method.Value: "op_Addition", ArgTypes.Value.Length: 2, Args.Value.Length: 2 } operation
            || operation.NativeMethodKey.Value != operatorKey
            || !ReferenceEquals(operation.Args.Value[0], operatorReceiver) || !ReferenceEquals(operation.Args.Value[1], operatorArgument)
            || operation.ArgTypes.Value.Any(type => type != decimalType))
            throw new InvalidOperationException("Native binding lost a selected member, exact signature, result stamp or occurrence");
        if (!ReferenceEquals(At(8), eventRead) || !eventRead.Static.Value || !ReferenceEquals(eventRead.NativeEvent.Value, nativeEvent)
            || eventRead.Ret.Value != eventHandle || eventRead.Sty.Value != eventStamp || eventRead.Recv.IsPresent
            || !ReferenceEquals(At(9), protectedCall) || protectedCall.OwnerType.Value != protectedOwner
            || protectedCall.Method.Value != "GetKeyForItem" || protectedCall.MemberVisibility.Value != "protected"
            || protectedCall.DeclarationId.Value != "selected-protected-member" || protectedCall.Ret.Value != text)
            throw new InvalidOperationException("Native event binding lost its result stamps or restricted binding changed source declaration facts");
        if (!ReferenceEquals(At(10), protectedProperty) || protectedProperty.Method.Value != getter.Name
            || protectedProperty.NativeMethodKey.Value != getterKey || protectedProperty.Prop.IsPresent)
            throw new InvalidOperationException("A selected protected accessor retained its source label or property classification after binding");
        // A CLR member without the frontend's recorded selection is a dropped
        // selection. Binding never searches the owner by name for it.
        void RequireSelection(IBirExpression operand)
        {
            var keyless = new BirFunctionDeclaration { Name = "keyless", DeclarationId = "keyless-probe",
                Ret = new TypeNode.Fqn("kotlin.Unit"), Params = Array.Empty<BirParameter>(),
                Body = new IBirStatement[] { Statement(operand) } };
            try
            {
                Apply(new BirFileDeclaration { FileClass = "KeylessProbeKt", Methods = new[] { keyless },
                    Types = Array.Empty<IBirTypeDeclaration>() }, refs);
            }
            catch (InvalidOperationException failure) when (failure.Message.Contains("carries no selected native method")) { return; }
            throw new InvalidOperationException("Native binding selected a CLR overload by name for a call without a recorded selection");
        }
        RequireSelection(new BirCallStatic {
            Target = BirStaticTarget.Lowered(ownerType: new TypeNode.Fqn("System.Math")),
            Method = "Abs",
            Sig = new TypeNode[] { integer }, Args = new IBirExpression[] { index } });
        RequireSelection(new BirCallInstance { Target = BirInstanceTarget.Lowered(wrappedBuilder), Method = "Length", Prop = "get",
            Recv = memberReceiver, Args = Array.Empty<IBirExpression>() });
        var dateTime = ReferenceMetadataIndex.ClrDefinitionType(typeof(DateTime));
        var exitCodeProperty = typeof(Environment).GetProperty(nameof(Environment.ExitCode))!;
        foreach (var accessor in exitCodeProperty.GetAccessors())
        {
            var write = accessor == exitCodeProperty.SetMethod;
            var dual = new BirCallStatic {
                Target = BirStaticTarget.Kotlin("unrelated", ownerType: ReferenceMetadataIndex.ClrDefinitionType(typeof(Environment)),
                    nativeMethodKey: CoreKey(accessor)), Method = exitCodeProperty.Name, Prop = write ? "set" : "get",
                Sig = write ? new TypeNode[] { integer } : Array.Empty<TypeNode>(),
                Args = write ? new IBirExpression[] { index } : Array.Empty<IBirExpression>() };
            var dualFile = new BirFileDeclaration { FileClass = "DualKt", Methods = new[] { new BirFunctionDeclaration {
                Name = "probe", Body = new IBirStatement[] { Statement(dual) } } } };
            try { Apply(dualFile, refs); }
            catch (InvalidOperationException error) when (error.Message.Contains("unrelated")) { continue; }
            throw new InvalidOperationException("A valid CLR property key replaced a conflicting Kotlin selection");
        }
        RequireSelection(new BirCallInstance { Target = BirInstanceTarget.Lowered(dateTime), Method = "compareTo", Recv = Local("left"),
            Sig = new TypeNode[] { dateTime }, Args = new IBirExpression[] { Local("right") } });
        var inlineBytes = ExecutableBirCodec.EncodeInline(ExecutableBirCodec.Codec, opaque);
        var opaqueFile = new BirFileDeclaration { Methods = new[] { new BirFunctionDeclaration { Name = "carrier", InlineBir = inlineBytes } } };
        Apply(opaqueFile, refs);
        if (!ReferenceEquals(opaqueFile.Methods.Value[0].InlineBir.Value, inlineBytes))
            throw new InvalidOperationException("Native binding entered an opaque executable payload");
        var empty = Array.Empty<TypeNode>();
        var signatures = SelectSignatures(empty, new TypeNode[] { floating }, new TypeNode[] { text });
        if (!ReferenceEquals(signatures.Declaration, empty) || signatures.Declared.Single() != text
            || signatures.Generic.Single() != floating || !ReferenceEquals(signatures.Operator, empty))
            throw new InvalidOperationException("Native binding conflated use-specific declaration vectors or lost explicit empty");
        var variable = new TypeNode.Tv("method", 0);
        if (NormalizeSignature(new TypeNode[] { new TypeNode.Array(new TypeNode.Nullable(variable)), new TypeNode.Nullable(integer) })
                is not [TypeNode.Array { Elem: TypeNode.Tv { Scope: "method", I: 0 } }, TypeNode.Nullable { Of: TypeNode.Fqn { Name: "kotlin.Int" } }])
            throw new InvalidOperationException("Native declaration normalization changed a real nullable value or retained a nullable open variable");
        var originalArgs = new TypeNode[] { text };
        var snapshot = SourceTypeVector.Create(new TypeNode[] { new TypeNode.Fqn("probe.Owner", originalArgs) });
        originalArgs[0] = floating;
        if (snapshot.Types.Single() is not TypeNode.Fqn { Args: [TypeNode.Fqn { Name: "System.String" }] }
            || SourceTypeVector.ReadFrozenText(snapshot.FrozenText).Types.Single() != snapshot.Types.Single()
            || SourceTypeVector.Create(empty).FrozenText != "[]")
            throw new InvalidOperationException("Frozen native declaration signature aliased its source vector");
        var genericOwner = new TypeNode.Fqn("System.Collections.Generic.List");
        if (CloseStaticOwner(genericOwner, typeof(List<>)) is not TypeNode.Fqn { Args: [TypeNode.Fqn { Name: "kotlin.Any" }] }
            || CloseStaticOwner(new TypeNode.Fqn(genericOwner.Name, empty), typeof(List<>)) is not TypeNode.Fqn { Args.Length: 0 }
            || CloseStaticOwner(new TypeNode.Nullable(genericOwner), typeof(List<>)) is not TypeNode.Nullable { Of: TypeNode.Fqn { Args: null } })
            throw new InvalidOperationException("Static-owner closure inferred absent arguments through wrappers or an explicit empty vector");
        Console.WriteLine("[typed native binding] self-test OK (owning declarations, native calls/fields/indexers/delegate invocation/events, restricted slots, enum ordinal, stamps, exact vectors, opaque payload and frozen signature)");
    }
}
