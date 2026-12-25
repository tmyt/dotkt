package kotlin.clr

// Requests the type tokens owned by the compiler's ordinary function representation.
@Target(AnnotationTarget.FUNCTION)
@Retention(AnnotationRetention.SOURCE)
internal annotation class ClrCanonicalFunctionCarriers
