import NUnit.Framework.TestAttribute
import NrtOverrides.Base
import NrtOverrides.Wrapper
import NrtOverrides.GenericWrapper
import NrtOverrides.Invariant
import NrtOverrides.IDescription
import NrtOverrides.InterfaceWrapper
import NrtOverrides.InterfaceOverride
import NrtOverrides.UnrelatedDescription
import NrtOverrides.JoinsDescription
import NrtOverrides.JoinedDescriptionOverride
import NrtOverrides.IInheritedLookup
import NrtOverrides.LookupBase
import NrtOverrides.JoinsLookup
import NrtOverrides.ILookupWithContext
import NrtOverrides.JoinsLookupWithContext
import NrtOverrides.IInheritedGenericLookup
import NrtOverrides.JoinsGenericLookup
import NrtOverrides.OpenLookup
import NrtOverrides.INestedLookup
import NrtOverrides.JoinsCompatibleNestedLookup
import NrtOverrides.JoinsConflictingNestedLookup
import NrtOverrides.Triple
import NrtOverrides.JoinsReconciledDescription
import NrtOverrides.IIndexLookup
import NrtOverrides.JoinsIndexLookup
import NrtOverrides.JoinsHiddenDescription
import NrtOverrides.IAlternateDescription
import NrtOverrides.ICompatibleDescription
import NrtOverrides.JoinsCompatibleDescription
import NrtOverrides.GenericInterfaceWrapper
import NrtOverrides.IArrayDescription
import NrtOverrides.MixedInterfaceWrapper
import NrtOverrides.ClassOverridesHiddenDescription

private class InheritDescription : Wrapper()
private class InheritGeneric : GenericWrapper()
private class InheritImplicitInterface : InterfaceWrapper()
private class InheritImplicitOverride : InterfaceOverride()
private class InheritJoinedOverride : JoinedDescriptionOverride()
private class InheritJoinedDescription : JoinsDescription()
private class OverrideJoinedDescription : JoinsDescription() {
    override fun Describe(name: String?): String = "kotlin override"
}
private class InheritJoinedLookup : JoinsLookup()
private open class ReimplementJoinedLookup : JoinsLookup(), IInheritedLookup {
    override fun Lookup(key: String): String = "kotlin"
}
private class OverrideReimplementedLookup : ReimplementJoinedLookup() {
    override fun Lookup(key: String): String = "kotlin override"
}
private open class FinalReimplementedLookup : JoinsLookup(), IInheritedLookup {
    final override fun Lookup(key: String): String = "kotlin final"
}
private class NullableReimplementedLookup<T> : JoinsLookupWithContext<T?>(), ILookupWithContext<T?> {
    override fun Lookup(key: String): String = "kotlin nullable interface"
}
private class InheritGenericLookup : JoinsGenericLookup()
private class InheritOpenLookup : OpenLookup<String>()
private class InheritCompatibleNestedLookup : JoinsCompatibleNestedLookup()
private class InheritConflictingNestedLookup : JoinsConflictingNestedLookup()
private class InheritReconciledDescription : JoinsReconciledDescription()
private class InheritIndexLookup : JoinsIndexLookup()
private class InheritHiddenDescription : JoinsHiddenDescription()
private class InheritCompatible : JoinsCompatibleDescription()
private class InheritGenericInterface : GenericInterfaceWrapper()
private class InheritMixedInterface : MixedInterfaceWrapper()

class NrtOverrideTests {
    @TestAttribute
    fun reintroducedInterfaceDoesNotReuseItsFinalClassImplementation() {
        val implementation = ReimplementJoinedLookup()
        check(implementation.Lookup("direct") == "kotlin")
        check((implementation as IInheritedLookup).Lookup("interface") == "kotlin")
        check((implementation as LookupBase).Lookup(null) == "base lookup")

        val overridden = OverrideReimplementedLookup()
        check((overridden as ReimplementJoinedLookup).Lookup("direct") == "kotlin override")
        check((overridden as IInheritedLookup).Lookup("interface") == "kotlin override")
        check((overridden as LookupBase).Lookup(null) == "base lookup")

        val final = FinalReimplementedLookup()
        check((final as IInheritedLookup).Lookup("interface") == "kotlin final")
        check((final as LookupBase).Lookup(null) == "base lookup")

        val nullable = NullableReimplementedLookup<Int>()
        val nullableFace: ILookupWithContext<Int?> = nullable
        check(nullableFace.Lookup("interface") == "kotlin nullable interface")
        check((nullable as LookupBase).Lookup(null) == "base lookup")
    }

    @TestAttribute
    fun interfaceIntroducedByAClassReusesTheInheritedMethodWithoutChangingItsSurface() {
        check(UnrelatedDescription().Describe(null) == "base")
        val joined = InheritJoinedDescription()
        check(joined.Describe(null) == "base")
        check((joined as IDescription).Describe("interface") == "base")
        val overridden = OverrideJoinedDescription()
        check((overridden as UnrelatedDescription).Describe(null) == "kotlin override")
        check((overridden as IDescription).Describe("interface") == "kotlin override")
        check((InheritJoinedOverride() as IDescription).Describe("interface") == "joined override")

        val lookup = InheritJoinedLookup()
        check(lookup.Lookup(originalKey = null) == "base lookup")
        check((lookup as IInheritedLookup).Lookup(key = "interface") == "interface")
        val generic = InheritGenericLookup()
        check(generic.Search(originalKey = null) == "base generic search")
        check((generic as IInheritedGenericLookup<String>).Search(key = "generic") == "generic")
        val openLookup = InheritOpenLookup()
        check(openLookup.Search(originalKey = null) == "base generic search")
        check((openLookup as IInheritedGenericLookup<String>).Search(key = "open") == "open")
        check((InheritCompatible() as ICompatibleDescription).Describe(null) == "base")

        val key = Triple<Invariant<String>, String, String?>()
        check((InheritCompatibleNestedLookup() as INestedLookup<Invariant<String>>).Find(key) == "nested")
        val conflicting = InheritConflictingNestedLookup()
        check(conflicting.Find(Triple<Invariant<String>, String?, String?>()) == "conflicting nested")
        check((conflicting as INestedLookup<Invariant<String>>).Find(key) == "conflicting nested")
        check((InheritReconciledDescription() as IDescription).Describe("interface") == "interface")

        val hidden = InheritHiddenDescription()
        val direct: String = hidden.Describe("direct")
        check(direct == "base")
        check((hidden as IDescription).Describe("interface") == "base")
        check((hidden as IAlternateDescription).Describe("alternate") == "base")

        val indexed = InheritIndexLookup()
        val indexedInterface: IIndexLookup = indexed
        indexed[null] = "direct index"
        check(indexedInterface["interface"] == "direct index")
        indexedInterface["interface"] = "interface index"
        check(indexed[null] == "interface index")
    }

    @TestAttribute
    fun inheritedSlotDoesNotBecomeAbstractWhenAnOverrideWidensNullability() {
        val wrapper = InheritDescription()
        val base: Base = wrapper
        check(base.Describe("ok") == "ok")
        check(wrapper.Describe(null) == "missing")
        check(wrapper.Describe(42) == "42")
        check(wrapper.Required("ok") == "ok")
        check(wrapper.Make(null).length == 4)
        check(base.Make("base") == "base")
        check(wrapper[null] == "indexed")
        val generic = InheritGeneric()
        check(generic.Choose(null, 0) == "first")
        check(generic.Choose(0, null) == "second")
        check(generic.Count(Invariant<String>()) == 1)
    }

    @TestAttribute
    fun implicitInterfaceImplementationDoesNotLeaveAnAbstractObligation() {
        val wrapper = InheritImplicitInterface()
        val description: IDescription = wrapper
        check(description.Describe("ok") == "ok")
        check(wrapper.Describe(null).length == 7)
        check(wrapper.Describe(42) == "42")
        check(InheritImplicitOverride().Describe(null) == "overridden")
        val joined: IDescription = InheritJoinedOverride()
        check(joined.Describe("ok") == "joined override")

        val generic = InheritGenericInterface()
        check(generic.Render(Invariant<String>()) == "generic")
        check(generic.Render(Invariant<String?>()) == "generic")

        val mixed = InheritMixedInterface()
        val explicit: IArrayDescription<String> = mixed
        val implicit: IArrayDescription<Any> = mixed
        check(explicit.Read(null) == "explicit")
        check(implicit.Read(null) == "implicit")
        check(mixed.Read(null as Array<Any>?) == "implicit")
        check(mixed.Read(arrayOf<String>("value")) == "separate")
        check(ClassOverridesHiddenDescription().Describe("value") == "class")
    }
}
