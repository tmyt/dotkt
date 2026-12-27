package roundtriptests.throwabledescription

import NUnit.Framework.TestAttribute
import DotKt.Tests.Suppression.NativeObservableDescription
import DotKt.Tests.Suppression.NativeMessageDescription
import DotKt.Tests.Suppression.ThrowableDescriptionBoundaryFactory
import roundtrip.throwabledescription.*

private const val opaqueDescription = "opaque first line\n   at user-owned text\nCaused by: still opaque"

private fun sameFailure(expected: Throwable, action: () -> Any?) {
    val actual = try { action(); null } catch (failure: Throwable) { failure }
    check(actual === expected)
}

class ThrowableDescriptionBoundariesTests {
    @TestAttribute
    fun sourceDescriptionIsShortAcrossTheProducerBoundary() {
        val native = ThrowableDescriptionBoundaryFactory.Captured()
        val source = native as Throwable
        val expected = "System.Exception: native-root"
        val typed = sourceThrowableDescription(source)
        val opaque = sourceAnyDescription(source)
        val generic = sourceGenericDescription(source)
        val caught = try { throw source } catch (failure: Throwable) { failure }
        val caughtDescription = sourceThrowableDescription(caught)
        val causeMessage = causeOnlyMessage(source)
        val nativeNullMessage = NativeMessageDescription(null)
        val nativeEmptyMessage = NativeMessageDescription("")
        check(nativeNullMessage.message == null)
        check(nativeEmptyMessage.message == "" && nativeEmptyMessage.Message == "")
        val nullMessage = nativeNullMessage as Throwable
        val emptyMessage = nativeEmptyMessage as Throwable
        val actual = listOf(typed, opaque, generic, caughtDescription, causeMessage,
            sourceThrowableDescription(nullMessage), sourceThrowableDescription(emptyMessage))
        check(actual == listOf(expected, expected, expected, expected, expected,
            "DotKt.Tests.Suppression.NativeMessageDescription", "DotKt.Tests.Suppression.NativeMessageDescription: ")) {
            actual.joinToString("\n---\n")
        }
        val genericException = ThrowableDescriptionBoundaryFactory.Generic() as Throwable
        check(sourceThrowableDescription(genericException) ==
            "DotKt.Tests.Suppression.NativeGenericDescription`1[System.String]: generic")
        check(sourceThrowableDescription(ProducerDefaultDescription()) ==
            "roundtrip.throwabledescription.ProducerDefaultDescription: producer-default")

        var child: Throwable = RuntimeException("chain-leaf")
        var expectedMessage = "chain-leaf"
        repeat(8) {
            val runtimeName = (child as System.Exception).GetType().ToString()
            expectedMessage = "$runtimeName: $expectedMessage"
            val parent = wrapCauseOnly(child)
            check(parent.cause === child && parent.message == expectedMessage)
            child = parent
        }
    }

    @TestAttribute
    fun authoredAndNativeOverridesRemainOpaqueAndAreCalledOnce() {
        val authored = ProducerObservableDescription(opaqueDescription, null)
        val native = NativeObservableDescription(opaqueDescription, null)
        check(sourceThrowableDescription(authored) == opaqueDescription && authored.calls == 1)
        check(sourceAnyDescription(authored) == opaqueDescription && authored.calls == 2)
        check(sourceGenericDescription(authored) == opaqueDescription && authored.calls == 3)
        check(sourceThrowableDescription(native as Throwable) == opaqueDescription && native.Calls == 1)
        check(sourceAnyDescription(native) == opaqueDescription && native.Calls == 2)
        check(sourceGenericDescription(native) == opaqueDescription && native.Calls == 3)
        check(nativeThrowableDescription(authored) == opaqueDescription && authored.calls == 4)
        check(nativeThrowableDescription(native as Throwable) == opaqueDescription && native.Calls == 4)
        check(causeOnlyMessage(authored) == opaqueDescription && authored.calls == 5)
        check(causeOnlyMessage(native as Throwable) == opaqueDescription && native.Calls == 5)
    }

    @TestAttribute
    fun formatterFailuresKeepTheirIdentityWithoutRetryOrFallback() {
        val nativeSentinel = System.Exception("formatting sentinel")
        val sentinel = nativeSentinel as Throwable
        val authored = ProducerObservableDescription("unreachable", sentinel)
        val native = NativeObservableDescription("unreachable", nativeSentinel)
        sameFailure(sentinel) { sourceThrowableDescription(authored) }
        sameFailure(sentinel) { nativeThrowableDescription(authored) }
        sameFailure(sentinel) { detailedThrowableDescription(authored) }
        sameFailure(sentinel) { causeOnlyMessage(authored) }
        check(authored.calls == 4)
        sameFailure(sentinel) { sourceThrowableDescription(native as Throwable) }
        sameFailure(sentinel) { nativeThrowableDescription(native as Throwable) }
        sameFailure(sentinel) { detailedThrowableDescription(native as Throwable) }
        sameFailure(sentinel) { causeOnlyMessage(native as Throwable) }
        check(native.Calls == 4)
    }

    @TestAttribute
    fun explicitNativeFormattingAndDetailedTraversalRemainSeparate() {
        val native = ThrowableDescriptionBoundaryFactory.Captured()
        val source = native as Throwable
        val nativeBefore = nativeThrowableDescription(source)
        check(nativeBefore.contains("native-cause") && nativeBefore.contains("   at "))
        source.addSuppressed(RuntimeException("logical-suppressed"))
        check(nativeThrowableDescription(source) == nativeBefore)
        val detailed = detailedThrowableDescription(source)
        check(detailed.substringBefore('\n') == "System.Exception: native-root")
        check(detailed.contains("   at ") && detailed.contains("Caused by (depth 1): "))
        check(detailed.contains("native-cause") && detailed.contains("Suppressed (depth 1): "))
        check(detailed.indexOf("native-cause") == detailed.lastIndexOf("native-cause"))
        check(detailed.contains("logical-suppressed"))
        val authored = ProducerObservableDescription(opaqueDescription, null)
        authored.addSuppressed(RuntimeException("authored-suppressed"))
        val authoredDetails = detailedThrowableDescription(authored)
        check(authoredDetails.startsWith(opaqueDescription) && authored.calls == 1)
        check(authoredDetails.contains("kotlin-cause") && authoredDetails.contains("authored-suppressed"))
    }
}
