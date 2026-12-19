package pluginprobe.identity

import pluginprobe.api.CompositeBox as GeneratedBox
import pluginprobe.api.GenerateBox

@GenerateBox
class Marked

fun platformReadsImportedBox(): String = importedBox().value

fun localBox(value: LocalGeneratedBox?): LocalGeneratedBox? = value

typealias LocalGeneratedBox = GeneratedBox
