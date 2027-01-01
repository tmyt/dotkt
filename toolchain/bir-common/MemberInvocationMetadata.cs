#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using MessagePack;

namespace DotKt.Bir;

internal sealed record MemberInnerFactory(string Inner, string Declaration, int[] TypeArguments)
{
    internal const int BottomTypeArgument = -1;
}

internal readonly record struct MemberPhysicalFrame(int MethodArity, int OperandCount, int OwnerArity, bool Static);

internal sealed record MemberPlanFacet(int PrimaryIndex, TypeNode Bound, bool NativeArgument);

// The exact address operand supplies the construction by preorder ordinal;
// only the projected MethodDef's absolute argument positions cross the wire.
internal sealed record MemberLocationUse(int Operand, int Construction, int[] Parameters);

internal abstract record MemberInvocationPlan(MemberPlanFacet[] Facets)
{
    internal sealed record Method(MemberPlanFacet[] Facets, int[] Addresses, int[] NativeArguments,
        int[] ReferenceArguments, string? RepresentationDeclaration) : MemberInvocationPlan(Facets)
    {
        internal const int WeakWitnessWidth = 4;
        internal int[] RelatedArguments { get; init; } = [];
        internal MemberLocationUse[] LocationUses { get; init; } = [];
        internal int PrimaryArity(int physicalArity) => checked(physicalArity - Facets.Length - Addresses.Length
            - NativeArguments.Length - RelatedArguments.Length - WeakWitnessWidth * ReferenceArguments.Length);
        internal Method RewriteBoundTypes(Func<TypeNode, TypeNode> rewrite) => this with {
            Facets = Facets.Select(facet => facet with { Bound = rewrite(facet.Bound) }).ToArray(),
        };
    }

    internal sealed record Factory(int Primary, int Captured, MemberPlanFacet[] Facets) : MemberInvocationPlan(Facets);
}

internal static class MemberInvocationCodec
{
    internal static void Validate(MemberInnerFactory? inner, MemberInvocationPlan? plan, MemberPhysicalFrame? frame,
        MemberMetadataTarget target)
    {
        if (inner is null && plan is null) return;
        if (frame is not { MethodArity: >= 0, OperandCount: >= 0, OwnerArity: >= 0 } physical)
            throw new FormatException("invocation metadata requires the selected physical declaration frame");
        if (inner is not null && (string.IsNullOrEmpty(inner.Inner) || string.IsNullOrEmpty(inner.Declaration) ||
                inner.TypeArguments.Any(index => index < MemberInnerFactory.BottomTypeArgument || index >= physical.MethodArity)))
            throw new FormatException("invalid inner factory link or argument map");

        switch (plan)
        {
            case null: return;
            case MemberInvocationPlan.Method method:
                var primary = method.PrimaryArity(physical.MethodArity);
                if (primary < 0 || method.RepresentationDeclaration is { Length: 0 })
                    throw new FormatException("invalid projected method frame");
                CheckIndices(method.Addresses, physical.OperandCount);
                CheckIndices(method.NativeArguments, primary);
                // Several dependent constructions can use independent physical
                // arguments for the same source binder.
                if (method.RelatedArguments.Any(i => (uint)i >= (uint)primary))
                    throw new FormatException("invalid related invocation argument");
                if (method.LocationUses.Length != 0)
                {
                    var locationKeys = new HashSet<(int Operand, int Construction)>();
                    foreach (var use in method.LocationUses)
                        if (!method.Addresses.Contains(use.Operand) || use.Construction < 0 || use.Parameters.Length == 0 ||
                            use.Parameters.Any(i => (uint)i >= (uint)physical.MethodArity) ||
                            !locationKeys.Add((use.Operand, use.Construction)))
                            throw new FormatException("invalid projected location construction link");
                }
                CheckIndices(method.ReferenceArguments, primary);
                if (method.ReferenceArguments.Except(method.NativeArguments).Any())
                    throw new FormatException("projected reference witnesses require corresponding native arguments");
                CheckFacets(method.Facets, primary, physical.MethodArity, physical.OwnerArity);
                break;
            case MemberInvocationPlan.Factory factory:
                var constructor = target == MemberMetadataTarget.Constructor;
                var width = constructor ? physical.OwnerArity : physical.MethodArity;
                if (physical.Static == constructor || factory.Captured < 0 || factory.Primary < factory.Captured ||
                    factory.Primary > width || factory.Facets.Length != width - factory.Primary)
                    throw new FormatException("invalid projected factory frame");
                // Factory bounds use the constructed type's owner frame. The
                // static MethodDef has the same primaries as generic arguments.
                CheckFacets(factory.Facets, factory.Primary, 0, factory.Primary);
                break;
            default: throw new FormatException("unknown invocation plan");
        }
    }

    internal static void ValidateAddressOperands(MemberInvocationPlan.Method plan, IReadOnlyList<TypeNode> operands)
    {
        foreach (var index in plan.Addresses)
        {
            if ((uint)index >= (uint)operands.Count) throw new FormatException("invalid projected address operand index");
            var operand = operands[index];
            while (operand is TypeNode.Mod modifier) operand = modifier.Of;
            if (operand is not TypeNode.ByRef)
                throw new FormatException("projected address operand is not a managed reference");
        }
    }

    private static void CheckIndices(int[] positions, int width)
    {
        if (positions.Any(index => (uint)index >= (uint)width) || positions.Distinct().Count() != positions.Length)
            throw new FormatException("invalid invocation plan indices");
    }

    private static void CheckFacets(MemberPlanFacet[] facets, int primary, int method, int owner)
    {
        foreach (var facet in facets)
        {
            if ((uint)facet.PrimaryIndex >= (uint)primary) throw new FormatException("invalid invocation facet primary index");
            DeclarationIdentityCodec.CheckSignatureVariables(facet.Bound, method, owner);
        }
    }

    internal static MemberInnerFactory ReadInner(ref MessagePackReader reader, Guid module)
    {
        if (reader.ReadMapHeader() != 3) throw new FormatException("invalid inner factory field count");
        string? inner = null, declaration = null;
        int[]? arguments = null;
        for (var i = 0; i < 3; i++)
        {
            switch (IrMessagePack.ReadString(ref reader))
            {
                case "inner" when inner is null: inner = IrMessagePack.ReadString(ref reader); break;
                case "declaration" when declaration is null: declaration = DefinitionOperands.Read(ref reader, module); break;
                case "typeArgs" when arguments is null: arguments = ReadVector(ref reader); break;
                default: throw new FormatException("unknown or duplicate inner factory field");
            }
        }
        return new(inner!, declaration!, arguments!);
    }

    internal static MemberInvocationPlan ReadPlan(ref MessagePackReader reader, Guid module)
    {
        var count = reader.ReadMapHeader();
        if (count is < 4 or > 8) throw new FormatException("invalid invocation plan field count");
        string? kind = null, declaration = null;
        int? primary = null, captured = null;
        int[]? addresses = null, native = null, reference = null, related = null;
        MemberPlanFacet[]? facets = null;
        MemberLocationUse[]? locationUses = null;
        for (var i = 0; i < count; i++)
        {
            switch (IrMessagePack.ReadString(ref reader))
            {
                case "kind" when kind is null: kind = IrMessagePack.ReadString(ref reader); break;
                case "representationDeclaration" when declaration is null: declaration = DefinitionOperands.Read(ref reader, module); break;
                case "primary" when primary is null: primary = reader.ReadInt32(); break;
                case "captured" when captured is null: captured = reader.ReadInt32(); break;
                case "addresses" when addresses is null: addresses = ReadVector(ref reader); break;
                case "nativeArguments" when native is null: native = ReadVector(ref reader); break;
                case "relatedArguments" when related is null: related = ReadVector(ref reader); break;
                case "referenceArguments" when reference is null: reference = ReadVector(ref reader); break;
                case "locationUses" when locationUses is null: locationUses = ReadLocationUses(ref reader); break;
                case "facets" when facets is null: facets = ReadFacets(ref reader); break;
                default: throw new FormatException("unknown or duplicate invocation plan field");
            }
        }
        if (facets is not null)
        {
            if (kind == "method" && addresses is not null && native is not null && reference is not { Length: 0 } &&
                related is not { Length: 0 } && locationUses is not { Length: 0 } && primary is null && captured is null)
                return new MemberInvocationPlan.Method(facets, addresses, native, reference ?? [], declaration)
                    { RelatedArguments = related ?? [], LocationUses = locationUses ?? [] };
            if (kind == "factory" && primary is int width && captured is int prefix &&
                addresses is null && native is null && reference is null && related is null && locationUses is null && declaration is null)
                return new MemberInvocationPlan.Factory(width, prefix, facets);
        }
        throw new FormatException("invalid invocation plan shape");
    }

    private static int ArrayLength(ref MessagePackReader reader)
    {
        var count = reader.ReadArrayHeader();
        return count <= reader.Sequence.Length - reader.Consumed ? count : throw new FormatException("invalid invocation vector length");
    }

    private static int[] ReadVector(ref MessagePackReader reader)
    {
        var result = new int[ArrayLength(ref reader)];
        for (var i = 0; i < result.Length; i++) result[i] = reader.ReadInt32();
        return result;
    }

    private static MemberLocationUse[] ReadLocationUses(ref MessagePackReader reader)
    {
        var result = new MemberLocationUse[ArrayLength(ref reader)];
        for (var i = 0; i < result.Length; i++)
        {
            if (reader.ReadArrayHeader() != 3) throw new FormatException("invalid projected location construction link");
            result[i] = new(reader.ReadInt32(), reader.ReadInt32(), ReadVector(ref reader));
        }
        return result;
    }

    private static MemberPlanFacet[] ReadFacets(ref MessagePackReader reader)
    {
        var result = new MemberPlanFacet[ArrayLength(ref reader)];
        for (var i = 0; i < result.Length; i++)
        {
            if (reader.ReadArrayHeader() != 3) throw new FormatException("invalid invocation facet");
            result[i] = new(reader.ReadInt32(), TypeNodeMessagePack.Read(ref reader), reader.ReadBoolean());
        }
        return result;
    }

    internal static void WriteInner(ref MessagePackWriter writer, MemberInnerFactory value, DefinitionOperands? operands)
    {
        writer.WriteMapHeader(3);
        writer.Write("inner"); IrMessagePack.WriteString(ref writer, value.Inner);
        writer.Write("declaration"); DefinitionOperands.Write(ref writer, value.Declaration, operands);
        WriteVector(ref writer, "typeArgs", value.TypeArguments);
    }

    internal static void WritePlan(ref MessagePackWriter writer, MemberInvocationPlan value, DefinitionOperands? operands)
    {
        switch (value)
        {
            case MemberInvocationPlan.Method method:
                writer.WriteMapHeader(4 + (method.RepresentationDeclaration is null ? 0 : 1) +
                    (method.ReferenceArguments.Length == 0 ? 0 : 1) + (method.RelatedArguments.Length == 0 ? 0 : 1) +
                    (method.LocationUses.Length == 0 ? 0 : 1));
                writer.Write("kind"); writer.Write("method");
                if (method.RepresentationDeclaration is { } declaration)
                { writer.Write("representationDeclaration"); DefinitionOperands.Write(ref writer, declaration, operands); }
                WriteFacets(ref writer, method.Facets);
                WriteVector(ref writer, "addresses", method.Addresses);
                WriteVector(ref writer, "nativeArguments", method.NativeArguments);
                if (method.RelatedArguments.Length != 0) WriteVector(ref writer, "relatedArguments", method.RelatedArguments);
                if (method.ReferenceArguments.Length != 0) WriteVector(ref writer, "referenceArguments", method.ReferenceArguments);
                if (method.LocationUses.Length != 0) WriteLocationUses(ref writer, method.LocationUses);
                break;
            case MemberInvocationPlan.Factory factory:
                writer.WriteMapHeader(4);
                writer.Write("kind"); writer.Write("factory");
                writer.Write("primary"); writer.Write(factory.Primary);
                writer.Write("captured"); writer.Write(factory.Captured);
                WriteFacets(ref writer, factory.Facets);
                break;
            default: throw new FormatException("unknown invocation plan");
        }
    }

    private static void WriteVector(ref MessagePackWriter writer, string name, int[] positions)
    {
        writer.Write(name);
        WriteVector(ref writer, positions);
    }

    private static void WriteVector(ref MessagePackWriter writer, int[] positions)
    {
        writer.WriteArrayHeader(positions.Length);
        foreach (var position in positions) writer.Write(position);
    }

    private static void WriteLocationUses(ref MessagePackWriter writer, MemberLocationUse[] uses)
    {
        writer.Write("locationUses"); writer.WriteArrayHeader(uses.Length);
        foreach (var use in uses)
        {
            writer.WriteArrayHeader(3); writer.Write(use.Operand); writer.Write(use.Construction);
            WriteVector(ref writer, use.Parameters);
        }
    }

    private static void WriteFacets(ref MessagePackWriter writer, MemberPlanFacet[] facets)
    {
        writer.Write("facets"); writer.WriteArrayHeader(facets.Length);
        foreach (var facet in facets)
        {
            writer.WriteArrayHeader(3); writer.Write(facet.PrimaryIndex);
            TypeNodeMessagePack.Write(ref writer, facet.Bound); writer.Write(facet.NativeArgument);
        }
    }
}
