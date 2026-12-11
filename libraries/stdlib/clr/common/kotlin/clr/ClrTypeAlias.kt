// @ClrTypeAlias marks a CLASS as a type alias to a .NET type: the Kotlin declaration *is* the named .NET type, so it is
// substituted away (NOT emitted) in the runtime/app assemblies and every use of it resolves to that .NET type. This is
// the TYPE-substitute role, split out of @ClrIntrinsic so the two concerns are separate:
//   - @ClrTypeAlias  on a CLASS   -> type-identity substitute  (kotlin.Int -> System.Int32, Iterable -> IEnumerable<T>)
//   - @ClrIntrinsic  on a MEMBER  -> call substitute           (List.size -> get_Count, String.format -> String.Format)
// bir2cir consumes it from the stdlib ref.dll by the FQN `kotlin.clr.ClrTypeAlias`. The
// REFERENCE assembly (bir2cir `--build-stdlib=metadata`) keeps the class and the attribute for round-trip metadata; the
// runtime/app assemblies substitute it away. Primitives (Int/Long/Byte/Short/Float/Double/Char/Boolean) carry it so the runtime
// typealias-strip is annotation-driven instead of a hard-coded compiler list.
//
// A non-core target declares the assembly that supplies its CLR definition.
// A same-named TypeDef in another assembly cannot satisfy that binding.
//
// This marker lives in the COMMON fragment (`clr/common/`), not the platform fragment: the unsigned value classes
// (UInt/UByte/UShort/ULong) are declared in common (`unsigned/src`, no platform actual) yet must carry @ClrTypeAlias to
// be substituted to System.UInt32/Byte/UInt16/UInt64. A platform-only declaration is invisible to common sources, so the
// annotation must be common; platform code (the primitive `actual`s in clr/builtins) still sees it (platform ⊇ common).
package kotlin.clr

@Target(AnnotationTarget.CLASS)
public annotation class ClrTypeAlias(val name: String, val assembly: String = "")
