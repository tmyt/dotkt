#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DotKt.Bir;

namespace DotKt.Cir;

public static class DeclarationSelfTest
{
    public static void Run()
    {
        // Serialization samples deliberately cover every record field, not a semantically executable program.
        // Real signature/body/MethodImpl emission is exercised by target-universe and the compiler corpus.
        var integer = new TypeNode.Fqn("System.Int32");
        var owner = new TypeNode.Fqn("Physical.Owner`1", [new TypeNode.Tv("type", 0)]);
        var reference = new MemberRefNode("method", "Physical", owner, "M", 1, integer,
            MemberRefNode.Instance, [integer]);
        var constructor = new MemberRefNode("ctor", "Physical", new TypeNode.Fqn("Physical.Attribute"),
            ".ctor", 0, MemberRefNode.Void, MemberRefNode.Instance, []);
        var attribute = new AttributeApplication(new TypeNode.Fqn("Physical.Attribute"), [], [], true, "Physical", constructor);
        var attributes = new[] { attribute };
        var position = new CirSourcePosition { F = "λ.kt", L = 0, C = 7 };
        var modifiers = new CirModifiers {
            Inline = true, Infix = true, Operator = true, Tailrec = true, External = true, Ext = true,
            ExtensionReceiver = true, Override = true, Abstract = true, Open = true, Suspend = true,
            Data = true, Sealed = true, Inner = true, Enum = true, Fun = true, Annotation = true, Value = true,
            Object = true, Const = true, Lateinit = true, Vararg = true, Noinline = true, Crossinline = true,
            InlineOnly = true, Context = true,
        };
        var generic = new CirTypeParameter { Name = "T", Variance = "out",
            Constraints = new TypeNode[] { new TypeNode.Fqn("System.IDisposable"), new TypeNode.Tv("type", 1) },
            SpecialConstraints = new[] { "class", "new" }, Attrs = attributes };
        var parameter = new CirParameter { Name = "value", Type = integer, Mods = modifiers,
            Default = new AttributeArgument.Int32Value(-19), Attrs = attributes,
            NullableFlags = new[] { 1, 2 }, SuspendFnType = owner, CtxFnType = 2 };
        var descriptor = new CirMethodImpl { Owner = owner, Member = "M", Arity = 1, Params = [integer],
            Ret = integer, TypeParams = new[] { generic }, MemberRef = reference };
        var localDescriptor = descriptor with { MemberRef = default, LocalMethodDefinitionSlot = 3 };
        var import = new CirPInvoke { Module = "physical", EntryPoint = "entry", CallingConvention = "cdecl",
            CallingConventionType = integer, CharSet = "unicode", CharSetType = integer, ExactSpelling = false,
            SetLastError = true, PreserveSig = false, BestFitMapping = false, ThrowOnUnmappableChar = true,
            PseudoFields = ["EntryPoint"], AttributeCtorRef = constructor };
        var method = new CirMethod { DefinitionKey = "key-Method", Name = "M", Static = false, Override = true, Virtual = true,
            LocalMethodDefinitionSlot = 0,
            Abstract = false, Vis = "protected", Params = [parameter], Ret = integer,
            Body = new ICirStatement[] { new CirReturn { Value = new CirLocal {
                Operand = new CirStorageOperand { Kind = CirStorageKind.Argument, Index = 0 },
            } } },
            TypeParams = new[] { generic }, Attrs = attributes, EntryPoint = true, EntryPointAttrs = attributes, RetAttrs = attributes, Mods = modifiers,
            Pos = position, Generated = true, ClrFinal = false, SpecialName = false, HideBySig = true,
            ClrInterfaceSlotBridge = true, RequiresClrOverride = true, ClrOverrideRef = reference, SuspendBridge = false,
            ClrInterfaceImpls = new[] { descriptor, localDescriptor }, ClrBaseImpls = new[] { descriptor }, Extern = false,
            Pinvoke = import, BodyTerminates = true, IndependentAliasSlot = false, PhysicalSlotBridge = true,
            InlineBir = new byte[] { 0, 1, 128, 255 }, RetNothing = false, RetNullableFlags = new[] { 1, 2 },
            RetSuspendFnType = owner, SuspendRet = integer, RetCtxFnType = 1,
        };
        var ctor = new CirConstructor { DefinitionKey = "key-Constructor", Vis = "public", Params = [parameter],
            BaseArgs = Array.Empty<ICirExpression>(), ThisArgs = OptionalField<ICirExpression[]>.Null,
            DelegationSig = new TypeNode[] { integer }, Body = [],
            BaseCtorRef = constructor, LocalCtorIndex = 0, Attrs = attributes,
            PreStmts = Array.Empty<ICirStatement>(), Pos = position };
        var field = new CirField { DefinitionKey = "key-Field", Name = "F", Type = integer, Static = false, ReadOnly = false, InitOnly = false,
            Vis = "private", Init = new CirConstant { Type = integer, Value = new AttributeArgument.Int32Value(42) },
            Constant = new AttributeArgument.Int32Value(42), Volatile = false, Const = false, Lateinit = false,
            Attrs = attributes, NullableFlags = new[] { 2 }, SuspendFnType = owner, Pos = position, LocalFieldDefinitionSlot = 7 };
        var property = new CirProperty { Name = "P", Type = integer, GetSlot = 2, SetSlot = 3,
            Attrs = attributes, NullableFlags = new[] { 1 },
            SuspendFnType = owner, Mods = modifiers, Vis = "public", Recv = owner, Pos = position };
        var entry = new CirEnumEntry { Name = "Entry", Ordinal = 0, Underlying = "System.Int32",
            PhysicalValue = "-19", Attrs = attributes };
        var @event = new CirEvent { K = "clrEventDecl", Name = "Changed", DelegateType = new TypeNode.Fqn("Physical.Handler"),
            AddSlot = 0, RemoveSlot = 1, RaiseSlot = 2 };
        var type = new CirTypeDeclaration { DefinitionKey = "key-TypeDeclaration", Name = "Nested", TypeDefName = "PhysicalNested",
            Kind = CirTypeKind.Class, Vis = "internal",
            Generated = false, Abstract = false, Final = false, SpecialName = false, BeforeFieldInit = false,
            NestedIn = "Parent", Base = owner, Interfaces = new TypeNode[] { owner }, TypeParams = new[] { generic },
            CapturedTypeParams = new[] { generic }, Fields = new[] { field }, Ctors = new[] { ctor },
            Methods = new[] { method }, Properties = new[] { property }, Attrs = attributes, Mods = modifiers,
            Pos = position, ClrEvents = new[] { @event }, Underlying = integer,
            Entries = new[] { entry },
            ImplementationOnly = true };
        var resource = new CirLinkedResource { Name = "linked", Bytes = [1, 0, 0, 0, 0], TokenOffsets = [1],
            TokenKeys = ["key-Facade"], TryDeflate = true };
        var external = new CirDefinitionReference { DefinitionKey = "external", MemberRef = reference };
        var file = new CirFileDeclaration { FileClass = "Facade", DefinitionKey = "key-Facade", Methods = [method],
            DefinitionReferences = new[] { external },
            LinkedResources = new[] { resource },
            Fields = [field], Types = [type], Properties = new[] { property }, AssemblyAttrs = attributes,
            Attrs = attributes, WellKnownRefs = new Dictionary<string, MemberRefNode> { ["physical"] = reference }, Pos = position };
        var json = DeclarationJson.Write(file);
        var read = DeclarationJson.Read(Encoding.UTF8.GetBytes(json));
        if (DeclarationJson.Write(CirFileCodec.Decode(CirFileCodec.Encode(file))) != json)
            throw new Exception("CIR MessagePack changed a declaration, executable subtree or opaque byte payload");
        if (DeclarationJson.Write(read) != json || !read.Methods[0].InlineBir.Value.SequenceEqual(method.InlineBir.Value)
            || read.Methods[0].Body.Value[0] is not CirReturn
            || read.Types[0].Ctors.Value[0].ThisArgs.IsNull != true)
            throw new Exception("CIR declaration roundtrip changed a physical fact or executable subtree");
        foreach (var kind in Enum.GetValues<CirTypeKind>())
        {
            var variant = DeclarationJson.Read(Encoding.UTF8.GetBytes(DeclarationJson.Write(file with { Types = [type with { Kind = kind }] })));
            if (variant.Types[0].Kind != kind) throw new Exception("CIR declaration kind changed");
            if (CirFileCodec.Decode(CirFileCodec.Encode(variant)).Types[0].Kind != kind)
                throw new Exception("CIR MessagePack declaration kind changed");
        }
        // Record schema coverage uses actual serialized values, not reflection over the declarations alone.
        object[] records = [import, modifiers, file, type, generic, parameter, method, ctor, field, property,
            entry, descriptor, localDescriptor, @event, position, resource, external];
        foreach (var (name, fields) in DeclarationWireContract.Properties)
        {
            var observed = new HashSet<string>();
            foreach (var record in records.Where(value => value.GetType().Name == name))
            {
                using var encoded = JsonDocument.Parse(JsonSerializer.Serialize(record, record.GetType(), AttributeJson.Options));
                observed.UnionWith(encoded.RootElement.EnumerateObject().Select(pair => pair.Name));
                CheckNullFields(record);
            }
            if (!observed.SetEquals(fields))
                throw new Exception("CIR declaration schema field coverage mismatch: " + name);
        }
        Presence(file, field);
        var malformed = file with { Fields = [field with { Static = OptionalField<bool>.Null }] };
        try { DeclarationJson.Write(malformed); throw new Exception("Schema-forbidden declaration null was written"); }
        catch (JsonException) { }
        var brokenJson = JsonNode.Parse(json)!;
        brokenJson["fields"]![0]!["static"] = null;
        try { DeclarationJson.Read(Encoding.UTF8.GetBytes(brokenJson.ToJsonString()));
            throw new Exception("Schema-forbidden declaration null was read"); }
        catch (JsonException) { }
        // Descriptor consumption keys must survive an independent parse, including arrays and constraints.
        var independent = read.Methods[0].ClrInterfaceImpls.Value[0];
        if (!descriptor.Equals(independent) || descriptor.GetHashCode() != independent.GetHashCode()
            || descriptor.Equals(independent with { Arity = 2 })
            || !localDescriptor.Equals(read.Methods[0].ClrInterfaceImpls.Value[1])
            || localDescriptor.Equals(localDescriptor with { LocalMethodDefinitionSlot = 4 }))
            throw new Exception("CIR MethodImpl structural bookkeeping key changed");
        Console.WriteLine($"[CIR declarations] self-test OK ({records.Length} record shapes, presence, bodies, opaque bytes, structural descriptor keys)");
    }

    static void Presence(CirFileDeclaration file, CirField field)
    {
        var sample = file with { Fields = [field with { Name = "absent", Init = default },
            field with { Name = "null", Init = OptionalField<ICirExpression>.Null },
            field with { Name = "value", Init = field.Init }] };
        var read = DeclarationJson.Read(Encoding.UTF8.GetBytes(DeclarationJson.Write(sample)));
        var binary = CirFileCodec.Decode(CirFileCodec.Encode(sample));
        if (binary.Fields[0].Init.IsPresent || !binary.Fields[1].Init.IsNull || !binary.Fields[2].Init.HasValue)
            throw new Exception("CIR MessagePack absent/null/value distinction changed");
        if (read.Fields[0].Init.IsPresent || !read.Fields[1].Init.IsNull || !read.Fields[2].Init.HasValue)
            throw new Exception("CIR absent/null/value distinction changed");
        CheckNullFields(sample.Fields[1]);
        CheckNullFields(file.Types[0] with { Base = OptionalField<TypeNode>.Null });
        var accessor = file.Properties.Value[0] with { SetSlot = default };
        var propertyFile = file with { Properties = new[] { accessor } };
        var property = CirFileCodec.Decode(CirFileCodec.Encode(propertyFile)).Properties.Value[0];
        if (property.GetSlot.Value != accessor.GetSlot.Value || property.SetSlot.IsPresent)
            throw new Exception("CIR MessagePack changed the getter-only Property link");
    }

    static void CheckNullFields(object record)
    {
        var allowed = DeclarationWireContract.NullableProperties.Single(item => item.Name == record.GetType().Name).Fields;
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(record, record.GetType(), AttributeJson.Options));
        foreach (var field in document.RootElement.EnumerateObject())
            if (field.Value.ValueKind == JsonValueKind.Null && !allowed.Contains(field.Name))
                throw new Exception($"CIR serialized null contradicts its schema: {record.GetType().Name}.{field.Name}");
    }
}
