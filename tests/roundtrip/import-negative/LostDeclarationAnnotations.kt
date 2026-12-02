package roundtrip.importnegative

import roundtrip.annotationproperties.oldApi
import roundtrip.annotationproperties.riskyApi

fun useRestrictedLibraryApis() {
    oldApi()
    riskyApi()
}
