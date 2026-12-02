package kotlin.clr

/**
 * Publishes a Kotlin class through its ordinary CLR type and property metadata.
 *
 * The class must be public, top-level and final, with an implicit [Any] base
 * and a public primary constructor containing only public `val` or `var`
 * parameters. Slots support non-null scalar primitives, concrete ordinary
 * CLR reference types, and bare type parameters of the declaring class.
 * Arrays, other CLR value types, and explicitly nullable type parameters
 * are not supported.
 */
@Target(AnnotationTarget.CLASS)
@Retention(AnnotationRetention.BINARY)
public annotation class ClrClass
