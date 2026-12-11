package capturedcellbridge

import roundtrip.defaultcapture.capturedCellDefault
import roundtrip.defaultcapture.capturedCellLambdaDefault
import roundtrip.defaultcapture.inlineCapturedCellDefault

// Imported captured-cell defaults realized in this module and published again:
// inside an inline body, and inside a default of this module's own.
inline fun relayedCapturedCells(): Int = capturedCellDefault() * 100 + inlineCapturedCellDefault()
fun nestedCapturedCellDefault(value: Int = capturedCellDefault() + capturedCellLambdaDefault()): Int = value
