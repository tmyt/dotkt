package kotlin.clr

import kotlin.reflect.KClass

// The linker signature is for a method on the actual declaring type, not its
// Kotlin reflection classifier. For compiler-provided stdlib dependencies only.
@Target(AnnotationTarget.FUNCTION)
@Retention(AnnotationRetention.SOURCE)
@Repeatable
internal annotation class ClrRetainMethodMetadata(val signature: String, val owner: KClass<*>)
