using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

sealed partial class ReferenceMetadataIndex
{
    readonly HashSet<string> _virtualArrayPublicationDeclarations = new(StringComparer.Ordinal);

    // The directive is a stdlib producer input only: neither its declaration nor
    // its applications need to survive into the metadata for another module.
    internal void CaptureVirtualArrayPublicationDeclarations(IEnumerable<BirFileDeclaration> roots)
    {
        const string directive = "kotlin.clr.ClrVirtualArrayPublication";
        static bool IsDirective(BirAttribute attribute) =>
            attribute.Attr.OrDefault() is TypeNode.Fqn { Name: directive, DeclarationAssembly: null };
        foreach (var root in roots)
        {
            if (root.Types.OrEmpty().Any(type => type.Name.OrDefault() == directive))
                root.Types = root.Types.Value.Where(type => type.Name.OrDefault() != directive).ToArray();
            foreach (var method in root.Types.OrEmpty().SelectMany(type => type.Methods.OrEmpty()))
            {
                if (!method.Attrs.OrEmpty().Any(IsDirective)) continue;
                method.Attrs = method.Attrs.Value.Where(attribute => !IsDirective(attribute)).ToArray();
                _virtualArrayPublicationDeclarations.Add(method.DeclarationId.Value);
            }
        }
    }

    internal bool SelectsVirtualArrayPublication(string declarationId) =>
        declarationId != null && _virtualArrayPublicationDeclarations.Contains(declarationId);

    // The BIR role belongs to this declaration, not to a name or use site.
    // Install the same binding as an inline marker before indexing aliases.
    void NormalizeStdlibBindings(IEnumerable<BirFileDeclaration> roots, IBirTypeDeclaration[] types)
    {
        const string typeAlias = "kotlin.clr.ClrTypeAlias";
        const string arrayFactory = "kotlin.clr.ClrArrayFactory";
        foreach (var type in types)
        {
            var role = type switch {
                BirClassDefinition declaration => declaration.StdlibType.OrDefault(),
                BirInterfaceDefinition declaration => declaration.StdlibType.OrDefault(),
                _ => null,
            };
            if (role == null) continue;
            UnsignedArrayElementKind? nativeArrayElement = role switch {
                "ubyteArray" => UnsignedArrayElementKind.UByte,
                "ushortArray" => UnsignedArrayElementKind.UShort,
                "uintArray" => UnsignedArrayElementKind.UInt,
                "ulongArray" => UnsignedArrayElementKind.ULong,
                _ => null,
            };
            if (nativeArrayElement != null)
            {
                if (type is not BirClassDefinition array)
                    throw new InvalidOperationException($"Unsigned-array role '{role}' requires a value class");
                CaptureUnsignedArrayView(array, nativeArrayElement.Value);
                array.StdlibType = default;
                continue;
            }
            var target = role switch {
                "sequence" => "System.Collections.Generic.IEnumerable",
                "ubyte" => "System.Byte",
                "ushort" => "System.UInt16",
                "uint" => "System.UInt32",
                "ulong" => "System.UInt64",
                _ => throw new InvalidOperationException($"Unknown stdlib classifier role '{role}'"),
            };
            type.Attrs = Bind(type.Attrs.OrEmpty(), type.Name.Value, typeAlias, target, "");
            switch (type)
            {
                case BirClassDefinition declaration: declaration.StdlibType = default; break;
                case BirInterfaceDefinition declaration: declaration.StdlibType = default; break;
            }
        }
        foreach (var method in roots.SelectMany(root => root.Methods.OrEmpty()))
        {
            if (method.StdlibFactory.OrDefault() is not { } role) continue;
            if (role != "arrayOf") throw new InvalidOperationException($"Unknown stdlib factory role '{role}'");
            method.Attrs = Bind(method.Attrs.OrEmpty(), method.DeclarationId.Value, arrayFactory, "vararg");
            method.StdlibFactory = default;
        }

        BirAttribute[] Bind(BirAttribute[] attributes, string declaration, string marker, params string[] values)
        {
            if (attributes.Any(attribute => attribute.Attr.OrDefault() is TypeNode.Fqn type
                    && (type.Name == marker || type.Name == "kotlin.clr.ClrIntrinsic")))
                throw new InvalidOperationException($"Stdlib declaration '{declaration}' has both a built-in role and an inline CLR binding");
            if (!_compilerRuntimeSourceTypes.Contains(marker))
                throw new InvalidOperationException($"Stdlib binding marker '{marker}' must be declared in this module");
            var (owner, constructor) = CompilerRuntimeConstructor(marker);
            var text = new TypeNode.Fqn("kotlin.String");
            return [.. attributes, new BirAttribute {
                Attr = owner,
                ConstructorDeclarationId = constructor,
                ArgTypes = values.Select(_ => (TypeNode)text).ToArray(),
                Args = values.Select(value => (IBirAttributeValue)new BirConstant {
                    Type = text, Value = new BirLiteral.TextLiteral(value),
                }).ToArray(),
            }];
        }
    }
}
