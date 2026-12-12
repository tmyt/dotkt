using System.Globalization;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// CLR P/INVOKE DECLARATIONS — consume Kotlin's `external` declaration fact together with the exact external
// DllImportAttribute application and normalize them into one physical CIR import descriptor. DllImportAttribute is a
// pseudo-custom attribute: it must not survive beside the descriptor as an ordinary attribute blob. ilemit receives
// every MethodDef/ImplMap decision explicitly and only writes it through Reflection.Emit's equivalent metadata API.
static partial class PInvokeLowering
{
    const string DllImport = "System.Runtime.InteropServices.DllImportAttribute";
    const string MarshalAs = "System.Runtime.InteropServices.MarshalAsAttribute";
    const string Out = "System.Runtime.InteropServices.OutAttribute";
    const string In = "System.Runtime.InteropServices.InAttribute";

    static readonly HashSet<string> ScalarTypes = new(StringComparer.Ordinal)
    {
        "System.SByte", "System.Byte", "System.Int16", "System.UInt16",
        "System.Int32", "System.UInt32", "System.Int64", "System.UInt64", "System.Single", "System.Double",
        "System.IntPtr", "System.UIntPtr",
    };

    internal static Dictionary<BirFunctionDeclaration, string> CaptureSourceOwners(IEnumerable<BirFileDeclaration> files)
    {
        var result = new Dictionary<BirFunctionDeclaration, string>(ReferenceEqualityComparer.Instance);
        foreach (var method in files.SelectMany(Methods))
            if (method.Mods.OrDefault()?.External.OrDefault() == true &&
                method.RoundtripDeclarationIdentity.OrDefault()?.DeclarationId.OrDefault() is { } id)
                result.Add(method, id);
        return result;
    }

    public static void Apply(BirFileDeclaration root, ReferenceMetadataIndex refs, IReadOnlySet<string> localEnums,
        Action<BirFunctionDeclaration> onImport = null)
    {
        foreach (var method in Methods(root))
        {
            ApplyMethod(method, refs, localEnums);
            if (method.Pinvoke.HasValue) onImport?.Invoke(method);
        }
    }

    static IEnumerable<BirFunctionDeclaration> Methods(BirFileDeclaration file) =>
        file.Methods.OrEmpty().Concat(file.Types.OrEmpty().SelectMany(Methods));

    // Owning declarations are flat; NestedIn records physical nesting. Do not
    // enter executable metadata payloads or body-local declaration templates.
    static BirFunctionDeclaration[] Methods(IBirTypeDeclaration type) => type switch {
        BirClassDefinition value => value.Methods.OrEmpty(),
        BirInterfaceDefinition value => value.Methods.OrEmpty(),
        BirEnumDefinition value => value.Methods.OrEmpty(),
        _ => throw new InvalidOperationException("Unaccounted P/Invoke declaration owner: " + type.GetType().Name),
    };

    static string StringConstant(BirFunctionDeclaration method, IBirAttributeValue node, string position)
    {
        if (node is BirConstant { Value.HasValue: true } constant && constant.Value.Value is BirLiteral.TextLiteral text)
            return text.Value;
        throw Error(method, $"{position} must be a constant String");
    }

    static bool BooleanConstant(BirFunctionDeclaration method, IBirAttributeValue node, string position)
    {
        if (node is BirConstant { Value.HasValue: true } constant && constant.Value.Value is BirLiteral.BooleanLiteral boolean)
            return boolean.Value;
        throw Error(method, $"{position} must be a constant Boolean");
    }

    static int EnumConstant(BirFunctionDeclaration method, IBirAttributeValue node, string position)
    {
        if (node is BirEnumValue value && value.PhysicalValue.HasValue &&
            int.TryParse(value.PhysicalValue.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result))
            return result;
        throw Error(method, $"{position} must be a resolved CLR enum constant");
    }

    // Keep source diagnostics recognizable as errors to MSBuild Exec, even at quiet verbosity.
    internal sealed class DiagnosticException(BirDeclarationPosition position, string message)
        : Exception("P/Invoke " + message)
    {
        public string Format()
        {
            var path = position?.F.OrDefault();
            var origin = string.IsNullOrEmpty(path) ? "bir2cir" : path;
            if (!string.IsNullOrEmpty(path) && position.L.OrDefault() is var line and > 0)
                origin += position.C.OrDefault() is var column and > 0 ? $"({line},{column})" : $"({line})";
            const string header = ": error DOTKTPINVOKE001:";
            // MSBuild Exec parses the first 400 characters for the diagnostic header.
            // Only a drive-letter prefix may contain a colon in its origin.
            int drive = path is { Length: >= 2 } && char.IsAsciiLetter(path[0]) && path[1] == ':' ? 2 : 0;
            return origin.Length + header.Length > 400 || (path?.IndexOf(':', drive) ?? -1) >= 0
                ? $"bir2cir{header} {Message} ({origin})"
                : $"{origin}{header} {Message}";
        }
    }

    static DiagnosticException Error(BirFunctionDeclaration method, string message) => new(method.Pos.OrDefault(), message);

    static void ApplyMethod(BirFunctionDeclaration method, ReferenceMetadataIndex refs, IReadOnlySet<string> localEnums)
    {
        var external = method.Mods.OrDefault()?.External.OrDefault() == true;
        var attrs = method.Attrs.OrEmpty();
        var imports = attrs.Where(attr => IsCoreDllImport(attr, refs)).ToArray();
        if (!external && imports.Length == 0) return;

        var name = method.Name.OrDefault() ?? "<unnamed>";
        if (!external)
            throw Error(method, $"'{name}': @DllImportAttribute requires an external function with no Kotlin body");
        if (imports.Length != 1)
            throw Error(method, $"'{name}': an external CLR function requires exactly one @DllImportAttribute application");
        if (!method.Static.OrDefault())
            throw Error(method, $"'{name}' must be static");
        if (method.TypeParams.OrEmpty().Length != 0)
            throw Error(method, $"'{name}' must not be generic");
        if (method.Abstract.OrDefault() || method.Virtual.OrDefault() || method.Override.OrDefault())
            throw Error(method, $"'{name}' must not occupy a managed virtual slot");

        var import = imports[0];
        if (!import.Args.HasValue || import.Args.Value.Length != 1)
            throw Error(method, $"'{name}' requires the DllImportAttribute(String) constructor");

        var module = StringConstant(method, import.Args.Value[0], "library name");
        if (module.Length == 0)
            throw Error(method, $"'{name}' has an empty native library name");
        var entryPoint = method.NativeImportDefaultName ?? name;
        var callingConvention = "winapi";
        var charSet = "none";
        var exactSpelling = false;
        var setLastError = false;
        var preserveSig = true;
        var bestFitMapping = false;
        var throwOnUnmappableChar = false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        // Reflection.Emit's raw DllImport pseudo-attribute API does not materialize the CLR Winapi default when the
        // field is omitted, whereas a C# DllImport declaration does. Conversely, explicitly writing CharSet.None
        // through that API produces AutoChar instead of the physical no-charset bits. State the exact pseudo fields
        // ilemit must write after this physical normalization; source-level presence is not an output fact.
        var pseudoFields = new List<string> { "CallingConvention" };

        foreach (var named in import.NamedArgs.OrEmpty())
            {
                var argumentName = named.Name.OrDefault()
                    ?? throw Error(method, $"'{name}' has an unnamed DllImport argument");
                if (named.Kind.OrDefault() != "field")
                    throw Error(method, $"'{name}' DllImport argument '{argumentName}' is not a CLR field");
                if (!seen.Add(argumentName))
                    throw Error(method, $"'{name}' repeats DllImport argument '{argumentName}'");
                var value = named.Value.OrDefault();
                switch (argumentName)
                {
                    case "EntryPoint": entryPoint = StringConstant(method, value, "EntryPoint"); break;
                    case "CallingConvention":
                        callingConvention = EnumConstant(method, value, "CallingConvention") switch
                        {
                            1 => "winapi", 2 => "cdecl", 3 => "stdcall", 4 => "thiscall", 5 => "fastcall",
                            var v => throw Error(method, $"'{name}' has unsupported CallingConvention value {v}"),
                        };
                        break;
                    case "CharSet":
                        charSet = EnumConstant(method, value, "CharSet") switch
                        {
                            1 => "none", 2 => "ansi", 3 => "unicode", 4 => "auto",
                            var v => throw Error(method, $"'{name}' has unsupported CharSet value {v}"),
                        };
                        break;
                    case "ExactSpelling": exactSpelling = BooleanConstant(method, value, "ExactSpelling"); break;
                    case "SetLastError": setLastError = BooleanConstant(method, value, "SetLastError"); break;
                    case "PreserveSig": preserveSig = BooleanConstant(method, value, "PreserveSig"); break;
                    case "BestFitMapping": bestFitMapping = BooleanConstant(method, value, "BestFitMapping"); break;
                    case "ThrowOnUnmappableChar":
                        throwOnUnmappableChar = BooleanConstant(method, value, "ThrowOnUnmappableChar");
                        break;
                    default:
                        throw Error(method, $"'{name}' has unsupported DllImport argument '{argumentName}'");
                }
                if (argumentName != "CallingConvention" && (argumentName != "CharSet" || charSet != "none"))
                    pseudoFields.Add(argumentName);
            }

        if (entryPoint != name && !seen.Contains("EntryPoint")) pseudoFields.Add("EntryPoint");
        ValidateSignature(method, name, refs, localEnums, charSet != "none");
        method.Pinvoke = new BirPInvoke
        {
            Module = module,
            EntryPoint = entryPoint,
            CallingConvention = callingConvention,
            CallingConventionType = new TypeNode.Fqn("System.Runtime.InteropServices.CallingConvention"),
            CharSet = charSet,
            CharSetType = new TypeNode.Fqn("System.Runtime.InteropServices.CharSet"),
            ExactSpelling = exactSpelling,
            SetLastError = setLastError,
            PreserveSig = preserveSig,
            BestFitMapping = bestFitMapping,
            ThrowOnUnmappableChar = throwOnUnmappableChar,
            PseudoFields = pseudoFields.ToArray(),
            // Reflection.Emit exposes DllImport as a pseudo-custom-attribute API. The exact constructor operand is
            // already resolved by bir2cir; ilemit consumes it only as that API's metadata handle, never as an emitted
            // CustomAttribute row or a member-selection request.
            AttributeCtorRef = (BirMemberReference)import.MemberRef.Value.DeepClone(),
        };
        method.Extern = true;
        method.Body = Array.Empty<IBirStatement>();
        if (method.Mods.HasValue)
        {
            var mods = method.Mods.Value;
            mods.External = default;
            if (mods == new BirModifiers()) method.Mods = default;
        }
        method.Attrs = attrs.Where(attribute => !ReferenceEquals(attribute, import)).ToArray();
    }

    static void ValidateSignature(
        BirFunctionDeclaration method,
        string name,
        ReferenceMetadataIndex refs,
        IReadOnlySet<string> localEnums,
        bool hasStringEncoding)
    {
        if (!method.Ret.HasValue)
            throw Error(method, $"'{name}' has no return type");
        var returnType = method.Ret.Value;
        if (returnType is TypeNode.Fqn { Name: "System.String", Args: null })
            ValidateStringMarshalling(method, $"'{name}' string return", method.RetAttrs.OrEmpty(), refs,
                hasStringEncoding, output: true);
        else if (returnType is not TypeNode.Fqn { Name: "System.Void" or "void" or "kotlin.Unit" } &&
            !SupportedScalar(returnType, refs, localEnums))
            throw Error(method,
                $"'{name}' does not support return type '{FieldLegality.Render(returnType)}'. " +
                "Use a supported blittable primitive, enum, IntPtr, UIntPtr, or an explicitly encoded string.");

        foreach (var parameter in method.Params.OrEmpty())
        {
            if (!parameter.Type.HasValue)
                throw Error(method, $"'{name}' has a parameter with no type");
            var type = parameter.Type.Value;
            var element = type is TypeNode.ByRef byRefType ? byRefType.Of : type;
            if (element is TypeNode.Fqn { Name: "System.String", Args: null })
            {
                var label = $"'{name}' string parameter '{parameter.Name.OrDefault() ?? "<unnamed>"}'";
                var output = ValidateDirection(method, label, parameter.Attrs.OrEmpty(), refs);
                if (output && type is not TypeNode.ByRef)
                    throw Error(method, $"{label} must be input-only; use StringBuilder for a writable buffer");
                ValidateStringMarshalling(method, label, parameter.Attrs.OrEmpty(), refs,
                    hasStringEncoding, output: type is TypeNode.ByRef);
                continue;
            }
            if (type is TypeNode.Fqn { Name: "System.Text.StringBuilder", Args: null } &&
                !SupportedScalar(type, refs, localEnums))
            {
                var label = $"'{name}' StringBuilder parameter '{parameter.Name.OrDefault() ?? "<unnamed>"}'";
                var standard = refs.ResolveRefTypeIn("System.Text.StringBuilder", "System.Runtime")
                    ?? refs.ResolveRefTypeIn("System.Text.StringBuilder", typeof(object).Assembly.GetName().Name);
                if (standard == null || refs.ResolveRefType("System.Text.StringBuilder") != standard)
                    throw Error(method, $"{label} requires the standard CLR System.Text.StringBuilder type");
                if (!ValidateDirection(method, label, parameter.Attrs.OrEmpty(), refs))
                    throw Error(method, $"{label} requires OutAttribute for its writable buffer");
                ValidateStringMarshalling(method, label, parameter.Attrs.OrEmpty(), refs,
                    hasStringEncoding, output: true);
                continue;
            }
            if (!SupportedScalar(type is TypeNode.ByRef byRef ? byRef.Of : type, refs, localEnums))
                throw Error(method,
                    $"'{name}' does not support parameter '{parameter.Name.OrDefault() ?? "<unnamed>"}' " +
                    $"of type '{FieldLegality.Render(type)}'. Use a supported blittable primitive, enum, IntPtr, " +
                    "UIntPtr, ClrRef of one of those types, an encoded string, or an explicitly directed StringBuilder.");
        }
    }

    // These pseudo-attributes must refer to the real CLR constructors: Reflection.Emit recognizes their names.
    // DllImportAttribute is a well-known platform pseudo-custom attribute. An application is an import exactly when its
    // selected constructor is declared by that type in the scope the application names; a same-named attribute in
    // another assembly is an ordinary attribute.
    static bool IsCoreDllImport(BirAttribute attr, ReferenceMetadataIndex refs)
    {
        var member = attr.MemberRef.OrDefault();
        return attr.AttrExternal.OrDefault() && member?.Kind.OrDefault() == "ctor"
            && member.DeclaringType.OrDefault() is TypeNode.Fqn { Name: DllImport }
            && member.Assembly.OrDefault() is { Length: > 0 } scope
            && refs.PlatformInteropType(DllImport) is { } platform && refs.ResolveRefTypeIn(DllImport, scope) == platform;
    }

    static BirMemberReference StandardStringCtor(BirFunctionDeclaration method, string label, BirAttribute attr,
        string fullName, string contract, ReferenceMetadataIndex refs)
    {
        var member = attr.MemberRef.OrDefault();
        var expected = refs.ResolveRefTypeIn(fullName, contract)
            ?? refs.ResolveRefTypeIn(fullName, typeof(object).Assembly.GetName().Name);
        if (!attr.AttrExternal.OrDefault() || member?.Kind.OrDefault() != "ctor" ||
            member.DeclaringType.OrDefault() is not TypeNode.Fqn owner || owner.Name != fullName ||
            expected == null || refs.ResolveRefTypeIn(fullName, member.Assembly.OrDefault()) != expected)
            throw Error(method, $"{label} requires the standard CLR {fullName} constructor");
        return member;
    }

    static bool ValidateDirection(BirFunctionDeclaration method, string label, BirAttribute[] attributes,
        ReferenceMetadataIndex refs)
    {
        var output = false;
        foreach (var attr in attributes.Where(a => a.Attr.OrDefault() is TypeNode.Fqn { Name: Out or In }))
        {
            var kind = ((TypeNode.Fqn)attr.Attr.Value).Name;
            if (StandardStringCtor(method, label, attr, kind, "System.Runtime", refs).ParameterTypes.OrEmpty().Length != 0)
                throw Error(method, $"{label} requires the parameterless CLR {kind} constructor");
            output |= kind == Out;
        }
        return output;
    }

    static void ValidateStringMarshalling(BirFunctionDeclaration method, string label, BirAttribute[] attributes,
        ReferenceMetadataIndex refs, bool hasStringEncoding, bool output)
    {
        var marshal = attributes.Where(attr => attr.Attr.OrDefault() is TypeNode.Fqn { Name: MarshalAs }).ToArray();
        if (marshal.Length == 0)
        {
            if (output && !hasStringEncoding)
                throw Error(method, $"{label} requires an explicit CharSet or MarshalAs encoding");
            return;
        }
        if (marshal.Length != 1 ||
            StandardStringCtor(method, label, marshal[0], MarshalAs, "System.Runtime.InteropServices", refs).ParameterTypes.OrEmpty() is not
                [TypeNode.Fqn { Name: "System.Runtime.InteropServices.UnmanagedType" or "System.Int16" }] ||
            marshal[0].NamedArgs.OrEmpty().Length != 0 ||
            marshal[0].Args.OrEmpty() is not [var value] ||
            MarshalAsValue(method, value) is not (
                (int)System.Runtime.InteropServices.UnmanagedType.LPStr or
                (int)System.Runtime.InteropServices.UnmanagedType.LPWStr or
                (int)System.Runtime.InteropServices.UnmanagedType.LPTStr or
                (int)System.Runtime.InteropServices.UnmanagedType.LPUTF8Str))
            throw Error(method, $"{label} supports only MarshalAs(LPStr, LPWStr, LPTStr, or LPUTF8Str)");
    }

    static int? MarshalAsValue(BirFunctionDeclaration method, IBirAttributeValue value) => value switch
    {
        BirEnumValue { Type.HasValue: true } e when
            e.Type.Value is TypeNode.Fqn { Name: "System.Runtime.InteropServices.UnmanagedType" } =>
            EnumConstant(method, e, "MarshalAs value"),
        BirConstant { Value.HasValue: true } c when c.Value.Value is BirLiteral.IntegerLiteral
            { Value: >= short.MinValue and <= short.MaxValue } literal => (int)literal.Value,
        _ => null,
    };

    static bool SupportedScalar(
        TypeNode type,
        ReferenceMetadataIndex refs,
        IReadOnlySet<string> localEnums) =>
        type is TypeNode.Fqn fqn && fqn.Args is null &&
        (ScalarTypes.Contains(fqn.Name) || localEnums.Contains(fqn.Name) || refs.IsEnumType(fqn));
}
