import ByRefLikeInterop.ByRefLikeApi
import ByRefLikeInterop.IRelayValue
import ByRefLikeInterop.IValueRelay
import ByRefLikeInterop.IStackFactory
import ByRefLikeInterop.IReferenceFactory
import ByRefLikeInterop.IDerivedReferenceFactory
import ByRefLikeInterop.IBoxFactory
import ByRefLikeInterop.BoxFactoryBase
import ByRefLikeInterop.IPlainFactory
import ByRefLikeInterop.ReferenceFactoryBase
import ByRefLikeInterop.KeyedRelay
import ByRefLikeInterop.NativeHeapFactory
import ByRefLikeInterop.NativeHiddenStackFactory
import ByRefLikeInterop.NativeStackFactory
import ByRefLikeInterop.RelayResult
import ByRefLikeInterop.SpecificRelayResult
import ByRefLikeInterop.StackFactoryBase
import NUnit.Framework.TestAttribute
import kotlin.clr.ClrRef

private open class KotlinValueRelay : IValueRelay {
    override fun <T : IRelayValue> Read(value: T): Int = value.Read()
    override fun <T : IRelayValue> Read(value: T, offset: Int): Int = value.Read() + offset
}

private class DerivedValueRelay : KotlinValueRelay() {
    override fun <T : IRelayValue> Read(value: T): Int = super.Read(value) + 1
}

private interface KotlinFactory { fun <T> Make(): RelayResult }
private class MixedFactory : KotlinFactory, IStackFactory {
    override fun <T> Make(): SpecificRelayResult = SpecificRelayResult().also { it.Tag = 42 }
}

private open class KotlinStackFactory : StackFactoryBase() {
    override fun <T> Make(): SpecificRelayResult = SpecificRelayResult().also { it.Tag = 17 }
}
private class InheritsStackFactory : KotlinStackFactory(), IStackFactory
private class InheritsNativeFactory : NativeStackFactory(), IStackFactory
private class InheritsHiddenFactory : NativeHiddenStackFactory(), IStackFactory
private class WiderInheritedFactory : NativeHeapFactory(), IReferenceFactory
private class MatchingInheritedFactory : ReferenceFactoryBase(), IDerivedReferenceFactory
private class InheritsBoxFactory : BoxFactoryBase(), IBoxFactory
private class ExplicitReferenceFactory : ReferenceFactoryBase(), IPlainFactory {
    override fun <T> Make(): SpecificRelayResult = SpecificRelayResult().also { it.Tag = 43 }
}
private class ExplicitNativeFactory : NativeHeapFactory(), IStackFactory {
    override fun <T> Make(): SpecificRelayResult = SpecificRelayResult().also { it.Tag = 31 }
}

private class IntKeyRelay : KeyedRelay<Int>() {
    override fun <T : IRelayValue> Read(value: T, key: ClrRef<Int>): Int = value.Read() + key.value
    override fun <T : IRelayValue> Read(value: T, key: String): Int = value.Read() + key.length
}

class RefLikeGenericOverrideTests {
    @TestAttribute fun inheritedMethodAdmitsTheFullNativeInterfaceDomain() {
        val factory: IStackFactory = InheritsStackFactory()
        check(factory.Make<String>().Tag == 17)
        check(ByRefLikeApi.MakeStack(factory).Tag == 17)
        check(ByRefLikeApi.MakeStack(InheritsNativeFactory()).Tag == 23)
        check(ByRefLikeApi.MakeStack(InheritsHiddenFactory()).Tag == 37)
        val wider: IReferenceFactory = WiderInheritedFactory()
        val matching: IReferenceFactory = MatchingInheritedFactory()
        check(wider.Make<String>().Tag == 29 && matching.Make<String>().Tag == 41)
        val boxed: IBoxFactory = InheritsBoxFactory()
        check(boxed.Box<String>().Tag == 47)
        val explicit: IPlainFactory = ExplicitReferenceFactory()
        check(explicit.Make<Int>().Tag == 43)
        check(ByRefLikeApi.MakeStack(ExplicitNativeFactory()).Tag == 31)
    }

    @TestAttribute fun preservesTheSelectedNativeGenericSlot() {
        check(ByRefLikeApi.ReadStack(KotlinValueRelay()) == 11)
        check(ByRefLikeApi.ReadStack(DerivedValueRelay()) == 12)
        check(ByRefLikeApi.ReadHeap(DerivedValueRelay()) == 10)
        check(ByRefLikeApi.ReadKeyed(IntKeyRelay()) == 23)
    }

    @TestAttribute fun nativeAdmissionDoesNotHideKotlinCovariantOverride() {
        val mixed = MixedFactory()
        val face: KotlinFactory = mixed
        check(face.Make<String>().Tag == 42)
        check(ByRefLikeApi.MakeStack(mixed).Tag == 42)
    }
}
