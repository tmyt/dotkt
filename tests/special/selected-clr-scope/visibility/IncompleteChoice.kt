import ScopeCase.Choice
import ScopeCase.FirstChoice

fun incomplete(value: Choice): Int = when (value) {
    is FirstChoice -> 1
}
