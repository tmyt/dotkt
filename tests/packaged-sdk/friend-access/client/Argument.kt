import friendaccess.PublicBox
import friendaccess.makeSecret

fun hiddenArgument() = PublicBox(makeSecret()).item.x
