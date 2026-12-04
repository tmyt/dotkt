fun ordinary() = System.Runtime.CompilerServices.IteratorStateMachineAttribute(String::class)

val runtimeType: kotlin.reflect.KClass<*> get() = error("not a constant")

@System.Runtime.CompilerServices.IteratorStateMachineAttribute(runtimeType)
fun notAnAnnotationConstant() {}
