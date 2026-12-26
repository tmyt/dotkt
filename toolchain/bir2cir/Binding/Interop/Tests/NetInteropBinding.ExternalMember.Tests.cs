using System.Buffers;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using DotKt.Toolchain;

static partial class NetInteropBinding
{
    sealed class ExternalGeneric<A, B> : IComparable<List<B>>
    {
        public int CompareTo(List<B> other) => 0;
    }

    static void SelectedExternalMemberSelfTest()
    {
        var refs = ReferenceMetadataIndex.Build(new[] { typeof(object).Assembly.Location });
        using var pe = new PEReader(System.IO.File.OpenRead(typeof(IComparable<>).Assembly.Location));
        var method = typeof(IComparable<>).GetMethod("CompareTo")!;
        var key = RawSignatureTypeProvider<object>.MethodKey(pe.GetMetadataReader(),
            (MethodDefinitionHandle)MetadataTokens.Handle(method.MetadataToken));
        var stringType = new TypeNode.Fqn("System.String");
        var intType = new TypeNode.Fqn("System.Int32");
        BirCallInstance Selected(TypeNode.Fqn declarationOwner, TypeNode argument) => new() {
            Target = BirInstanceTarget.Native(declarationOwner, key, new BirExternalMemberBinding { Member = "CompareTo",
                Owner = SourceDeclarationType.Create(new TypeNode.Fqn("System.IComparable`1", new[] { argument })) }), Method = "compareTo", Ret = intType, Sty = intType,
            Recv = new BirLocal { Binding = new BirLocalBinding() }, Args = new IBirExpression[] { new BirLocal { Binding = new BirLocalBinding() } },
        };
        BirFileDeclaration File(BirCallInstance call) => new() { FileClass = "SelectedExternal",
            Methods = new[] { new BirFunctionDeclaration { Name = "test", Body = new IBirStatement[] { new BirReturn { Value = call } } } } };
        BirCallInstance Call(BirFileDeclaration file) => (BirCallInstance)((BirReturn)file.Methods.Value[0].Body.Value[0]).Value.Value;
        BirGraphValue Lower(BirFileDeclaration file)
        {
            var original = Call(file);
            var receiver = original.Recv.Value;
            var arguments = original.Args.Value;
            Apply(file, refs);
            ClrMemberResolution.Apply(file, refs, null);
            var result = (BirGraphValue)((BirReturn)file.Methods.Value[0].Body.Value[0]).Value.Value;
            var (recv, args, member, ret, sty) = result switch {
                BirConstrainedCall value => (value.Recv.Value, value.Args.Value, value.MemberRef.Value, value.Ret.Value, value.Sty.Value),
                BirNativeInstance value when value.Dispatch.Value == "callvirt"
                    => (value.Recv.Value, value.Args.Value, value.MemberRef.Value, value.Ret.Value, value.Sty.Value),
                _ => throw new InvalidOperationException("Selected external receiver has no explicit physical dispatch"),
            };
            if (!ReferenceEquals(recv, receiver) || !ReferenceEquals(args, arguments)
                || member.Name.Value != "CompareTo"
                || member.ParameterTypes.Value is not [TypeNode.Tv { Scope: "type", I: 0 }]
                || ret != intType || sty != intType)
                throw new InvalidOperationException("Selected external member lost its open declaration, results or actual operands");
            ClrMemberResolution.Apply(file, refs, null);
            var after = (BirGraphValue)((BirReturn)file.Methods.Value[0].Body.Value[0]).Value.Value;
            if (!ReferenceEquals(result, after) || result is BirNativeInstance native &&
                (!ReferenceEquals(native.MemberRef.Value, member) || native.ArgTypes.IsPresent || native.ResolvedMemberParams.IsPresent))
                throw new InvalidOperationException("Native resolution reselected an authored external target");
            DeclarationSelectionCustody.Validate(result, DeclarationSelectionCustody.Boundary.Binder, "ProjectedReceiver", null);
            return result;
        }
        foreach (var argument in new[] { stringType, intType })
        {
            // Both native classes select the SAME generic-definition MethodDef;
            // the selected construction, not an argument-overload guess, differs.
            var file = File(Selected(argument, argument));
            var buffer = new ArrayBufferWriter<byte>();
            using (var writer = new Utf8JsonWriter(buffer)) file.WriteJson(writer);
            var json = BirGraphJson.ReadFile(buffer.WrittenSpan.ToArray());
            var binary = BirFileCodec.Decode(BirFileCodec.Encode(file));
            if (Call(json).ExternalMember.Value.Owner.Value.Type != Call(binary).ExternalMember.Value.Owner.Value.Type)
                throw new InvalidOperationException("JSON and MessagePack changed a selected constructed owner");
            foreach (var copy in new[] { file, json, binary })
            {
                var result = Lower(copy);
                var selectedOwner = result switch {
                    BirConstrainedCall value when argument == intType && value.Iface.OrDefault() is TypeNode.Fqn { Assembly: not null } applied
                        && applied.Assembly == value.MemberRef.Value.Assembly.Value => applied with { Assembly = null },
                    BirNativeInstance value when argument == stringType => value.Type.Value,
                    _ => throw new InvalidOperationException("Reference/value receiver dispatch changed"),
                };
                if (selectedOwner != new TypeNode.Fqn("System.IComparable`1", new[] { argument }))
                    throw new InvalidOperationException("Selected external construction collapsed");
            }
        }
        var generic = new TypeNode.Fqn(typeof(ExternalGeneric<,>).FullName!, new TypeNode[] { stringType, intType });
        var declared = new TypeNode.Fqn("System.Collections.Generic.List`1", new TypeNode[] { new TypeNode.Tv("type", 1) });
        var mapped = (BirNativeInstance)Lower(File(Selected(generic, declared)));
        if (mapped.Type.Value is not TypeNode.Fqn { Args: [TypeNode.Fqn { Name: "System.Collections.Generic.List`1", Args: [TypeNode.Fqn { Name: "System.Int32" }] }] }
            || mapped.MemberRef.Value.ParameterTypes.Value is not [TypeNode.Tv { Scope: "type", I: 0 }])
            throw new InvalidOperationException("Selected external member used the caller's frame instead of the declaring owner's frame");
        var nonvirtual = Selected(stringType, stringType);
        nonvirtual.Super = true;
        var rejectedSuper = false;
        var superFile = File(nonvirtual);
        Apply(superFile, refs);
        try { ClrMemberResolution.Apply(superFile, refs, null); }
        catch (InvalidOperationException error) when (error.Message.Contains("Cannot call abstract CLR declaration")) { rejectedSuper = true; }
        if (!rejectedSuper) throw new InvalidOperationException("Projected super call was allowed to call an abstract MethodDef");
        var pending = Selected(stringType, stringType);
        var rejected = false;
        try { BirCallConversion.MoveInstanceToStatic(pending); }
        catch (InvalidOperationException) { rejected = true; }
        if (!rejected || !pending.ExternalMember.HasValue)
            throw new InvalidOperationException("Static-call authoring silently discarded a selected external declaration");
        pending.Target = pending.Target.ConsumeNativeKey();
        try { Apply(File(pending), refs); }
        catch (InvalidOperationException error) when (error.Message == "Projected CLR instance call has no selected MethodDef") { return; }
        throw new InvalidOperationException("Projected CLR instance binding reselected a method without its key");
    }

    static void SelectedComparisonSelfTest()
    {
        var definition = typeof(decimal);
        using var refs = ReferenceMetadataIndex.Build([definition.Assembly.Location]);
        using var pe = new PEReader(System.IO.File.OpenRead(definition.Assembly.Location));
        var owner = new TypeNode.Fqn(definition.FullName!) { Assembly = definition.Assembly.GetName().Name };
        string[] names = ["op_LessThan", "op_GreaterThan"];
        var keys = names.Select(name => RawSignatureTypeProvider<object>.MethodKey(pe.GetMetadataReader(),
            (MethodDefinitionHandle)MetadataTokens.Handle(definition.GetMethod(name, [definition, definition])!.MetadataToken))).ToArray();
        var source = new BirFileDeclaration { FileClass = "SelectedComparison", Methods = new[] { new BirFunctionDeclaration {
            Name = "test", Body = new IBirStatement[] { new BirReturn { Value = new BirCallStatic {
                Target = BirStaticTarget.Native(keys[0], ownerType: owner, externalMember: new BirExternalMemberBinding {
                    Owner = SourceDeclarationType.Create(owner), Member = names[0], PairedMethodKey = keys[1],
                }), Method = "compareTo",
                Ret = new TypeNode.Fqn("kotlin.Int"),
                Args = new IBirExpression[] { new BirLocal { Binding = new BirLocalBinding() }, new BirLocal { Binding = new BirLocalBinding() } },
                ArgTypes = new TypeNode[] { owner, owner }, Sig = new TypeNode[] { owner, owner },
            } } },
        } } };
        var file = BirFileCodec.Decode(BirFileCodec.Encode(source));
        Apply(file, refs);
        var calls = new List<BirNativeStatic>();
        void Visit(BirGraphValue node)
        {
            if (node == null) return;
            if (node is BirNativeStatic call) calls.Add(call);
            node.VisitChildSlots(slot => Visit(slot.Value));
        }
        Visit(file);
        if (!calls.Select(call => call.NativeMethodKey.OrDefault()).SequenceEqual(keys)
            || calls.Any(call => call.Type.OrDefault() != owner))
            throw new InvalidOperationException("Comparison expansion lost a selected MethodDef or its declaring scope");
        ClrMemberResolution.Apply(file, refs, null);
        if (!calls.Select(call => call.MemberRef.Value.Name.Value).SequenceEqual(names)
            || calls.Any(call => call.NativeMethodKey.IsPresent || call.MemberRef.Value.Assembly.Value != owner.Assembly))
            throw new InvalidOperationException("Comparison binding did not consume the exact predicate keys");
        Console.WriteLine("[selected native comparison] self-test OK (both predicate keys and exact owner)");
    }
}
