package kotlin.clr

/**
 * Publishes a Kotlin class through its ordinary CLR type and property metadata.
 *
 * The class must be public, top-level and final, with an implicit [Any] base
 * and a public primary constructor containing only public `val` or `var`
 * parameters. Its property types must have ordinary CLR representations.
 */
@Target(AnnotationTarget.CLASS)
@Retention(AnnotationRetention.BINARY)
public annotation class ClrClass
