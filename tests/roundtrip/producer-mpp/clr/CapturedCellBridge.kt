package capturedcellbridge

import roundtrip.defaultcapture.capturedCellDefault
import roundtrip.defaultcapture.capturedCellLambdaDefault
import roundtrip.defaultcapture.inlineCapturedCellDefault
import roundtrip.defaultcapture.inlineDeferredCell
import roundtrip.defaultcapture.inlineDeferredSharedCell
import roundtrip.defaultcapture.inlineSharedCell
import roundtrip.defaultcapture.sharedCellDefault

// Imported captured-cell defaults evaluated by this module and published again:
// inside an inline body, and inside a default of this module's own.
inline fun relayedCapturedCells(): Int = capturedCellDefault() * 100 + inlineCapturedCellDefault()
fun nestedCapturedCellDefault(value: Int = capturedCellDefault() + capturedCellLambdaDefault()): Int = value

// The same producer cells, named again from this module's published inline body.
inline fun relayedSharedCells(): Int =
    sharedCellDefault() + inlineSharedCell { it } + inlineDeferredSharedCell { it } + inlineDeferredCell { it }
