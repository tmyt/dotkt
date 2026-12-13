package ByRefLikeInterop

import NUnit.Framework.TestAttribute

class ScopeCollisionTicket

class ScopedRefStructIdentityTests {
    @TestAttribute
    fun localClassDoesNotChangeImportedRefStructNullComparison() {
        var calls = 0
        check(ByRefLikeApi.MakeScopeCollisionTicket(++calls) != null)
        check(null != ByRefLikeApi.MakeScopeCollisionTicket(++calls))
        check(calls == 2)
    }
}
