import Fixture.Converted
import kotlin.clr.conversionTarget

fun main() {
    val value = Converted()
    val ordinary = Converted.op_ExplicitTo_Type_System_Ns_Int32_From_Type_Fixture_Ns_Converted(value, conversionTarget<Int>())
    val modified = Converted.op_ExplicitTo_Optional_Of_Type_System_Ns_Runtime_Ns_CompilerServices_Ns_IsReadOnlyAttribute_On_Type_System_Ns_Int32_End_From_Type_Fixture_Ns_Converted(
        value, conversionTarget<Int>())
    check(ordinary == 1 && modified == 2)
    println("CONVERSION_TARGET_SHAPES_OK")
}
