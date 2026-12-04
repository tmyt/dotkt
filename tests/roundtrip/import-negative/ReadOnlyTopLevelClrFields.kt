package roundtrip.importnegative

import fieldprojection.topLevelReadOnly
import fieldprojection.topLevelRestricted

fun writeFieldVal() { topLevelReadOnly = 0 }
fun writePrivateSetField() { topLevelRestricted = 0 }
