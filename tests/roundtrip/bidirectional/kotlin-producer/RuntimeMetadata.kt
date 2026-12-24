import kotlin.reflect.full.companionObjectInstance
import roundtrip.entries.SuperRenderedEntry
import roundtrip.entries.producerStarEntryName

private enum class Tone(val hue: Int) {
    WARM(30), COLD(210);
    @kotlin.clr.ClrName("\$enumComparison\$1") fun unrelated(): String = "user"
}

private class Song { companion object { override fun toString() = "song" } }

private fun <T : Enum<T>> enumIndex(value: T) = value.ordinal

fun checkRuntimeMetadata() {
    check(producerStarEntryName(SuperRenderedEntry.SECOND) == "SECOND")
    check(producerStarEntryName(Tone.COLD) == "COLD")
    check(Tone.COLD.unrelated() == "user" && enumIndex(Tone.COLD) == 1)
    check(Song::class.companionObjectInstance.toString() == "song")
    check(Int::class.companionObjectInstance != null)
}
