import NUnit.Framework.TestAttribute
import NrtOverrides.Base
import NrtOverrides.Wrapper
import NrtOverrides.GenericWrapper
import NrtOverrides.Invariant
import NrtOverrides.IDescription
import NrtOverrides.InterfaceWrapper
import NrtOverrides.InterfaceOverride
import NrtOverrides.JoinedDescriptionOverride
import NrtOverrides.GenericInterfaceWrapper
import NrtOverrides.IArrayDescription
import NrtOverrides.MixedInterfaceWrapper
import NrtOverrides.ClassOverridesHiddenDescription

private class InheritDescription : Wrapper()
private class InheritGeneric : GenericWrapper()
private class InheritImplicitInterface : InterfaceWrapper()
private class InheritImplicitOverride : InterfaceOverride()
private class InheritJoinedOverride : JoinedDescriptionOverride()
private class InheritGenericInterface : GenericInterfaceWrapper()
private class InheritMixedInterface : MixedInterfaceWrapper()

class NrtOverrideTests {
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
