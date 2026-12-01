// Keep the FSharp.Core polyfill collision observable regardless of the F# SDK installed by the runner.
namespace System.Diagnostics.CodeAnalysis { internal enum DynamicallyAccessedMemberTypes { None } }
namespace System.Runtime.CompilerServices { internal enum UnsafeAccessorKind { Method } }
