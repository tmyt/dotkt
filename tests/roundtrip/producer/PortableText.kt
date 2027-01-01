@file:Suppress("DEPRECATION")

package roundtrip.portabletext

fun replaceText(value: String, old: String, new: String, ignoreCase: Boolean): String = value.replace(old, new, ignoreCase)
fun replaceFirstChar(value: String, old: Char, new: Char): String = value.replaceFirst(old, new, true)
fun repeatedText(value: CharSequence, count: Int): String = value.repeat(count)
fun textVector(value: StringBuilder): Array<CharSequence> = arrayOf<CharSequence>(value)
fun echoTextVector(values: Array<CharSequence>): Array<CharSequence> = values
fun writeTextVector(values: Array<CharSequence>, value: StringBuilder) { values[0] = value }
fun capitalizedText(value: String): String = value.capitalize()
fun uppercaseText(value: String): String = value.uppercase()
fun lowercaseText(value: String): String = value.lowercase()
fun titlecaseCharacter(value: Char): String = value.titlecase()
fun savedUppercase(): (String) -> String = String::uppercase
inline fun inlineLowercase(value: String): String = value.lowercase()
fun emptyDefault(value: String = String()): String = value
inline fun withEmptyText(block: (String) -> String): String = block(String())
fun controlCharacter(value: Char): Boolean = value.isISOControl()
fun savedReplacement(): (String, String, String, Boolean) -> String = String::replace
class SavedText(val value: CharSequence?)
fun appendText(output: Appendable, text: CharSequence?) = output.append(text)
fun textKind(value: Any) = 1
fun textKind(value: CharSequence) = 2
fun textKind(value: Appendable) = 3
open class TextBase(val text: CharSequence, val vector: Array<CharSequence>)
inline fun saveBuilder(read: () -> StringBuilder?) = SavedText(read())
inline fun observeReplacement(value: String, old: String, new: String, block: (String) -> String): String =
    block(value.replace(old, new))
