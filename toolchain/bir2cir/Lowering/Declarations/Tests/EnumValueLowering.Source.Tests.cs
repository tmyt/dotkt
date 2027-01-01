using System.Buffers;
using System.Reflection;
using System.Reflection.Emit;
using System.Text.Json;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class EnumValueLowering
{
    internal static void SelfTest()
    {
        var declaration = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { new BirClassDefinition {
            Kind = "class", Name = "MappedRich", EnumRich = true, Fields = new[] {
                new BirFieldDeclaration { DeclarationId = "display-id", Name = "display", Type = new TypeNode.Fqn("kotlin.String") },
                new BirFieldDeclaration { DeclarationId = "rank-id", Name = "rank", Type = new TypeNode.Fqn("kotlin.Int") },
            }, RichEnum = new BirRichEnumDeclaration {
                Entries = Array.Empty<BirRichEnumEntry>(), Name = "display-id", Ordinal = "rank-id", Values = "all", ValueOf = "parse" } } } };
        var fields = CollectRichInstanceFields(new[] { new BirFileDeclaration(), declaration });
        // A failed parse constructs the stdlib's Kotlin failure through its own
        // selected constructor row.
        var refs = ClrMemberResolution.RuntimeFailureFixture(Array.Empty<string>(), "kotlin.IllegalArgumentException");
        var none = new Dictionary<string, BasicEnumMetadata>();
        bool Selects(string id, string owner, string name, int parameters, bool isStatic) =>
            id == "stdlib-enum-" + name && owner == "kotlin.Enum" && parameters == 0 && !isStatic;
        foreach (var propertyCall in new[] { false, true })
            foreach (var (property, field, result) in new[] { ("name", "display", "kotlin.String"), ("ordinal", "rank", "kotlin.Int") })
            {
                var owner = new TypeNode.Fqn("MappedRich");
                var receiver = new BirLocal { Binding = new BirLocalBinding() };
                IBirExpression expression = propertyCall
                    ? new BirCallInstance { Target = BirInstanceTarget.Kotlin(owner, "stdlib-enum-" + property), Method = property, Prop = "get",
                        Recv = receiver, Args = Array.Empty<IBirExpression>() }
                    : property == "name" ? new BirEnumName { Type = owner, E = receiver } : new BirEnumOrdinal { Type = owner, E = receiver };
                if (!propertyCall && BirNodeType.Of((BirGraphNode)expression) != new TypeNode.Fqn(result))
                    throw new InvalidOperationException("Semantic enum access lost its node-local result before lowering");
                var slot = new BirExpressionStatement { Expr = OptionalField<IBirExpression>.Of(expression) };
                var method = new BirFunctionDeclaration { Name = "use", Params = Array.Empty<BirParameter>(), Body = new IBirStatement[] { slot } };
                var file = new BirFileDeclaration { Methods = new[] { method } };
                Apply(file, refs, fields, new HashSet<string>(), none, none, Selects);
                if (slot.Expr.Value is not BirFieldGet read || read.Name.Value != field || read.OwnerType.Value != owner
                    || read.LocalFieldDefinition is not { } identity
                    || !ReferenceEquals(identity, (property == "name" ? fields["MappedRich"].Name : fields["MappedRich"].Ordinal).LocalFieldDefinition)
                    || read.Recv.Value is not BirLocal readReceiver || readReceiver.Binding.Value != receiver.Binding.Value
                    || ReferenceEquals(read.Recv.Value, receiver)
                    || read.Ret.Value != new TypeNode.Fqn(result) || !ReferenceEquals(file.Methods.Value[0], method))
                    throw new InvalidOperationException("Typed rich enum access lost its storage map, copied receiver or continuing method");
            }
        var selected = new BirCallInstance { Target = BirInstanceTarget.Kotlin(new TypeNode.Fqn("MappedRich.Entry"), "stdlib-enum-name", overrides: new[] { new BirOverride {
                Owner = new TypeNode.Fqn("kotlin.Enum", new TypeNode[] { new TypeNode.Fqn("MappedRich") }), Member = "name", Kind = "getter", DeclarationId = "stdlib-enum-name" } }), Method = "name", Prop = "get",
            Args = Array.Empty<IBirExpression>(), Recv = new BirLocal { Binding = new BirLocalBinding() } };
        var selectedField = new BirFieldDeclaration { Name = "name", Init = selected };
        Apply(new BirFileDeclaration { Fields = new[] { selectedField } }, refs, fields, new HashSet<string>(), none, none, Selects);
        if (selectedField.Init.Value is not BirFieldGet { OwnerType.Value: TypeNode.Fqn { Name: "MappedRich" }, Name.Value: "display" })
            throw new InvalidOperationException("Typed enum property used an entry-specific dispatch owner instead of its selected declaration");
        // A property merely spelled `name`/`ordinal` on a rich enum owner is not the selected Enum getter.
        foreach (var property in new[] { "name", "ordinal" })
        {
            var homonym = new BirCallInstance { Target = BirInstanceTarget.Kotlin(new TypeNode.Fqn("MappedRich"), "user-" + property), Method = property, Prop = "get",
                Recv = new BirLocal { Binding = new BirLocalBinding() }, Args = Array.Empty<IBirExpression>() };
            var homonymField = new BirFieldDeclaration { Name = "homonym", Init = homonym };
            Apply(new BirFileDeclaration { Fields = new[] { homonymField } }, refs, fields, new HashSet<string>(), none, none, Selects);
            if (!ReferenceEquals(homonymField.Init.Value, homonym))
                throw new InvalidOperationException("A property spelled like an Enum getter was classified as one");
        }
        OrdinalOperandSelfTest(refs, fields);
        ExplicitValuesSelfTest(refs, fields);
        MissingEntrySelfTest(fields, Selects);
        NativeEntryVisibilitySelfTest();
        Console.WriteLine("[enum instance fields] self-test OK (actual slots, selected inherited property, exact ordered constants/parse and both codecs)");
    }

    // `if (e == null) -1 else e.ordinal` from a compiler plugin has no cast on `e`: the operand keeps the type `E?`.
    static void OrdinalOperandSelfTest(ReferenceMetadataIndex refs, IReadOnlyDictionary<string, (BirFieldDeclaration Name, BirFieldDeclaration Ordinal)> rich)
    {
        var type = new TypeNode.Fqn("Basic");
        var input = new BirLocal { Binding = new BirLocalBinding(), Sty = new TypeNode.Nullable(type) };
        var ordinal = new BirEnumOrdinal { Type = type, E = input };
        var none = new Dictionary<string, BasicEnumMetadata>();
        Apply(new BirFileDeclaration { Fields = new[] { new BirFieldDeclaration { Name = "read", Init = ordinal } } },
            refs, rich, new HashSet<string> { "Basic" }, none, none, (_, _, _, _, _) => false);
        if (ordinal.Type.IsPresent || ordinal.E.Value is not BirCast { E.Value: BirLocal nullableInput } operand
            || nullableInput.Binding.Value != input.Binding.Value
            || operand.Type.Value != type)
            throw new InvalidOperationException("A basic enum ordinal lost the conversion of its nullable operand");
    }

    static void NativeEntryVisibilitySelfTest()
    {
        const string assemblyName = "ProjectedNativeEnumEntries";
        var directory = Directory.CreateTempSubdirectory("dotkt-native-enum-");
        try
        {
            var assembly = new PersistedAssemblyBuilder(new AssemblyName(assemblyName), typeof(object).Assembly);
            var type = assembly.DefineDynamicModule(assemblyName)
                .DefineType("NativeProbe.Values", TypeAttributes.Public | TypeAttributes.Sealed, typeof(Enum));
            type.DefineField("value__", typeof(int), FieldAttributes.Public | FieldAttributes.SpecialName | FieldAttributes.RTSpecialName);
            type.DefineField("Included", type, FieldAttributes.Static | FieldAttributes.Literal | FieldAttributes.Family).SetConstant(42);
            type.DefineField("Excluded", type, FieldAttributes.Static | FieldAttributes.Literal | FieldAttributes.Private).SetConstant(43);
            type.CreateType();
            var path = Path.Combine(directory.FullName, assemblyName + ".dll");
            assembly.Save(path);
            using var refs = ReferenceMetadataIndex.Build([typeof(object).Assembly.Location, path]);
            var owner = new TypeNode.Fqn("NativeProbe.Values") { Assembly = assemblyName };
            if (!refs.TryNativeEnumEntries(owner, out var entries)
                || entries.Entries.Single() is not { Name: "Included", PhysicalValue: "42" }
                || refs.ResolveNetEnumConstant(owner, "Included") is not { Underlying: "System.Int32", Value: "42" }
                || refs.ResolveNetEnumConstant(owner, "Excluded") is not null)
                throw new InvalidOperationException("Native enum value lookup disagrees with its projected entries");
        }
        finally { directory.Delete(recursive: true); }
    }

    static void MissingEntrySelfTest(IReadOnlyDictionary<string, (BirFieldDeclaration Name, BirFieldDeclaration Ordinal)> rich,
        Func<string, string, string, int, bool, bool> selectsStdlib)
    {
        var core = typeof(object).Assembly.Location;
        using var refs = ReferenceMetadataIndex.Build([core, Path.Combine(Path.GetDirectoryName(core)!, "System.Runtime.dll")]);
        var explicitEnums = new Dictionary<string, BasicEnumMetadata> {
            ["Sparse"] = new("System.Int32", [new BasicEnumEntry("FIRST", 0, "4")]) };
        BirEnumValue Lower(TypeNode.Fqn owner, string entry)
        {
            var value = new BirEnumValue { Type = owner, Entry = entry, Ordinal = 0 };
            var file = new BirFileDeclaration { Fields = new[] { new BirFieldDeclaration { Name = "selected", Init = value } } };
            Apply(file, refs, rich, new HashSet<string>(), explicitEnums, explicitEnums, selectsStdlib);
            return value;
        }
        void Rejects(TypeNode.Fqn owner, string entry, string diagnostic)
        {
            try { Lower(owner, entry); }
            catch (InvalidOperationException error) when (error.Message.Contains(diagnostic, StringComparison.Ordinal)) { return; }
            throw new InvalidOperationException($"Enum entry '{owner.Name}.{entry}' missing from its declaring table did not fail");
        }
        var native = new TypeNode.Fqn("System.DayOfWeek") { Assembly = "System.Runtime" };
        if (Lower(native, "Friday") is not { Underlying.Value: "System.Int32", PhysicalValue.Value: "5" })
            throw new InvalidOperationException("Native enum entry used its input ordinal instead of its scoped literal");
        Rejects(native, "Funday", "has no declaration in this module or its references");
        Rejects(new TypeNode.Fqn("Sparse"), "SECOND", "has no trusted entry 'SECOND'");
        if (Lower(new TypeNode.Fqn("MappedRich"), "ANY").PhysicalValue.IsPresent)
            throw new InvalidOperationException("Local rich enum entry was rebound through a reference table");
    }

    static void ExplicitValuesSelfTest(ReferenceMetadataIndex refs, IReadOnlyDictionary<string, (BirFieldDeclaration Name, BirFieldDeclaration Ordinal)> rich)
    {
        var type = new TypeNode.Fqn("Sparse");
        var metadata = new BasicEnumMetadata("System.UInt64", new[] { new BasicEnumEntry("FIRST", 0, "18446744073709551615"),
            new BasicEnumEntry("ALIAS", 1, "18446744073709551615"), new BasicEnumEntry("ZERO", 2, "0") });
        var maps = new Dictionary<string, BasicEnumMetadata> { ["Sparse"] = metadata };
        var entry = new BirEnumValue { Type = type, Entry = "FIRST", Ordinal = 0 };
        var entryInput = new BirParameter { Name = "entry", Type = type };
        var nameInput = new BirParameter { Name = "name", Type = new TypeNode.Fqn("kotlin.String") };
        var ordinal = new BirEnumOrdinal { Type = type, E = new BirLocal { Binding = entryInput.Binding } };
        var values = new BirEnumValues { Type = type };
        var input = new BirCallStatic {
            Target = BirStaticTarget.Kotlin("sourceName", owner: new TypeNode.Fqn("Probe")),
            Method = "sourceName", Args = Array.Empty<IBirExpression>(), Ret = new TypeNode.Fqn("kotlin.String") };
        var parse = new BirEnumParse { Type = type, Arg = input };
        var genericParse = new BirEnumParse { Type = new TypeNode.Tv("method", 0), Arg = new BirLocal { Binding = nameInput.Binding } };
        var statements = new IBirStatement[] { new BirExpressionStatement { Expr = entry }, new BirExpressionStatement { Expr = ordinal },
            new BirExpressionStatement { Expr = values }, new BirExpressionStatement { Expr = parse }, new BirExpressionStatement { Expr = genericParse } };
        var method = new BirFunctionDeclaration { Name = "use", DeclarationId = "enum:use", Params = new[] { entryInput, nameInput },
            TypeParams = new[] { new BirTypeParameter { Name = "T" } }, Body = statements };
        var file = new BirFileDeclaration { FileClass = "EnumProbe", Methods = new[] { method }, Types = Array.Empty<IBirTypeDeclaration>() };
        if (!Apply(file, refs, rich, new HashSet<string>(), maps, maps, (_, _, _, _, _) => false)
            || !ReferenceEquals(((BirExpressionStatement)statements[0]).Expr.Value, entry)
            || entry.Underlying.Value != "System.UInt64" || entry.PhysicalValue.Value != "18446744073709551615"
            || ordinal.E.Value is not BirCast { Type.Value: TypeNode.Fqn { Name: "Sparse" }, E.Value: BirLocal ordinalRead }
            || ordinalRead.Binding.Value != entryInput.Binding.Value
            || !ordinal.Values.Value.Select(value => value.PhysicalValue.Value).SequenceEqual(new[] { "18446744073709551615", "18446744073709551615", "0" })
            || !values.Values.Value.Select(value => value.Ordinal.Value).SequenceEqual(new[] { 0, 1, 2 })
            || ReferenceEquals(ordinal.Values.Value[0], values.Values.Value[0]))
            throw new InvalidOperationException("Typed enum value tables lost unsigned bits, aliases, declaration order or independent ownership");
        var block = ((BirExpressionStatement)statements[3]).Expr.Value as BirValueBlock;
        if (block?.Stmts.Value is not [BirVariable { Init.Value: BirCallStatic { Method.Value: "sourceName" } } temporary]
            || ReferenceEquals(temporary.Init.Value, input))
            throw new InvalidOperationException("Typed enum parse did not snapshot the original name once");
        var current = block.Result.Value;
        foreach (var expected in metadata.Entries)
        {
            if (current is not BirConditional branch || branch.Cond.Value is not BirObjectEquals {
                    Lhs.Value: BirLocal local, Rhs.Value: BirConstant { Value.Value: BirLiteral.TextLiteral literal } }
                || local.Binding.Value != temporary.Binding.Value || literal.Value != expected.Name
                || branch.Then.Value is not BirEnumValue physical || physical.PhysicalValue.Value != expected.PhysicalValue)
                throw new InvalidOperationException("Typed enum parse changed the exact name comparison/declaration order");
            current = branch.Else.Value;
        }
        if (current is not BirThrowExpression { Value.Value: BirNew { Type.Value: TypeNode.Fqn { Name: "kotlin.IllegalArgumentException" },
                ConstructorDeclarationId.Value: "kotlin.IllegalArgumentException:<init>(message)" } }
            || ((BirExpressionStatement)statements[4]).Expr.Value is not BirCast { E.Value: BirCallStatic {
                RuntimeStaticSlot: { Name: "kotlinEnumValueOf",
                    Parameters: [TypeNode.Fqn { Name: "System.Object" }, TypeNode.Fqn { Name: "System.String" }],
                    Return: TypeNode.Fqn { Name: "System.Object" } },
                Args.Value: [BirClassReference { Type.Value: TypeNode.Tv { Scope: "method", I: 0 } }, BirLocal nameRead] } }
            || nameRead.Binding.Value != nameInput.Binding.Value)
            throw new InvalidOperationException("Typed enum parse lost its Kotlin failure or runtime generic frame");
        var evaluations = 0;
        file.Visit(node => { if (node is BirCallStatic { Method.Value: "sourceName" }) evaluations++; });
        if (evaluations != 1) throw new InvalidOperationException("Typed enum parse evaluates its name more than once");
        var any = new TypeNode.Fqn("kotlin.Any");
        var runtime = new BirFileDeclaration { FileClass = "DotKt.Runtime.CompilerServices.EnumRuntimeKt",
            Methods = new[] { new BirFunctionDeclaration {
                Name = "kotlinEnumValueOf", DeclarationId = "parse", Static = true, Ret = any,
                Params = new[] { new BirParameter { Type = any }, new BirParameter { Type = nameInput.Type } },
            } } };
        LocalRuntimeStaticCalls.PublishReferences(new BirInlinePayload { Body = method.Body }, new SourceHelperBinder([runtime], null));
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer)) { file.WriteJson(writer); writer.Flush(); }
        if (!ExecutableLocalBindings.AlphaEquivalent(file, BirGraphJson.ReadFile(buffer.WrittenSpan.ToArray()))
            || !ExecutableLocalBindings.AlphaEquivalent(file, BirFileCodec.Decode(BirFileCodec.Encode(file))))
            throw new InvalidOperationException("Typed enum operations lost current JSON or MessagePack facts");
    }
}
