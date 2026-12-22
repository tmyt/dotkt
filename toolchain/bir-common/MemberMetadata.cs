#nullable enable
using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using MessagePack;

namespace DotKt.Bir;

internal enum MemberMetadataTarget { Method, Constructor, Field }

internal enum MethodRole { Inherited = 13, Projection = 14, Continuation = 15, ConstructorFactory = 16, ConstraintEntry = 17, ConstraintDispatch = 18, ConstructedDispatch = 19, InheritedProjection = 21 }
internal sealed record MethodLink(MethodRole Role, byte[] Rows, string[]? Sources = null)
{
    internal static bool SuppliesResult(MethodRole role) =>
        role is MethodRole.Projection or MethodRole.ConstraintEntry or MethodRole.ConstructedDispatch;

    internal int Row(int index = 0) =>
        System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(Rows.AsSpan(index * sizeof(int)));
}

[Flags]
internal enum MemberFlags
{
    None = 0, PhysicalParameterRoles = 1, NonPositionalSlots = 2, Suspend = 4,
    FacadeOpen = 16, FacadeAbstract = 32, InheritedPublicDeclaration = 64,
}

// Presence is an explicit association even without a distinct name or a target ID.
internal sealed record MemberOrigin(string? SourceDeclaration = null, string? Name = null, bool UseOwnName = false)
{
    internal string ResolveName(string physicalName, DeclarationIdentityMetadata? identity) =>
        UseOwnName ? identity?.DistinctName ?? throw new FormatException("origin has no own declaration name")
            : Name ?? physicalName;
}

internal abstract record MemberSuspendResult
{
    internal sealed record Literal(TypeNode Type) : MemberSuspendResult;
    internal sealed record SourceReturn : MemberSuspendResult;

    internal TypeNode Resolve(DeclarationIdentityMetadata? identity) => this switch
    {
        Literal literal => literal.Type,
        SourceReturn => identity?.Signature?.ReturnType
            ?? throw new FormatException("suspend result has no own declaration signature"),
        _ => throw new InvalidOperationException("unknown suspend result reference"),
    };
}

// Missing name/role can only be filled by the owning PE's exact native property edge.
internal sealed record MemberPropertyAccessor(string? Name = null, string? Kind = null,
    string? Association = null, string? SourceAssociation = null, string? EventAdderId = null, bool Inherited = false,
    string? InheritedEventAdderKey = null)
{
    // The caller supplies the exact, unique MethodSemantics association from
    // the same owner. An absent association is not replaced by a synthetic ID.
    internal MemberPropertyAccessor Resolve(string? nativeName, string? nativeKind)
    {
        if (nativeKind is null && (Name is null || Kind is null || Association is null))
            throw new FormatException("property accessor without an exact native edge requires name, kind and association");
        if (nativeKind is not null && Kind is not null && Kind != nativeKind)
            throw new FormatException("property accessor role disagrees with its native edge");
        var kind = Kind ?? nativeKind;
        if ((EventAdderId is not null || Inherited) && kind != "get")
            throw new FormatException("property event association requires a getter");
        return this with { Name = Name ?? nativeName, Kind = kind };
    }
}

internal sealed record MemberPropertyStorage(string Owner, string Field);
internal sealed record MemberLateinitState(string Owner, string Declaration);
internal sealed record MemberCompanionExtension(TypeNode.Fqn Receiver, string Name, string Kind);

internal sealed record MemberMetadata(
    MemberFlags Flags = MemberFlags.None,
    string? Visibility = null,
    MemberOrigin? Origin = null,
    IReadOnlyDictionary<int, TypeNode[]>? Bounds = null,
    MemberSuspendResult? SuspendResult = null,
    MemberPropertyAccessor? Accessor = null,
    MemberPropertyStorage? Storage = null,
    MemberLateinitState? LateinitState = null,
    MemberCompanionExtension? CompanionExtension = null,
    string? ExtensionCore = null,
    MemberInnerFactory? InnerFactory = null,
    MemberInvocationPlan? InvocationPlan = null,
    SlotMetadata? FieldSlot = null,
    MethodLink? Link = null,
    DeclarationIdentityMetadata? Callable = null)
{
    internal bool IsEmpty => Flags == MemberFlags.None && Visibility is null && Origin is null &&
        Bounds is null && SuspendResult is null && Accessor is null && Storage is null &&
        LateinitState is null && CompanionExtension is null && ExtensionCore is null &&
        InnerFactory is null && InvocationPlan is null && FieldSlot is null && Link is null && Callable is null;
}

internal static class MemberMetadataCodec
{
    internal const string AttributeName = CompilerCarrierCatalog.Binding;
    private const int Flags = 0, Visibility = 1, Origin = 2, Bounds = 3, SuspendResult = 4;
    private const int Accessor = 5, Storage = 6, LateinitState = 7, CompanionExtension = 8, ExtensionCore = 9;
    private const int InnerFactory = 10, InvocationPlan = 11, FieldSlot = 12, Callable = 20, Last = (int)MethodRole.InheritedProjection;
    private const MemberFlags SupportedFlags = MemberFlags.PhysicalParameterRoles | MemberFlags.NonPositionalSlots | MemberFlags.Suspend |
        MemberFlags.FacadeOpen | MemberFlags.FacadeAbstract |
        MemberFlags.InheritedPublicDeclaration;

    internal static byte[] Encode(MemberMetadata value, MemberMetadataTarget target, int sourceArity = 0,
        MemberPhysicalFrame? physicalFrame = null, DefinitionOperands? operands = null)
    {
        Validate(value, target, sourceArity, physicalFrame);
        if (operands == null) return BirCarrier.EncodeMetadata(value,
            (ref MessagePackWriter writer, MemberMetadata facts) => Write(ref writer, facts, null));
        var writer = new MessagePackWriter(operands.Output);
        Write(ref writer, value, operands);
        writer.Flush();
        return operands.Output.WrittenSpan.ToArray();
    }

    internal static MemberMetadata Decode(string codec, byte[] content, MemberMetadataTarget target, int sourceArity = 0,
        MemberPhysicalFrame? physicalFrame = null, Guid module = default, int token = 0)
    {
        try
        {
            var reader = new MessagePackReader(BirCarrier.LogicalMessagePack(codec, content, BirCarrier.BindingV1));
            var count = reader.ReadMapHeader();
            if (count < 1 || count > Last + 1) throw new FormatException("invalid field count");
            var seen = 0;
            var flags = MemberFlags.None;
            string? visibility = null;
            MemberOrigin? origin = null;
            Dictionary<int, TypeNode[]>? bounds = null;
            MemberSuspendResult? suspendResult = null;
            MemberPropertyAccessor? accessor = null;
            MemberPropertyStorage? storage = null;
            MemberLateinitState? lateinitState = null;
            MemberCompanionExtension? companionExtension = null;
            string? extensionCore = null;
            MemberInnerFactory? innerFactory = null;
            MemberInvocationPlan? invocationPlan = null;
            SlotMetadata? fieldSlot = null;
            MethodLink? link = null;
            DeclarationIdentityMetadata? callable = null;
            for (var i = 0; i < count; i++)
            {
                var key = reader.ReadInt32();
                if (key is < 0 or > Last || (seen & (1 << key)) != 0)
                    throw new FormatException("unknown or duplicate field");
                seen |= 1 << key;
                switch (key)
                {
                    case Flags: flags = ReadFlags(ref reader); break;
                    case Visibility: visibility = IrMessagePack.ReadString(ref reader); break;
                    case Origin: origin = ReadOrigin(ref reader, module); break;
                    case Bounds: bounds = ReadBounds(ref reader, sourceArity); break;
                    case SuspendResult: suspendResult = ReadSuspendResult(ref reader); break;
                    case Accessor: accessor = ReadAccessor(ref reader, module); break;
                    case Storage: storage = ReadStorage(ref reader); break;
                    case LateinitState: lateinitState = ReadLateinitState(ref reader, module); break;
                    case CompanionExtension: companionExtension = ReadCompanionExtension(ref reader); break;
                    case ExtensionCore: extensionCore = IrMessagePack.ReadString(ref reader); break;
                    case InnerFactory: innerFactory = MemberInvocationCodec.ReadInner(ref reader, module); break;
                    case FieldSlot:
                        fieldSlot = SlotMetadataCodec.Decode(BirCarrier.BindingV1, reader.ReadRaw().ToArray(), SlotMetadataTarget.Field);
                        break;
                    case InvocationPlan: invocationPlan = MemberInvocationCodec.ReadPlan(ref reader, module); break;
                    case Callable:
                        callable = DeclarationIdentityCodec.Decode(BirCarrier.BindingV1, reader.ReadRaw().ToArray(),
                            physicalFrame?.MethodArity ?? sourceArity, target == MemberMetadataTarget.Constructor, $"{module:N}:{token:X8}");
                        sourceArity = callable.NullableFrame?.SourceArity ?? sourceArity;
                        break;
                    case (int)MethodRole.Inherited:
                    case (int)MethodRole.InheritedProjection:
                        var sources = new string[reader.ReadArrayHeader()];
                        for (var index = 0; index < sources.Length; ++index)
                            sources[index] = DefinitionOperands.Read(ref reader, module);
                        link = new((MethodRole)key, [], sources);
                        break;
                    case > FieldSlot: link = new((MethodRole)key, reader.ReadBytes()!.Value.ToArray()); break;
                }
            }
            if (!reader.End) throw new FormatException("trailing member data");
            var value = new MemberMetadata(flags, visibility, origin, bounds, suspendResult,
                accessor, storage, lateinitState, companionExtension, extensionCore, innerFactory, invocationPlan, fieldSlot, link, callable);
            Validate(value, target, sourceArity, physicalFrame);
            return value;
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or InvalidOperationException
            or OverflowException or NotSupportedException or EndOfStreamException or MessagePackSerializationException)
        {
            throw new InvalidDataException("malformed [KotlinMemberMetadata] payload: " + ex.Message, ex);
        }
    }

    private static void Validate(MemberMetadata value, MemberMetadataTarget target, int sourceArity,
        MemberPhysicalFrame? physicalFrame)
    {
        if (value.IsEmpty || sourceArity < 0 || (value.Flags & ~SupportedFlags) != 0)
            throw new FormatException("invalid member facts");
        if ((value.Flags & MemberFlags.Suspend) != 0 && value.SuspendResult is null &&
            !(value.Link is { Rows.Length: sizeof(int) } link && MethodLink.SuppliesResult(link.Role)))
            throw new FormatException("suspend member has no logical result");
        if (value.Visibility is not (null or "private" or "protected" or "internal" or "public"))
            throw new FormatException("invalid member visibility");
        var allowedFlags = target switch {
            MemberMetadataTarget.Field => MemberFlags.None,
            MemberMetadataTarget.Constructor => MemberFlags.NonPositionalSlots,
            _ => SupportedFlags,
        };
        if ((value.Flags & ~allowedFlags) != 0 || (target != MemberMetadataTarget.Method &&
            (value.Origin is not null || value.Bounds is not null || value.SuspendResult is not null ||
                value.Accessor is not null || value.Storage is not null || value.LateinitState is not null || value.ExtensionCore is not null ||
                value.InnerFactory is not null || value.InvocationPlan is not null)))
            throw new FormatException("member facts on an unsupported target");
        if (value.Origin is { } origin &&
            (origin.Name is { Length: 0 } || origin.SourceDeclaration is { Length: 0 } ||
                (origin.UseOwnName && origin.Name is not null)))
            throw new FormatException("invalid source origin");
        if (value.Bounds is { } bounds && (bounds.Count == 0 || bounds.Keys.Any(key => (uint)key >= (uint)sourceArity)))
            throw new FormatException("invalid method bound indices");
        if (value.Accessor is { } accessor &&
            (accessor == new MemberPropertyAccessor() || accessor.Kind is not (null or "get" or "set") ||
                accessor.Name is { Length: 0 } || accessor.Association is { Length: 0 } || accessor.SourceAssociation is { Length: 0 } ||
                accessor.EventAdderId is { Length: 0 } || ((accessor.EventAdderId is not null || accessor.Inherited) && accessor.Kind == "set") ||
                (accessor.InheritedEventAdderKey is not null &&
                    (!accessor.Inherited || accessor.InheritedEventAdderKey.Length == 0 || accessor.EventAdderId is not null))))
            throw new FormatException("invalid property accessor facts");
        if (value.Storage is { } storage && (string.IsNullOrEmpty(storage.Owner) || string.IsNullOrEmpty(storage.Field)))
            throw new FormatException("invalid property storage edge");
        if (value.LateinitState is { } state && (string.IsNullOrEmpty(state.Owner) || string.IsNullOrEmpty(state.Declaration)))
            throw new FormatException("invalid lateinit state edge");
        if (value.CompanionExtension is { } extension &&
            (extension.Receiver is not { Args: null } || string.IsNullOrEmpty(extension.Name) || (target switch {
                MemberMetadataTarget.Field => extension.Kind != "field",
                MemberMetadataTarget.Method => extension.Kind is not ("function" or "get" or "set"),
                _ => true,
            })))
            throw new FormatException("invalid companion extension facts");
        if (value.ExtensionCore is { Length: 0 }) throw new FormatException("empty extension core name");
        MemberInvocationCodec.Validate(value.InnerFactory, value.InvocationPlan, physicalFrame);
    }

    private static void Write(ref MessagePackWriter writer, MemberMetadata value, DefinitionOperands? operands)
    {
        writer.WriteMapHeader((value.Flags != MemberFlags.None ? 1 : 0) + (value.Visibility is null ? 0 : 1)
            + (value.Origin is null ? 0 : 1) + (value.Bounds is null ? 0 : 1) + (value.SuspendResult is null ? 0 : 1)
            + (value.Accessor is null ? 0 : 1) + (value.Storage is null ? 0 : 1) + (value.LateinitState is null ? 0 : 1)
            + (value.CompanionExtension is null ? 0 : 1) + (value.ExtensionCore is null ? 0 : 1)
            + (value.InnerFactory is null ? 0 : 1) + (value.InvocationPlan is null ? 0 : 1)
            + (value.FieldSlot is null ? 0 : 1) + (value.Link is null ? 0 : 1) + (value.Callable is null ? 0 : 1));
        if (value.Callable is { } callable)
        {
            writer.Write(Callable);
            DeclarationIdentityCodec.WriteFacts(ref writer, callable);
        }
        if (value.Flags != MemberFlags.None) { writer.Write(Flags); writer.Write((int)value.Flags); }
        if (value.Visibility is { } visibility) { writer.Write(Visibility); IrMessagePack.WriteString(ref writer, visibility); }
        if (value.Origin is { } origin)
        {
            writer.Write(Origin);
            writer.WriteMapHeader((origin.SourceDeclaration is null ? 0 : 1) + (origin.Name is null ? 0 : 1)
                + (origin.UseOwnName ? 1 : 0));
            if (origin.SourceDeclaration is { } id) { writer.Write("sourceDeclaration"); DefinitionOperands.Write(ref writer, id, operands); }
            if (origin.Name is { } name) { writer.Write("name"); IrMessagePack.WriteString(ref writer, name); }
            if (origin.UseOwnName) { writer.Write("useOwnName"); writer.Write(true); }
        }
        if (value.Bounds is { } bounds)
        {
            writer.Write(Bounds);
            writer.WriteMapHeader(bounds.Count);
            foreach (var (index, types) in bounds.OrderBy(pair => pair.Key))
            {
                writer.Write(index.ToString(CultureInfo.InvariantCulture));
                writer.WriteArrayHeader(types.Length);
                foreach (var type in types) TypeNodeMessagePack.Write(ref writer, type);
            }
        }
        if (value.SuspendResult is { } suspend)
        {
            writer.Write(SuspendResult);
            if (suspend is MemberSuspendResult.Literal literal) TypeNodeMessagePack.Write(ref writer, literal.Type);
            else if (suspend is MemberSuspendResult.SourceReturn) writer.Write(0);
            else throw new FormatException("invalid suspend result");
        }
        if (value.Accessor is { } accessor)
        {
            writer.Write(Accessor);
            writer.WriteMapHeader((accessor.Name is null ? 0 : 1) + (accessor.Kind is null ? 0 : 1) + (accessor.Association is null ? 0 : 1)
                + (accessor.SourceAssociation is null ? 0 : 1) + (accessor.EventAdderId is null ? 0 : 1)
                + (accessor.Inherited ? 1 : 0) + (accessor.InheritedEventAdderKey is null ? 0 : 1));
            WriteText(ref writer, "name", accessor.Name);
            WriteText(ref writer, "kind", accessor.Kind);
            WriteText(ref writer, "association", accessor.Association);
            WriteText(ref writer, "sourceAssociation", accessor.SourceAssociation);
            if (accessor.EventAdderId is { } adder)
            {
                writer.Write("eventAdderId");
                DefinitionOperands.Write(ref writer, adder, operands);
            }
            if (accessor.Inherited) { writer.Write("inherited"); writer.Write(true); }
            WriteText(ref writer, "inheritedEventAdderKey", accessor.InheritedEventAdderKey);
        }
        if (value.Storage is { } storage)
        {
            writer.Write(Storage);
            writer.WriteMapHeader(2);
            WriteText(ref writer, "owner", storage.Owner);
            WriteText(ref writer, "field", storage.Field);
        }
        if (value.LateinitState is { } state)
        {
            writer.Write(LateinitState);
            writer.WriteMapHeader(2);
            WriteText(ref writer, "owner", state.Owner);
            writer.Write("declaration"); DefinitionOperands.Write(ref writer, state.Declaration, operands);
        }
        if (value.CompanionExtension is { } extension)
        {
            writer.Write(CompanionExtension);
            writer.WriteMapHeader(3);
            writer.Write("receiver"); TypeNodeMessagePack.Write(ref writer, extension.Receiver);
            WriteText(ref writer, "name", extension.Name);
            WriteText(ref writer, "kind", extension.Kind);
        }
        if (value.ExtensionCore is { } core) { writer.Write(ExtensionCore); IrMessagePack.WriteString(ref writer, core); }
        if (value.InnerFactory is { } inner) { writer.Write(InnerFactory); MemberInvocationCodec.WriteInner(ref writer, inner, operands); }
        if (value.InvocationPlan is { } plan) { writer.Write(InvocationPlan); MemberInvocationCodec.WritePlan(ref writer, plan, operands); }
        if (value.FieldSlot is { } slot) { writer.Write(FieldSlot); SlotMetadataCodec.WriteField(ref writer, slot); }
        if (value.Link is { } link)
        {
            writer.Write((int)link.Role);
            if (link.Sources is { } sources)
            {
                writer.WriteArrayHeader(sources.Length);
                foreach (var source in sources) DefinitionOperands.Write(ref writer, source, operands);
            }
            else writer.Write(link.Rows);
        }
    }

    private static void WriteText(ref MessagePackWriter writer, string key, string? value)
    {
        if (value is null) return;
        writer.Write(key);
        IrMessagePack.WriteString(ref writer, value);
    }

    private static MemberPropertyAccessor ReadAccessor(ref MessagePackReader reader, Guid module)
    {
        var count = reader.ReadMapHeader();
        if (count is < 1 or > 7) throw new FormatException("invalid accessor field count");
        string? name = null, kind = null, association = null, source = null, eventAdderId = null, inheritedAdderKey = null;
        var inherited = false;
        for (var i = 0; i < count; i++)
            switch (IrMessagePack.ReadString(ref reader))
            {
                case "name" when name is null: name = IrMessagePack.ReadString(ref reader); break;
                case "kind" when kind is null: kind = IrMessagePack.ReadString(ref reader); break;
                case "association" when association is null: association = IrMessagePack.ReadString(ref reader); break;
                case "sourceAssociation" when source is null: source = IrMessagePack.ReadString(ref reader); break;
                case "eventAdderId" when eventAdderId is null: eventAdderId = DefinitionOperands.Read(ref reader, module); break;
                case "inherited" when !inherited && reader.ReadBoolean(): inherited = true; break;
                case "inheritedEventAdderKey" when inheritedAdderKey is null: inheritedAdderKey = IrMessagePack.ReadString(ref reader); break;
                default: throw new FormatException("unknown or duplicate accessor field");
            }
        return new(name, kind, association, source, eventAdderId, inherited, inheritedAdderKey);
    }

    private static MemberPropertyStorage ReadStorage(ref MessagePackReader reader)
    {
        if (reader.ReadMapHeader() != 2) throw new FormatException("invalid property storage field count");
        string? owner = null, field = null;
        for (var i = 0; i < 2; i++)
            switch (IrMessagePack.ReadString(ref reader))
            {
                case "owner" when owner is null: owner = IrMessagePack.ReadString(ref reader); break;
                case "field" when field is null: field = IrMessagePack.ReadString(ref reader); break;
                default: throw new FormatException("unknown or duplicate property storage field");
            }
        return new(owner ?? throw new FormatException("missing storage owner"), field ?? throw new FormatException("missing storage field"));
    }

    private static MemberLateinitState ReadLateinitState(ref MessagePackReader reader, Guid module)
    {
        if (reader.ReadMapHeader() != 2) throw new FormatException("invalid lateinit state field count");
        string? owner = null, declaration = null;
        for (var i = 0; i < 2; i++)
            switch (IrMessagePack.ReadString(ref reader))
            {
                case "owner" when owner is null: owner = IrMessagePack.ReadString(ref reader); break;
                case "declaration" when declaration is null: declaration = DefinitionOperands.Read(ref reader, module); break;
                default: throw new FormatException("unknown or duplicate lateinit state field");
            }
        return new(owner ?? throw new FormatException("missing lateinit state owner"),
            declaration ?? throw new FormatException("missing lateinit state declaration"));
    }

    private static MemberCompanionExtension ReadCompanionExtension(ref MessagePackReader reader)
    {
        if (reader.ReadMapHeader() != 3) throw new FormatException("invalid companion extension field count");
        TypeNode? receiver = null;
        string? name = null, kind = null;
        for (var i = 0; i < 3; i++)
            switch (IrMessagePack.ReadString(ref reader))
            {
                case "receiver" when receiver is null: receiver = TypeNodeMessagePack.Read(ref reader); break;
                case "name" when name is null: name = IrMessagePack.ReadString(ref reader); break;
                case "kind" when kind is null: kind = IrMessagePack.ReadString(ref reader); break;
                default: throw new FormatException("unknown or duplicate companion extension field");
            }
        return new(receiver as TypeNode.Fqn ?? throw new FormatException("companion extension receiver is not a classifier"),
            name ?? throw new FormatException("missing companion extension name"), kind ?? throw new FormatException("missing companion extension kind"));
    }

    private static MemberFlags ReadFlags(ref MessagePackReader reader)
    {
        var flags = (MemberFlags)reader.ReadInt32();
        return flags != MemberFlags.None && (flags & ~SupportedFlags) == 0
            ? flags : throw new FormatException("invalid member flags");
    }

    private static MemberOrigin ReadOrigin(ref MessagePackReader reader, Guid module)
    {
        var count = reader.ReadMapHeader();
        if (count > 2) throw new FormatException("invalid origin field count");
        string? id = null, name = null;
        var useOwnName = false;
        for (var i = 0; i < count; i++)
            switch (IrMessagePack.ReadString(ref reader))
            {
                case "sourceDeclaration" when id is null: id = DefinitionOperands.Read(ref reader, module); break;
                case "name" when name is null && !useOwnName: name = IrMessagePack.ReadString(ref reader); break;
                case "useOwnName" when name is null && !useOwnName && reader.ReadBoolean(): useOwnName = true; break;
                default: throw new FormatException("unknown, contradictory or duplicate origin field");
            }
        return new(id, name, useOwnName);
    }

    private static Dictionary<int, TypeNode[]> ReadBounds(ref MessagePackReader reader, int sourceArity)
    {
        var count = reader.ReadMapHeader();
        if (count < 1 || count > sourceArity) throw new FormatException("invalid method bound count");
        var bounds = new Dictionary<int, TypeNode[]>();
        for (var i = 0; i < count; i++)
        {
            var key = IrMessagePack.ReadString(ref reader);
            if (!int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var index) ||
                index.ToString(CultureInfo.InvariantCulture) != key || (uint)index >= (uint)sourceArity || bounds.ContainsKey(index))
                throw new FormatException("invalid or duplicate method bound index");
            var size = reader.ReadArrayHeader();
            if (size > reader.Sequence.Length - reader.Consumed) throw new FormatException("invalid method bound length");
            var types = new TypeNode[size];
            for (var j = 0; j < types.Length; j++) types[j] = TypeNodeMessagePack.Read(ref reader);
            bounds.Add(index, types);
        }
        return bounds;
    }

    private static MemberSuspendResult ReadSuspendResult(ref MessagePackReader reader)
    {
        if (reader.NextMessagePackType != MessagePackType.Integer)
            return new MemberSuspendResult.Literal(TypeNodeMessagePack.Read(ref reader));
        return reader.ReadInt32() == 0 ? new MemberSuspendResult.SourceReturn() :
            throw new FormatException("invalid suspend result reference");
    }
}
