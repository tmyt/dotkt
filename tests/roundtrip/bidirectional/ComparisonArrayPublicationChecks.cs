using System;

static class ComparisonArrayPublicationChecks
{
    sealed class InheritsKotlin : KotlinArrayComparison { }
    sealed class InheritsExact : KotlinArrayComparison, IComparable<object> { }
    sealed class InheritsReflected : KotlinArraySlot, IComparable<Array> { }

    internal static void Run()
    {
        foreach (var receiver in new ComparisonArrayObserver[]
        {
            new ExactComparisonArrayObserver(),
            new RawComparisonArrayObserver(),
            new ReflectiveComparisonArrayObserver(),
            new InheritedNativeArrayComparison(),
        })
            if (!ComparisonArrayPublicationKt.checkNativeArrayComparison(receiver))
                throw new InvalidOperationException($"Comparison lost the repaired array or selected slot: {receiver.GetType()}");

        foreach (var receiver in new object[] { new InheritsKotlin(), new InheritsExact(), new InheritsReflected() })
            if (ComparisonArrayPublicationKt.compareKotlinOnlyArray(receiver) != 42)
                throw new InvalidOperationException($"Lost inherited Kotlin comparison: {receiver.GetType()}");
    }
}
