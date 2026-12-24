import NUnit.Framework.TestAttribute

class NestedAliasTests {
    @TestAttribute
    fun nestedConcreteCollectionsKeepTheirElementTypes() {
        val rows = ArrayList<ArrayList<Int>>()
        rows.add(arrayListOf(1))
        check(rows[0][0] == 1)

        val nullableRows = ArrayList<ArrayList<Int?>>(2)
        nullableRows.add(arrayListOf(null, 3))
        check(nullableRows[0][0] == null && nullableRows[0][1] == 3)

        val copies = ArrayList<ArrayList<Int>>(rows)
        check(copies[0] === rows[0])
    }
}
