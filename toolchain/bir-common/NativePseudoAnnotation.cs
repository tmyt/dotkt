#nullable enable
using System.Reflection;
using System.Reflection.Metadata;

namespace DotKt.Bir;

// PersistedAssemblyBuilder consumes these applications rather than writing a
// CustomAttribute row. A selector is still required: the CLR facts do not say
// whether the user wrote the pseudo-attribute or the compiler set the flags.
internal readonly record struct NativePseudoAnnotation(NativePseudoAnnotation.Kind Storage, uint Mask = 0)
{
    internal enum Kind { CustomAttribute, Flags, ImplFlags, FieldOffset, Layout, Marshal, MethodImpl, Import }

    private const string Interop = "System.Runtime.InteropServices.";
    private const string Compiler = "System.Runtime.CompilerServices.";

    internal string? FixedEnum => Storage switch
    {
        Kind.Layout => Interop + "LayoutKind",
        Kind.Marshal => Interop + "UnmanagedType",
        Kind.MethodImpl => Compiler + "MethodImplOptions",
        _ => null,
    };

    internal static bool IsFrameworkAssembly(string? name) =>
        NativeAnnotationValues.IsPrimitiveAssembly(name) || name == "System.Runtime.InteropServices";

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
}
