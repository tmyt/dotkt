// Generated from docs/kotlin-typealias.schema.json; run scripts/generate-ir-model.py.
#nullable enable
using System;
using System.Collections.Generic;
using MessagePack;
namespace DotKt.Bir;

public static class SourceMetadataMessagePack
{
    public static SourceTypeAlias Read(ref MessagePackReader reader) => ReadSourceTypeAlias(ref reader);
    public static void Write(ref MessagePackWriter writer, SourceTypeAlias value) => WriteSourceTypeAlias(ref writer, value, 0);
    public static void Write(ref MessagePackWriter writer, SourceTypeAlias value, int depth) => WriteSourceTypeAlias(ref writer, value, depth);
    public static SourceCallable ReadCallable(ref MessagePackReader reader) => ReadSourceCallable(ref reader);
    public static void Write(ref MessagePackWriter writer, SourceCallable value) => WriteSourceCallable(ref writer, value, 0);
    public static void Write(ref MessagePackWriter writer, SourceCallable value, int depth) => WriteSourceCallable(ref writer, value, depth);
    public static SourceDeclarationAnnotations ReadDeclarationAnnotations(ref MessagePackReader reader) => ReadSourceDeclarationAnnotations(ref reader);
    public static void Write(ref MessagePackWriter writer, SourceDeclarationAnnotations value) => WriteSourceDeclarationAnnotations(ref writer, value, 0);
    public static void Write(ref MessagePackWriter writer, SourceDeclarationAnnotations value, int depth) => WriteSourceDeclarationAnnotations(ref writer, value, depth);

    private static SourceTypeAlias ReadSourceTypeAlias(ref MessagePackReader reader)
    {
        var count = ReadMap(ref reader);
        ulong seen = 0;
        string? packageName = default;
        string[]? ownerPath = default;
        string? name = default;
        string? visibility = default;
        SourceTypeParameter[]? typeParameters = default;
        SourceType? underlyingType = default;
        SourceType? expandedType = default;
        SourceAnnotation[]? annotations = default;
        for (var i = 0; i < count; i++)
        {
            switch (ReadText(ref reader))
            {
                case "packageName":
                    Seen(ref seen, 1UL);
                    packageName = ReadText(ref reader);
                    break;
                case "ownerPath":
                    Seen(ref seen, 2UL);
                    ownerPath = ReadArray(ref reader, ReadText);
                    break;
                case "name":
                    Seen(ref seen, 4UL);
                    name = ReadText(ref reader);
                    break;
                case "visibility":
                    Seen(ref seen, 8UL);
                    visibility = ReadText(ref reader);
                    break;
                case "typeParameters":
                    Seen(ref seen, 16UL);
                    typeParameters = ReadArray(ref reader, ReadSourceTypeParameter);
                    break;
                case "underlyingType":
                    Seen(ref seen, 32UL);
                    underlyingType = ReadSourceType(ref reader);
                    break;
                case "expandedType":
                    Seen(ref seen, 64UL);
                    expandedType = ReadSourceType(ref reader);
                    break;
                case "annotations":
                    Seen(ref seen, 128UL);
                    annotations = ReadArray(ref reader, ReadSourceAnnotation);
                    break;
                default: throw new FormatException();
            }
        }
        if ((seen & 255UL) != 255UL) throw new FormatException();
        reader.Depth--;
        return new SourceTypeAlias(packageName!, ownerPath!, name!, visibility!, typeParameters!, underlyingType!, expandedType!, annotations!);
    }

    private static void WriteSourceTypeAlias(ref MessagePackWriter writer, SourceTypeAlias value, int depth)
    {
        if (depth >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteMapHeader(8);
        writer.Write("packageName");
        IrMessagePack.WriteString(ref writer, value.PackageName);
        writer.Write("ownerPath");
        if (depth + 1 >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteArrayHeader(value.OwnerPath.Length);
        foreach (var item in value.OwnerPath)
        {
            IrMessagePack.WriteString(ref writer, item);
        }
        writer.Write("name");
        IrMessagePack.WriteString(ref writer, value.Name);
        writer.Write("visibility");
        IrMessagePack.WriteString(ref writer, value.Visibility);
        writer.Write("typeParameters");
        if (depth + 1 >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteArrayHeader(value.TypeParameters.Length);
        foreach (var item in value.TypeParameters)
        {
            WriteSourceTypeParameter(ref writer, item, depth + 2);
        }
        writer.Write("underlyingType");
        WriteSourceType(ref writer, value.UnderlyingType, depth + 1);
        writer.Write("expandedType");
        WriteSourceType(ref writer, value.ExpandedType, depth + 1);
        writer.Write("annotations");
        if (depth + 1 >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteArrayHeader(value.Annotations.Length);
        foreach (var item in value.Annotations)
        {
            WriteSourceAnnotation(ref writer, item, depth + 2);
        }
    }

    private static SourceDeclarationAnnotations ReadSourceDeclarationAnnotations(ref MessagePackReader reader)
    {
        var count = ReadMap(ref reader);
        ulong seen = 0;
        SourceAnnotationSite[]? sites = default;
        SourceClassifier? classifier = default;
        string? declarationId = default;
        SourceClassifier? fieldProperty = default;
        string? annotationDependencyVisibility = default;
        for (var i = 0; i < count; i++)
        {
            switch (ReadText(ref reader))
            {
                case "classifier":
                    Seen(ref seen, 1UL);
                    classifier = ReadSourceClassifier(ref reader);
                    break;
                case "declarationId":
                    Seen(ref seen, 2UL);
                    declarationId = ReadText(ref reader);
                    break;
                case "fieldProperty":
                    Seen(ref seen, 4UL);
                    fieldProperty = ReadSourceClassifier(ref reader);
                    break;
                case "sites":
                    Seen(ref seen, 8UL);
                    sites = ReadArray(ref reader, ReadSourceAnnotationSite);
                    break;
                case "annotationDependencyVisibility":
                    Seen(ref seen, 16UL);
                    annotationDependencyVisibility = ReadText(ref reader);
                    break;
                default: throw new FormatException();
            }
        }
        if ((seen & 8UL) != 8UL) throw new FormatException();
        reader.Depth--;
        return new SourceDeclarationAnnotations(sites!, classifier, declarationId, fieldProperty, annotationDependencyVisibility);
    }

    private static void WriteSourceDeclarationAnnotations(ref MessagePackWriter writer, SourceDeclarationAnnotations value, int depth)
    {
        if (depth >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteMapHeader(1 + (value.Classifier is null ? 0 : 1) + (value.DeclarationId is null ? 0 : 1) + (value.FieldProperty is null ? 0 : 1) + (value.AnnotationDependencyVisibility is null ? 0 : 1));
        if (value.Classifier is { } classifier)
        {
            writer.Write("classifier");
            WriteSourceClassifier(ref writer, classifier, depth + 1);
        }
        if (value.DeclarationId is { } declarationId)
        {
            writer.Write("declarationId");
            IrMessagePack.WriteString(ref writer, declarationId);
        }
        if (value.FieldProperty is { } fieldProperty)
        {
            writer.Write("fieldProperty");
            WriteSourceClassifier(ref writer, fieldProperty, depth + 1);
        }
        writer.Write("sites");
        if (depth + 1 >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteArrayHeader(value.Sites.Length);
        foreach (var item in value.Sites)
        {
            WriteSourceAnnotationSite(ref writer, item, depth + 2);
        }
        if (value.AnnotationDependencyVisibility is { } annotationDependencyVisibility)
        {
            writer.Write("annotationDependencyVisibility");
            IrMessagePack.WriteString(ref writer, annotationDependencyVisibility);
        }
    }

    private static SourceAnnotationSite ReadSourceAnnotationSite(ref MessagePackReader reader)
    {
        var count = ReadMap(ref reader);
        ulong seen = 0;
        string? site = default;
        SourceAnnotation[]? annotations = default;
        int? index = default;
        string? name = default;
        int[]? nativeOrder = default;
        string? nativeField = default;
        SourceExternalAnnotationRow[]? nativeExternal = default;
        SourceAnnotationArgumentOrder[]? nativeArgumentOrders = default;
        for (var i = 0; i < count; i++)
        {
            switch (ReadText(ref reader))
            {
                case "site":
                    Seen(ref seen, 1UL);
                    site = ReadText(ref reader);
                    break;
                case "index":
                    Seen(ref seen, 2UL);
                    index = reader.ReadInt32();
                    break;
                case "name":
                    Seen(ref seen, 4UL);
                    name = ReadText(ref reader);
                    break;
                case "annotations":
                    Seen(ref seen, 8UL);
                    annotations = ReadArray(ref reader, ReadSourceAnnotation);
                    break;
                case "nativeOrder":
                    Seen(ref seen, 16UL);
                    nativeOrder = ReadArray(ref reader, static (ref MessagePackReader item) => item.ReadInt32());
                    break;
                case "nativeField":
                    Seen(ref seen, 32UL);
                    nativeField = ReadText(ref reader);
                    break;
                case "nativeExternal":
                    Seen(ref seen, 64UL);
                    nativeExternal = ReadArray(ref reader, ReadSourceExternalAnnotationRow);
                    break;
                case "nativeArgumentOrders":
                    Seen(ref seen, 128UL);
                    nativeArgumentOrders = ReadArray(ref reader, ReadSourceAnnotationArgumentOrder);
                    break;
                default: throw new FormatException();
            }
        }
        if ((seen & 9UL) != 9UL) throw new FormatException();
        reader.Depth--;
        return new SourceAnnotationSite(site!, annotations!, index, name, nativeOrder, nativeField, nativeExternal, nativeArgumentOrders);
    }

    private static void WriteSourceAnnotationSite(ref MessagePackWriter writer, SourceAnnotationSite value, int depth)
    {
        if (depth >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteMapHeader(2 + (value.Index is null ? 0 : 1) + (value.Name is null ? 0 : 1) + (value.NativeOrder is null ? 0 : 1) + (value.NativeField is null ? 0 : 1) + (value.NativeExternal is null ? 0 : 1) + (value.NativeArgumentOrders is null ? 0 : 1));
        writer.Write("site");
        IrMessagePack.WriteString(ref writer, value.Site);
        if (value.Index is { } index)
        {
            writer.Write("index");
            writer.Write(index);
        }
        if (value.Name is { } name)
        {
            writer.Write("name");
            IrMessagePack.WriteString(ref writer, name);
        }
        writer.Write("annotations");
        if (depth + 1 >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteArrayHeader(value.Annotations.Length);
        foreach (var item in value.Annotations)
        {
            WriteSourceAnnotation(ref writer, item, depth + 2);
        }
        if (value.NativeOrder is { } nativeOrder)
        {
            writer.Write("nativeOrder");
            if (depth + 1 >= BirJson.MaxDepth) throw new FormatException();
            writer.WriteArrayHeader(nativeOrder.Length);
            foreach (var item in nativeOrder)
            {
                writer.Write(item);
            }
        }
        if (value.NativeField is { } nativeField)
        {
            writer.Write("nativeField");
            IrMessagePack.WriteString(ref writer, nativeField);
        }
        if (value.NativeExternal is { } nativeExternal)
        {
            writer.Write("nativeExternal");
            if (depth + 1 >= BirJson.MaxDepth) throw new FormatException();
            writer.WriteArrayHeader(nativeExternal.Length);
            foreach (var item in nativeExternal)
            {
                WriteSourceExternalAnnotationRow(ref writer, item, depth + 2);
            }
        }
        if (value.NativeArgumentOrders is { } nativeArgumentOrders)
        {
            writer.Write("nativeArgumentOrders");
            if (depth + 1 >= BirJson.MaxDepth) throw new FormatException();
            writer.WriteArrayHeader(nativeArgumentOrders.Length);
            foreach (var item in nativeArgumentOrders)
            {
                WriteSourceAnnotationArgumentOrder(ref writer, item, depth + 2);
            }
        }
    }

    private static SourceAnnotationArgumentOrder ReadSourceAnnotationArgumentOrder(ref MessagePackReader reader)
    {
        var count = ReadMap(ref reader);
        ulong seen = 0;
        int position = default;
        int[]? indices = default;
        for (var i = 0; i < count; i++)
        {
            switch (ReadText(ref reader))
            {
                case "position":
                    Seen(ref seen, 1UL);
                    position = reader.ReadInt32();
                    break;
                case "indices":
                    Seen(ref seen, 2UL);
                    indices = ReadArray(ref reader, static (ref MessagePackReader item) => item.ReadInt32());
                    break;
                default: throw new FormatException();
            }
        }
        if ((seen & 3UL) != 3UL) throw new FormatException();
        reader.Depth--;
        return new SourceAnnotationArgumentOrder(position, indices!);
    }

    private static void WriteSourceAnnotationArgumentOrder(ref MessagePackWriter writer, SourceAnnotationArgumentOrder value, int depth)
    {
        if (depth >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteMapHeader(2);
        writer.Write("position");
        writer.Write(value.Position);
        writer.Write("indices");
        if (depth + 1 >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteArrayHeader(value.Indices.Length);
        foreach (var item in value.Indices)
        {
            writer.Write(item);
        }
    }

    private static SourceExternalAnnotationRow ReadSourceExternalAnnotationRow(ref MessagePackReader reader)
    {
        var count = ReadMap(ref reader);
        ulong seen = 0;
        string? assembly = default;
        string? type = default;
        int occurrence = default;
        bool? pseudoParameterless = default;
        string[]? pseudoArgumentOrder = default;
        SourceAnnotationArgument? pseudoResidualArgument = default;
        for (var i = 0; i < count; i++)
        {
            switch (ReadText(ref reader))
            {
                case "assembly":
                    Seen(ref seen, 1UL);
                    assembly = ReadText(ref reader);
                    break;
                case "type":
                    Seen(ref seen, 2UL);
                    type = ReadText(ref reader);
                    break;
                case "occurrence":
                    Seen(ref seen, 4UL);
                    occurrence = reader.ReadInt32();
                    break;
                case "pseudoParameterless":
                    Seen(ref seen, 8UL);
                    pseudoParameterless = reader.ReadBoolean();
                    break;
                case "pseudoArgumentOrder":
                    Seen(ref seen, 16UL);
                    pseudoArgumentOrder = ReadArray(ref reader, ReadText);
                    break;
                case "pseudoResidualArgument":
                    Seen(ref seen, 32UL);
                    pseudoResidualArgument = ReadSourceAnnotationArgument(ref reader);
                    break;
                default: throw new FormatException();
            }
        }
        if ((seen & 7UL) != 7UL) throw new FormatException();
        reader.Depth--;
        return new SourceExternalAnnotationRow(assembly!, type!, occurrence, pseudoParameterless, pseudoArgumentOrder, pseudoResidualArgument);
    }

    private static void WriteSourceExternalAnnotationRow(ref MessagePackWriter writer, SourceExternalAnnotationRow value, int depth)
    {
        if (depth >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteMapHeader(3 + (value.PseudoParameterless is null ? 0 : 1) + (value.PseudoArgumentOrder is null ? 0 : 1) + (value.PseudoResidualArgument is null ? 0 : 1));
        writer.Write("assembly");
        IrMessagePack.WriteString(ref writer, value.Assembly);
        writer.Write("type");
        IrMessagePack.WriteString(ref writer, value.Type);
        writer.Write("occurrence");
        writer.Write(value.Occurrence);
        if (value.PseudoParameterless is { } pseudoParameterless)
        {
            writer.Write("pseudoParameterless");
            writer.Write(pseudoParameterless);
        }
        if (value.PseudoArgumentOrder is { } pseudoArgumentOrder)
        {
            writer.Write("pseudoArgumentOrder");
            if (depth + 1 >= BirJson.MaxDepth) throw new FormatException();
            writer.WriteArrayHeader(pseudoArgumentOrder.Length);
            foreach (var item in pseudoArgumentOrder)
            {
                IrMessagePack.WriteString(ref writer, item);
            }
        }
        if (value.PseudoResidualArgument is { } pseudoResidualArgument)
        {
            writer.Write("pseudoResidualArgument");
            WriteSourceAnnotationArgument(ref writer, pseudoResidualArgument, depth + 1);
        }
    }

    private static SourceCallable ReadSourceCallable(ref MessagePackReader reader)
    {
        var count = ReadMap(ref reader);
        ulong seen = 0;
        string? declarationId = default;
        string? name = default;
        int flags = default;
        SourceTypeParameter[]? typeParameters = default;
        int[]? reifiedParameters = default;
        SourceValueParameter[]? contextParameters = default;
        SourceValueParameter[]? valueParameters = default;
        SourceType? returnType = default;
        SourceType? receiverType = default;
        SourcePropertyAccessors? propertyAccessors = default;
        for (var i = 0; i < count; i++)
        {
            switch (ReadText(ref reader))
            {
                case "declarationId":
                    Seen(ref seen, 1UL);
                    declarationId = ReadText(ref reader);
                    break;
                case "name":
                    Seen(ref seen, 2UL);
                    name = ReadText(ref reader);
                    break;
                case "flags":
                    Seen(ref seen, 4UL);
                    flags = reader.ReadInt32();
                    break;
                case "typeParameters":
                    Seen(ref seen, 8UL);
                    typeParameters = ReadArray(ref reader, ReadSourceTypeParameter);
                    break;
                case "reifiedParameters":
                    Seen(ref seen, 16UL);
                    reifiedParameters = ReadArray(ref reader, static (ref MessagePackReader item) => item.ReadInt32());
                    break;
                case "receiverType":
                    Seen(ref seen, 32UL);
                    receiverType = ReadSourceType(ref reader);
                    break;
                case "contextParameters":
                    Seen(ref seen, 64UL);
                    contextParameters = ReadArray(ref reader, ReadSourceValueParameter);
                    break;
                case "valueParameters":
                    Seen(ref seen, 128UL);
                    valueParameters = ReadArray(ref reader, ReadSourceValueParameter);
                    break;
                case "returnType":
                    Seen(ref seen, 256UL);
                    returnType = ReadSourceType(ref reader);
                    break;
                case "propertyAccessors":
                    Seen(ref seen, 512UL);
                    propertyAccessors = ReadSourcePropertyAccessors(ref reader);
                    break;
                default: throw new FormatException();
            }
        }
        if ((seen & 479UL) != 479UL) throw new FormatException();
        reader.Depth--;
        return new SourceCallable(declarationId!, name!, flags, typeParameters!, reifiedParameters!, contextParameters!, valueParameters!, returnType!, receiverType, propertyAccessors);
    }

    private static void WriteSourceCallable(ref MessagePackWriter writer, SourceCallable value, int depth)
    {
        if (depth >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteMapHeader(8 + (value.ReceiverType is null ? 0 : 1) + (value.PropertyAccessors is null ? 0 : 1));
        writer.Write("declarationId");
        IrMessagePack.WriteString(ref writer, value.DeclarationId);
        writer.Write("name");
        IrMessagePack.WriteString(ref writer, value.Name);
        writer.Write("flags");
        writer.Write(value.Flags);
        writer.Write("typeParameters");
        if (depth + 1 >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteArrayHeader(value.TypeParameters.Length);
        foreach (var item in value.TypeParameters)
        {
            WriteSourceTypeParameter(ref writer, item, depth + 2);
        }
        writer.Write("reifiedParameters");
        if (depth + 1 >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteArrayHeader(value.ReifiedParameters.Length);
        foreach (var item in value.ReifiedParameters)
        {
            writer.Write(item);
        }
        if (value.ReceiverType is { } receiverType)
        {
            writer.Write("receiverType");
            WriteSourceType(ref writer, receiverType, depth + 1);
        }
        writer.Write("contextParameters");
        if (depth + 1 >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteArrayHeader(value.ContextParameters.Length);
        foreach (var item in value.ContextParameters)
        {
            WriteSourceValueParameter(ref writer, item, depth + 2);
        }
        writer.Write("valueParameters");
        if (depth + 1 >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteArrayHeader(value.ValueParameters.Length);
        foreach (var item in value.ValueParameters)
        {
            WriteSourceValueParameter(ref writer, item, depth + 2);
        }
        writer.Write("returnType");
        WriteSourceType(ref writer, value.ReturnType, depth + 1);
        if (value.PropertyAccessors is { } propertyAccessors)
        {
            writer.Write("propertyAccessors");
            WriteSourcePropertyAccessors(ref writer, propertyAccessors, depth + 1);
        }
    }

    private static SourcePropertyAccessors ReadSourcePropertyAccessors(ref MessagePackReader reader)
    {
        var count = ReadMap(ref reader);
        ulong seen = 0;
        int? getterFlags = default;
        int? setterFlags = default;
        SourceValueParameter? setterParameter = default;
        for (var i = 0; i < count; i++)
        {
            switch (ReadText(ref reader))
            {
                case "getterFlags":
                    Seen(ref seen, 1UL);
                    getterFlags = reader.ReadInt32();
                    break;
                case "setterFlags":
                    Seen(ref seen, 2UL);
                    setterFlags = reader.ReadInt32();
                    break;
                case "setterParameter":
                    Seen(ref seen, 4UL);
                    setterParameter = ReadSourceValueParameter(ref reader);
                    break;
                default: throw new FormatException();
            }
        }
        if ((seen & 0UL) != 0UL) throw new FormatException();
        reader.Depth--;
        return new SourcePropertyAccessors(getterFlags, setterFlags, setterParameter);
    }

    private static void WriteSourcePropertyAccessors(ref MessagePackWriter writer, SourcePropertyAccessors value, int depth)
    {
        if (depth >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteMapHeader(0 + (value.GetterFlags is null ? 0 : 1) + (value.SetterFlags is null ? 0 : 1) + (value.SetterParameter is null ? 0 : 1));
        if (value.GetterFlags is { } getterFlags)
        {
            writer.Write("getterFlags");
            writer.Write(getterFlags);
        }
        if (value.SetterFlags is { } setterFlags)
        {
            writer.Write("setterFlags");
            writer.Write(setterFlags);
        }
        if (value.SetterParameter is { } setterParameter)
        {
            writer.Write("setterParameter");
            WriteSourceValueParameter(ref writer, setterParameter, depth + 1);
        }
    }

    private static SourceValueParameter ReadSourceValueParameter(ref MessagePackReader reader)
    {
        var count = ReadMap(ref reader);
        ulong seen = 0;
        string? name = default;
        int flags = default;
        SourceType? type = default;
        SourceType? varargElementType = default;
        for (var i = 0; i < count; i++)
        {
            switch (ReadText(ref reader))
            {
                case "name":
                    Seen(ref seen, 1UL);
                    name = ReadText(ref reader);
                    break;
                case "flags":
                    Seen(ref seen, 2UL);
                    flags = reader.ReadInt32();
                    break;
                case "type":
                    Seen(ref seen, 4UL);
                    type = ReadSourceType(ref reader);
                    break;
                case "varargElementType":
                    Seen(ref seen, 8UL);
                    varargElementType = ReadSourceType(ref reader);
                    break;
                default: throw new FormatException();
            }
        }
        if ((seen & 7UL) != 7UL) throw new FormatException();
        reader.Depth--;
        return new SourceValueParameter(name!, flags, type!, varargElementType);
    }

    private static void WriteSourceValueParameter(ref MessagePackWriter writer, SourceValueParameter value, int depth)
    {
        if (depth >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteMapHeader(3 + (value.VarargElementType is null ? 0 : 1));
        writer.Write("name");
        IrMessagePack.WriteString(ref writer, value.Name);
        writer.Write("flags");
        writer.Write(value.Flags);
        writer.Write("type");
        WriteSourceType(ref writer, value.Type, depth + 1);
        if (value.VarargElementType is { } varargElementType)
        {
            writer.Write("varargElementType");
            WriteSourceType(ref writer, varargElementType, depth + 1);
        }
    }

    private static SourceClassifier ReadSourceClassifier(ref MessagePackReader reader)
    {
        var count = ReadMap(ref reader);
        ulong seen = 0;
        string? packageName = default;
        string[]? ownerPath = default;
        string? name = default;
        string? declaringAssembly = default;
        for (var i = 0; i < count; i++)
        {
            switch (ReadText(ref reader))
            {
                case "packageName":
                    Seen(ref seen, 1UL);
                    packageName = ReadText(ref reader);
                    break;
                case "ownerPath":
                    Seen(ref seen, 2UL);
                    ownerPath = ReadArray(ref reader, ReadText);
                    break;
                case "name":
                    Seen(ref seen, 4UL);
                    name = ReadText(ref reader);
                    break;
                case "declaringAssembly":
                    Seen(ref seen, 8UL);
                    declaringAssembly = ReadText(ref reader);
                    break;
                default: throw new FormatException();
            }
        }
        if ((seen & 7UL) != 7UL) throw new FormatException();
        reader.Depth--;
        return new SourceClassifier(packageName!, ownerPath!, name!, declaringAssembly);
    }

    private static void WriteSourceClassifier(ref MessagePackWriter writer, SourceClassifier value, int depth)
    {
        if (depth >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteMapHeader(3 + (value.DeclaringAssembly is null ? 0 : 1));
        writer.Write("packageName");
        IrMessagePack.WriteString(ref writer, value.PackageName);
        writer.Write("ownerPath");
        if (depth + 1 >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteArrayHeader(value.OwnerPath.Length);
        foreach (var item in value.OwnerPath)
        {
            IrMessagePack.WriteString(ref writer, item);
        }
        writer.Write("name");
        IrMessagePack.WriteString(ref writer, value.Name);
        if (value.DeclaringAssembly is { } declaringAssembly)
        {
            writer.Write("declaringAssembly");
            IrMessagePack.WriteString(ref writer, declaringAssembly);
        }
    }

    private static SourceTypeParameter ReadSourceTypeParameter(ref MessagePackReader reader)
    {
        var count = ReadMap(ref reader);
        ulong seen = 0;
        int id = default;
        string? name = default;
        string? variance = default;
        SourceType[]? bounds = default;
        SourceAnnotation[]? annotations = default;
        for (var i = 0; i < count; i++)
        {
            switch (ReadText(ref reader))
            {
                case "id":
                    Seen(ref seen, 1UL);
                    id = reader.ReadInt32();
                    break;
                case "name":
                    Seen(ref seen, 2UL);
                    name = ReadText(ref reader);
                    break;
                case "variance":
                    Seen(ref seen, 4UL);
                    variance = ReadText(ref reader);
                    break;
                case "bounds":
                    Seen(ref seen, 8UL);
                    bounds = ReadArray(ref reader, ReadSourceType);
                    break;
                case "annotations":
                    Seen(ref seen, 16UL);
                    annotations = ReadArray(ref reader, ReadSourceAnnotation);
                    break;
                default: throw new FormatException();
            }
        }
        if ((seen & 31UL) != 31UL) throw new FormatException();
        reader.Depth--;
        return new SourceTypeParameter(id, name!, variance!, bounds!, annotations!);
    }

    private static void WriteSourceTypeParameter(ref MessagePackWriter writer, SourceTypeParameter value, int depth)
    {
        if (depth >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteMapHeader(5);
        writer.Write("id");
        writer.Write(value.Id);
        writer.Write("name");
        IrMessagePack.WriteString(ref writer, value.Name);
        writer.Write("variance");
        IrMessagePack.WriteString(ref writer, value.Variance);
        writer.Write("bounds");
        if (depth + 1 >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteArrayHeader(value.Bounds.Length);
        foreach (var item in value.Bounds)
        {
            WriteSourceType(ref writer, item, depth + 2);
        }
        writer.Write("annotations");
        if (depth + 1 >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteArrayHeader(value.Annotations.Length);
        foreach (var item in value.Annotations)
        {
            WriteSourceAnnotation(ref writer, item, depth + 2);
        }
    }

    private static SourceType ReadSourceType(ref MessagePackReader reader) =>
        Discriminator(reader, "kind") switch
        {
            "class" => ReadSourceTypeClassType(ref reader),
            "alias" => ReadSourceTypeAliasType(ref reader),
            "parameter" => ReadSourceTypeParameterType(ref reader),
            _ => throw new FormatException(),
        };

    private static void WriteSourceType(ref MessagePackWriter writer, SourceType value, int depth)
    {
        switch (value)
        {
            case SourceType.ClassType node: WriteSourceTypeClassType(ref writer, node, depth); break;
            case SourceType.AliasType node: WriteSourceTypeAliasType(ref writer, node, depth); break;
            case SourceType.ParameterType node: WriteSourceTypeParameterType(ref writer, node, depth); break;
            default: throw new FormatException();
        }
    }

    private static SourceType.ClassType ReadSourceTypeClassType(ref MessagePackReader reader)
    {
        var count = ReadMap(ref reader);
        ulong seen = 0;
        SourceClassifier? classifier = default;
        bool nullable = default;
        bool suspend = default;
        bool definitelyNotNull = default;
        SourceTypeArgument[]? arguments = default;
        SourceAnnotation[]? annotations = default;
        SourceType? outerType = default;
        SourceType? abbreviatedType = default;
        SourceType? flexibleUpperBound = default;
        string? flexibleCapabilities = default;
        for (var i = 0; i < count; i++)
        {
            switch (ReadText(ref reader))
            {
                case "kind":
                    Seen(ref seen, 1UL);
                    if (ReadText(ref reader) != "class") throw new FormatException();
                    break;
                case "classifier":
                    Seen(ref seen, 2UL);
                    classifier = ReadSourceClassifier(ref reader);
                    break;
                case "nullable":
                    Seen(ref seen, 4UL);
                    nullable = reader.ReadBoolean();
                    break;
                case "suspend":
                    Seen(ref seen, 8UL);
                    suspend = reader.ReadBoolean();
                    break;
                case "definitelyNotNull":
                    Seen(ref seen, 16UL);
                    definitelyNotNull = reader.ReadBoolean();
                    break;
                case "arguments":
                    Seen(ref seen, 32UL);
                    arguments = ReadArray(ref reader, ReadSourceTypeArgument);
                    break;
                case "annotations":
                    Seen(ref seen, 64UL);
                    annotations = ReadArray(ref reader, ReadSourceAnnotation);
                    break;
                case "outerType":
                    Seen(ref seen, 128UL);
                    outerType = ReadSourceType(ref reader);
                    break;
                case "abbreviatedType":
                    Seen(ref seen, 256UL);
                    abbreviatedType = ReadSourceType(ref reader);
                    break;
                case "flexibleUpperBound":
                    Seen(ref seen, 512UL);
                    flexibleUpperBound = ReadSourceType(ref reader);
                    break;
                case "flexibleCapabilities":
                    Seen(ref seen, 1024UL);
                    flexibleCapabilities = ReadText(ref reader);
                    break;
                default: throw new FormatException();
            }
        }
        if ((seen & 127UL) != 127UL) throw new FormatException();
        reader.Depth--;
        return new SourceType.ClassType(classifier!, nullable, suspend, definitelyNotNull, arguments!, annotations!, outerType, abbreviatedType, flexibleUpperBound, flexibleCapabilities);
    }

    private static void WriteSourceTypeClassType(ref MessagePackWriter writer, SourceType.ClassType value, int depth)
    {
        if (depth >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteMapHeader(7 + (value.OuterType is null ? 0 : 1) + (value.AbbreviatedType is null ? 0 : 1) + (value.FlexibleUpperBound is null ? 0 : 1) + (value.FlexibleCapabilities is null ? 0 : 1));
        writer.Write("kind");
        writer.Write("class");
        writer.Write("classifier");
        WriteSourceClassifier(ref writer, value.Classifier, depth + 1);
        writer.Write("nullable");
        writer.Write(value.Nullable);
        writer.Write("suspend");
        writer.Write(value.Suspend);
        writer.Write("definitelyNotNull");
        writer.Write(value.DefinitelyNotNull);
        writer.Write("arguments");
        if (depth + 1 >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteArrayHeader(value.Arguments.Length);
        foreach (var item in value.Arguments)
        {
            WriteSourceTypeArgument(ref writer, item, depth + 2);
        }
        writer.Write("annotations");
        if (depth + 1 >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteArrayHeader(value.Annotations.Length);
        foreach (var item in value.Annotations)
        {
            WriteSourceAnnotation(ref writer, item, depth + 2);
        }
        if (value.OuterType is { } outerType)
        {
            writer.Write("outerType");
            WriteSourceType(ref writer, outerType, depth + 1);
        }
        if (value.AbbreviatedType is { } abbreviatedType)
        {
            writer.Write("abbreviatedType");
            WriteSourceType(ref writer, abbreviatedType, depth + 1);
        }
        if (value.FlexibleUpperBound is { } flexibleUpperBound)
        {
            writer.Write("flexibleUpperBound");
            WriteSourceType(ref writer, flexibleUpperBound, depth + 1);
        }
        if (value.FlexibleCapabilities is { } flexibleCapabilities)
        {
            writer.Write("flexibleCapabilities");
            IrMessagePack.WriteString(ref writer, flexibleCapabilities);
        }
    }

    private static SourceType.AliasType ReadSourceTypeAliasType(ref MessagePackReader reader)
    {
        var count = ReadMap(ref reader);
        ulong seen = 0;
        SourceClassifier? classifier = default;
        bool nullable = default;
        bool suspend = default;
        bool definitelyNotNull = default;
        SourceTypeArgument[]? arguments = default;
        SourceAnnotation[]? annotations = default;
        SourceType? outerType = default;
        SourceType? abbreviatedType = default;
        SourceType? flexibleUpperBound = default;
        string? flexibleCapabilities = default;
        for (var i = 0; i < count; i++)
        {
            switch (ReadText(ref reader))
            {
                case "kind":
                    Seen(ref seen, 1UL);
                    if (ReadText(ref reader) != "alias") throw new FormatException();
                    break;
                case "classifier":
                    Seen(ref seen, 2UL);
                    classifier = ReadSourceClassifier(ref reader);
                    break;
                case "nullable":
                    Seen(ref seen, 4UL);
                    nullable = reader.ReadBoolean();
                    break;
                case "suspend":
                    Seen(ref seen, 8UL);
                    suspend = reader.ReadBoolean();
                    break;
                case "definitelyNotNull":
                    Seen(ref seen, 16UL);
                    definitelyNotNull = reader.ReadBoolean();
                    break;
                case "arguments":
                    Seen(ref seen, 32UL);
                    arguments = ReadArray(ref reader, ReadSourceTypeArgument);
                    break;
                case "annotations":
                    Seen(ref seen, 64UL);
                    annotations = ReadArray(ref reader, ReadSourceAnnotation);
                    break;
                case "outerType":
                    Seen(ref seen, 128UL);
                    outerType = ReadSourceType(ref reader);
                    break;
                case "abbreviatedType":
                    Seen(ref seen, 256UL);
                    abbreviatedType = ReadSourceType(ref reader);
                    break;
                case "flexibleUpperBound":
                    Seen(ref seen, 512UL);
                    flexibleUpperBound = ReadSourceType(ref reader);
                    break;
                case "flexibleCapabilities":
                    Seen(ref seen, 1024UL);
                    flexibleCapabilities = ReadText(ref reader);
                    break;
                default: throw new FormatException();
            }
        }
        if ((seen & 127UL) != 127UL) throw new FormatException();
        reader.Depth--;
        return new SourceType.AliasType(classifier!, nullable, suspend, definitelyNotNull, arguments!, annotations!, outerType, abbreviatedType, flexibleUpperBound, flexibleCapabilities);
    }

    private static void WriteSourceTypeAliasType(ref MessagePackWriter writer, SourceType.AliasType value, int depth)
    {
        if (depth >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteMapHeader(7 + (value.OuterType is null ? 0 : 1) + (value.AbbreviatedType is null ? 0 : 1) + (value.FlexibleUpperBound is null ? 0 : 1) + (value.FlexibleCapabilities is null ? 0 : 1));
        writer.Write("kind");
        writer.Write("alias");
        writer.Write("classifier");
        WriteSourceClassifier(ref writer, value.Classifier, depth + 1);
        writer.Write("nullable");
        writer.Write(value.Nullable);
        writer.Write("suspend");
        writer.Write(value.Suspend);
        writer.Write("definitelyNotNull");
        writer.Write(value.DefinitelyNotNull);
        writer.Write("arguments");
        if (depth + 1 >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteArrayHeader(value.Arguments.Length);
        foreach (var item in value.Arguments)
        {
            WriteSourceTypeArgument(ref writer, item, depth + 2);
        }
        writer.Write("annotations");
        if (depth + 1 >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteArrayHeader(value.Annotations.Length);
        foreach (var item in value.Annotations)
        {
            WriteSourceAnnotation(ref writer, item, depth + 2);
        }
        if (value.OuterType is { } outerType)
        {
            writer.Write("outerType");
            WriteSourceType(ref writer, outerType, depth + 1);
        }
        if (value.AbbreviatedType is { } abbreviatedType)
        {
            writer.Write("abbreviatedType");
            WriteSourceType(ref writer, abbreviatedType, depth + 1);
        }
        if (value.FlexibleUpperBound is { } flexibleUpperBound)
        {
            writer.Write("flexibleUpperBound");
            WriteSourceType(ref writer, flexibleUpperBound, depth + 1);
        }
        if (value.FlexibleCapabilities is { } flexibleCapabilities)
        {
            writer.Write("flexibleCapabilities");
            IrMessagePack.WriteString(ref writer, flexibleCapabilities);
        }
    }

    private static SourceType.ParameterType ReadSourceTypeParameterType(ref MessagePackReader reader)
    {
        var count = ReadMap(ref reader);
        ulong seen = 0;
        int id = default;
        bool nullable = default;
        bool suspend = default;
        bool definitelyNotNull = default;
        SourceTypeArgument[]? arguments = default;
        SourceAnnotation[]? annotations = default;
        SourceType? outerType = default;
        SourceType? abbreviatedType = default;
        SourceType? flexibleUpperBound = default;
        string? flexibleCapabilities = default;
        for (var i = 0; i < count; i++)
        {
            switch (ReadText(ref reader))
            {
                case "kind":
                    Seen(ref seen, 1UL);
                    if (ReadText(ref reader) != "parameter") throw new FormatException();
                    break;
                case "id":
                    Seen(ref seen, 2UL);
                    id = reader.ReadInt32();
                    break;
                case "nullable":
                    Seen(ref seen, 4UL);
                    nullable = reader.ReadBoolean();
                    break;
                case "suspend":
                    Seen(ref seen, 8UL);
                    suspend = reader.ReadBoolean();
                    break;
                case "definitelyNotNull":
                    Seen(ref seen, 16UL);
                    definitelyNotNull = reader.ReadBoolean();
                    break;
                case "arguments":
                    Seen(ref seen, 32UL);
                    arguments = ReadArray(ref reader, ReadSourceTypeArgument);
                    break;
                case "annotations":
                    Seen(ref seen, 64UL);
                    annotations = ReadArray(ref reader, ReadSourceAnnotation);
                    break;
                case "outerType":
                    Seen(ref seen, 128UL);
                    outerType = ReadSourceType(ref reader);
                    break;
                case "abbreviatedType":
                    Seen(ref seen, 256UL);
                    abbreviatedType = ReadSourceType(ref reader);
                    break;
                case "flexibleUpperBound":
                    Seen(ref seen, 512UL);
                    flexibleUpperBound = ReadSourceType(ref reader);
                    break;
                case "flexibleCapabilities":
                    Seen(ref seen, 1024UL);
                    flexibleCapabilities = ReadText(ref reader);
                    break;
                default: throw new FormatException();
            }
        }
        if ((seen & 127UL) != 127UL) throw new FormatException();
        reader.Depth--;
        return new SourceType.ParameterType(id, nullable, suspend, definitelyNotNull, arguments!, annotations!, outerType, abbreviatedType, flexibleUpperBound, flexibleCapabilities);
    }

    private static void WriteSourceTypeParameterType(ref MessagePackWriter writer, SourceType.ParameterType value, int depth)
    {
        if (depth >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteMapHeader(7 + (value.OuterType is null ? 0 : 1) + (value.AbbreviatedType is null ? 0 : 1) + (value.FlexibleUpperBound is null ? 0 : 1) + (value.FlexibleCapabilities is null ? 0 : 1));
        writer.Write("kind");
        writer.Write("parameter");
        writer.Write("id");
        writer.Write(value.Id);
        writer.Write("nullable");
        writer.Write(value.Nullable);
        writer.Write("suspend");
        writer.Write(value.Suspend);
        writer.Write("definitelyNotNull");
        writer.Write(value.DefinitelyNotNull);
        writer.Write("arguments");
        if (depth + 1 >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteArrayHeader(value.Arguments.Length);
        foreach (var item in value.Arguments)
        {
            WriteSourceTypeArgument(ref writer, item, depth + 2);
        }
        writer.Write("annotations");
        if (depth + 1 >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteArrayHeader(value.Annotations.Length);
        foreach (var item in value.Annotations)
        {
            WriteSourceAnnotation(ref writer, item, depth + 2);
        }
        if (value.OuterType is { } outerType)
        {
            writer.Write("outerType");
            WriteSourceType(ref writer, outerType, depth + 1);
        }
        if (value.AbbreviatedType is { } abbreviatedType)
        {
            writer.Write("abbreviatedType");
            WriteSourceType(ref writer, abbreviatedType, depth + 1);
        }
        if (value.FlexibleUpperBound is { } flexibleUpperBound)
        {
            writer.Write("flexibleUpperBound");
            WriteSourceType(ref writer, flexibleUpperBound, depth + 1);
        }
        if (value.FlexibleCapabilities is { } flexibleCapabilities)
        {
            writer.Write("flexibleCapabilities");
            IrMessagePack.WriteString(ref writer, flexibleCapabilities);
        }
    }

    private static SourceTypeArgument ReadSourceTypeArgument(ref MessagePackReader reader) =>
        Discriminator(reader, "variance") switch
        {
            "inv" => ReadSourceTypeArgumentInvArgument(ref reader),
            "in" => ReadSourceTypeArgumentInArgument(ref reader),
            "out" => ReadSourceTypeArgumentOutArgument(ref reader),
            "star" => ReadSourceTypeArgumentStarArgument(ref reader),
            _ => throw new FormatException(),
        };

    private static void WriteSourceTypeArgument(ref MessagePackWriter writer, SourceTypeArgument value, int depth)
    {
        switch (value)
        {
            case SourceTypeArgument.InvArgument node: WriteSourceTypeArgumentInvArgument(ref writer, node, depth); break;
            case SourceTypeArgument.InArgument node: WriteSourceTypeArgumentInArgument(ref writer, node, depth); break;
            case SourceTypeArgument.OutArgument node: WriteSourceTypeArgumentOutArgument(ref writer, node, depth); break;
            case SourceTypeArgument.StarArgument node: WriteSourceTypeArgumentStarArgument(ref writer, node, depth); break;
            default: throw new FormatException();
        }
    }

    private static SourceTypeArgument.InvArgument ReadSourceTypeArgumentInvArgument(ref MessagePackReader reader)
    {
        var count = ReadMap(ref reader);
        ulong seen = 0;
        SourceType? type = default;
        for (var i = 0; i < count; i++)
        {
            switch (ReadText(ref reader))
            {
                case "variance":
                    Seen(ref seen, 1UL);
                    if (ReadText(ref reader) != "inv") throw new FormatException();
                    break;
                case "type":
                    Seen(ref seen, 2UL);
                    type = ReadSourceType(ref reader);
                    break;
                default: throw new FormatException();
            }
        }
        if ((seen & 3UL) != 3UL) throw new FormatException();
        reader.Depth--;
        return new SourceTypeArgument.InvArgument(type!);
    }

    private static void WriteSourceTypeArgumentInvArgument(ref MessagePackWriter writer, SourceTypeArgument.InvArgument value, int depth)
    {
        if (depth >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteMapHeader(2);
        writer.Write("variance");
        writer.Write("inv");
        writer.Write("type");
        WriteSourceType(ref writer, value.Type, depth + 1);
    }

    private static SourceTypeArgument.InArgument ReadSourceTypeArgumentInArgument(ref MessagePackReader reader)
    {
        var count = ReadMap(ref reader);
        ulong seen = 0;
        SourceType? type = default;
        for (var i = 0; i < count; i++)
        {
            switch (ReadText(ref reader))
            {
                case "variance":
                    Seen(ref seen, 1UL);
                    if (ReadText(ref reader) != "in") throw new FormatException();
                    break;
                case "type":
                    Seen(ref seen, 2UL);
                    type = ReadSourceType(ref reader);
                    break;
                default: throw new FormatException();
            }
        }
        if ((seen & 3UL) != 3UL) throw new FormatException();
        reader.Depth--;
        return new SourceTypeArgument.InArgument(type!);
    }

    private static void WriteSourceTypeArgumentInArgument(ref MessagePackWriter writer, SourceTypeArgument.InArgument value, int depth)
    {
        if (depth >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteMapHeader(2);
        writer.Write("variance");
        writer.Write("in");
        writer.Write("type");
        WriteSourceType(ref writer, value.Type, depth + 1);
    }

    private static SourceTypeArgument.OutArgument ReadSourceTypeArgumentOutArgument(ref MessagePackReader reader)
    {
        var count = ReadMap(ref reader);
        ulong seen = 0;
        SourceType? type = default;
        for (var i = 0; i < count; i++)
        {
            switch (ReadText(ref reader))
            {
                case "variance":
                    Seen(ref seen, 1UL);
                    if (ReadText(ref reader) != "out") throw new FormatException();
                    break;
                case "type":
                    Seen(ref seen, 2UL);
                    type = ReadSourceType(ref reader);
                    break;
                default: throw new FormatException();
            }
        }
        if ((seen & 3UL) != 3UL) throw new FormatException();
        reader.Depth--;
        return new SourceTypeArgument.OutArgument(type!);
    }

    private static void WriteSourceTypeArgumentOutArgument(ref MessagePackWriter writer, SourceTypeArgument.OutArgument value, int depth)
    {
        if (depth >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteMapHeader(2);
        writer.Write("variance");
        writer.Write("out");
        writer.Write("type");
        WriteSourceType(ref writer, value.Type, depth + 1);
    }

    private static SourceTypeArgument.StarArgument ReadSourceTypeArgumentStarArgument(ref MessagePackReader reader)
    {
        var count = ReadMap(ref reader);
        ulong seen = 0;
        for (var i = 0; i < count; i++)
        {
            switch (ReadText(ref reader))
            {
                case "variance":
                    Seen(ref seen, 1UL);
                    if (ReadText(ref reader) != "star") throw new FormatException();
                    break;
                default: throw new FormatException();
            }
        }
        if ((seen & 1UL) != 1UL) throw new FormatException();
        reader.Depth--;
        return new SourceTypeArgument.StarArgument();
    }

    private static void WriteSourceTypeArgumentStarArgument(ref MessagePackWriter writer, SourceTypeArgument.StarArgument value, int depth)
    {
        if (depth >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteMapHeader(1);
        writer.Write("variance");
        writer.Write("star");
    }

    private static SourceAnnotation ReadSourceAnnotation(ref MessagePackReader reader)
    {
        var count = ReadMap(ref reader);
        ulong seen = 0;
        SourceClassifier? classifier = default;
        SourceAnnotationArgument[]? arguments = default;
        for (var i = 0; i < count; i++)
        {
            switch (ReadText(ref reader))
            {
                case "classifier":
                    Seen(ref seen, 1UL);
                    classifier = ReadSourceClassifier(ref reader);
                    break;
                case "arguments":
                    Seen(ref seen, 2UL);
                    arguments = ReadArray(ref reader, ReadSourceAnnotationArgument);
                    break;
                default: throw new FormatException();
            }
        }
        if ((seen & 3UL) != 3UL) throw new FormatException();
        reader.Depth--;
        return new SourceAnnotation(classifier!, arguments!);
    }

    private static void WriteSourceAnnotation(ref MessagePackWriter writer, SourceAnnotation value, int depth)
    {
        if (depth >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteMapHeader(2);
        writer.Write("classifier");
        WriteSourceClassifier(ref writer, value.Classifier, depth + 1);
        writer.Write("arguments");
        if (depth + 1 >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteArrayHeader(value.Arguments.Length);
        foreach (var item in value.Arguments)
        {
            WriteSourceAnnotationArgument(ref writer, item, depth + 2);
        }
    }

    private static SourceAnnotationArgument ReadSourceAnnotationArgument(ref MessagePackReader reader)
    {
        var count = ReadMap(ref reader);
        ulong seen = 0;
        string? name = default;
        SourceAnnotationValue? value = default;
        for (var i = 0; i < count; i++)
        {
            switch (ReadText(ref reader))
            {
                case "name":
                    Seen(ref seen, 1UL);
                    name = ReadText(ref reader);
                    break;
                case "value":
                    Seen(ref seen, 2UL);
                    value = ReadSourceAnnotationValue(ref reader);
                    break;
                default: throw new FormatException();
            }
        }
        if ((seen & 3UL) != 3UL) throw new FormatException();
        reader.Depth--;
        return new SourceAnnotationArgument(name!, value!);
    }

    private static void WriteSourceAnnotationArgument(ref MessagePackWriter writer, SourceAnnotationArgument value, int depth)
    {
        if (depth >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteMapHeader(2);
        writer.Write("name");
        IrMessagePack.WriteString(ref writer, value.Name);
        writer.Write("value");
        WriteSourceAnnotationValue(ref writer, value.Value, depth + 1);
    }

    private static SourceAnnotationValue ReadSourceAnnotationValue(ref MessagePackReader reader) =>
        Discriminator(reader, "kind") switch
        {
            "byte" => ReadSourceAnnotationValueByteValue(ref reader),
            "char" => ReadSourceAnnotationValueCharValue(ref reader),
            "short" => ReadSourceAnnotationValueShortValue(ref reader),
            "int" => ReadSourceAnnotationValueIntValue(ref reader),
            "long" => ReadSourceAnnotationValueLongValue(ref reader),
            "boolean" => ReadSourceAnnotationValueBooleanValue(ref reader),
            "string" => ReadSourceAnnotationValueStringValue(ref reader),
            "float" => ReadSourceAnnotationValueFloatValue(ref reader),
            "double" => ReadSourceAnnotationValueDoubleValue(ref reader),
            "class" => ReadSourceAnnotationValueClassValue(ref reader),
            "enum" => ReadSourceAnnotationValueEnumValue(ref reader),
            "annotation" => ReadSourceAnnotationValueAnnotationValue(ref reader),
            "array" => ReadSourceAnnotationValueArrayValue(ref reader),
            _ => throw new FormatException(),
        };

    private static void WriteSourceAnnotationValue(ref MessagePackWriter writer, SourceAnnotationValue value, int depth)
    {
        switch (value)
        {
            case SourceAnnotationValue.ByteValue node: WriteSourceAnnotationValueByteValue(ref writer, node, depth); break;
            case SourceAnnotationValue.CharValue node: WriteSourceAnnotationValueCharValue(ref writer, node, depth); break;
            case SourceAnnotationValue.ShortValue node: WriteSourceAnnotationValueShortValue(ref writer, node, depth); break;
            case SourceAnnotationValue.IntValue node: WriteSourceAnnotationValueIntValue(ref writer, node, depth); break;
            case SourceAnnotationValue.LongValue node: WriteSourceAnnotationValueLongValue(ref writer, node, depth); break;
            case SourceAnnotationValue.BooleanValue node: WriteSourceAnnotationValueBooleanValue(ref writer, node, depth); break;
            case SourceAnnotationValue.StringValue node: WriteSourceAnnotationValueStringValue(ref writer, node, depth); break;
            case SourceAnnotationValue.FloatValue node: WriteSourceAnnotationValueFloatValue(ref writer, node, depth); break;
            case SourceAnnotationValue.DoubleValue node: WriteSourceAnnotationValueDoubleValue(ref writer, node, depth); break;
            case SourceAnnotationValue.ClassValue node: WriteSourceAnnotationValueClassValue(ref writer, node, depth); break;
            case SourceAnnotationValue.EnumValue node: WriteSourceAnnotationValueEnumValue(ref writer, node, depth); break;
            case SourceAnnotationValue.AnnotationValue node: WriteSourceAnnotationValueAnnotationValue(ref writer, node, depth); break;
            case SourceAnnotationValue.ArrayValue node: WriteSourceAnnotationValueArrayValue(ref writer, node, depth); break;
            default: throw new FormatException();
        }
    }

    private static SourceAnnotationValue.ByteValue ReadSourceAnnotationValueByteValue(ref MessagePackReader reader)
    {
        var count = ReadMap(ref reader);
        ulong seen = 0;
        bool unsigned = default;
        long value = default;
        for (var i = 0; i < count; i++)
        {
            switch (ReadText(ref reader))
            {
                case "unsigned":
                    Seen(ref seen, 1UL);
                    unsigned = reader.ReadBoolean();
                    break;
                case "kind":
                    Seen(ref seen, 2UL);
                    if (ReadText(ref reader) != "byte") throw new FormatException();
                    break;
                case "value":
                    Seen(ref seen, 4UL);
                    value = reader.ReadInt64();
                    break;
                default: throw new FormatException();
            }
        }
        if ((seen & 7UL) != 7UL) throw new FormatException();
        reader.Depth--;
        return new SourceAnnotationValue.ByteValue(unsigned, value);
    }

    private static void WriteSourceAnnotationValueByteValue(ref MessagePackWriter writer, SourceAnnotationValue.ByteValue value, int depth)
    {
        if (depth >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteMapHeader(3);
        writer.Write("unsigned");
        writer.Write(value.Unsigned);
        writer.Write("kind");
        writer.Write("byte");
        writer.Write("value");
        writer.Write(value.Value);
    }

    private static SourceAnnotationValue.CharValue ReadSourceAnnotationValueCharValue(ref MessagePackReader reader)
    {
        var count = ReadMap(ref reader);
        ulong seen = 0;
        bool unsigned = default;
        long value = default;
        for (var i = 0; i < count; i++)
        {
            switch (ReadText(ref reader))
            {
                case "unsigned":
                    Seen(ref seen, 1UL);
                    unsigned = reader.ReadBoolean();
                    break;
                case "kind":
                    Seen(ref seen, 2UL);
                    if (ReadText(ref reader) != "char") throw new FormatException();
                    break;
                case "value":
                    Seen(ref seen, 4UL);
                    value = reader.ReadInt64();
                    break;
                default: throw new FormatException();
            }
        }
        if ((seen & 7UL) != 7UL) throw new FormatException();
        reader.Depth--;
        return new SourceAnnotationValue.CharValue(unsigned, value);
    }

    private static void WriteSourceAnnotationValueCharValue(ref MessagePackWriter writer, SourceAnnotationValue.CharValue value, int depth)
    {
        if (depth >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteMapHeader(3);
        writer.Write("unsigned");
        writer.Write(value.Unsigned);
        writer.Write("kind");
        writer.Write("char");
        writer.Write("value");
        writer.Write(value.Value);
    }

    private static SourceAnnotationValue.ShortValue ReadSourceAnnotationValueShortValue(ref MessagePackReader reader)
    {
        var count = ReadMap(ref reader);
        ulong seen = 0;
        bool unsigned = default;
        long value = default;
        for (var i = 0; i < count; i++)
        {
            switch (ReadText(ref reader))
            {
                case "unsigned":
                    Seen(ref seen, 1UL);
                    unsigned = reader.ReadBoolean();
                    break;
                case "kind":
                    Seen(ref seen, 2UL);
                    if (ReadText(ref reader) != "short") throw new FormatException();
                    break;
                case "value":
                    Seen(ref seen, 4UL);
                    value = reader.ReadInt64();
                    break;
                default: throw new FormatException();
            }
        }
        if ((seen & 7UL) != 7UL) throw new FormatException();
        reader.Depth--;
        return new SourceAnnotationValue.ShortValue(unsigned, value);
    }

    private static void WriteSourceAnnotationValueShortValue(ref MessagePackWriter writer, SourceAnnotationValue.ShortValue value, int depth)
    {
        if (depth >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteMapHeader(3);
        writer.Write("unsigned");
        writer.Write(value.Unsigned);
        writer.Write("kind");
        writer.Write("short");
        writer.Write("value");
        writer.Write(value.Value);
    }

    private static SourceAnnotationValue.IntValue ReadSourceAnnotationValueIntValue(ref MessagePackReader reader)
    {
        var count = ReadMap(ref reader);
        ulong seen = 0;
        bool unsigned = default;
        long value = default;
        for (var i = 0; i < count; i++)
        {
            switch (ReadText(ref reader))
            {
                case "unsigned":
                    Seen(ref seen, 1UL);
                    unsigned = reader.ReadBoolean();
                    break;
                case "kind":
                    Seen(ref seen, 2UL);
                    if (ReadText(ref reader) != "int") throw new FormatException();
                    break;
                case "value":
                    Seen(ref seen, 4UL);
                    value = reader.ReadInt64();
                    break;
                default: throw new FormatException();
            }
        }
        if ((seen & 7UL) != 7UL) throw new FormatException();
        reader.Depth--;
        return new SourceAnnotationValue.IntValue(unsigned, value);
    }

    private static void WriteSourceAnnotationValueIntValue(ref MessagePackWriter writer, SourceAnnotationValue.IntValue value, int depth)
    {
        if (depth >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteMapHeader(3);
        writer.Write("unsigned");
        writer.Write(value.Unsigned);
        writer.Write("kind");
        writer.Write("int");
        writer.Write("value");
        writer.Write(value.Value);
    }

    private static SourceAnnotationValue.LongValue ReadSourceAnnotationValueLongValue(ref MessagePackReader reader)
    {
        var count = ReadMap(ref reader);
        ulong seen = 0;
        bool unsigned = default;
        long value = default;
        for (var i = 0; i < count; i++)
        {
            switch (ReadText(ref reader))
            {
                case "unsigned":
                    Seen(ref seen, 1UL);
                    unsigned = reader.ReadBoolean();
                    break;
                case "kind":
                    Seen(ref seen, 2UL);
                    if (ReadText(ref reader) != "long") throw new FormatException();
                    break;
                case "value":
                    Seen(ref seen, 4UL);
                    value = reader.ReadInt64();
                    break;
                default: throw new FormatException();
            }
        }
        if ((seen & 7UL) != 7UL) throw new FormatException();
        reader.Depth--;
        return new SourceAnnotationValue.LongValue(unsigned, value);
    }

    private static void WriteSourceAnnotationValueLongValue(ref MessagePackWriter writer, SourceAnnotationValue.LongValue value, int depth)
    {
        if (depth >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteMapHeader(3);
        writer.Write("unsigned");
        writer.Write(value.Unsigned);
        writer.Write("kind");
        writer.Write("long");
        writer.Write("value");
        writer.Write(value.Value);
    }

    private static SourceAnnotationValue.BooleanValue ReadSourceAnnotationValueBooleanValue(ref MessagePackReader reader)
    {
        var count = ReadMap(ref reader);
        ulong seen = 0;
        bool unsigned = default;
        long value = default;
        for (var i = 0; i < count; i++)
        {
            switch (ReadText(ref reader))
            {
                case "unsigned":
                    Seen(ref seen, 1UL);
                    unsigned = reader.ReadBoolean();
                    break;
                case "kind":
                    Seen(ref seen, 2UL);
                    if (ReadText(ref reader) != "boolean") throw new FormatException();
                    break;
                case "value":
                    Seen(ref seen, 4UL);
                    value = reader.ReadInt64();
                    break;
                default: throw new FormatException();
            }
        }
        if ((seen & 7UL) != 7UL) throw new FormatException();
        reader.Depth--;
        return new SourceAnnotationValue.BooleanValue(unsigned, value);
    }

    private static void WriteSourceAnnotationValueBooleanValue(ref MessagePackWriter writer, SourceAnnotationValue.BooleanValue value, int depth)
    {
        if (depth >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteMapHeader(3);
        writer.Write("unsigned");
        writer.Write(value.Unsigned);
        writer.Write("kind");
        writer.Write("boolean");
        writer.Write("value");
        writer.Write(value.Value);
    }

    private static SourceAnnotationValue.StringValue ReadSourceAnnotationValueStringValue(ref MessagePackReader reader)
    {
        var count = ReadMap(ref reader);
        ulong seen = 0;
        bool unsigned = default;
        string? value = default;
        for (var i = 0; i < count; i++)
        {
            switch (ReadText(ref reader))
            {
                case "unsigned":
                    Seen(ref seen, 1UL);
                    unsigned = reader.ReadBoolean();
                    break;
                case "kind":
                    Seen(ref seen, 2UL);
                    if (ReadText(ref reader) != "string") throw new FormatException();
                    break;
                case "value":
                    Seen(ref seen, 4UL);
                    value = ReadText(ref reader);
                    break;
                default: throw new FormatException();
            }
        }
        if ((seen & 7UL) != 7UL) throw new FormatException();
        reader.Depth--;
        return new SourceAnnotationValue.StringValue(unsigned, value!);
    }

    private static void WriteSourceAnnotationValueStringValue(ref MessagePackWriter writer, SourceAnnotationValue.StringValue value, int depth)
    {
        if (depth >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteMapHeader(3);
        writer.Write("unsigned");
        writer.Write(value.Unsigned);
        writer.Write("kind");
        writer.Write("string");
        writer.Write("value");
        IrMessagePack.WriteString(ref writer, value.Value);
    }

    private static SourceAnnotationValue.FloatValue ReadSourceAnnotationValueFloatValue(ref MessagePackReader reader)
    {
        var count = ReadMap(ref reader);
        ulong seen = 0;
        bool unsigned = default;
        long bits = default;
        for (var i = 0; i < count; i++)
        {
            switch (ReadText(ref reader))
            {
                case "unsigned":
                    Seen(ref seen, 1UL);
                    unsigned = reader.ReadBoolean();
                    break;
                case "kind":
                    Seen(ref seen, 2UL);
                    if (ReadText(ref reader) != "float") throw new FormatException();
                    break;
                case "bits":
                    Seen(ref seen, 4UL);
                    bits = reader.ReadInt64();
                    break;
                default: throw new FormatException();
            }
        }
        if ((seen & 7UL) != 7UL) throw new FormatException();
        reader.Depth--;
        return new SourceAnnotationValue.FloatValue(unsigned, bits);
    }

    private static void WriteSourceAnnotationValueFloatValue(ref MessagePackWriter writer, SourceAnnotationValue.FloatValue value, int depth)
    {
        if (depth >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteMapHeader(3);
        writer.Write("unsigned");
        writer.Write(value.Unsigned);
        writer.Write("kind");
        writer.Write("float");
        writer.Write("bits");
        writer.Write(value.Bits);
    }

    private static SourceAnnotationValue.DoubleValue ReadSourceAnnotationValueDoubleValue(ref MessagePackReader reader)
    {
        var count = ReadMap(ref reader);
        ulong seen = 0;
        bool unsigned = default;
        long bits = default;
        for (var i = 0; i < count; i++)
        {
            switch (ReadText(ref reader))
            {
                case "unsigned":
                    Seen(ref seen, 1UL);
                    unsigned = reader.ReadBoolean();
                    break;
                case "kind":
                    Seen(ref seen, 2UL);
                    if (ReadText(ref reader) != "double") throw new FormatException();
                    break;
                case "bits":
                    Seen(ref seen, 4UL);
                    bits = reader.ReadInt64();
                    break;
                default: throw new FormatException();
            }
        }
        if ((seen & 7UL) != 7UL) throw new FormatException();
        reader.Depth--;
        return new SourceAnnotationValue.DoubleValue(unsigned, bits);
    }

    private static void WriteSourceAnnotationValueDoubleValue(ref MessagePackWriter writer, SourceAnnotationValue.DoubleValue value, int depth)
    {
        if (depth >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteMapHeader(3);
        writer.Write("unsigned");
        writer.Write(value.Unsigned);
        writer.Write("kind");
        writer.Write("double");
        writer.Write("bits");
        writer.Write(value.Bits);
    }

    private static SourceAnnotationValue.ClassValue ReadSourceAnnotationValueClassValue(ref MessagePackReader reader)
    {
        var count = ReadMap(ref reader);
        ulong seen = 0;
        bool unsigned = default;
        SourceClassifier? classifier = default;
        int arrayDimensions = default;
        for (var i = 0; i < count; i++)
        {
            switch (ReadText(ref reader))
            {
                case "unsigned":
                    Seen(ref seen, 1UL);
                    unsigned = reader.ReadBoolean();
                    break;
                case "kind":
                    Seen(ref seen, 2UL);
                    if (ReadText(ref reader) != "class") throw new FormatException();
                    break;
                case "classifier":
                    Seen(ref seen, 4UL);
                    classifier = ReadSourceClassifier(ref reader);
                    break;
                case "arrayDimensions":
                    Seen(ref seen, 8UL);
                    arrayDimensions = reader.ReadInt32();
                    break;
                default: throw new FormatException();
            }
        }
        if ((seen & 15UL) != 15UL) throw new FormatException();
        reader.Depth--;
        return new SourceAnnotationValue.ClassValue(unsigned, classifier!, arrayDimensions);
    }

    private static void WriteSourceAnnotationValueClassValue(ref MessagePackWriter writer, SourceAnnotationValue.ClassValue value, int depth)
    {
        if (depth >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteMapHeader(4);
        writer.Write("unsigned");
        writer.Write(value.Unsigned);
        writer.Write("kind");
        writer.Write("class");
        writer.Write("classifier");
        WriteSourceClassifier(ref writer, value.Classifier, depth + 1);
        writer.Write("arrayDimensions");
        writer.Write(value.ArrayDimensions);
    }

    private static SourceAnnotationValue.EnumValue ReadSourceAnnotationValueEnumValue(ref MessagePackReader reader)
    {
        var count = ReadMap(ref reader);
        ulong seen = 0;
        bool unsigned = default;
        SourceClassifier? classifier = default;
        string? name = default;
        for (var i = 0; i < count; i++)
        {
            switch (ReadText(ref reader))
            {
                case "unsigned":
                    Seen(ref seen, 1UL);
                    unsigned = reader.ReadBoolean();
                    break;
                case "kind":
                    Seen(ref seen, 2UL);
                    if (ReadText(ref reader) != "enum") throw new FormatException();
                    break;
                case "classifier":
                    Seen(ref seen, 4UL);
                    classifier = ReadSourceClassifier(ref reader);
                    break;
                case "name":
                    Seen(ref seen, 8UL);
                    name = ReadText(ref reader);
                    break;
                default: throw new FormatException();
            }
        }
        if ((seen & 15UL) != 15UL) throw new FormatException();
        reader.Depth--;
        return new SourceAnnotationValue.EnumValue(unsigned, classifier!, name!);
    }

    private static void WriteSourceAnnotationValueEnumValue(ref MessagePackWriter writer, SourceAnnotationValue.EnumValue value, int depth)
    {
        if (depth >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteMapHeader(4);
        writer.Write("unsigned");
        writer.Write(value.Unsigned);
        writer.Write("kind");
        writer.Write("enum");
        writer.Write("classifier");
        WriteSourceClassifier(ref writer, value.Classifier, depth + 1);
        writer.Write("name");
        IrMessagePack.WriteString(ref writer, value.Name);
    }

    private static SourceAnnotationValue.AnnotationValue ReadSourceAnnotationValueAnnotationValue(ref MessagePackReader reader)
    {
        var count = ReadMap(ref reader);
        ulong seen = 0;
        bool unsigned = default;
        SourceAnnotation? value = default;
        for (var i = 0; i < count; i++)
        {
            switch (ReadText(ref reader))
            {
                case "unsigned":
                    Seen(ref seen, 1UL);
                    unsigned = reader.ReadBoolean();
                    break;
                case "kind":
                    Seen(ref seen, 2UL);
                    if (ReadText(ref reader) != "annotation") throw new FormatException();
                    break;
                case "value":
                    Seen(ref seen, 4UL);
                    value = ReadSourceAnnotation(ref reader);
                    break;
                default: throw new FormatException();
            }
        }
        if ((seen & 7UL) != 7UL) throw new FormatException();
        reader.Depth--;
        return new SourceAnnotationValue.AnnotationValue(unsigned, value!);
    }

    private static void WriteSourceAnnotationValueAnnotationValue(ref MessagePackWriter writer, SourceAnnotationValue.AnnotationValue value, int depth)
    {
        if (depth >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteMapHeader(3);
        writer.Write("unsigned");
        writer.Write(value.Unsigned);
        writer.Write("kind");
        writer.Write("annotation");
        writer.Write("value");
        WriteSourceAnnotation(ref writer, value.Value, depth + 1);
    }

    private static SourceAnnotationValue.ArrayValue ReadSourceAnnotationValueArrayValue(ref MessagePackReader reader)
    {
        var count = ReadMap(ref reader);
        ulong seen = 0;
        bool unsigned = default;
        SourceAnnotationValue[]? value = default;
        for (var i = 0; i < count; i++)
        {
            switch (ReadText(ref reader))
            {
                case "unsigned":
                    Seen(ref seen, 1UL);
                    unsigned = reader.ReadBoolean();
                    break;
                case "kind":
                    Seen(ref seen, 2UL);
                    if (ReadText(ref reader) != "array") throw new FormatException();
                    break;
                case "value":
                    Seen(ref seen, 4UL);
                    value = ReadArray(ref reader, ReadSourceAnnotationValue);
                    break;
                default: throw new FormatException();
            }
        }
        if ((seen & 7UL) != 7UL) throw new FormatException();
        reader.Depth--;
        return new SourceAnnotationValue.ArrayValue(unsigned, value!);
    }

    private static void WriteSourceAnnotationValueArrayValue(ref MessagePackWriter writer, SourceAnnotationValue.ArrayValue value, int depth)
    {
        if (depth >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteMapHeader(3);
        writer.Write("unsigned");
        writer.Write(value.Unsigned);
        writer.Write("kind");
        writer.Write("array");
        writer.Write("value");
        if (depth + 1 >= BirJson.MaxDepth) throw new FormatException();
        writer.WriteArrayHeader(value.Value.Length);
        foreach (var item in value.Value)
        {
            WriteSourceAnnotationValue(ref writer, item, depth + 2);
        }
    }

    private delegate T Reader<T>(ref MessagePackReader reader);
    private static T[] ReadArray<T>(ref MessagePackReader reader, Reader<T> read)
    {
        Enter(ref reader);
        var count = reader.ReadArrayHeader();
        var values = new T[count];
        for (var i = 0; i < count; i++) values[i] = read(ref reader);
        reader.Depth--;
        return values;
    }
    private static int ReadMap(ref MessagePackReader reader)
    {
        Enter(ref reader);
        return reader.ReadMapHeader();
    }
    private static void Enter(ref MessagePackReader reader)
    {
        if (reader.Depth++ >= BirJson.MaxDepth) throw new FormatException();
    }
    private static string Discriminator(MessagePackReader reader, string property)
    {
        var count = ReadMap(ref reader);
        string? result = null;
        for (var i = 0; i < count; i++)
        {
            if (ReadText(ref reader) == property)
            {
                if (result != null) throw new FormatException();
                result = ReadText(ref reader);
            }
            else reader.Skip();
        }
        return result ?? throw new FormatException();
    }
    private static void Seen(ref ulong seen, ulong bit)
    {
        if ((seen & bit) != 0) throw new FormatException();
        seen |= bit;
    }
    private static string ReadText(ref MessagePackReader reader) => IrMessagePack.ReadString(ref reader);
}
