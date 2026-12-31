using System.Buffers;
using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Reflection.Metadata;
using DotKt.Bir;
using DotKt.Klib.Metadata;
using Google.Protobuf;
using MessagePack;
using QNameKind = DotKt.Klib.Metadata.QualifiedNameTable.Types.QualifiedName.Types.Kind;

internal sealed partial class AssemblyScanner
{
    private const int HasDefault = 1 << 1;
    private const int SecondaryConstructor = 1 << 4;
    private const string AttributeSuffix = "Attribute";
    private const string ConstructorPlan = "dotkt.attributeConstructors";

    private sealed record AnnotationConstructor(ProjectedConstructor Original, Constructor View,
        string Key, int Arity, int[] Required);

    private sealed record AttributeViewDraft(Constructor Constructor, string Canonical, string?[] Aliases);
    private readonly ConcurrentDictionary<Class, AttributeViewDraft[]> _attributeViewDrafts =
        new(ReferenceEqualityComparer.Instance);

    private void ProjectAttributeConstructors(TypeDefinitionHandle owner, Class target,
        IReadOnlyList<ProjectedConstructor> constructors, IReadOnlyList<AttributeNamedArgument> namedArguments,
        NameTable names, bool platformMarshalAs)
    {
        var source = new List<AnnotationConstructor>();
        foreach (var original in constructors)
        {
            var method = _md.GetMethodDefinition(original.Handle);
            if ((method.Attributes & (MethodAttributes.MemberAccessMask | MethodAttributes.Static)) != MethodAttributes.Public ||
                NativeAnnotationSlots(_md, method.Signature) is not { } slots) continue;
            var binding = ClrExternalAnnotation(names, owner);
            var key = RawSignatureTypeProvider.ConstructorKey(_md, original.Handle);
            AddStringAnnotationArgument(binding, names, "constructorKey", key);
            AddBooleanAnnotationArgument(binding, names, "annotationOnly", true);
            var view = new Constructor
            {
                Flags = (original.Declaration.Flags & ~SecondaryConstructor) | 1,
                ValueParameter = { original.Declaration.ValueParameter.Select(parameter => parameter.Clone()) },
                ConstructorAnnotation = { binding },
            };
            AddLowPriorityAnnotation(view.ConstructorAnnotation, names);
            var arity = view.ValueParameter.Count;
            RenameFixedAttributeParameters(view.ValueParameter, namedArguments, names);
            var required = new List<int>();
            for (var i = 0; i < arity; i++)
            {
                var parameter = view.ValueParameter[i];
                if (slots[i].Element == NativeAnnotationValues.ClassToken)
                {
                    parameter.Type = ClassLiteralAnnotationType(names, slots[i].Array);
                    if (slots[i].Array && parameter.VarargElementType is not null)
                        parameter.VarargElementType = parameter.Type.Argument.Single().Type.Clone();
                }
                // Optional without a Constant row can describe an ordinary
                // interop call, but supplies no fixed CustomAttribute value.
                if ((parameter.Flags & HasDefault) != 0 && parameter.VarargElementType is null)
                {
                    var row = ParameterSlot(_md, method, i + 1);
                    if (row.IsNil || _md.GetParameter(row).GetDefaultValue().IsNil)
                        parameter.Flags &= ~HasDefault;
                }
                if ((parameter.Flags & HasDefault) == 0 && parameter.VarargElementType is null)
                    required.Add(i);
            }
            foreach (var named in namedArguments)
            {
                var parameter = new ValueParameter
                {
                    Name = names.String(named.Name),
                    Type = named.ClassLiteralArray is bool array
                        ? ClassLiteralAnnotationType(names, array) : named.Type.Clone(),
                    Flags = 1 | HasDefault,
                };
                parameter.ParameterAnnotation.Add(ClrAttributeNamedArgumentAnnotation(names, named.Kind, named.Name));
                view.ValueParameter.Add(parameter);
            }
            source.Add(new(original, view, key, arity, required.ToArray()));
        }
        if (source.Count == 0) return;

        // This existing pseudo-attribute projects the documented enum form;
        // the Int16 form remains an actual constructor and explicit spelling.
        var bare = platformMarshalAs
            ? source.SingleOrDefault(ctor => ctor.Original.Declaration.ValueParameter is [var slot] &&
                slot.Type.HasClassName && names.ClassName(slot.Type.ClassName) == "System.Runtime.InteropServices.UnmanagedType")
            : source.Count == 1 ? source[0] : null;
        if (bare != null)
        {
            // Keep ordinary construction direct when the annotation surface
            // did not change any slots.
            if (bare.View.ValueParameter.SequenceEqual(bare.Original.Declaration.ValueParameter))
                bare.Original.Declaration.Flags &= ~SecondaryConstructor;
            else target.Constructor.Add(bare.View);
        }
        else if (!platformMarshalAs && CompatibleAnnotationChain(source) is { } chain)
        {
            var primary = chain[^1].View.Clone();
            var minimum = chain[0].Arity;
            for (var i = minimum; i < chain[^1].Arity; i++)
                primary.ValueParameter[i].Flags |= HasDefault;
            var binding = primary.ConstructorAnnotation[0];
            binding.Argument.Remove(binding.Argument.Single(arg => names.StringValue(arg.NameId) == "constructorKey"));
            primary.CompilerPluginData.Add(new CompilerPluginData
            {
                PluginId = names.String(ConstructorPlan),
                Data = EncodePlan(chain),
            });
            target.Constructor.Add(primary);
        }

        // Overloaded attributes always have a stable exact spelling for each
        // supported constructor, including when their bare view also works.
        if (constructors.Count(ctor => (_md.GetMethodDefinition(ctor.Handle).Attributes &
                (MethodAttributes.MemberAccessMask | MethodAttributes.Static)) == MethodAttributes.Public) > 1)
        {
            if (AllowsRepeatedAttributeApplications(owner))
                target.ClassAnnotation.Add(new Annotation
                {
                    Id = names.Class("kotlin.annotation.Repeatable", MetadataAttributes.StdlibClassifierAssembly),
                });
            var full = names.StringValue(names.QualifiedNames.QualifiedName[target.FqName].ShortName);
            var stem = full.EndsWith(AttributeSuffix, StringComparison.Ordinal) ? full[..^AttributeSuffix.Length] : full;
            _attributeViewDrafts.TryAdd(target, source.Select(ctor =>
                DraftAttributeView(owner, stem, ctor, names)).OrderBy(view => view.Canonical, StringComparer.Ordinal).ToArray());
        }
    }

    private static AnnotationConstructor[]? CompatibleAnnotationChain(List<AnnotationConstructor> source)
    {
        var chain = source.OrderBy(ctor => ctor.Arity).ToArray();
        // An omitted vararg may already be materialized as an empty array at
        // the IR boundary. Keep those constructors on explicit declarations.
        if (chain.Any(ctor => ctor.View.ValueParameter.Take(ctor.Arity).Any(slot => slot.VarargElementType is not null)))
            return null;
        for (var i = 1; i < chain.Length; i++)
        {
            var shorter = chain[i - 1];
            var longer = chain[i];
            if (longer.Arity == shorter.Arity || !longer.Required.Any(index => index >= shorter.Arity) ||
                !shorter.View.ValueParameter.Take(shorter.Arity)
                    .SequenceEqual(longer.View.ValueParameter.Take(shorter.Arity)) ||
                !shorter.Original.PhysicalParameters.SequenceEqual(longer.Original.PhysicalParameters.Take(shorter.Arity)))
                return null;
        }
        return chain;
    }

    private static ByteString EncodePlan(IReadOnlyList<AnnotationConstructor> chain)
    {
        var buffer = new ArrayBufferWriter<byte>();
        var writer = new MessagePackWriter(buffer);
        writer.WriteArrayHeader(chain.Count);
        foreach (var ctor in chain)
        {
            writer.WriteArrayHeader(3);
            writer.Write(ctor.Key);
            writer.Write(ctor.Arity);
            writer.WriteArrayHeader(ctor.Required.Length);
            foreach (var index in ctor.Required) writer.Write(index);
        }
        writer.Flush();
        return ByteString.CopyFrom(buffer.WrittenSpan);
    }

    private AttributeViewDraft DraftAttributeView(TypeDefinitionHandle owner, string stem,
        AnnotationConstructor ctor, NameTable names)
    {
        var method = _md.GetMethodDefinition(ctor.Original.Handle);
        var signature = method.DecodeSignature(new RawSignatureTypeProvider((reader, handle) =>
        {
            if (_publicTypeCatalog.TryResolveDefinition(reader, handle, out var resolved))
                (reader, handle) = (resolved.Reader, resolved.Handle);
            var (scope, name) = NativeSignatureReader.NominalLeaf(reader, handle);
            return Escape(new AssemblyName(scope).Name + "\0" + name);
        }), default!);
        var stable = FormattableString.Invariant($"{signature.Header.RawValue}:{signature.RequiredParameterCount}:") +
            string.Concat(signature.ParameterTypes.Select(slot => FormattableString.Invariant($"{slot.Length}:{slot}")));
        var canonicalStem = AttributeAliases.IsIdentifier(stem) ? stem : "ClrAttribute";
        var canonical = canonicalStem + "Ctor_" + Escape(AssemblySimpleName(_md) + "\0" + ExactMetadataTypeName(owner) + "\0" + stable) +
            AttributeSuffix;
        var labels = method.GetParameters().Select(_md.GetParameter).Where(p => p.SequenceNumber > 0)
            .OrderBy(p => p.SequenceNumber).Select(p => _md.GetString(p.Name)).ToArray();
        var label = labels.Length == ctor.Arity && labels.Distinct(StringComparer.Ordinal).Count() == ctor.Arity &&
            labels.All(AttributeAliases.IsIdentifier)
            ? stem + (ctor.Arity == 0 ? "Parameterless" : string.Concat(labels.Select(Pascal))) + AttributeSuffix
            : null;
        var slots = NativeAnnotationSlots(_md, method.Signature)!;
        var types = slots.Select((slot, i) =>
        {
            var projected = ctor.Original.Declaration.ValueParameter[i].Type;
            if (slot.Array && projected.Argument.Count == 1) projected = projected.Argument[0].Type;
            var type = slot.Enum && projected.HasClassName
                ? names.StringValue(names.QualifiedNames.QualifiedName[projected.ClassName].ShortName)
                : slot.Element == NativeAnnotationValues.ClassToken ? "Type" : slot.Element.ToString();
            return type + (slot.Array ? "Array" : "");
        });
        // A type name can itself be the ambiguous parameter label. Keep the
        // common spelling reserved; don't redirect it to the type's constructor.
        var qualifier = (ctor.Arity == 0 ? "Parameterless" : string.Concat(types)) + AttributeSuffix;
        return new(ctor.View, canonical, [label, stem + qualifier, stem + "ByType_" + qualifier]);
    }

    private static string Pascal(string label) => char.ToUpperInvariant(label[0]) + label[1..];
    private static string Escape(string text) => string.Concat(text.Select(character =>
        char.IsAsciiLetterOrDigit(character) ? character.ToString()
            : "_" + ((int)character).ToString("X4", CultureInfo.InvariantCulture) + "_"));

    private AttributeViewCandidate[] AddAttributeViews(PackageFragment fragment, NameTable names)
    {
        var candidates = new List<AttributeViewCandidate>();
        var declarations = fragment.Class.ToDictionary(klass => klass.FqName);
        foreach (var target in fragment.Class.ToArray())
        {
            if (!_attributeViewDrafts.TryRemove(target, out var drafts)) continue;
            var parent = names.QualifiedNames.QualifiedName[target.FqName].ParentQualifiedName;
            var nested = parent >= 0 && names.QualifiedNames.QualifiedName[parent].Kind == QNameKind.Class;
            foreach (var draft in drafts)
            {
                var fqName = names.AttributeView(parent, draft.Canonical, SignatureDecoderSeeds.ClassifierAssembly(_md));
                var view = new Class
                {
                    FqName = fqName,
                    Flags = target.Flags,
                    Supertype = { target.Supertype.Select(type => type.Clone()) },
                    TypeParameter = { target.TypeParameter.Select(parameter => parameter.Clone()) },
                    ClassAnnotation = { target.ClassAnnotation.Select(annotation => annotation.Clone()) },
                    Constructor = { draft.Constructor },
                };
                // This classifier denotes a selected constructor view, not the
                // native TypeDef. Only its constructor binds to the CLR owner.
                var projection = view.ClassAnnotation.Single(a => a.Id == names.Class("kotlin.clr.ClrExternal"));
                AddBooleanAnnotationArgument(projection, names, "annotationOnly", true);
                fragment.Class.Add(view);
                fragment.ClassName.Add(fqName);
                if (nested)
                    declarations[parent].NestedClassName.Add(names.QualifiedNames.QualifiedName[fqName].ShortName);
                // Alias writers publish closed, zero-parameter classifiers.
                // A generic view is still addressable by its full exact name.
                var labels = view.TypeParameter.Count != 0 ? null
                    : draft.Aliases.OfType<string>().Distinct(StringComparer.Ordinal)
                    .Where(AttributeAliases.IsIdentifier).Select(label =>
                        new AttributeViewAlias(label, names.String(label),
                            names.String(label[..^AttributeSuffix.Length]))).ToArray();
                candidates.Add(new(fqName, nested ? parent : -1, draft.Canonical, labels));
            }
        }
        return candidates.ToArray();
    }
}
