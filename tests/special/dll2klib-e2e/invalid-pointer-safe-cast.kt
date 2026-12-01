package invalidpointercast

import kotlin.clr.ClrPointer
import System.Collections.Generic.IReadOnlyList

fun asList(value: ClrPointer<Int>): IReadOnlyList<Int>? = value as? IReadOnlyList<Int>
