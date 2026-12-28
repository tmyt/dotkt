package pluginprobe.api

@Target(AnnotationTarget.FUNCTION)
annotation class Marker

@Marker fun replaced(): Int = 881
fun retained(): Int = 882
