#nullable enable
namespace DotKt.Bir;

internal static class NativePseudoAnnotation
{
    internal const string InteropContractAssembly = "System.Runtime.InteropServices";

    internal static bool IsFrameworkAssembly(string? name) =>
        NativeAnnotationValues.IsPrimitiveAssembly(name) || name == InteropContractAssembly;
}
