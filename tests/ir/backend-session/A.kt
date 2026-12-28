import backendsession.selected
import backendsession.fromDefault

// Exercise both an imported inline SAM and a default argument's lifted lambda.
fun answer(): String = selected(compareBy<String> { it.length }.compare("a", "b") + fromDefault())
