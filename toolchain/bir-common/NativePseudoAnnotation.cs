#nullable enable
using System.Reflection;
using System.Reflection.Metadata;
using System.Runtime.InteropServices;

namespace DotKt.Bir;

// PersistedAssemblyBuilder consumes these applications rather than writing a
// CustomAttribute row. A selector is still required: the CLR facts do not say
// whether the user wrote the pseudo-attribute or the compiler set the flags.
internal readonly record struct NativePseudoAnnotation(NativePseudoAnnotation.Kind Storage, uint Mask = 0)
{
    internal enum Kind { CustomAttribute, Flags, ImplFlags, FieldOffset, Layout, Marshal, MethodImpl, Import }

    internal const string InteropContractAssembly = "System.Runtime.InteropServices";
    private const string Interop = InteropContractAssembly + ".";
    private const string Compiler = "System.Runtime.CompilerServices.";

    internal string? FixedEnum => Storage switch
    {
        Kind.Layout => Interop + "LayoutKind",
        Kind.Marshal => Interop + "UnmanagedType",
        Kind.MethodImpl => Compiler + "MethodImplOptions",
        _ => null,
    };

    internal static bool IsFrameworkAssembly(string? name) =>
        NativeAnnotationValues.IsPrimitiveAssembly(name) || name == InteropContractAssembly;

#pragma warning disable SYSLIB0050 // Inspect metadata flags, not formatter-based serialization.
    internal static NativePseudoAnnotation Of(HandleKind owner, string type) => (owner, type) switch
    {
        (HandleKind.TypeDefinition, Interop + "StructLayoutAttribute") => new(Kind.Layout),
        (HandleKind.TypeDefinition, Compiler + "SpecialNameAttribute") => new(Kind.Flags, (uint)TypeAttributes.SpecialName),
        (HandleKind.TypeDefinition, "System.SerializableAttribute") => new(Kind.Flags, (uint)TypeAttributes.Serializable),
        (HandleKind.TypeDefinition, Interop + "ComImportAttribute") => new(Kind.Flags, (uint)TypeAttributes.Import),
        (HandleKind.TypeDefinition, Interop + "WindowsRuntime.WindowsRuntimeImportAttribute") => new(Kind.Flags, (uint)TypeAttributes.WindowsRuntime),
        (HandleKind.MethodDefinition, Compiler + "MethodImplAttribute") => new(Kind.MethodImpl),
        (HandleKind.MethodDefinition, Interop + "DllImportAttribute") => new(Kind.Import),
        (HandleKind.MethodDefinition, Interop + "PreserveSigAttribute") => new(Kind.ImplFlags, (uint)MethodImplAttributes.PreserveSig),
        (HandleKind.MethodDefinition, Compiler + "SpecialNameAttribute") => new(Kind.Flags, (uint)MethodAttributes.SpecialName),
        (HandleKind.PropertyDefinition, Compiler + "SpecialNameAttribute") => new(Kind.Flags, (uint)PropertyAttributes.SpecialName),
        (HandleKind.FieldDefinition, Interop + "FieldOffsetAttribute") => new(Kind.FieldOffset),
        (HandleKind.FieldDefinition, "System.NonSerializedAttribute") => new(Kind.Flags, (uint)FieldAttributes.NotSerialized),
        (HandleKind.FieldDefinition, Compiler + "SpecialNameAttribute") => new(Kind.Flags, (uint)FieldAttributes.SpecialName),
        (HandleKind.FieldDefinition or HandleKind.Parameter, Interop + "MarshalAsAttribute") => new(Kind.Marshal),
        (HandleKind.Parameter, Interop + "InAttribute") => new(Kind.Flags, (uint)ParameterAttributes.In),
        (HandleKind.Parameter, Interop + "OutAttribute") => new(Kind.Flags, (uint)ParameterAttributes.Out),
        (HandleKind.Parameter, Interop + "OptionalAttribute") => new(Kind.Flags, (uint)ParameterAttributes.Optional),
        _ => default,
    };
#pragma warning restore SYSLIB0050

    // The leading FieldMarshal value uses the CLI compressed unsigned encoding.
    internal static bool ValidMarshalCode(int value) => value is >= 0 and <= 0x1fffffff;

    internal (SignatureTypeCode Code, string? Enum)? NamedOperand(int value, string name) => (Storage, value, name) switch
    {
        (Kind.Layout, _, "CharSet") => (SignatureTypeCode.Int32, Interop + "CharSet"),
        (Kind.Layout, (int)LayoutKind.Sequential or (int)LayoutKind.Explicit, "Pack" or "Size") => (SignatureTypeCode.Int32, null),
        (Kind.Marshal, (int)UnmanagedType.LPArray or (int)UnmanagedType.ByValArray, "ArraySubType") =>
            (SignatureTypeCode.Int32, Interop + "UnmanagedType"),
        (Kind.Marshal, (int)UnmanagedType.LPArray or (int)UnmanagedType.ByValArray or (int)UnmanagedType.ByValTStr, "SizeConst") =>
            (SignatureTypeCode.Int32, null),
        (Kind.Marshal, (int)UnmanagedType.LPArray, "SizeParamIndex") => (SignatureTypeCode.Int16, null),
        (Kind.Marshal, (int)UnmanagedType.IUnknown or (int)UnmanagedType.IDispatch or (int)UnmanagedType.Interface, "IidParameterIndex") =>
            (SignatureTypeCode.Int32, null),
        (Kind.Marshal, (int)UnmanagedType.SafeArray, "SafeArraySubType") =>
            (SignatureTypeCode.Int32, Interop + "VarEnum"),
        (Kind.Marshal, (int)UnmanagedType.SafeArray, "SafeArrayUserDefinedSubType") or
        (Kind.Marshal, (int)UnmanagedType.CustomMarshaler, "MarshalTypeRef") =>
            (NativeAnnotationValues.ClassToken, null),
        (Kind.Marshal, (int)UnmanagedType.CustomMarshaler, "MarshalType" or "MarshalCookie") =>
            (SignatureTypeCode.String, null),
        _ => null,
    };

    internal bool ValidNamedIntegral(string name, int value) => Storage == Kind.Layout
        ? name switch
        {
            // None and Ansi encode as the same flag. A selected row cannot
            // recover an authored None, even when the name was explicit.
            "CharSet" => value is (int)CharSet.Ansi or (int)CharSet.Unicode or (int)CharSet.Auto,
            "Pack" => value is >= 0 and <= ushort.MaxValue,
            _ => value >= 0,
        }
        : ValidMarshalCode(value);
}
