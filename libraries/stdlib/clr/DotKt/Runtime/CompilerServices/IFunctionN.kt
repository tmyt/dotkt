package DotKt.Runtime.CompilerServices

/** CLR invocation contract for ordinary, boxable Kotlin function values of arity 23 and above. */
public interface IFunctionN {
    public val Arity: Int

    /** The array must have exactly [Arity] elements. */
    public fun Invoke(arguments: Array<Any?>): Any?
}
