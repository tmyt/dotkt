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
import NrtOverrides.JoinsLookup
import NrtOverrides.IInheritedGenericLookup
import NrtOverrides.JoinsGenericLookup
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
private class InheritGenericLookup : JoinsGenericLookup()
private class InheritCompatible : JoinsCompatibleDescription()
private class InheritGenericInterface : GenericInterfaceWrapper()
private class InheritMixedInterface : MixedInterfaceWrapper()

class NrtOverrideTests {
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
        check((InheritCompatible() as ICompatibleDescription).Describe(null) == "base")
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
