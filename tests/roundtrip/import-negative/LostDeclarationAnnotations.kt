package roundtrip.importnegative

import roundtrip.annotationproperties.oldApi
import roundtrip.annotationproperties.riskyApi
import roundtrip.annotationproperties.privatePreviewApi
import roundtrip.annotationproperties.AnnotationHost
import roundtrip.annotationproperties.legacy

fun useRestrictedLibraryApis() {
    oldApi()
    riskyApi()
    privatePreviewApi()
    AnnotationHost.legacy
}
